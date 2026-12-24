using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Pen = System.Windows.Media.Pen;
using Point = System.Windows.Point;
using Size = System.Windows.Size;
using VerticalAlignment = System.Windows.VerticalAlignment;
using Cursors = System.Windows.Input.Cursors;

namespace NexusUsageWidget;

internal sealed class RingControl : FrameworkElement
{
    private const double RingThickness = 6.5;
    private const double RingInset = 5.0;

    private static readonly Brush TrackBrush = MakeBrush(0x59, 0x27, 0x40);
    private double _progress;
    private Brush _progressBrush = MakeBrush(0x43, 0xCF, 0x9D);

    public double Progress
    {
        get => _progress;
        set
        {
            _progress = value;
            InvalidateVisual();
        }
    }

    public Brush ProgressBrush
    {
        get => _progressBrush;
        set
        {
            _progressBrush = value;
            InvalidateVisual();
        }
    }

    protected override void OnRender(DrawingContext drawingContext)
    {
        base.OnRender(drawingContext);
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0) return;

        var center = new Point(ActualWidth / 2, ActualHeight / 2);
        var radius = (size - (RingInset * 2) - RingThickness) / 2;
        var trackPen = new Pen(TrackBrush, RingThickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        drawingContext.DrawEllipse(null, trackPen, center, radius, radius);

        var fraction = Math.Clamp(_progress, 0, 1);
        if (fraction <= 0.0005) return;

        var progressPen = new Pen(_progressBrush, RingThickness)
        {
            StartLineCap = PenLineCap.Round,
            EndLineCap = PenLineCap.Round,
        };
        if (fraction >= 0.9995)
        {
            drawingContext.DrawEllipse(null, progressPen, center, radius, radius);
            return;
        }

        const double startAngle = -90;
        var sweep = 360 * fraction;
        var start = PointOnCircle(center, radius, startAngle);
        var end = PointOnCircle(center, radius, startAngle + sweep);
        var geometry = new StreamGeometry();
        using (var context = geometry.Open())
        {
            context.BeginFigure(start, false, false);
            context.ArcTo(end, new Size(radius, radius), 0, sweep > 180, SweepDirection.Clockwise, true, false);
        }
        geometry.Freeze();
        drawingContext.DrawGeometry(null, progressPen, geometry);
    }

    private static Point PointOnCircle(Point center, double radius, double degrees)
    {
        var radians = degrees * Math.PI / 180;
        return new Point(center.X + radius * Math.Cos(radians), center.Y + radius * Math.Sin(radians));
    }

    private static SolidColorBrush MakeBrush(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}

internal sealed class WidgetWindow : Window
{
    private static readonly Brush TextBrush = Frozen(0xF9, 0xF7, 0xF5);
    private static readonly Brush MutedBrush = Frozen(0xC9, 0xC2, 0xC2);
    private static readonly Brush NormalBrush = Frozen(0x43, 0xCF, 0x9D);
    private static readonly Brush WarningBrush = Frozen(0xFF, 0xBA, 0x50);
    private static readonly Brush DangerBrush = Frozen(0xFB, 0x2D, 0x74);
    private static readonly Brush DangerTextBrush = Frozen(0xFC, 0xA1, 0xB4);
    private static readonly Brush SurfaceBrush = Frozen(0x42, 0x1D, 0x2F);
    private static readonly Brush BorderBrushValue = Frozen(0x5E, 0x1D, 0x45);

    private readonly RingControl _ring = new();
    private readonly TextBlock _valueText;
    private readonly System.Windows.Shapes.Path _logoMark;
    private readonly Border _root;

    public event Action? ToggleCardRequested;
    public event Action? RefreshRequested;

    public WidgetWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = 92;
        Height = 92;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Focusable = false;
        Title = "Nexus Usage Widget";

        _valueText = new TextBlock
        {
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = 19,
            FontWeight = FontWeights.Bold,
            Foreground = MutedBrush,
            HorizontalAlignment = HorizontalAlignment.Center,
            TextAlignment = TextAlignment.Center,
            Text = "…",
        };
        _logoMark = FireworksLogo.CreateMark(26, 12, TextBrush);
        _logoMark.Margin = new Thickness(0, 1, 0, 0);

        var stack = new StackPanel
        {
            VerticalAlignment = VerticalAlignment.Center,
            HorizontalAlignment = HorizontalAlignment.Center,
        };
        stack.Children.Add(_valueText);
        stack.Children.Add(_logoMark);

        var contentGrid = new Grid();
        contentGrid.Children.Add(_ring);
        contentGrid.Children.Add(stack);

        _root = new Border
        {
            Width = 76,
            Height = 76,
            CornerRadius = new CornerRadius(38),
            Background = SurfaceBrush,
            BorderBrush = BorderBrushValue,
            BorderThickness = new Thickness(1),
            HorizontalAlignment = HorizontalAlignment.Center,
            VerticalAlignment = VerticalAlignment.Center,
            Cursor = Cursors.Hand,
            Child = contentGrid,
            ToolTip = "Nexus 使用量を取得しています…",
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 18,
                ShadowDepth = 2,
                Direction = 270,
                Opacity = 0.5,
                RenderingBias = RenderingBias.Quality,
            },
        };
        _root.MouseLeftButtonUp += (_, args) =>
        {
            ToggleCardRequested?.Invoke();
            args.Handled = true;
        };
        _root.MouseRightButtonUp += (_, args) =>
        {
            RefreshRequested?.Invoke();
            args.Handled = true;
        };

        var outer = new Grid();
        outer.Children.Add(_root);
        Content = outer;
        SourceInitialized += OnSourceInitialized;
    }

    public void SetLoading()
    {
        _ring.Progress = 0;
        _ring.ProgressBrush = MutedBrush;
        _valueText.Text = "…";
        _valueText.FontSize = 19;
        _valueText.Foreground = MutedBrush;
        _logoMark.Opacity = 0.55;
        _root.ToolTip = "Nexus 使用量を取得しています…";
    }

    public void SetUsage(UsageData data)
    {
        var local = data.LocalMonthly;
        if (local is null)
        {
            _ring.Progress = 0;
            _ring.ProgressBrush = DangerBrush;
            _valueText.Text = "--%";
            _valueText.FontSize = 19;
            _valueText.Foreground = DangerTextBrush;
            _logoMark.Opacity = 1;
            _root.ToolTip =
                "月間ローカル推定を取得できませんでした\n" +
                (data.LocalError ?? "nexus codex usage --json の結果がありません") +
                "\n公式月間使用率: " + FormatPercent(data.MonthlyUsedPercent) + "%";
            return;
        }

        var used = local.UsedPercent;
        var stateBrush = used >= 100 ? DangerBrush : used >= 85 ? WarningBrush : NormalBrush;
        _ring.Progress = used / 100.0;
        _ring.ProgressBrush = stateBrush;

        _valueText.Text = FormatPercent(used) + "%";
        _valueText.FontSize = _valueText.Text.Length >= 6 ? 15.5 : _valueText.Text.Length >= 5 ? 17 : 19;
        _valueText.Foreground = TextBrush;
        _logoMark.Opacity = 1;

        var lines = new List<string>
        {
            "Fireworks Nexus 月間ローカル推定",
            FormatPercent(used) + "% 使用（残り " + FormatPercent(local.RemainingPercent) + "%）",
            "推定 " + FormatUsd(local.EstimatedCostUsd) + " / " + FormatUsd(local.AllowanceUsd, false),
            "公式月間使用率: " + FormatPercent(data.MonthlyUsedPercent) + "%",
        };
        if (data.MonthlyEnd is not null)
        {
            lines.Add("リセット: " + FormatJst(data.MonthlyEnd.Value) + " JST");
        }
        lines.Add("取得: " + FormatJst(data.FetchedAt) + " JST");
        lines.Add("左クリックで詳細カードを表示／非表示");
        lines.Add("右クリックで更新");
        _root.ToolTip = string.Join("\n", lines);
    }

    public void SetError(string message)
    {
        _ring.Progress = 0;
        _ring.ProgressBrush = DangerBrush;
        _valueText.Text = "--%";
        _valueText.FontSize = 19;
        _valueText.Foreground = DangerTextBrush;
        _logoMark.Opacity = 1;
        _root.ToolTip = "Nexus 使用量を取得できませんでした\n" + message + "\n\nクリックで再試行";
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle).ToInt64();
        style |= NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow;
        NativeMethods.SetWindowLongPtr(handle, NativeMethods.GwlExStyle, new IntPtr(style));
    }

    internal static string FormatPercent(double value)
    {
        var rounded = Math.Round(value, 1, MidpointRounding.AwayFromZero);
        if (value > 0 && rounded == 0) return "<0.1";
        return rounded == Math.Truncate(rounded)
            ? rounded.ToString("0", CultureInfo.InvariantCulture)
            : rounded.ToString("0.0", CultureInfo.InvariantCulture);
    }

    internal static string FormatUsd(double value, bool cents = true)
    {
        return "$" + value.ToString(cents ? "0.00" : "0.##", CultureInfo.InvariantCulture);
    }

    private static string FormatJst(DateTimeOffset value)
    {
        var jst = value.ToOffset(TimeSpan.FromHours(9));
        return jst.ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
