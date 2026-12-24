using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Effects;
using Brush = System.Windows.Media.Brush;
using Brushes = System.Windows.Media.Brushes;
using Color = System.Windows.Media.Color;
using Colors = System.Windows.Media.Colors;
using FontFamily = System.Windows.Media.FontFamily;
using HorizontalAlignment = System.Windows.HorizontalAlignment;
using Orientation = System.Windows.Controls.Orientation;
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace NexusUsageWidget;

internal sealed class DetailCardWindow : Window
{
    public const double CardWidthDip = 312;
    public const double CardHeightDip = 300;
    public const double ShadowMarginDip = 10;

    private static readonly Brush SurfaceBrush = Frozen(0x25, 0x11, 0x1A);
    private static readonly Brush TileBrush = Frozen(0x42, 0x1D, 0x2F);
    private static readonly Brush BorderBrushValue = Frozen(0x5E, 0x1D, 0x45);
    private static readonly Brush TrackBrush = Frozen(0x59, 0x27, 0x40);
    private static readonly Brush TextPrimary = Frozen(0xF9, 0xF7, 0xF5);
    private static readonly Brush TextSecondary = Frozen(0xC9, 0xC2, 0xC2);
    private static readonly Brush TextMuted = Frozen(0xB6, 0xAD, 0xAF);
    private static readonly Brush NormalAccent = Frozen(0x43, 0xCF, 0x9D);
    private static readonly Brush NormalBadgeBackground = Frozen(0x5E, 0x1D, 0x45);
    private static readonly Brush NormalBadgeText = Frozen(0xFF, 0xC0, 0xE7);
    private static readonly Brush WarningAccent = Frozen(0xFF, 0xBA, 0x50);
    private static readonly Brush WarningBadgeBackground = Frozen(0x5A, 0x2B, 0x12);
    private static readonly Brush WarningBadgeText = Frozen(0xFF, 0xD0, 0x8A);
    private static readonly Brush DangerAccent = Frozen(0xFB, 0x2D, 0x74);
    private static readonly Brush DangerBadgeBackground = Frozen(0x5A, 0x16, 0x30);
    private static readonly Brush DangerBadgeText = Frozen(0xFC, 0xA1, 0xB4);

    private readonly TextBlock _updatedText;
    private readonly Border _badge;
    private readonly TextBlock _badgeText;
    private readonly TextBlock _valueText;
    private readonly TextBlock _captionText;
    private readonly Border _barTrack;
    private readonly Border _barFill;
    private readonly TextBlock _remainingText;
    private readonly TextBlock _resetText;
    private readonly TextBlock _periodText;
    private double _usedPercent;

    public DetailCardWindow()
    {
        WindowStyle = WindowStyle.None;
        AllowsTransparency = true;
        Background = Brushes.Transparent;
        ResizeMode = ResizeMode.NoResize;
        ShowInTaskbar = false;
        ShowActivated = false;
        Topmost = true;
        Width = CardWidthDip;
        Height = CardHeightDip;
        WindowStartupLocation = WindowStartupLocation.Manual;
        Focusable = false;
        Title = "Nexus Usage 詳細";

        var icon = new Border
        {
            Width = 30,
            Height = 30,
            CornerRadius = new CornerRadius(8),
            Background = TileBrush,
            BorderBrush = BorderBrushValue,
            BorderThickness = new Thickness(1),
            VerticalAlignment = VerticalAlignment.Top,
            Child = FireworksLogo.CreateMark(22, 10, TextPrimary),
        };

        var titleStack = new StackPanel
        {
            Margin = new Thickness(10, 0, 0, 0),
            VerticalAlignment = VerticalAlignment.Center,
        };
        titleStack.Children.Add(new TextBlock
        {
            Text = "Nexus 使用量",
            FontSize = 15,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimary,
        });
        titleStack.Children.Add(new TextBlock
        {
            Text = "Fireworks Nexus",
            FontSize = 10.5,
            Foreground = TextMuted,
            Margin = new Thickness(0, 1, 0, 0),
        });

        _updatedText = new TextBlock
        {
            Text = "取得中…",
            FontSize = 10.5,
            Foreground = TextMuted,
            VerticalAlignment = VerticalAlignment.Top,
            HorizontalAlignment = HorizontalAlignment.Right,
            Margin = new Thickness(8, 2, 0, 0),
        };

        var header = new Grid();
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        header.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        Grid.SetColumn(icon, 0);
        Grid.SetColumn(titleStack, 1);
        Grid.SetColumn(_updatedText, 2);
        header.Children.Add(icon);
        header.Children.Add(titleStack);
        header.Children.Add(_updatedText);

        _badgeText = new TextBlock
        {
            Text = "取得中",
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextMuted,
        };
        _badge = new Border
        {
            CornerRadius = new CornerRadius(10),
            Padding = new Thickness(8, 3, 8, 3),
            Background = TrackBrush,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            Child = _badgeText,
        };

        var topRow = new Grid();
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        topRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        var metricLabel = new TextBlock
        {
            Text = "月間プラン",
            FontSize = 13,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextSecondary,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(metricLabel, 0);
        Grid.SetColumn(_badge, 1);
        topRow.Children.Add(metricLabel);
        topRow.Children.Add(_badge);

        _valueText = new TextBlock
        {
            Text = "--",
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = 36,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimary,
            VerticalAlignment = VerticalAlignment.Bottom,
        };
        var unitText = new TextBlock
        {
            Text = "%",
            FontSize = 16,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextSecondary,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(2, 0, 0, 5),
        };
        _captionText = new TextBlock
        {
            Text = "使用",
            FontSize = 12,
            Foreground = TextMuted,
            VerticalAlignment = VerticalAlignment.Bottom,
            Margin = new Thickness(8, 0, 0, 6),
        };
        var valueRow = new StackPanel
        {
            Orientation = Orientation.Horizontal,
            Margin = new Thickness(0, 6, 0, 0),
        };
        valueRow.Children.Add(_valueText);
        valueRow.Children.Add(unitText);
        valueRow.Children.Add(_captionText);

        _barFill = new Border
        {
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = NormalAccent,
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0,
        };
        _barTrack = new Border
        {
            Height = 8,
            CornerRadius = new CornerRadius(4),
            Background = TrackBrush,
            Margin = new Thickness(0, 10, 0, 0),
            ClipToBounds = true,
            Child = _barFill,
        };
        _barTrack.SizeChanged += (_, _) => UpdateBarWidth();

        _remainingText = MakeFactValue("–");
        _resetText = MakeFactValue("–");
        var facts = new Grid { Margin = new Thickness(0, 12, 0, 0) };
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        facts.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
        facts.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

        var remainingLabel = MakeFactLabel("残り");
        var resetLabel = MakeFactLabel("リセット");
        resetLabel.Margin = new Thickness(0, 4, 0, 0);
        _resetText.Margin = new Thickness(0, 4, 0, 0);
        Grid.SetRow(remainingLabel, 0);
        Grid.SetColumn(remainingLabel, 0);
        Grid.SetRow(_remainingText, 0);
        Grid.SetColumn(_remainingText, 1);
        Grid.SetRow(resetLabel, 1);
        Grid.SetColumn(resetLabel, 0);
        Grid.SetRow(_resetText, 1);
        Grid.SetColumn(_resetText, 1);
        facts.Children.Add(remainingLabel);
        facts.Children.Add(_remainingText);
        facts.Children.Add(resetLabel);
        facts.Children.Add(_resetText);

        _periodText = new TextBlock
        {
            Text = "集計期間: –",
            FontSize = 10.5,
            Foreground = TextMuted,
            Margin = new Thickness(0, 10, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var tileStack = new StackPanel();
        tileStack.Children.Add(topRow);
        tileStack.Children.Add(valueRow);
        tileStack.Children.Add(_barTrack);
        tileStack.Children.Add(facts);
        tileStack.Children.Add(_periodText);

        var tile = new Border
        {
            Background = TileBrush,
            BorderBrush = BorderBrushValue,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(13, 12, 13, 12),
            Margin = new Thickness(0, 12, 0, 0),
            Child = tileStack,
        };

        var mainStack = new StackPanel();
        mainStack.Children.Add(header);
        mainStack.Children.Add(tile);

        var card = new Border
        {
            CornerRadius = new CornerRadius(18),
            Background = SurfaceBrush,
            BorderBrush = BorderBrushValue,
            BorderThickness = new Thickness(1),
            Padding = new Thickness(18),
            Child = mainStack,
            Effect = new DropShadowEffect
            {
                Color = Colors.Black,
                BlurRadius = 22,
                ShadowDepth = 3,
                Direction = 270,
                Opacity = 0.55,
                RenderingBias = RenderingBias.Quality,
            },
        };

        var outer = new Grid { Margin = new Thickness(ShadowMarginDip) };
        outer.Children.Add(card);
        Content = outer;
        SourceInitialized += OnSourceInitialized;
    }

    public void SetLoading()
    {
        _usedPercent = 0;
        UpdateBarWidth();
        _updatedText.Text = "取得中…";
        _badge.Background = TrackBrush;
        _badgeText.Text = "取得中";
        _badgeText.Foreground = TextMuted;
        _valueText.Text = "--";
        _valueText.FontSize = 36;
        _valueText.Foreground = TextPrimary;
        _captionText.Text = "使用";
        _barFill.Background = TextMuted;
        _remainingText.Text = "–";
        _resetText.Text = "–";
        _periodText.Text = "集計期間: –";
    }

    public void SetUsage(UsageData data)
    {
        var used = data.MonthlyUsedPercent;
        Brush accent;
        Brush badgeBackground;
        Brush badgeForeground;
        string stateLabel;
        if (used >= 100)
        {
            accent = DangerAccent;
            badgeBackground = DangerBadgeBackground;
            badgeForeground = DangerBadgeText;
            stateLabel = "上限到達";
        }
        else if (used >= 85)
        {
            accent = WarningAccent;
            badgeBackground = WarningBadgeBackground;
            badgeForeground = WarningBadgeText;
            stateLabel = "残りわずか";
        }
        else
        {
            accent = NormalAccent;
            badgeBackground = NormalBadgeBackground;
            badgeForeground = NormalBadgeText;
            stateLabel = "余裕あり";
        }

        _usedPercent = used;
        UpdateBarWidth();
        _barFill.Background = accent;
        _badge.Background = badgeBackground;
        _badgeText.Text = stateLabel;
        _badgeText.Foreground = badgeForeground;

        var value = WidgetWindow.FormatPercent(used);
        _valueText.Text = value;
        _valueText.FontSize = value.Length >= 5 ? 30 : 36;
        _valueText.Foreground = TextPrimary;
        _captionText.Text = "使用";
        _remainingText.Text = WidgetWindow.FormatPercent(data.MonthlyRemainingPercent) + "%";
        _resetText.Text = FormatJst(data.MonthlyEnd) ?? "–";
        _updatedText.Text = "取得 " + FormatTime(data.FetchedAt) + " JST";

        var start = FormatShortJst(data.MonthlyStart);
        var end = FormatShortJst(data.MonthlyEnd);
        _periodText.Text = start is not null && end is not null
            ? "集計期間: " + start + " 〜 " + end
            : "集計期間は API 応答に含まれていません。";
    }

    public void SetError(string message)
    {
        _usedPercent = 0;
        UpdateBarWidth();
        _updatedText.Text = "取得エラー";
        _badge.Background = DangerBadgeBackground;
        _badgeText.Text = "エラー";
        _badgeText.Foreground = DangerBadgeText;
        _valueText.Text = "--";
        _valueText.FontSize = 36;
        _valueText.Foreground = DangerBadgeText;
        _captionText.Text = "使用";
        _barFill.Background = DangerAccent;
        _remainingText.Text = "–";
        _resetText.Text = "–";
        _periodText.Text = message;
    }

    private void UpdateBarWidth()
    {
        if (_barTrack.ActualWidth <= 0) return;
        var fraction = Math.Clamp(_usedPercent / 100.0, 0, 1);
        _barFill.Width = _barTrack.ActualWidth * fraction;
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle).ToInt64();
        style |= NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow;
        NativeMethods.SetWindowLongPtr(handle, NativeMethods.GwlExStyle, new IntPtr(style));
    }

    private static TextBlock MakeFactLabel(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 12,
            Foreground = TextMuted,
            VerticalAlignment = VerticalAlignment.Center,
        };
    }

    private static TextBlock MakeFactValue(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 12.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimary,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("Segoe UI, Yu Gothic UI"),
        };
    }

    private static string? FormatJst(DateTimeOffset? value)
    {
        if (value is null) return null;
        return value.Value.ToOffset(TimeSpan.FromHours(9)).ToString("M月d日 HH:mm", CultureInfo.InvariantCulture);
    }

    private static string? FormatShortJst(DateTimeOffset? value)
    {
        if (value is null) return null;
        return value.Value.ToOffset(TimeSpan.FromHours(9)).ToString("M/d HH:mm", CultureInfo.InvariantCulture);
    }

    private static string FormatTime(DateTimeOffset value)
    {
        return value.ToOffset(TimeSpan.FromHours(9)).ToString("HH:mm", CultureInfo.InvariantCulture);
    }

    private static SolidColorBrush Frozen(byte r, byte g, byte b)
    {
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        return brush;
    }
}
