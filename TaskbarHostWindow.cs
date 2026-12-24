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
        Title = "Nexus Usage";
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
        SourceInitialized += (_, _) => _handle = new WindowInteropHelper(this).Handle;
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
}
