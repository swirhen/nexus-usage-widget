using System.Diagnostics;
using System.Drawing.Drawing2D;
using System.IO;
using System.Windows.Automation;
using System.Windows.Interop;
using System.Windows.Threading;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace NexusUsageWidget;

internal static class Program
{
    // 標準の右クリックメニューの「アイコンを並べ替える」から渡される引数。
    public const string ReorderArgument = "--reorder-icons";
    public const string ReorderEventName = @"Local\NexusUsageWidget.ReorderIcons";

    [STAThread]
    private static int Main(string[] args)
    {
        NativeMethods.SetProcessDpiAwarenessContext(new IntPtr(-4));
        NativeMethods.SetCurrentProcessExplicitAppUserModelID("swirhen.NexusUsageWidget.Desktop");
        using var mutex = new Mutex(true, @"Local\NexusUsageWidget.SingleInstance", out var createdNew);
        var reorder = args.Contains(ReorderArgument);
        if (!createdNew)
        {
            // 起動中のアプリに伝えて、自分は終了する。
            if (reorder && EventWaitHandle.TryOpenExisting(ReorderEventName, out var request))
            {
                using (request) request.Set();
            }
            return 0;
        }

        var app = new System.Windows.Application
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown,
        };
        var controller = new WidgetController(app);
        controller.Start();
        if (reorder) controller.StartReordering();
        try
        {
            app.Run();
        }
        finally
        {
            controller.Dispose();
        }
        return 0;
    }
}

internal sealed class WidgetController : IDisposable
{
    private sealed record Anchor(IntPtr CodexHwnd, NativeMethods.Rect EditRect, NativeMethods.Rect WindowRect, uint Dpi);

    private const double WindowDip = 92;
    private const double MarginDip = 8;
    private const double GapDip = 24;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(60);
    private static readonly TimeSpan ReorderDuration = TimeSpan.FromSeconds(30);

    private readonly System.Windows.Application _app;
    private readonly WidgetWindow _widget;
    private readonly DetailCardWindow _detailCard;
    private readonly DetailCardWindow _hoverCard;
    private readonly TaskbarHostWindow _taskbarHost;
    private readonly TaskbarButtonLocator _buttonLocator = new();
    private readonly TaskbarButtonCovers _buttonCovers;
    private readonly EventWaitHandle _reorderRequest = new(false, EventResetMode.AutoReset, Program.ReorderEventName);
    private readonly RegisteredWaitHandle _reorderWait;
    private readonly UsageService _usageService = new();
    private readonly CancellationTokenSource _cancellation = new();
    private readonly SemaphoreSlim _refreshGate = new(1, 1);
    private readonly WinForms.NotifyIcon _tray;
    private readonly WinForms.ContextMenuStrip _trayMenu;
    private readonly WinForms.ToolStripMenuItem _trayToggleItem;
    private readonly WinForms.ToolStripMenuItem _trayRefreshItem;
    private readonly WinForms.ToolStripMenuItem _trayExitItem;
    private Drawing.Icon _trayIcon;
    private Drawing.Icon? _taskbarIcon;

    private IntPtr _widgetHwnd;
    private IntPtr _detailCardHwnd;
    private IntPtr _hoverCardHwnd;
    // 起動時から円形ウィジェットを表示する。
    private volatile bool _isOpen = true;
    private volatile bool _disposed;
    private bool _widgetShown;
    private bool _detailCardShown;
    private bool _isCardOpen;
    private bool _hoverCardShown;
    private uint _hoverCardDpi;
    private bool _cursorNearTaskbar;
    private bool _handlingTaskbarClick;
    private bool _suppressTaskbarActivation;
    private bool _trayPromotionDone;
    private DateTime _lastTaskbarActivationUtc = DateTime.MinValue;
    private int _lastX = int.MinValue;
    private int _lastY = int.MinValue;
    private int _lastSize = int.MinValue;
    private int _cardLastX = int.MinValue;
    private int _cardLastY = int.MinValue;
    private int _cardLastWidth = int.MinValue;
    private int _cardLastHeight = int.MinValue;
    private UsageData? _lastUsage;
    private string? _lastError;
    private DateTimeOffset _lastFetchAt = DateTimeOffset.MinValue;

    public WidgetController(System.Windows.Application app)
    {
        _app = app;

        _widget = new WidgetWindow
        {
            Left = -32000,
            Top = -32000,
        };
        _detailCard = new DetailCardWindow
        {
            Left = -32000,
            Top = -32000,
        };
        _hoverCard = new DetailCardWindow
        {
            Left = -32000,
            Top = -32000,
        };
        _buttonCovers = new TaskbarButtonCovers();
        _taskbarHost = new TaskbarHostWindow();
        _taskbarHost.CloseRequested += ExitApplicationFromTaskbarClose;
        _taskbarHost.Activated += (_, _) =>
        {
            var now = DateTime.UtcNow;
            if (_disposed || _handlingTaskbarClick || _suppressTaskbarActivation ||
                now - _lastTaskbarActivationUtc < TimeSpan.FromMilliseconds(300))
            {
                return;
            }
            _lastTaskbarActivationUtc = now;
            _handlingTaskbarClick = true;
            var previous = _buttonCovers.ForegroundBeforeClick;
            _app.Dispatcher.BeginInvoke(
                new Action(async () =>
                {
                    try
                    {
                        await Task.Delay(120);
                        if (_disposed) return;
                        Log.Write("taskbar button left-click ignored");
                        RestoreForegroundAfterClick(previous);
                        await Task.Delay(120);
                        if (!_disposed)
                        {
                            RestoreForegroundAfterClick(previous);
                        }
                    }
                    finally
                    {
                        _handlingTaskbarClick = false;
                    }
                }),
                DispatcherPriority.ApplicationIdle);
        };
        _widget.ToggleCardRequested += ToggleDetailCard;
        _widget.RefreshRequested += () =>
        {
            Log.Write("widget right-click refresh requested");
            _ = RefreshAsync();
        };

        _trayIcon = LoadStaticTaskbarIcon();
        _trayMenu = new WinForms.ContextMenuStrip();
        _trayToggleItem = new WinForms.ToolStripMenuItem("表示する");
        _trayToggleItem.Click += (_, _) => ToggleOpen();
        _trayRefreshItem = new WinForms.ToolStripMenuItem("更新");
        _trayRefreshItem.Click += (_, _) => _ = RefreshAsync();
        _trayExitItem = new WinForms.ToolStripMenuItem("終了");
        _trayExitItem.Click += (_, _) => ExitApplication();
        _trayMenu.Items.Add(_trayToggleItem);
        _trayMenu.Items.Add(_trayRefreshItem);
        _trayMenu.Items.Add(new WinForms.ToolStripSeparator());
        _trayMenu.Items.Add(_trayExitItem);
        _trayMenu.Opening += (_, _) =>
        {
            _trayToggleItem.Text = _isOpen ? "非表示にする" : "表示する";
        };
        _tray = new WinForms.NotifyIcon
        {
            Icon = _trayIcon,
            Text = "Nexus Usage",
            Visible = true,
            ContextMenuStrip = _trayMenu,
        };
        _tray.MouseClick += (_, args) =>
        {
            if (args.Button == WinForms.MouseButtons.Left)
            {
                ToggleOpen();
            }
        };
        _reorderWait = ThreadPool.RegisterWaitForSingleObject(
            _reorderRequest,
            (_, _) => StartReordering(),
            null,
            Timeout.Infinite,
            executeOnlyOnce: false);
    }

    public void Start()
    {
        _widgetHwnd = new WindowInteropHelper(_widget).EnsureHandle();
        _taskbarIcon = CreateRingIcon(48, null, false);
        _taskbarHost.SetIcon(_taskbarIcon);
        _taskbarHost.Show();
        RegisterJumpList();
        Log.Write("started; hwnd=" + _widgetHwnd + " open=" + _isOpen);
        _ = Task.Run(() => RunLoopAsync(_cancellation.Token));

        _app.Dispatcher.BeginInvoke(
            new Action(async () =>
            {
                _suppressTaskbarActivation = true;
                try
                {
                    await Task.Delay(250);
                    if (_disposed) return;
                    NativeMethods.SwitchToThisWindow(_taskbarHost.Handle, true);
                    NativeMethods.SetForegroundWindow(_taskbarHost.Handle);
                    await Task.Delay(450);
                    BringCodexToForeground();
                    await Task.Delay(250);
                    if (!_disposed) BringCodexToForeground();
                }
                finally
                {
                    _suppressTaskbarActivation = false;
                }
            }),
            DispatcherPriority.ApplicationIdle);
    }

    private void ToggleOpen()
    {
        if (_isOpen)
        {
            _isOpen = false;
            _isCardOpen = false;
            HideWidget();
            return;
        }

        _isOpen = true;
        if (!BringCodexToForeground())
        {
            _tray.ShowBalloonTip(
                2500,
                "Nexus Usage",
                "Codex アプリが見つかりません。ChatGPT を起動してから再度クリックしてください。",
                WinForms.ToolTipIcon.Info);
        }
        _ = RefreshAsync();
    }

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested && !_disposed)
        {
            try
            {
                // Thread-pool threads can retain a different DPI context from the UI thread.
                // UIA bounds and cursor coordinates must be physical pixels on every monitor.
                NativeMethods.SetThreadDpiAwarenessContext(new IntPtr(-4));
                if (!_trayPromotionDone) _trayPromotionDone = EnsureTrayIconPromoted();

                UpdateTaskbarHoverCard();

                // タスクバーアイコンとホバーカードは常に見えるため、ウィジェットが非表示でも取得する。
                var now = DateTimeOffset.UtcNow;
                if (_lastFetchAt == DateTimeOffset.MinValue || now - _lastFetchAt >= RefreshInterval)
                {
                    _ = RefreshAsync();
                }

                if (_isOpen)
                {
                    var anchor = FindCodexComposerAnchor();
                    if (anchor is not null)
                    {
                        _app.Dispatcher.Invoke(() => ShowWidgetAt(anchor), DispatcherPriority.Normal);
                    }
                    else
                    {
                        _app.Dispatcher.Invoke(HideWidget, DispatcherPriority.Normal);
                    }
                }
                else if (_widgetShown)
                {
                    _app.Dispatcher.Invoke(HideWidget, DispatcherPriority.Normal);
                }
            }
            catch (OperationCanceledException)
            {
                break;
            }
            catch (Exception ex)
            {
                Debug.WriteLine("[nexus-usage-widget] " + ex);
                Log.Write("loop error: " + ex);
            }

            try
            {
                await Task.Delay(_cursorNearTaskbar ? 100 : 250, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private static bool EnsureTrayIconPromoted()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return false;
            using var root = Microsoft.Win32.Registry.CurrentUser.OpenSubKey(
                @"Control Panel\NotifyIconSettings",
                writable: false);
            if (root is null) return false;
            foreach (var name in root.GetSubKeyNames())
            {
                using var key = root.OpenSubKey(name, writable: true);
                if (key is null) continue;
                var path = key.GetValue("ExecutablePath") as string;
                if (!string.Equals(path, exe, StringComparison.OrdinalIgnoreCase)) continue;
                if (key.GetValue("IsPromoted") is int promoted && promoted == 1) return true;
                key.SetValue("IsPromoted", 1, Microsoft.Win32.RegistryValueKind.DWord);
                Log.Write("tray icon promoted");
                return true;
            }
        }
        catch (Exception ex)
        {
            Log.Write("tray promotion error: " + ex.Message);
        }
        return false;
    }

    private void UpdateTaskbarHoverCard()
    {
        if (_disposed || !NativeMethods.GetCursorPos(out var cursor)) return;
        var bounds = WinForms.Screen.FromPoint(new Drawing.Point(cursor.X, cursor.Y)).Bounds;
        _cursorNearTaskbar = cursor.Y >= bounds.Bottom - 180;
        var buttons = _buttonLocator.Locate(_cursorNearTaskbar);

        var hovered = _buttonCovers.Update(buttons, cursor);
        _app.Dispatcher.Invoke(
            () =>
            {
                if (_disposed) return;
                if (hovered is not null && !_trayMenu.Visible) ShowHoverCardAt(hovered.Rect, hovered.Dpi);
                else HideHoverCard();
            },
            DispatcherPriority.Normal);
    }

    // タスクバーの標準の右クリックメニューに、アイコンの並べ替えを加える。
    private static void RegisterJumpList()
    {
        try
        {
            var exe = Environment.ProcessPath;
            if (string.IsNullOrEmpty(exe)) return;
            var jumpList = new System.Windows.Shell.JumpList();
            jumpList.JumpItems.Add(new System.Windows.Shell.JumpTask
            {
                Title = "アイコンを並べ替える",
                Description = "30秒間、タスクバーのアイコンをドラッグで動かせるようにします",
                ApplicationPath = exe,
                Arguments = Program.ReorderArgument,
                IconResourcePath = exe,
            });
            jumpList.Apply();
            Log.Write("jump list registered");
        }
        catch (Exception ex)
        {
            Log.Write("jump list error: " + ex.Message);
        }
    }

    // カバーがあるとボタンをドラッグできないため、しばらく取り除く。
    public void StartReordering()
    {
        if (_disposed) return;
        _buttonCovers.Pause(ReorderDuration);
        Log.Write("reordering started");
        _app.Dispatcher.BeginInvoke(() =>
        {
            if (_disposed) return;
            HideHoverCard();
            _tray.ShowBalloonTip(
                3000,
                "アイコンを並べ替えられます",
                "30秒以内に、タスクバーのアイコンをドラッグしてください。",
                WinForms.ToolTipIcon.None);
        });
    }

    private void ShowHoverCardAt(NativeMethods.Rect buttonRect, uint dpi)
    {
        if (_disposed) return;
        var dpiChanged = _hoverCardDpi != dpi;
        _hoverCardDpi = dpi;
        var scale = dpi / 96.0;
        var cardWidth = (int)Math.Round(DetailCardWindow.CardWidthDip * scale);
        var cardHeight = (int)Math.Round(_hoverCard.ContentHeightDip * scale);
        var gap = (int)Math.Round(2 * scale);
        var x = buttonRect.Left + (buttonRect.Width / 2) - (cardWidth / 2);
        var y = buttonRect.Top - cardHeight - gap;
        var screen = WinForms.Screen.FromPoint(
            new Drawing.Point(
                buttonRect.Left + (buttonRect.Width / 2),
                buttonRect.Top + (buttonRect.Height / 2)));
        var bounds = screen.Bounds;
        var minX = bounds.Left;
        var maxX = bounds.Right - cardWidth;
        if (x < minX) x = minX;
        if (x > maxX) x = maxX;
        if (y < bounds.Top) y = bounds.Top;

        if (!_hoverCardShown)
        {
            _hoverCard.Show();
            _hoverCardShown = true;
            _hoverCardHwnd = new WindowInteropHelper(_hoverCard).Handle;
            if (_lastError is not null) _hoverCard.SetError(_lastError);
            else if (_lastUsage is not null) _hoverCard.SetUsage(_lastUsage);
            else _hoverCard.SetLoading();
        }

        NativeMethods.SetWindowPos(
            _hoverCardHwnd,
            NativeMethods.HwndTopmost,
            x,
            y,
            cardWidth,
            cardHeight,
            NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
        NativeMethods.GetWindowRect(_hoverCardHwnd, out var actual);
        if (actual.Width != cardWidth || actual.Height != cardHeight)
        {
            // WPF can apply the old monitor's DPI once while handling WM_DPICHANGED.
            // Reapply the physical size before the card is presented to avoid a tiny frame.
            NativeMethods.SetWindowPos(
                _hoverCardHwnd,
                NativeMethods.HwndTopmost,
                x,
                y,
                cardWidth,
                cardHeight,
                NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
            NativeMethods.GetWindowRect(_hoverCardHwnd, out actual);
        }

        if (!dpiChanged) return;
        var wpf = System.Windows.Media.VisualTreeHelper.GetDpi(_hoverCard);
        Log.Write(
            "hover card dpi=" + dpi +
            " button=" + buttonRect.Left + "," + buttonRect.Top + "," + buttonRect.Width + "," + buttonRect.Height +
            " window=" + actual.Left + "," + actual.Top + "," + actual.Width + "," + actual.Height +
            " nativeDpi=" + NativeMethods.GetDpiForWindow(_hoverCardHwnd) +
            " wpfDpi=" + wpf.PixelsPerInchX + "," + wpf.PixelsPerInchY +
            " logical=" + _hoverCard.ActualWidth + "," + _hoverCard.ActualHeight);
    }

    private void HideHoverCard()
    {
        if (!_hoverCardShown) return;
        _hoverCard.Hide();
        _hoverCardShown = false;
    }

    private static Drawing.Icon LoadStaticTaskbarIcon()
    {
        var assembly = typeof(WidgetController).Assembly;
        using var stream = assembly.GetManifestResourceStream("NexusUsageWidget.Assets.app.ico")
            ?? throw new InvalidOperationException("アプリアイコンの埋め込みリソースが見つかりません。");
        return new Drawing.Icon(stream);
    }

    private async Task RefreshAsync()
    {
        if (!_refreshGate.Wait(0)) return;
        try
        {
            if (_lastUsage is null)
            {
                _app.Dispatcher.Invoke(() => _widget.SetLoading());
                _app.Dispatcher.Invoke(() => _detailCard.SetLoading());
                _app.Dispatcher.Invoke(() => _hoverCard.SetLoading());
            }

            var data = await _usageService.FetchAsync(_cancellation.Token).ConfigureAwait(false);
            _lastUsage = data;
            _lastError = null;
            _lastFetchAt = DateTimeOffset.UtcNow;
            _app.Dispatcher.Invoke(() =>
            {
                _widget.SetUsage(data);
                _detailCard.SetUsage(data);
                _hoverCard.SetUsage(data);
                var local = data.LocalMonthly;
                UpdateStatusIcons(local?.UsedPercent, local is null);
                _tray.Text = local is not null
                    ? "Nexus Usage ローカル " + WidgetWindow.FormatPercent(local.UsedPercent) +
                      "% / 公式 " + WidgetWindow.FormatPercent(data.MonthlyUsedPercent) + "%"
                    : "Nexus Usage ローカル取得エラー / 公式 " +
                      WidgetWindow.FormatPercent(data.MonthlyUsedPercent) + "%";
            });
        }
        catch (OperationCanceledException)
        {
            // Application shutdown.
        }
        catch (Exception ex)
        {
            _lastFetchAt = DateTimeOffset.UtcNow;
            _lastError = ex.Message;
            Log.Write("refresh error: " + ex.Message);
            _app.Dispatcher.Invoke(() =>
            {
                _widget.SetError(ex.Message);
                _detailCard.SetError(ex.Message);
                _hoverCard.SetError(ex.Message);
                UpdateStatusIcons(null, true);
                _tray.Text = "Nexus Usage 取得エラー";
            });
        }
        finally
        {
            _refreshGate.Release();
        }
    }

    private void ShowWidgetAt(Anchor anchor)
    {
        if (_disposed) return;
        if (!_widgetShown)
        {
            _widget.Show();
            _widgetShown = true;
            _widgetHwnd = new WindowInteropHelper(_widget).Handle;
            if (_lastUsage is not null) _widget.SetUsage(_lastUsage);
            _lastX = int.MinValue;
        }

        var scale = anchor.Dpi / 96.0;
        var windowPx = (int)Math.Round(WindowDip * scale);
        var marginPx = (int)Math.Round(MarginDip * scale);
        var gapPx = (int)Math.Round(GapDip * scale);
        var x = anchor.EditRect.Right + gapPx - marginPx;
        var y = anchor.EditRect.Top + (anchor.EditRect.Height / 2) - (windowPx / 2);
        var maxX = anchor.WindowRect.Right - windowPx - (int)Math.Round(8 * scale);
        if (x > maxX) x = maxX;

        if (x != _lastX || y != _lastY || windowPx != _lastSize)
        {
            NativeMethods.SetWindowPos(
                _widgetHwnd,
                NativeMethods.HwndTopmost,
                x,
                y,
                windowPx,
                windowPx,
                NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
            _lastX = x;
            _lastY = y;
            _lastSize = windowPx;
        }

        if (_isCardOpen)
        {
            ShowDetailCardAt(anchor, x, y, windowPx, marginPx);
        }
        else
        {
            HideDetailCard();
        }
    }

    private void ShowDetailCardAt(Anchor anchor, int ringX, int ringY, int ringWindowPx, int ringMarginPx)
    {
        var scale = anchor.Dpi / 96.0;
        var cardWidth = (int)Math.Round(DetailCardWindow.CardWidthDip * scale);
        var cardHeight = (int)Math.Round(_detailCard.ContentHeightDip * scale);
        var cardMargin = (int)Math.Round(DetailCardWindow.ShadowMarginDip * scale);
        var gap = (int)Math.Round(14 * scale);

        var visibleRingRight = ringX + ringWindowPx - ringMarginPx;
        var cardX = visibleRingRight - (cardWidth - cardMargin);
        var visibleRingTop = ringY + ringMarginPx;
        var cardY = visibleRingTop - gap - (cardHeight - cardMargin);

        var edge = (int)Math.Round(8 * scale);
        var minX = anchor.WindowRect.Left + edge;
        var maxX = anchor.WindowRect.Right - cardWidth - edge;
        if (cardX < minX) cardX = minX;
        if (cardX > maxX) cardX = maxX;
        var minY = anchor.WindowRect.Top + edge;
        if (cardY < minY) cardY = minY;

        if (!_detailCardShown)
        {
            _detailCard.Show();
            _detailCardShown = true;
            _detailCardHwnd = new WindowInteropHelper(_detailCard).Handle;
            if (_lastError is not null) _detailCard.SetError(_lastError);
            else if (_lastUsage is not null) _detailCard.SetUsage(_lastUsage);
            else _detailCard.SetLoading();
            _cardLastX = int.MinValue;
        }

        if (cardX == _cardLastX && cardY == _cardLastY &&
            cardWidth == _cardLastWidth && cardHeight == _cardLastHeight)
        {
            return;
        }

        NativeMethods.SetWindowPos(
            _detailCardHwnd,
            NativeMethods.HwndTopmost,
            cardX,
            cardY,
            cardWidth,
            cardHeight,
            NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow);
        _cardLastX = cardX;
        _cardLastY = cardY;
        _cardLastWidth = cardWidth;
        _cardLastHeight = cardHeight;
    }

    private void ToggleDetailCard()
    {
        if (!_isOpen || !_widgetShown) return;
        _isCardOpen = !_isCardOpen;
        Log.Write("detail card " + (_isCardOpen ? "opened" : "closed"));
        if (!_isCardOpen)
        {
            HideDetailCard();
            return;
        }

        if (_lastError is not null) _detailCard.SetError(_lastError);
        else if (_lastUsage is not null) _detailCard.SetUsage(_lastUsage);
        else _detailCard.SetLoading();
    }

    private void HideDetailCard()
    {
        if (!_detailCardShown) return;
        _detailCard.Hide();
        _detailCardShown = false;
        _cardLastX = int.MinValue;
        _cardLastY = int.MinValue;
        _cardLastWidth = int.MinValue;
        _cardLastHeight = int.MinValue;
    }

    private void HideWidget()
    {
        HideDetailCard();
        if (!_widgetShown) return;
        _widget.Hide();
        _widgetShown = false;
        _lastX = int.MinValue;
        _lastY = int.MinValue;
        _lastSize = int.MinValue;
    }

    private static Anchor? FindCodexComposerAnchor()
    {
        var foreground = NativeMethods.GetForegroundWindow();
        if (foreground == IntPtr.Zero) return null;

        var root = NativeMethods.GetAncestor(foreground, NativeMethods.GaRoot);
        if (root == IntPtr.Zero) root = foreground;
        NativeMethods.GetWindowThreadProcessId(root, out var processId);
        if (!IsCodexProcess(processId)) return null;
        if (!NativeMethods.IsWindowVisible(root) || NativeMethods.IsIconic(root)) return null;
        if (!NativeMethods.GetWindowRect(root, out var windowRect)) return null;

        try
        {
            var rootElement = AutomationElement.FromHandle(root);
            var edits = rootElement.FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Edit));
            NativeMethods.Rect? best = null;
            foreach (AutomationElement element in edits)
            {
                try
                {
                    var current = element.Current;
                    if (current.IsOffscreen) continue;
                    if (string.IsNullOrEmpty(current.ClassName) ||
                        !current.ClassName.Contains("ProseMirror", StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }
                    var bounds = current.BoundingRectangle;
                    if (double.IsInfinity(bounds.X) || double.IsInfinity(bounds.Y) ||
                        double.IsNaN(bounds.Width) || double.IsNaN(bounds.Height) ||
                        bounds.Width < 200 || bounds.Height < 20)
                    {
                        continue;
                    }
                    var rect = new NativeMethods.Rect
                    {
                        Left = (int)Math.Round(bounds.X),
                        Top = (int)Math.Round(bounds.Y),
                        Right = (int)Math.Round(bounds.Right),
                        Bottom = (int)Math.Round(bounds.Bottom),
                    };
                    if (best is null || rect.Bottom > best.Value.Bottom) best = rect;
                }
                catch
                {
                    // Element disappeared while walking the tree.
                }
            }
            if (best is null) return null;

            var dpi = NativeMethods.GetDpiForWindow(root);
            if (dpi == 0) dpi = 96;
            return new Anchor(root, best.Value, windowRect, dpi);
        }
        catch (Exception ex)
        {
            Log.Write("composer anchor lookup failed: " + ex.Message);
            return null;
        }
    }

    private static bool IsCodexProcess(uint processId)
    {
        try
        {
            using var process = Process.GetProcessById((int)processId);
            if (!string.Equals(process.ProcessName, "ChatGPT", StringComparison.OrdinalIgnoreCase)) return false;
            var path = process.MainModule?.FileName;
            return path is not null &&
                   path.Contains("OpenAI.Codex", StringComparison.OrdinalIgnoreCase) &&
                   path.EndsWith("ChatGPT.exe", StringComparison.OrdinalIgnoreCase);
        }
        catch
        {
            return false;
        }
    }

    private static IntPtr FindCodexWindow()
    {
        foreach (var process in Process.GetProcessesByName("ChatGPT"))
        {
            try
            {
                var path = process.MainModule?.FileName;
                if (path is null ||
                    !path.Contains("OpenAI.Codex", StringComparison.OrdinalIgnoreCase) ||
                    !path.EndsWith("ChatGPT.exe", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                process.Refresh();
                if (process.MainWindowHandle != IntPtr.Zero) return process.MainWindowHandle;
            }
            catch
            {
                // Ignore inaccessible processes.
            }
            finally
            {
                process.Dispose();
            }
        }
        return IntPtr.Zero;
    }

    // クリック前のウィンドウへ前面を戻す。分からないときは Codex を前面にする。
    private void RestoreForegroundAfterClick(IntPtr previous)
    {
        if (previous != IntPtr.Zero && previous != _taskbarHost.Handle &&
            NativeMethods.IsWindowVisible(previous) && NativeMethods.SetForegroundWindow(previous))
        {
            return;
        }
        BringCodexToForeground();
    }

    private static bool BringCodexToForeground()
    {
        var hwnd = FindCodexWindow();
        if (hwnd == IntPtr.Zero) return false;
        if (NativeMethods.IsIconic(hwnd)) NativeMethods.ShowWindow(hwnd, NativeMethods.SwRestore);
        NativeMethods.SetForegroundWindow(hwnd);
        return true;
    }

    private void ExitApplicationFromTaskbarClose()
    {
        Log.Write("taskbar close window requested; exiting");
        ExitApplication();
    }

    private void ExitApplication()
    {
        Log.Write("exiting application");
        _isOpen = false;
        _taskbarHost.AllowClose = true;
        _tray.Visible = false;
        _cancellation.Cancel();
        _app.Shutdown();
    }

    private void UpdateStatusIcons(double? usedPercent, bool error)
    {
        var taskbar = CreateRingIcon(48, usedPercent, error);
        var previousTaskbar = _taskbarIcon;
        _taskbarIcon = taskbar;
        _taskbarHost.SetIcon(taskbar);
        previousTaskbar?.Dispose();
    }

    private static Drawing.Icon CreateRingIcon(int size, double? usedPercent, bool error)
    {
        using var bitmap = new Drawing.Bitmap(size, size);
        using (var graphics = Drawing.Graphics.FromImage(bitmap))
        {
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            graphics.PixelOffsetMode = PixelOffsetMode.HighQuality;
            graphics.TextRenderingHint = System.Drawing.Text.TextRenderingHint.AntiAliasGridFit;
            graphics.Clear(Drawing.Color.Transparent);

            var margin = size * 0.03f;
            using var background = new Drawing.SolidBrush(Drawing.Color.FromArgb(0x42, 0x1D, 0x2F));
            graphics.FillEllipse(background, margin, margin, size - (margin * 2), size - (margin * 2));
            using var border = new Drawing.Pen(
                Drawing.Color.FromArgb(0x5E, 0x1D, 0x45),
                Math.Max(1f, size * 0.035f));
            graphics.DrawEllipse(border, margin, margin, size - (margin * 2), size - (margin * 2));

            var inset = size * 0.105f;
            var thickness = size * 0.105f;
            var radius = (size - (inset * 2) - thickness) / 2f;
            var center = size / 2f;
            using var trackPen = new Drawing.Pen(Drawing.Color.FromArgb(0x59, 0x27, 0x40), thickness)
            {
                StartCap = Drawing.Drawing2D.LineCap.Round,
                EndCap = Drawing.Drawing2D.LineCap.Round,
            };
            graphics.DrawEllipse(trackPen, center - radius, center - radius, radius * 2, radius * 2);

            var progressColor = error
                ? Drawing.Color.FromArgb(0xFB, 0x2D, 0x74)
                : usedPercent is >= 100
                    ? Drawing.Color.FromArgb(0xFB, 0x2D, 0x74)
                    : usedPercent is >= 85
                        ? Drawing.Color.FromArgb(0xFF, 0xBA, 0x50)
                        : Drawing.Color.FromArgb(0x43, 0xCF, 0x9D);
            var fraction = usedPercent is double used ? Math.Clamp(used / 100.0, 0, 1) : 0;
            if (fraction > 0.004)
            {
                using var progressPen = new Drawing.Pen(progressColor, thickness)
                {
                    StartCap = Drawing.Drawing2D.LineCap.Round,
                    EndCap = Drawing.Drawing2D.LineCap.Round,
                };
                if (fraction >= 0.995)
                {
                    graphics.DrawEllipse(progressPen, center - radius, center - radius, radius * 2, radius * 2);
                }
                else
                {
                    graphics.DrawArc(
                        progressPen,
                        center - radius,
                        center - radius,
                        radius * 2,
                        radius * 2,
                        -90f,
                        (float)(360 * fraction));
                }
            }

            string label;
            if (error)
            {
                label = "!";
            }
            else if (usedPercent is null)
            {
                label = "…";
            }
            else
            {
                var rounded = (int)Math.Round(usedPercent.Value, MidpointRounding.AwayFromZero);
                if (rounded >= 100) label = "100%";
                else if (rounded == 0 && usedPercent.Value > 0) label = "<1%";
                else label = rounded + "%";
            }

            var fontSize = label.Length >= 4 ? size * 0.21f : label.Length >= 3 ? size * 0.25f : size * 0.30f;
            using var font = new Drawing.Font(
                "Segoe UI",
                fontSize,
                Drawing.FontStyle.Bold,
                Drawing.GraphicsUnit.Pixel);
            using var textBrush = new Drawing.SolidBrush(
                error ? Drawing.Color.FromArgb(0xFC, 0xA1, 0xB4) : Drawing.Color.FromArgb(0xF9, 0xF7, 0xF5));
            using var format = new Drawing.StringFormat
            {
                Alignment = Drawing.StringAlignment.Center,
                LineAlignment = Drawing.StringAlignment.Center,
                FormatFlags = Drawing.StringFormatFlags.NoWrap,
            };
            graphics.DrawString(label, font, textBrush, new Drawing.RectangleF(0, 0, size, size), format);
        }

        var handle = bitmap.GetHicon();
        try
        {
            using var temporary = Drawing.Icon.FromHandle(handle);
            return (Drawing.Icon)temporary.Clone();
        }
        finally
        {
            NativeMethods.DestroyIcon(handle);
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Log.Write("disposing");
        _cancellation.Cancel();
        _tray.Visible = false;
        _tray.Dispose();
        _trayMenu.Dispose();
        _reorderWait.Unregister(null);
        _reorderRequest.Dispose();
        _buttonCovers.Dispose();
        _trayIcon.Dispose();
        _taskbarIcon?.Dispose();
        _taskbarHost.AllowClose = true;
        _taskbarHost.Close();
        _widget.Close();
        _detailCard.Close();
        _hoverCard.Close();
        _cancellation.Dispose();
        _refreshGate.Dispose();
    }
}

internal static class Log
{
    private static readonly object Gate = new();
    private static readonly string DirectoryPath =
        Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "NexusUsageWidget");
    private static readonly string FilePath = Path.Combine(DirectoryPath, "widget.log");

    public static void Write(string message)
    {
        try
        {
            lock (Gate)
            {
                Directory.CreateDirectory(DirectoryPath);
                var info = new FileInfo(FilePath);
                if (info.Exists && info.Length > 512 * 1024)
                {
                    File.Move(FilePath, FilePath + ".old", true);
                }
                File.AppendAllText(
                    FilePath,
                    DateTimeOffset.Now.ToString("yyyy-MM-dd HH:mm:ss.fff zzz") + " " + message + Environment.NewLine);
            }
        }
        catch
        {
            // Logging must never break the widget.
        }
    }
}

