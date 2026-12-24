using System.Diagnostics;
using System.Text;
using System.Windows.Automation;
using Drawing = System.Drawing;
using WinForms = System.Windows.Forms;

namespace NexusUsageWidget;

internal sealed record TaskbarButtonInfo(IntPtr Taskbar, NativeMethods.Rect Rect, uint Dpi);

// 全モニターのタスクバーから、このアプリのボタンの位置を調べる。
// ボタンの探索は重いので、見つけた UI Automation 要素を使い回す。
internal sealed class TaskbarButtonLocator
{
    private const string AppIdPart = "swirhen.NexusUsageWidget";
    private static readonly TimeSpan IdleInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan NearSearchInterval = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan IdleSearchInterval = TimeSpan.FromSeconds(5);

    private readonly Dictionary<IntPtr, AutomationElement> _elements = new();
    private readonly Dictionary<IntPtr, long> _lastSearch = new();
    private IReadOnlyList<TaskbarButtonInfo> _last = Array.Empty<TaskbarButtonInfo>();
    private long _lastLocate;

    public IReadOnlyList<TaskbarButtonInfo> Locate(bool cursorNearTaskbar)
    {
        // ドラッグ中に問い合わせると、タスクバーの動きが鈍くなる。
        if (NativeMethods.IsAnyMouseButtonDown()) return _last;
        if (!cursorNearTaskbar && _lastLocate != 0 && Stopwatch.GetElapsedTime(_lastLocate) < IdleInterval)
        {
            return _last;
        }
        _lastLocate = Stopwatch.GetTimestamp();

        var result = new List<TaskbarButtonInfo>();
        foreach (var taskbar in FindTaskbars())
        {
            NativeMethods.Rect? rect = null;
            if (_elements.TryGetValue(taskbar, out var cached))
            {
                rect = TryGetButtonRect(cached);
                if (rect is null) _elements.Remove(taskbar);
            }
            if (rect is null) rect = Search(taskbar, cursorNearTaskbar);
            if (rect is null) continue;

            var dpi = NativeMethods.GetDpiForWindow(taskbar);
            result.Add(new TaskbarButtonInfo(taskbar, rect.Value, dpi == 0 ? 96 : dpi));
        }
        _last = result;
        return result;
    }

    private static List<IntPtr> FindTaskbars()
    {
        var taskbars = new List<IntPtr>();
        NativeMethods.EnumWindows(
            (hwnd, _) =>
            {
                if (!NativeMethods.IsWindowVisible(hwnd)) return true;
                var className = new StringBuilder(64);
                NativeMethods.GetClassName(hwnd, className, className.Capacity);
                if (className.ToString() is "Shell_TrayWnd" or "Shell_SecondaryTrayWnd") taskbars.Add(hwnd);
                return true;
            },
            IntPtr.Zero);
        return taskbars;
    }

    private NativeMethods.Rect? Search(IntPtr taskbar, bool cursorNearTaskbar)
    {
        var interval = cursorNearTaskbar ? NearSearchInterval : IdleSearchInterval;
        if (_lastSearch.TryGetValue(taskbar, out var last) && Stopwatch.GetElapsedTime(last) < interval) return null;
        _lastSearch[taskbar] = Stopwatch.GetTimestamp();
        try
        {
            var buttons = AutomationElement.FromHandle(taskbar).FindAll(
                TreeScope.Descendants,
                new PropertyCondition(AutomationElement.ControlTypeProperty, ControlType.Button));
            foreach (AutomationElement button in buttons)
            {
                var rect = TryGetButtonRect(button);
                if (rect is null) continue;
                _elements[taskbar] = button;
                return rect;
            }
        }
        catch (Exception ex)
        {
            Log.Write("taskbar button lookup failed: " + ex.Message);
        }
        return null;
    }

    private static NativeMethods.Rect? TryGetButtonRect(AutomationElement element)
    {
        try
        {
            var current = element.Current;
            // 要素は別のボタンに再利用されることがあるため、毎回このアプリのものか確かめる。
            var matches =
                current.AutomationId?.Contains(AppIdPart, StringComparison.OrdinalIgnoreCase) == true ||
                current.Name?.Contains("NexusUsageWidget", StringComparison.OrdinalIgnoreCase) == true ||
                current.Name?.Contains("Nexus Usage Widget", StringComparison.OrdinalIgnoreCase) == true;
            if (!matches) return null;
            var bounds = current.BoundingRectangle;
            if (bounds.IsEmpty || bounds.Width < 10 || bounds.Height < 10) return null;
            return new NativeMethods.Rect
            {
                Left = (int)Math.Round(bounds.Left),
                Top = (int)Math.Round(bounds.Top),
                Right = (int)Math.Round(bounds.Right),
                Bottom = (int)Math.Round(bounds.Bottom),
            };
        }
        catch
        {
            // タスクバーの更新で要素が消えた。
            return null;
        }
    }
}

// タスクバーのボタンの真上に透明なウィンドウを重ね、Explorer にホバーを検知させない。
// 標準プレビューは後から隠すのではなく、そもそも作られなくなる。
// 詳細カードの描画でマウスの反応が遅れないよう、カバーとマウスの監視は専用スレッドで動かす。
// ボタンを押した瞬間にカバーを外すので、クリックやドラッグは本物の操作がそのままタスクバーに届く。
internal sealed class TaskbarButtonCovers : IDisposable
{
    private const int WhMouseLl = 14;
    private const int WmLeftButtonDown = 0x0201;
    private const int WmMiddleButtonDown = 0x0207;
    private const int WmXButtonDown = 0x020B;

    private readonly NativeMethods.LowLevelMouseProc _mouseCallback;
    private readonly Dictionary<IntPtr, CoverForm> _covers = new();
    private WinForms.Control _dispatcher = null!;
    private IntPtr _mouseHook;
    private IntPtr _foregroundBeforeClick;
    private long _clickedAt;
    private long _pausedUntil;

    public TaskbarButtonCovers()
    {
        _mouseCallback = OnMouseEvent;
        using var ready = new ManualResetEventSlim();
        var thread = new Thread(() =>
        {
            NativeMethods.SetThreadDpiAwarenessContext(new IntPtr(-4));
            _dispatcher = new WinForms.Control();
            _ = _dispatcher.Handle;
            ready.Set();
            WinForms.Application.Run();
        })
        {
            IsBackground = true,
            Name = "taskbar button covers",
            Priority = ThreadPriority.AboveNormal,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        ready.Wait();
    }

    // 直前のクリックの前に前面だったウィンドウ。クリック以外で前面になったときは 0 を返す。
    public IntPtr ForegroundBeforeClick =>
        Environment.TickCount64 - Volatile.Read(ref _clickedAt) < 2000 ? _foregroundBeforeClick : IntPtr.Zero;

    // 指定した時間だけカバーを取り除く。次の Update で反映される。
    public void Pause(TimeSpan duration) =>
        Volatile.Write(ref _pausedUntil, Environment.TickCount64 + (long)duration.TotalMilliseconds);

    // カバーの位置を合わせ、詳細カードを出すボタンを返す。
    public TaskbarButtonInfo? Update(IReadOnlyList<TaskbarButtonInfo> buttons, NativeMethods.Point cursor)
    {
        try
        {
            return _dispatcher.Invoke(() => UpdateCore(buttons, cursor));
        }
        catch (InvalidOperationException)
        {
            // 終了処理でスレッドが先に終わった。
            return null;
        }
    }

    private TaskbarButtonInfo? UpdateCore(IReadOnlyList<TaskbarButtonInfo> buttons, NativeMethods.Point cursor)
    {
        var now = Environment.TickCount64;
        var pausedUntil = Volatile.Read(ref _pausedUntil);
        if (now < pausedUntil)
        {
            // ドラッグの途中で時間が切れても、ボタンを離すまでカバーを戻さない。
            if (NativeMethods.IsAnyMouseButtonDown())
            {
                Interlocked.CompareExchange(ref _pausedUntil, Math.Max(pausedUntil, now + 1000), pausedUntil);
            }
            RemoveMouseHook();
            foreach (var cover in _covers.Values) cover.Dispose();
            _covers.Clear();
            return null;
        }

        foreach (var taskbar in _covers.Keys.Where(key => buttons.All(button => button.Taskbar != key)).ToList())
        {
            _covers[taskbar].Dispose();
            _covers.Remove(taskbar);
        }

        TaskbarButtonInfo? hovered = null;
        var overCover = false;
        foreach (var button in buttons)
        {
            if (!_covers.TryGetValue(button.Taskbar, out var cover))
            {
                cover = new CoverForm(InstallMouseHook);
                _covers[button.Taskbar] = cover;
                Log.Write("taskbar button cover added: taskbar=" + button.Taskbar);
            }
            cover.Place(button, cursor);
            // 全画面アプリなどに隠れているときは、カバーにカーソルが届かないので対象外になる。
            if (!cover.IsUnder(cursor)) continue;
            overCover = true;
            if (!cover.CardBlocked) hovered = button;
        }

        // マウスの監視は、カーソルがカバー上にある間だけ行う。
        if (overCover) InstallMouseHook();
        else RemoveMouseHook();
        return hovered;
    }

    public void Dispose()
    {
        if (_dispatcher.IsDisposed) return;
        _dispatcher.Invoke(() =>
        {
            RemoveMouseHook();
            foreach (var cover in _covers.Values) cover.Dispose();
            _covers.Clear();
            _dispatcher.Dispose();
            WinForms.Application.ExitThread();
        });
    }

    private void InstallMouseHook()
    {
        if (_mouseHook != IntPtr.Zero) return;
        _mouseHook = NativeMethods.SetWindowsHookEx(
            WhMouseLl,
            _mouseCallback,
            NativeMethods.GetModuleHandle(null),
            0);
        if (_mouseHook == IntPtr.Zero)
        {
            Log.Write("mouse hook failed: " + System.Runtime.InteropServices.Marshal.GetLastWin32Error());
        }
    }

    private void RemoveMouseHook()
    {
        if (_mouseHook == IntPtr.Zero) return;
        NativeMethods.UnhookWindowsHookEx(_mouseHook);
        _mouseHook = IntPtr.Zero;
    }

    // 押下がウィンドウへ配られる前に呼ばれる。ここでカバーを外すと、押下はタスクバーに届く。
    private IntPtr OnMouseEvent(int code, IntPtr message, IntPtr data)
    {
        if (code >= 0 && message.ToInt32() is WmLeftButtonDown or WmMiddleButtonDown or WmXButtonDown)
        {
            var point = System.Runtime.InteropServices.Marshal.PtrToStructure<NativeMethods.Point>(data);
            var cover = _covers.Values.FirstOrDefault(item => item.IsUnder(point));
            if (cover is not null)
            {
                _foregroundBeforeClick = NativeMethods.GetForegroundWindow();
                Volatile.Write(ref _clickedAt, Environment.TickCount64);
                cover.StepAside();
                // ドラッグ中のマウス移動を中継しないよう、すぐに監視をやめる。
                _dispatcher.BeginInvoke(RemoveMouseHook);
            }
        }
        return NativeMethods.CallNextHookEx(_mouseHook, code, message, data);
    }

    private sealed class CoverForm : WinForms.Form
    {
        private const int WmMouseActivate = 0x0021;
        private const int MaNoActivate = 3;
        private const int ResumeDelayMs = 400;

        private readonly Action _mouseEntered;
        private NativeMethods.Rect _rect;
        private bool _suspended;
        private long _resumeAt;

        // 標準メニューを開いた後、カーソルが離れるまで詳細カードを重ねない。
        public bool CardBlocked { get; private set; }

        public CoverForm(Action mouseEntered)
        {
            _mouseEntered = mouseEntered;
            FormBorderStyle = WinForms.FormBorderStyle.None;
            StartPosition = WinForms.FormStartPosition.Manual;
            AutoScaleMode = WinForms.AutoScaleMode.None;
            ShowInTaskbar = false;
            BackColor = Drawing.Color.Black;
            // 完全な透明ではマウス入力が素通りするため、見えない程度の濃さを残す。
            Opacity = 0.005;
        }

        protected override WinForms.CreateParams CreateParams
        {
            get
            {
                var parameters = base.CreateParams;
                parameters.ExStyle |= (int)(NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow);
                return parameters;
            }
        }

        public bool IsUnder(NativeMethods.Point point) => NativeMethods.WindowFromPoint(point) == Handle;

        // カバーを外して、操作をタスクバーに任せる。ボタンを離してしばらくすると Place で戻る。
        public void StepAside()
        {
            _suspended = true;
            _resumeAt = Environment.TickCount64 + ResumeDelayMs;
            NativeMethods.ShowWindow(Handle, NativeMethods.SwHide);
        }

        public void Place(TaskbarButtonInfo button, NativeMethods.Point cursor)
        {
            _rect = button.Rect;
            if (!Contains(cursor)) CardBlocked = false;
            if (_suspended)
            {
                var now = Environment.TickCount64;
                if (NativeMethods.IsAnyMouseButtonDown())
                {
                    _resumeAt = Math.Max(_resumeAt, now + ResumeDelayMs);
                    return;
                }
                if (now < _resumeAt) return;
                _suspended = false;
            }

            // タスクバーのすぐ上に置く。常に最前面にすると、全画面アプリの上にも残ってしまう。
            var above = NativeMethods.GetWindow(button.Taskbar, NativeMethods.GwHwndPrev);
            NativeMethods.GetWindowRect(Handle, out var actual);
            if (above == Handle && NativeMethods.IsWindowVisible(Handle) &&
                actual.Left == _rect.Left && actual.Top == _rect.Top &&
                actual.Right == _rect.Right && actual.Bottom == _rect.Bottom)
            {
                return;
            }
            var flags = NativeMethods.SwpNoActivate | NativeMethods.SwpShowWindow;
            if (above == Handle) flags |= NativeMethods.SwpNoZOrder;
            NativeMethods.SetWindowPos(
                Handle,
                above == IntPtr.Zero ? NativeMethods.HwndTopmost : above,
                _rect.Left,
                _rect.Top,
                _rect.Width,
                _rect.Height,
                flags);
        }

        protected override void WndProc(ref WinForms.Message m)
        {
            if (m.Msg == WmMouseActivate)
            {
                m.Result = new IntPtr(MaNoActivate);
                return;
            }
            base.WndProc(ref m);
        }

        // 定期確認を待たずに、カーソルが入った時点で監視を始める。
        protected override void OnMouseEnter(EventArgs e) => _mouseEntered();

        protected override void OnMouseUp(WinForms.MouseEventArgs e)
        {
            if (e.Button == WinForms.MouseButtons.Right && ClientRectangle.Contains(e.Location)) OpenNativeMenu();
        }

        // カバーを外し、右クリックをタスクバーへ送り直して標準メニューを開く。
        private async void OpenNativeMenu()
        {
            CardBlocked = true;
            StepAside();
            // タスクバーがカーソルを認識してから押さないと、クリックが無視される。
            NativeMethods.SendMouseNudge();
            await Task.Delay(60);
            NativeMethods.SendRightClick();
            Log.Write("native menu requested");
        }

        private bool Contains(NativeMethods.Point point) =>
            point.X >= _rect.Left && point.X < _rect.Right && point.Y >= _rect.Top && point.Y < _rect.Bottom;
    }
}
