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
    [STAThread]
    private static int Main(string[] args)
    {
        NativeMethods.SetProcessDpiAwarenessContext(new IntPtr(-4));
        NativeMethods.SetCurrentProcessExplicitAppUserModelID("swirhen.NexusUsageWidget.Desktop");
        using var mutex = new Mutex(true, @"Local\NexusUsageWidget.SingleInstance", out var createdNew);
        if (!createdNew) return 0;

        var app = new System.Windows.Application
        {
            ShutdownMode = System.Windows.ShutdownMode.OnExplicitShutdown,
        };
        var controller = new WidgetController(app, args.Contains("--open", StringComparer.OrdinalIgnoreCase));
        controller.Start();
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
    private sealed record TaskbarButtonInfo(NativeMethods.Rect Rect, uint Dpi);

    private const double WindowDip = 92;
    private const double MarginDip = 8;
    private const double GapDip = 24;
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(15);

    private readonly System.Windows.Application _app;
    private readonly WidgetWindow _widget;
    private readonly DetailCardWindow _detailCard;
    private readonly DetailCardWindow _hoverCard;
    private readonly TaskbarHostWindow _taskbarHost;
    private readonly NativeHoverSuppressor _nativeHoverSuppressor;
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
    private readonly Drawing.Icon _staticTaskbarIcon;
    private readonly bool _startOpen;

    private IntPtr _widgetHwnd;
    private IntPtr _detailCardHwnd;
    private IntPtr _hoverCardHwnd;
    private volatile bool _isOpen;
    private volatile bool _disposed;
    private bool _widgetShown;
    private bool _detailCardShown;
    private bool _isCardOpen;
    private bool _hoverCardShown;
    private uint _hoverCardDpi;
    private NativeMethods.Rect? _hoverButtonRect;
    private volatile bool _dormant;
    private bool _handlingTaskbarClick;
    private bool _suppressTaskbarActivation;
    private bool _trayPromotionDone;
    private DateTime _lastTaskbarActivationUtc = DateTime.MinValue;
    private DateTime _suppressWakeUntilUtc = DateTime.MinValue;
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

    public WidgetController(System.Windows.Application app, bool startOpen)
    {
        _app = app;
        _startOpen = startOpen;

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
        _taskbarHost = new TaskbarHostWindow();
        _taskbarHost.CloseRequested += EnterDormantModeFromTaskbarClose;
        _staticTaskbarIcon = LoadStaticTaskbarIcon();
        _taskbarHost.Activated += (_, _) =>
        {
            var now = DateTime.UtcNow;
            if (_disposed || _handlingTaskbarClick || _suppressTaskbarActivation ||
                now < _suppressWakeUntilUtc ||
                now - _lastTaskbarActivationUtc < TimeSpan.FromSeconds(3))
            {
                return;
            }
            _lastTaskbarActivationUtc = now;
            _handlingTaskbarClick = true;
            _app.Dispatcher.BeginInvoke(
                new Action(async () =>
                {
                    try
                    {
                        await Task.Delay(120);
                        if (_disposed) return;
                        if (_dormant)
                        {
                            if (DateTime.UtcNow < _suppressWakeUntilUtc)
                            {
                                Log.Write("ignored taskbar activation after close window");
                                return;
                            }
                            Log.Write("taskbar button clicked (wake)");
                            WakeFromDormant();
                            BringCodexToForeground();
                        }
                        else
                        {
                            Log.Write("taskbar button clicked");
                            BringCodexToForeground();
                            ToggleOpen();
                        }
                        await Task.Delay(120);
                        if (!_disposed)
                        {
                            BringCodexToForeground();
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

        var taskbar = NativeMethods.FindWindow("Shell_TrayWnd", null);
        uint explorerProcessId = 0;
        if (taskbar != IntPtr.Zero)
        {
            NativeMethods.GetWindowThreadProcessId(taskbar, out explorerProcessId);
        }
        _nativeHoverSuppressor = new NativeHoverSuppressor(
            explorerProcessId,
            () => _hoverCardShown && !_dormant && !_disposed,
            () => _hoverButtonRect);
    }

    public void Start()
    {
        _widgetHwnd = new WindowInteropHelper(_widget).EnsureHandle();
        _taskbarIcon = CreateRingIcon(48, null, false);
        _taskbarHost.SetIcon(_taskbarIcon);
        _taskbarHost.Show();
        Log.Write("started; hwnd=" + _widgetHwnd + " open=" + _startOpen);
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
                    if (_startOpen)
                    {
                        _isOpen = true;
                        _ = RefreshAsync();
                    }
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
                if (!_dormant && !_trayPromotionDone) _trayPromotionDone = EnsureTrayIconPromoted();

                if (_dormant)
                {
                    if (_widgetShown || _hoverCardShown)
                    {
                        _app.Dispatcher.Invoke(
                            () =>
                            {
                                HideWidget();
                                HideHoverCard();
                            },
                            DispatcherPriority.Normal);
                    }
                }
                else
                {
                    UpdateTaskbarHoverCard();

                    if (_isOpen)
                    {
                        var now = DateTimeOffset.UtcNow;
                        if (_lastFetchAt == DateTimeOffset.MinValue || now - _lastFetchAt >= RefreshInterval)
                        {
                            _ = RefreshAsync();
                        }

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
                await Task.Delay(_hoverCardShown ? 120 : 250, cancellationToken).ConfigureAwait(false);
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
        if (_dormant || _disposed)
        {
            if (_hoverCardShown) _app.Dispatcher.Invoke(HideHoverCard);
            return;
        }

        if (!NativeMethods.GetCursorPos(out var cursor)) return;
        var screen = WinForms.Screen.FromPoint(new Drawing.Point(cursor.X, cursor.Y));
        var bounds = screen.Bounds;

        var info = cursor.Y >= bounds.Bottom - 180
            ? FindTaskbarButtonInfo(cursor)
            : null;
        if (info is not null)
        {
            _app.Dispatcher.Invoke(
                () => ShowHoverCardAt(info.Rect, info.Dpi),
                DispatcherPriority.Normal);
        }
        else if (_hoverCardShown)
        {
            _app.Dispatcher.Invoke(HideHoverCard, DispatcherPriority.Normal);
        }
    }

    private static TaskbarButtonInfo? FindTaskbarButtonInfo(NativeMethods.Point cursor)
    {
        try
        {
            var taskbars = new List<IntPtr>();
            NativeMethods.EnumWindows(
                (hWnd, _) =>
                {
                    if (!NativeMethods.IsWindowVisible(hWnd)) return true;
                    var className = new System.Text.StringBuilder(256);
                    NativeMethods.GetClassName(hWnd, className, className.Capacity);
                    var name = className.ToString();
                    if (name == "Shell_TrayWnd" || name == "Shell_SecondaryTrayWnd")
                    {
                        taskbars.Add(hWnd);
                    }
                    return true;
                },
                IntPtr.Zero);

            foreach (var tray in taskbars)
            {
                try
                {
                    var root = AutomationElement.FromHandle(tray);
                    var buttons = root.FindAll(
                        TreeScope.Descendants,
                        new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
                    foreach (AutomationElement element in buttons)
                    {
                        try
                        {
                            var current = element.Current;
                            var matchesId = current.AutomationId?.Contains(
                                "swirhen.NexusUsageWidget",
                                StringComparison.OrdinalIgnoreCase) == true;
                            var matchesName =
                                current.Name?.Contains("NexusUsageWidget", StringComparison.OrdinalIgnoreCase) == true ||
                                current.Name?.Contains("Nexus Usage Widget", StringComparison.OrdinalIgnoreCase) == true;
                            if (!matchesId && !matchesName) continue;
                            var bounds = current.BoundingRectangle;
                            if (bounds.Width < 10 || bounds.Height < 10) continue;
                            var rect = new NativeMethods.Rect
                            {
                                Left = (int)Math.Round(bounds.X),
                                Top = (int)Math.Round(bounds.Y),
                                Right = (int)Math.Round(bounds.Right),
                                Bottom = (int)Math.Round(bounds.Bottom),
                            };
                            if (cursor.X < rect.Left - 2 || cursor.X > rect.Right + 2 ||
                                cursor.Y < rect.Top - 2 || cursor.Y > rect.Bottom + 2)
                            {
                                continue;
                            }
                            var dpi = NativeMethods.GetDpiForWindow(tray);
                            if (dpi == 0) dpi = 96;
                            return new TaskbarButtonInfo(rect, dpi);
                        }
                        catch
                        {
                            // Ignore transient taskbar elements.
                        }
                    }
                }
                catch
                {
                    // Try the next taskbar.
                }
            }
        }
        catch (Exception ex)
        {
            Log.Write("taskbar button lookup failed: " + ex.Message);
        }
        return null;
    }

    private void ShowHoverCardAt(NativeMethods.Rect buttonRect, uint dpi)
    {
        if (_disposed || _dormant) return;
        _nativeHoverSuppressor.ObserveButtons();
        _hoverButtonRect = buttonRect;
        var dpiChanged = _hoverCardDpi != dpi;
        _hoverCardDpi = dpi;
        var scale = dpi / 96.0;
        var cardWidth = (int)Math.Round(DetailCardWindow.CardWidthDip * scale);
        var cardHeight = (int)Math.Round(DetailCardWindow.CardHeightDip * scale);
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

        _nativeHoverSuppressor.Sweep();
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
        _hoverButtonRect = null;
        _nativeHoverSuppressor.ReleaseSuppressed();
    }

    private void EnterDormantMode()
    {
        if (_disposed || _dormant) return;
        _dormant = true;
        _isOpen = false;
        _isCardOpen = false;
        HideWidget();
        HideHoverCard();
        _tray.Visible = false;
        _taskbarHost.SetIcon(_staticTaskbarIcon);
        Log.Write("entered dormant mode");
    }

    private void EnterDormantModeFromTaskbarClose()
    {
        var now = DateTime.UtcNow;
        _suppressWakeUntilUtc = now.AddMilliseconds(900);
        _lastTaskbarActivationUtc = now;
        Log.Write("taskbar close window requested");
        EnterDormantMode();
    }

    private void WakeFromDormant()
    {
        if (!_dormant) return;
        _dormant = false;
        _tray.Visible = true;
        _isOpen = true;
        _isCardOpen = false;
        _lastFetchAt = DateTimeOffset.MinValue;
        if (_lastError is not null) UpdateStatusIcons(null, true);
        else UpdateStatusIcons(_lastUsage?.MonthlyUsedPercent, false);
        Log.Write("woke from dormant");
        _ = RefreshAsync();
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
                UpdateStatusIcons(data.MonthlyUsedPercent, false);
                _tray.Text = "Nexus Usage 月間 " + WidgetWindow.FormatPercent(data.MonthlyUsedPercent) + "%";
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
        if (_disposed || _dormant) return;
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
        var cardHeight = (int)Math.Round(DetailCardWindow.CardHeightDip * scale);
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

    private static bool BringCodexToForeground()
    {
        var hwnd = FindCodexWindow();
        if (hwnd == IntPtr.Zero) return false;
        if (NativeMethods.IsIconic(hwnd)) NativeMethods.ShowWindow(hwnd, NativeMethods.SwRestore);
        NativeMethods.SetForegroundWindow(hwnd);
        return true;
    }

    private void ExitApplication()
    {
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
        _nativeHoverSuppressor.Dispose();
        _trayIcon.Dispose();
        _taskbarIcon?.Dispose();
        _staticTaskbarIcon.Dispose();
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

