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
// 標準プレビューは後から隠すのではなく、そもそも作られなくなる。UI スレッドから使う。
internal sealed class TaskbarButtonCovers(Action<IntPtr, NativeMethods.Rect> showMenu) : IDisposable
{
    private readonly Dictionary<IntPtr, CoverForm> _covers = new();

    // カバーの位置を合わせ、カーソルがカバー上にあるボタンを返す。
    public TaskbarButtonInfo? Update(IReadOnlyList<TaskbarButtonInfo> buttons, NativeMethods.Point cursor)
    {
        foreach (var taskbar in _covers.Keys.Where(key => buttons.All(button => button.Taskbar != key)).ToList())
        {
            _covers[taskbar].Dispose();
            _covers.Remove(taskbar);
        }

        TaskbarButtonInfo? hovered = null;
        foreach (var button in buttons)
        {
            if (!_covers.TryGetValue(button.Taskbar, out var cover))
            {
                cover = new CoverForm(showMenu);
                _covers[button.Taskbar] = cover;
                Log.Write("taskbar button cover added: taskbar=" + button.Taskbar);
            }
            cover.Place(button, cursor);
            // 全画面アプリなどに隠れているときは、カバーにカーソルが届かないので対象外になる。
            if (NativeMethods.WindowFromPoint(cursor) == cover.Handle) hovered = button;
        }
        return hovered;
    }

    public void Dispose()
    {
        foreach (var cover in _covers.Values) cover.Dispose();
        _covers.Clear();
    }

    private sealed class CoverForm : WinForms.Form
    {
        private const int WmMouseActivate = 0x0021;
        private const int MaNoActivate = 3;

        private readonly Action<IntPtr, NativeMethods.Rect> _showMenu;
        private NativeMethods.Rect _rect;
        private Drawing.Point _leftDownAt;
        private bool _leftDown;
        private bool _dragPending;
        private bool _suspended;

        public CoverForm(Action<IntPtr, NativeMethods.Rect> showMenu)
        {
            _showMenu = showMenu;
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

        public void Place(TaskbarButtonInfo button, NativeMethods.Point cursor)
        {
            _rect = button.Rect;
            if (_suspended)
            {
                // 渡したクリックの操作が終わり、カーソルがボタンから離れるまで戻さない。
                if (Contains(cursor) || WinForms.Control.MouseButtons != WinForms.MouseButtons.None) return;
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

        protected override void OnMouseDown(WinForms.MouseEventArgs e)
        {
            // 左クリックは何もしない仕様なので、ここで止める。
            if (e.Button == WinForms.MouseButtons.Left)
            {
                _leftDown = true;
                _leftDownAt = e.Location;
            }
        }

        protected override void OnMouseMove(WinForms.MouseEventArgs e)
        {
            if (!_leftDown || !ClientRectangle.Contains(e.Location)) return;
            var threshold = WinForms.SystemInformation.DragSize;
            if (Math.Abs(e.X - _leftDownAt.X) < threshold.Width &&
                Math.Abs(e.Y - _leftDownAt.Y) < threshold.Height)
            {
                return;
            }
            // ボタンの並べ替えができるように、ドラッグはタスクバーへ渡す。
            // 押したまま渡すと受け付けられないため、いったん離したことにしてから押し直す。
            _leftDown = false;
            _dragPending = true;
            NativeMethods.SendMouseButton(rightButton: false, down: false);
        }

        protected override void OnMouseUp(WinForms.MouseEventArgs e)
        {
            if (e.Button == WinForms.MouseButtons.Left)
            {
                _leftDown = false;
                if (!_dragPending) return;
                _dragPending = false;
                PassToTaskbar(rightButton: false);
            }
            else if (e.Button == WinForms.MouseButtons.Right && ClientRectangle.Contains(e.Location))
            {
                // 標準メニューは、メイン画面でアイコンから離れた位置に出ることがある。
                // 普段はアプリのメニューを出し、Shift を押しているときだけ標準メニューを開く。
                if (ModifierKeys.HasFlag(WinForms.Keys.Shift)) PassToTaskbar(rightButton: true);
                else _showMenu(Handle, _rect);
            }
        }

        // カバーを隠し、下にあるタスクバーのボタンへ操作を送り直す。
        // 右ボタンはクリック、左ボタンは押下だけを送る（離す操作は実際のマウスから届く）。
        private async void PassToTaskbar(bool rightButton)
        {
            _suspended = true;
            NativeMethods.ShowWindow(Handle, NativeMethods.SwHide);
            // タスクバーがカーソルを認識してから押さないと、クリックが無視される。
            NativeMethods.SendMouseNudge();
            // Shift を押したままだと、ピン留めなどの項目がない古いメニューになる。
            if (rightButton) NativeMethods.ReleaseShiftKeys();
            await Task.Delay(40);
            NativeMethods.SendMouseButton(rightButton, down: true);
            if (rightButton) NativeMethods.SendMouseButton(rightButton, down: false);
        }

        private bool Contains(NativeMethods.Point point) =>
            point.X >= _rect.Left && point.X < _rect.Right && point.Y >= _rect.Top && point.Y < _rect.Bottom;
    }
}
