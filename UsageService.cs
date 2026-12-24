using System.Globalization;
using System.IO;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace NexusUsageWidget;

internal sealed record UsageData(
    double MonthlyUsedPercent,
    double MonthlyRemainingPercent,
    DateTimeOffset? MonthlyStart,
    DateTimeOffset? MonthlyEnd,
    DateTimeOffset FetchedAt);

internal sealed partial class UsageService
{
    private const string CredentialTarget = "fireworks-api-key.FireworksAI";
    private const string ApiBase = "https://api.fireworks.ai";

    private static readonly HttpClient Http = new()
    {
        Timeout = TimeSpan.FromSeconds(15),
    };

    [GeneratedRegex("^accounts/([^/]+)/users/([^/]+)$")]
    private static partial Regex UserResourceRegex();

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

        return new UsageData(
            monthlyUsed,
            Math.Max(0, 100 - monthlyUsed),
            monthlyStart,
            monthlyEnd,
            DateTimeOffset.UtcNow);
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
