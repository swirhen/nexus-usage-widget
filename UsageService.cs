using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NexusUsageWidget;

internal sealed record LocalMonthlyUsage(
    double EstimatedCostUsd,
    double AllowanceUsd,
    double UsedPercent,
    double RemainingPercent,
    int SessionCount,
    int RequestCount,
    int UnpricedRequests);

internal sealed record UsageData(
    double MonthlyUsedPercent,
    double MonthlyRemainingPercent,
    DateTimeOffset? MonthlyStart,
    DateTimeOffset? MonthlyEnd,
    DateTimeOffset FetchedAt,
    LocalMonthlyUsage? LocalMonthly,
    string? LocalError);

internal sealed partial class UsageService
{
    private const string CredentialTarget = "fireworks-api-key.FireworksAI";
    private const string ApiBase = "https://api.fireworks.ai";
    private const double DefaultMonthlyAllowanceUsd = 85.0;
    private const string AllowanceEnvironmentVariable = "NEXUS_WIDGET_MONTHLY_ALLOWANCE_USD";
    private const int LocalSessionLimit = 30;
    private static readonly TimeSpan LocalCommandTimeout = TimeSpan.FromSeconds(20);

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    [GeneratedRegex("^accounts/([^/]+)/users/([^/]+)$")]
    private static partial Regex UserResourceRegex();

    [GeneratedRegex(@"rollout-(\d{4})-(\d{2})-(\d{2})T(\d{2})-(\d{2})-(\d{2})")]
    private static partial Regex SessionStartRegex();

    public async Task<UsageData> FetchAsync(CancellationToken cancellationToken)
    {
        var apiKey = NativeMethods.ReadGenericCredential(CredentialTarget);
        if (string.IsNullOrWhiteSpace(apiKey))
        {
            throw new InvalidOperationException(
                "Nexus の API キーを Windows 資格情報マネージャーから読み出せませんでした。`nexus login` でサインインしてください。");
        }

        var (accountId, userId) = ReadIdentity();
        var url =
            $"{ApiBase}/v1/accounts/{Uri.EscapeDataString(accountId)}/users/{Uri.EscapeDataString(userId)}/nexusPlanUsage";

        using var request = new HttpRequestMessage(HttpMethod.Get, url);
        request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", apiKey.Trim());
        request.Headers.Accept.Add(new MediaTypeWithQualityHeaderValue("application/json"));

        using var response = await Http.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, cancellationToken);
        var text = await response.Content.ReadAsStringAsync(cancellationToken);
        if (!response.IsSuccessStatusCode)
        {
            if (response.StatusCode is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden)
            {
                throw new InvalidOperationException(
                    "Nexus 使用量 API が HTTP " + (int)response.StatusCode +
                    " を返しました。Nexus CLI のキーの有効期限が切れている可能性があります。");
            }
            throw new InvalidOperationException(
                "Nexus 使用量 API が HTTP " + (int)response.StatusCode + " を返しました。");
        }

        using var document = JsonDocument.Parse(text);
        var root = document.RootElement;
        if (!root.TryGetProperty("monthly", out var monthly) ||
            !monthly.TryGetProperty("usedPercent", out var usedElement) ||
            !usedElement.TryGetDouble(out var monthlyUsed))
        {
            throw new InvalidOperationException("Nexus 使用量 API の応答に monthly.usedPercent がありません。");
        }

        DateTimeOffset? monthlyStart = null;
        if (monthly.TryGetProperty("startTime", out var startElement) &&
            startElement.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(
                startElement.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsedStart))
        {
            monthlyStart = parsedStart;
        }

        DateTimeOffset? monthlyEnd = null;
        if (monthly.TryGetProperty("endTime", out var endElement) &&
            endElement.ValueKind == JsonValueKind.String &&
            DateTimeOffset.TryParse(
                endElement.GetString(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsedEnd))
        {
            monthlyEnd = parsedEnd;
        }

        LocalMonthlyUsage? localMonthly = null;
        string? localError = null;
        try
        {
            localMonthly = await FetchLocalMonthlyAsync(monthlyStart, monthlyEnd, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            localError = ex.Message;
            Log.Write("local usage error: " + ex.Message);
        }

        return new UsageData(
            monthlyUsed,
            Math.Max(0, 100 - monthlyUsed),
            monthlyStart,
            monthlyEnd,
            DateTimeOffset.UtcNow,
            localMonthly,
            localError);
    }

    private static async Task<LocalMonthlyUsage> FetchLocalMonthlyAsync(
        DateTimeOffset? monthlyStart,
        DateTimeOffset? monthlyEnd,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        var windowStart = monthlyStart ??
            new DateTimeOffset(now.Year, now.Month, 1, 0, 0, 0, TimeSpan.Zero);
        var lookbackDays = Math.Clamp((int)Math.Ceiling((now - windowStart).TotalDays) + 2, 1, 365);

        var (cliPath, isScript) = FindNexusCli();
        var arguments = $"codex usage --days {lookbackDays} --last-n {LocalSessionLimit} --json";
        var startInfo = new ProcessStartInfo
        {
            UseShellExecute = false,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            CreateNoWindow = true,
            StandardOutputEncoding = Encoding.UTF8,
            StandardErrorEncoding = Encoding.UTF8,
            WorkingDirectory = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
        };
        if (isScript)
        {
            startInfo.FileName = Environment.GetEnvironmentVariable("ComSpec") ?? "cmd.exe";
            startInfo.Arguments = $"/d /s /c \"\"{cliPath}\" {arguments}\"";
        }
        else
        {
            startInfo.FileName = cliPath;
            startInfo.Arguments = arguments;
        }

        using var process = new Process { StartInfo = startInfo };
        if (!process.Start())
        {
            throw new InvalidOperationException("nexus codex usage を起動できませんでした。");
        }

        var stdoutTask = process.StandardOutput.ReadToEndAsync();
        var stderrTask = process.StandardError.ReadToEndAsync();
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(LocalCommandTimeout);
        try
        {
            await process.WaitForExitAsync(timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            try
            {
                process.Kill(entireProcessTree: true);
            }
            catch
            {
                // The process may already have exited.
            }
            if (cancellationToken.IsCancellationRequested) throw;
            throw new InvalidOperationException("nexus codex usage がタイムアウトしました。");
        }

        var stdout = await stdoutTask.ConfigureAwait(false);
        var stderr = await stderrTask.ConfigureAwait(false);
        if (process.ExitCode != 0)
        {
            var detail = FirstNonEmptyLine(stderr) ?? FirstNonEmptyLine(stdout) ?? "詳細なし";
            throw new InvalidOperationException(
                "nexus codex usage が終了コード " + process.ExitCode + " で失敗しました: " + detail);
        }

        return ParseLocalMonthly(stdout, windowStart, monthlyEnd);
    }

    private static LocalMonthlyUsage ParseLocalMonthly(
        string json,
        DateTimeOffset windowStart,
        DateTimeOffset? windowEnd)
    {
        using var document = JsonDocument.Parse(json);
        if (!document.RootElement.TryGetProperty("sessions", out var sessions) ||
            sessions.ValueKind != JsonValueKind.Array)
        {
            throw new InvalidOperationException("nexus codex usage の応答に sessions がありません。");
        }

        var cost = 0.0;
        var sessionCount = 0;
        var requestCount = 0;
        var unpricedRequests = 0;
        foreach (var session in sessions.EnumerateArray())
        {
            if (!session.TryGetProperty("path", out var pathElement) ||
                !TryReadSessionStart(pathElement.GetString(), out var startedAt) ||
                startedAt < windowStart ||
                (windowEnd is not null && startedAt >= windowEnd.Value))
            {
                continue;
            }
            if (!session.TryGetProperty("totals", out var totals) ||
                !totals.TryGetProperty("cost", out var costElement) ||
                !costElement.TryGetDouble(out var sessionCost))
            {
                continue;
            }
            cost += sessionCost;
            sessionCount++;
            if (session.TryGetProperty("requests", out var requestsElement) &&
                requestsElement.TryGetInt32(out var requests))
            {
                requestCount += requests;
            }
            if (session.TryGetProperty("unpriced", out var unpricedElement) &&
                unpricedElement.TryGetInt32(out var unpriced))
            {
                unpricedRequests += unpriced;
            }
        }

        var allowance = ReadMonthlyAllowanceUsd();
        var usedPercent = cost / allowance * 100.0;
        return new LocalMonthlyUsage(
            cost,
            allowance,
            usedPercent,
            Math.Max(0, 100.0 - usedPercent),
            sessionCount,
            requestCount,
            unpricedRequests);
    }

    private static bool TryReadSessionStart(string? path, out DateTimeOffset startedAt)
    {
        startedAt = default;
        if (string.IsNullOrEmpty(path)) return false;
        var match = SessionStartRegex().Match(path);
        if (!match.Success) return false;
        if (!DateTime.TryParseExact(
                $"{match.Groups[1].Value}-{match.Groups[2].Value}-{match.Groups[3].Value} " +
                $"{match.Groups[4].Value}:{match.Groups[5].Value}:{match.Groups[6].Value}",
                "yyyy-MM-dd HH:mm:ss",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var local))
        {
            return false;
        }
        startedAt = new DateTimeOffset(local, TimeZoneInfo.Local.GetUtcOffset(local)).ToUniversalTime();
        return true;
    }

    private static double ReadMonthlyAllowanceUsd()
    {
        var configured = Environment.GetEnvironmentVariable(AllowanceEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(configured) &&
            double.TryParse(configured, NumberStyles.Float, CultureInfo.InvariantCulture, out var parsed) &&
            parsed > 0)
        {
            return parsed;
        }
        return DefaultMonthlyAllowanceUsd;
    }

    private static (string Path, bool IsScript) FindNexusCli()
    {
        var configured = Environment.GetEnvironmentVariable("NEXUS_CLI_PATH");
        if (!string.IsNullOrWhiteSpace(configured) && File.Exists(configured))
        {
            var extension = Path.GetExtension(configured);
            return (configured, extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
                                 extension.Equals(".bat", StringComparison.OrdinalIgnoreCase));
        }

        var candidates = new List<string>();
        var pathVariable = Environment.GetEnvironmentVariable("PATH") ?? string.Empty;
        foreach (var directory in pathVariable.Split(Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries))
        {
            candidates.Add(Path.Combine(directory.Trim(), "nexus.exe"));
            candidates.Add(Path.Combine(directory.Trim(), "nexus.cmd"));
            candidates.Add(Path.Combine(directory.Trim(), "nexus.bat"));
        }
        var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
        candidates.Add(Path.Combine(home, ".local", "bin", "nexus.exe"));
        candidates.Add(Path.Combine(home, ".local", "bin", "nexus.cmd"));
        foreach (var candidate in candidates)
        {
            if (!File.Exists(candidate)) continue;
            var extension = Path.GetExtension(candidate);
            return (candidate, extension.Equals(".cmd", StringComparison.OrdinalIgnoreCase) ||
                                 extension.Equals(".bat", StringComparison.OrdinalIgnoreCase));
        }
        throw new InvalidOperationException("nexus コマンドが見つかりません。PATH または NEXUS_CLI_PATH を確認してください。");
    }

    private static string? FirstNonEmptyLine(string text)
    {
        foreach (var line in text.Split(['\r', '\n'], StringSplitOptions.RemoveEmptyEntries))
        {
            var trimmed = line.Trim();
            if (trimmed.Length > 0) return trimmed;
        }
        return null;
    }

    private static (string AccountId, string UserId) ReadIdentity()
    {
        var configured = Environment.GetEnvironmentVariable("NEXUS_USER_RESOURCE");
        if (!string.IsNullOrWhiteSpace(configured))
        {
            var configuredMatch = UserResourceRegex().Match(configured.Trim());
            if (configuredMatch.Success)
            {
                return (configuredMatch.Groups[1].Value, configuredMatch.Groups[2].Value);
            }
            throw new InvalidOperationException(
                "環境変数 NEXUS_USER_RESOURCE は accounts/<account>/users/<user> 形式で指定してください。");
        }

        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var path = Path.Combine(home, ".nexus", "minted-key.json");
            if (File.Exists(path))
            {
                using var document = JsonDocument.Parse(File.ReadAllText(path));
                if (document.RootElement.TryGetProperty("userName", out var userName) &&
                    userName.ValueKind == JsonValueKind.String)
                {
                    var resource = userName.GetString() ?? string.Empty;
                    var match = UserResourceRegex().Match(resource);
                    if (match.Success)
                    {
                        return (match.Groups[1].Value, match.Groups[2].Value);
                    }
                }
            }
        }
        catch
        {
            // Report the actionable error below.
        }

        throw new InvalidOperationException(
            "Nexus のアカウント情報を ~/.nexus/minted-key.json から読み取れませんでした。`nexus login` でサインインするか、環境変数 NEXUS_USER_RESOURCE を accounts/<account>/users/<user> 形式で設定してください。");
    }
}
