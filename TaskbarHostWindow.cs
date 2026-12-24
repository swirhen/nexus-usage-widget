using System.ComponentModel;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media.Imaging;
using Brushes = System.Windows.Media.Brushes;
using Drawing = System.Drawing;

namespace NexusUsageWidget;

internal sealed class TaskbarHostWindow : Window
{
    private IntPtr _handle;
    private HwndSource? _source;
    private bool _loggedThumbnailRequest;
    private bool _loggedLivePreviewRequest;

    public bool AllowClose { get; set; }
    public event Action? CloseRequested;

    public IntPtr Handle
    {
        get
        {
            if (_handle == IntPtr.Zero) _handle = new WindowInteropHelper(this).EnsureHandle();
            return _handle;
        }
    }

    public TaskbarHostWindow()
    {
        Title = "";
        Width = 16;
        Height = 16;
        Left = 0;
        Top = 0;
        WindowStyle = WindowStyle.None;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = true;
        ShowActivated = false;
        Topmost = false;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Focusable = false;
        SourceInitialized += OnSourceInitialized;
    }

    public void SetIcon(Drawing.Icon icon)
    {
        var source = Imaging.CreateBitmapSourceFromHIcon(
            icon.Handle,
            Int32Rect.Empty,
            BitmapSizeOptions.FromEmptyOptions());
        source.Freeze();
        Icon = source;
        if (_handle == IntPtr.Zero) _handle = new WindowInteropHelper(this).EnsureHandle();
        NativeMethods.SendMessage(
            _handle,
            NativeMethods.WmSetIcon,
            new IntPtr(NativeMethods.IconBig),
            icon.Handle);
        NativeMethods.SendMessage(
            _handle,
            NativeMethods.WmSetIcon,
            new IntPtr(NativeMethods.IconSmall),
            icon.Handle);
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        if (!AllowClose)
        {
            e.Cancel = true;
            CloseRequested?.Invoke();
        }
        base.OnClosing(e);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        _handle = new WindowInteropHelper(this).Handle;
        _source = HwndSource.FromHwnd(_handle);
        _source?.AddHook(WndProc);
        var enabled = 1;
        var iconicResult = NativeMethods.DwmSetWindowAttribute(_handle, 7, ref enabled, sizeof(int));
        var bitmapResult = NativeMethods.DwmSetWindowAttribute(_handle, 10, ref enabled, sizeof(int));
        var disallowPeekResult = NativeMethods.DwmSetWindowAttribute(_handle, 11, ref enabled, sizeof(int));
        var excludePeekResult = NativeMethods.DwmSetWindowAttribute(_handle, 12, ref enabled, sizeof(int));
        Log.Write(
            "dwm preview attributes: " + iconicResult + ", " + bitmapResult + ", " +
            disallowPeekResult + ", " + excludePeekResult);
    }

    private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
    {
        if (msg == 0x0323 || msg == 0x0326)
        {
            var result = SuppressNativePreview(hwnd, msg);
            if (msg == 0x0323 && !_loggedThumbnailRequest)
            {
                _loggedThumbnailRequest = true;
                Log.Write("dwm thumbnail request suppressed: " + result);
            }
            else if (msg == 0x0326 && !_loggedLivePreviewRequest)
            {
                _loggedLivePreviewRequest = true;
                Log.Write("dwm live preview request suppressed: " + result);
            }
            handled = true;
        }
        return IntPtr.Zero;
    }

    private static int SuppressNativePreview(IntPtr hwnd, int msg)
    {
        using var bitmap = new Drawing.Bitmap(
            16,
            16,
            Drawing.Imaging.PixelFormat.Format32bppArgb);
        var hBitmap = bitmap.GetHbitmap(Drawing.Color.FromArgb(0, 0, 0, 0));
        try
        {
            if (msg == 0x0323)
            {
                return NativeMethods.DwmSetIconicThumbnail(hwnd, hBitmap, 0);
            }
            return NativeMethods.DwmSetIconicLivePreviewBitmap(hwnd, hBitmap, IntPtr.Zero, 0);
        }
        finally
        {
            NativeMethods.DeleteObject(hBitmap);
        }
    }
}
