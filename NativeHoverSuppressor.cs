using System.Runtime.InteropServices;
using System.Text;

namespace NexusUsageWidget;

// Windows 11 draws the taskbar thumbnail preview in a XAML flyout owned by
// Explorer. There is no supported per-window API to opt out of that flyout.
// Hide the Explorer flyout immediately when it is shown over our own button.
internal sealed class NativeHoverSuppressor : IDisposable
{
    private const int VkLeftButton = 0x01;
    private const int VkRightButton = 0x02;
    private const int VkMiddleButton = 0x04;
    private const int VkXButton1 = 0x05;
    private const int VkXButton2 = 0x06;
    private const long ButtonGuardMilliseconds = 1500;

    private readonly NativeMethods.WinEventDelegate _callback;
    private readonly NativeMethods.LowLevelMouseProc _mouseCallback;
    private readonly Func<bool> _isArmed;
    private readonly Func<NativeMethods.Rect?> _buttonRect;
    private readonly uint _explorerProcessId;
    private readonly IntPtr _hook;
    private readonly IntPtr _mouseHook;
    private readonly HashSet<IntPtr> _suppressedWindows = new();
    private long _ignoreUntilTick;
    private bool _clickFlyoutOpen;
    private int _hiddenCount;
    private bool _disposed;

    public NativeHoverSuppressor(
        uint explorerProcessId,
        Func<bool> isArmed,
        Func<NativeMethods.Rect?> buttonRect)
    {
        _explorerProcessId = explorerProcessId;
        _isArmed = isArmed;
        _buttonRect = buttonRect;
        _callback = OnWinEvent;
        _mouseCallback = OnMouseEvent;
        if (explorerProcessId == 0)
        {
            Log.Write("native hover suppressor unavailable: explorer pid missing");
            return;
        }
        _hook = NativeMethods.SetWinEventHook(
            NativeMethods.EventObjectShow,
            NativeMethods.EventObjectShow,
            IntPtr.Zero,
            _callback,
            explorerProcessId,
            0,
            NativeMethods.WinEventOutOfContext);
        if (_hook == IntPtr.Zero)
        {
            Log.Write("native hover suppressor hook failed: " + Marshal.GetLastWin32Error());
        }
        else
        {
            Log.Write("native hover suppressor installed: explorer=" + explorerProcessId);
        }
        _mouseHook = NativeMethods.SetWindowsHookEx(
            NativeMethods.WhMouseLl,
            _mouseCallback,
            NativeMethods.GetModuleHandle(null),
            0);
        if (_mouseHook == IntPtr.Zero)
        {
            Log.Write("native hover mouse guard failed: " + Marshal.GetLastWin32Error());
        }
    }

    private IntPtr OnMouseEvent(int nCode, IntPtr wParam, IntPtr lParam)
    {
        if (nCode >= 0 && _isArmed())
        {
            var message = wParam.ToInt32();
            if (message == NativeMethods.WmLeftButtonDown ||
                message == NativeMethods.WmRightButtonDown ||
                message == NativeMethods.WmMiddleButtonDown ||
                message == NativeMethods.WmXButtonDown)
            {
                ReleaseSuppressed();
                Volatile.Write(ref _ignoreUntilTick, Environment.TickCount64 + ButtonGuardMilliseconds);
                _clickFlyoutOpen = true;
            }
        }
        return NativeMethods.CallNextHookEx(_mouseHook, nCode, wParam, lParam);
    }

    // Called from the UI thread while the detail card is visible. A short guard
    // after a click keeps the taskbar context menu and jump list intact.
    public void ObserveButtons()
    {
        if (_disposed) return;
        if (IsAnyMouseButtonDown())
        {
            ReleaseSuppressed();
            Volatile.Write(ref _ignoreUntilTick, Environment.TickCount64 + ButtonGuardMilliseconds);
            _clickFlyoutOpen = true;
        }
    }

    // The hover card can become visible just after Explorer showed its flyout.
    // Sweep existing Explorer XAML windows once when the card is opened.
    public void Sweep()
    {
        if (_disposed || _hook == IntPtr.Zero) return;
        NativeMethods.EnumWindows(
            (hwnd, _) =>
            {
                TryHide(hwnd, "sweep");
                return true;
            },
            IntPtr.Zero);
    }

    private void OnWinEvent(
        IntPtr hWinEventHook,
        uint eventType,
        IntPtr hwnd,
        int idObject,
        int idChild,
        uint dwEventThread,
        uint dwmsEventTime)
    {
        if (_disposed || hwnd == IntPtr.Zero || idObject != 0 || eventType != NativeMethods.EventObjectShow)
        {
            return;
        }
        TryHide(hwnd, "show");
    }

    private bool CanHide()
    {
        if (_disposed || !_isArmed()) return false;
        ObserveButtons();
        var rect = _buttonRect();
        if (rect is null) return false;
        if (!NativeMethods.GetCursorPos(out var cursor)) return false;
        var overButton = cursor.X >= rect.Value.Left && cursor.X <= rect.Value.Right &&
                         cursor.Y >= rect.Value.Top && cursor.Y <= rect.Value.Bottom;
        if (!overButton)
        {
            _clickFlyoutOpen = false;
            return false;
        }
        if (_clickFlyoutOpen) return false;
        return Environment.TickCount64 >= Volatile.Read(ref _ignoreUntilTick);
    }

    private void TryHide(IntPtr hwnd, string source)
    {
        if (!CanHide()) return;
        NativeMethods.GetWindowThreadProcessId(hwnd, out var processId);
        if (processId != _explorerProcessId) return;

        var className = new StringBuilder(128);
        NativeMethods.GetClassName(hwnd, className, className.Capacity);
        var cls = className.ToString();
        if (!IsFlyoutClass(cls)) return;
        if (NativeMethods.GetAncestor(hwnd, NativeMethods.GaRoot) != hwnd) return;

        var titleBuilder = new StringBuilder(128);
        NativeMethods.GetWindowText(hwnd, titleBuilder, titleBuilder.Capacity);
        var title = titleBuilder.ToString();
        if (string.Equals(title, "Task Switching", StringComparison.OrdinalIgnoreCase)) return;

        NativeMethods.ShowWindow(hwnd, NativeMethods.SwHide);
        var newlySuppressed = _suppressedWindows.Add(hwnd);
        if (newlySuppressed || source == "show")
        {
            _hiddenCount++;
            Log.Write(
                "native taskbar flyout hidden: source=" + source +
                " hwnd=" + hwnd + " class=" + cls + " title=[" + title + "]" +
                " count=" + _hiddenCount);
        }
    }

    private static bool IsFlyoutClass(string cls)
    {
        return cls.StartsWith("Xaml", StringComparison.OrdinalIgnoreCase) ||
               cls.Equals("Windows.UI.Composition.DesktopWindowContentBridge", StringComparison.OrdinalIgnoreCase) ||
               cls.Equals("Microsoft.UI.Content.DesktopChildSiteBridge", StringComparison.OrdinalIgnoreCase);
    }

    public void ReleaseSuppressed()
    {
        _clickFlyoutOpen = false;
        if (_suppressedWindows.Count == 0) return;
        foreach (var hwnd in _suppressedWindows)
        {
            NativeMethods.ShowWindow(hwnd, NativeMethods.SwHide);
        }
        Log.Write("native taskbar flyout released: count=" + _suppressedWindows.Count);
        _suppressedWindows.Clear();
    }

    private static bool IsAnyMouseButtonDown()
    {
        return IsDown(VkLeftButton) || IsDown(VkRightButton) || IsDown(VkMiddleButton) ||
               IsDown(VkXButton1) || IsDown(VkXButton2);
    }

    private static bool IsDown(int virtualKey)
    {
        return (NativeMethods.GetAsyncKeyState(virtualKey) & 0x8000) != 0;
    }

    public void Dispose()
    {
        if (_disposed) return;
        ReleaseSuppressed();
        _disposed = true;
        if (_hook != IntPtr.Zero)
        {
            NativeMethods.UnhookWinEvent(_hook);
        }
        if (_mouseHook != IntPtr.Zero)
        {
            NativeMethods.UnhookWindowsHookEx(_mouseHook);
        }
    }
}
