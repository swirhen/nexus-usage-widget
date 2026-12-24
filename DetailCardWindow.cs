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
using VerticalAlignment = System.Windows.VerticalAlignment;

namespace NexusUsageWidget;

internal sealed class DetailCardWindow : Window
{
    public const double CardWidthDip = 312;
    // 通常の表示がちょうど収まる高さ。
    public const double CardHeightDip = 280;
    public const double ShadowMarginDip = 10;

    private static readonly Brush SurfaceBrush = Frozen(0x25, 0x11, 0x1A);
    private static readonly Brush TileBrush = Frozen(0x42, 0x1D, 0x2F);
    private static readonly Brush BorderBrushValue = Frozen(0x5E, 0x1D, 0x45);
    private static readonly Brush TrackBrush = Frozen(0x59, 0x27, 0x40);
    private static readonly Brush TextPrimary = Frozen(0xF9, 0xF7, 0xF5);
    private static readonly Brush TextSecondary = Frozen(0xC9, 0xC2, 0xC2);
    private static readonly Brush TextMuted = Frozen(0xB6, 0xAD, 0xAF);
    private static readonly Brush NormalAccent = Frozen(0x43, 0xCF, 0x9D);
    private static readonly Brush WarningAccent = Frozen(0xFF, 0xBA, 0x50);
    private static readonly Brush DangerAccent = Frozen(0xFB, 0x2D, 0x74);
    private static readonly Brush DangerText = Frozen(0xFC, 0xA1, 0xB4);

    private readonly TextBlock _updatedText;
    private readonly TextBlock _localValueText;
    private readonly Border _localBarTrack;
    private readonly Border _localBarFill;
    private readonly TextBlock _localCostText;
    private readonly TextBlock _localDetailText;
    private readonly TextBlock _officialValueText;
    private readonly Border _officialBarTrack;
    private readonly Border _officialBarFill;
    private readonly TextBlock _officialRemainingText;
    private readonly TextBlock _officialDetailText;
    private readonly TextBlock _resetText;
    private readonly TextBlock _periodText;
    private double _localPercent;
    private double _officialPercent;

    // 表示中の内容に必要な高さ。長いエラー文のときだけ CardHeightDip より大きくなる。
    public double ContentHeightDip { get; private set; } = CardHeightDip;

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
        titleStack.Children.Add(MakeText("Nexus 使用量", 15, FontWeights.SemiBold, TextPrimary));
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

        _localValueText = MakeMetricValue();
        _localCostText = MakeMetricSubValue("推定額を取得中…");
        _localDetailText = MakeMetricCaption("–");
        var localStack = MakeMetricStack(
            "ローカル月間推定",
            _localValueText,
            out _localBarTrack,
            out _localBarFill,
            _localCostText,
            _localDetailText);

        _officialValueText = MakeMetricValue();
        _officialRemainingText = MakeMetricSubValue("残り –");
        _officialDetailText = MakeMetricCaption("取得中");
        var officialStack = MakeMetricStack(
            "公式月間使用率",
            _officialValueText,
            out _officialBarTrack,
            out _officialBarFill,
            _officialRemainingText,
            _officialDetailText);

        var divider = new Border
        {
            Width = 1,
            Background = BorderBrushValue,
            Margin = new Thickness(9, 1, 9, 1),
        };
        var metrics = new Grid();
        metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        metrics.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        Grid.SetColumn(localStack, 0);
        Grid.SetColumn(divider, 1);
        Grid.SetColumn(officialStack, 2);
        metrics.Children.Add(localStack);
        metrics.Children.Add(divider);
        metrics.Children.Add(officialStack);

        var separator = new Border
        {
            Height = 1,
            Background = BorderBrushValue,
            Margin = new Thickness(0, 10, 0, 0),
        };

        _resetText = new TextBlock
        {
            Text = "–",
            FontSize = 12,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimary,
            HorizontalAlignment = HorizontalAlignment.Right,
            VerticalAlignment = VerticalAlignment.Center,
            FontFamily = new FontFamily("Segoe UI, Yu Gothic UI"),
        };
        var resetRow = new Grid { Margin = new Thickness(0, 8, 0, 0) };
        resetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        resetRow.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        var resetLabel = new TextBlock
        {
            Text = "リセット",
            FontSize = 11.5,
            Foreground = TextMuted,
            VerticalAlignment = VerticalAlignment.Center,
        };
        Grid.SetColumn(resetLabel, 0);
        Grid.SetColumn(_resetText, 1);
        resetRow.Children.Add(resetLabel);
        resetRow.Children.Add(_resetText);

        _periodText = new TextBlock
        {
            Text = "集計期間: –",
            FontSize = 10.5,
            Foreground = TextMuted,
            Margin = new Thickness(0, 6, 0, 0),
            TextWrapping = TextWrapping.Wrap,
            TextTrimming = TextTrimming.CharacterEllipsis,
        };

        var tileStack = new StackPanel();
        tileStack.Children.Add(metrics);
        tileStack.Children.Add(separator);
        tileStack.Children.Add(resetRow);
        tileStack.Children.Add(_periodText);

        var tile = new Border
        {
            Background = TileBrush,
            BorderBrush = BorderBrushValue,
            BorderThickness = new Thickness(1),
            CornerRadius = new CornerRadius(14),
            Padding = new Thickness(13, 11, 13, 11),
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
        _localBarTrack.SizeChanged += (_, _) => UpdateBarWidths();
        _officialBarTrack.SizeChanged += (_, _) => UpdateBarWidths();
        SourceInitialized += OnSourceInitialized;
    }

    public void SetLoading()
    {
        _updatedText.Text = "取得中…";
        SetBar(_localValueText, _localBarFill, ref _localPercent, null, TextMuted, "--%");
        SetBar(_officialValueText, _officialBarFill, ref _officialPercent, null, TextMuted, "--%");
        _localCostText.Text = "推定額を取得中…";
        _localDetailText.Text = "–";
        _officialRemainingText.Text = "残り –";
        _officialDetailText.Text = "取得中";
        _resetText.Text = "–";
        _periodText.Text = "集計期間: –";
        UpdateContentHeight();
    }

    public void SetUsage(UsageData data)
    {
        _updatedText.Text = "取得 " + FormatTime(data.FetchedAt) + " JST";

        var official = data.MonthlyUsedPercent;
        var officialState = StateFor(official);
        SetBar(
            _officialValueText,
            _officialBarFill,
            ref _officialPercent,
            official,
            officialState.Accent,
            WidgetWindow.FormatPercent(official) + "%");
        _officialRemainingText.Text = "残り " + WidgetWindow.FormatPercent(data.MonthlyRemainingPercent) + "%";
        _officialDetailText.Text = officialState.Label;

        var local = data.LocalMonthly;
        if (local is not null)
        {
            var localState = StateFor(local.UsedPercent);
            SetBar(
                _localValueText,
                _localBarFill,
                ref _localPercent,
                local.UsedPercent,
                localState.Accent,
                WidgetWindow.FormatPercent(local.UsedPercent) + "%");
            _localCostText.Text =
                "推定 " + WidgetWindow.FormatUsd(local.EstimatedCostUsd) + " / " +
                WidgetWindow.FormatUsd(local.AllowanceUsd, false);
            _localDetailText.Text = local.RequestCount.ToString("N0", CultureInfo.InvariantCulture) +
                                    "回・" + local.SessionCount + "セッション";
            if (local.UnpricedRequests > 0)
            {
                _localDetailText.Text += "・未価格" + local.UnpricedRequests;
            }
        }
        else
        {
            SetBar(_localValueText, _localBarFill, ref _localPercent, null, DangerAccent, "--%");
            _localValueText.Foreground = DangerText;
            _localCostText.Text = "ローカル推定を取得できません";
            _localDetailText.Text = "CLIエラー";
        }

        _resetText.Text = FormatJst(data.MonthlyEnd) ?? "–";
        var start = FormatShortJst(data.MonthlyStart);
        var end = FormatShortJst(data.MonthlyEnd);
        _periodText.Text = start is not null && end is not null
            ? "集計期間: " + start + " 〜 " + end
            : "集計期間は API 応答に含まれていません。";
        UpdateContentHeight();
    }

    public void SetError(string message)
    {
        _updatedText.Text = "取得エラー";
        SetBar(_localValueText, _localBarFill, ref _localPercent, null, DangerAccent, "--%");
        SetBar(_officialValueText, _officialBarFill, ref _officialPercent, null, DangerAccent, "--%");
        _localCostText.Text = "取得できません";
        _localDetailText.Text = "エラー";
        _officialRemainingText.Text = "残り –";
        _officialDetailText.Text = "エラー";
        _localValueText.Foreground = DangerText;
        _officialValueText.Foreground = DangerText;
        _resetText.Text = "–";
        _periodText.Text = message;
        UpdateContentHeight();
    }

    private void UpdateContentHeight()
    {
        if (Content is not FrameworkElement root) return;
        root.Measure(new System.Windows.Size(CardWidthDip, double.PositiveInfinity));
        ContentHeightDip = Math.Max(CardHeightDip, Math.Ceiling(root.DesiredSize.Height));
        // 測るために変えた制約を、次のレイアウトで実際の大きさに戻す。
        root.InvalidateMeasure();
        InvalidateMeasure();
    }

    private void SetBar(
        TextBlock valueText,
        Border fill,
        ref double percent,
        double? value,
        Brush accent,
        string display)
    {
        percent = value ?? 0;
        fill.Background = accent;
        valueText.Text = display;
        valueText.FontSize = display.Length >= 6 ? 22 : 26;
        valueText.Foreground = TextPrimary;
        UpdateBarWidths();
    }

    private void UpdateBarWidths()
    {
        UpdateBarWidth(_localBarTrack, _localBarFill, _localPercent);
        UpdateBarWidth(_officialBarTrack, _officialBarFill, _officialPercent);
    }

    private static void UpdateBarWidth(Border track, Border fill, double percent)
    {
        if (track.ActualWidth <= 0) return;
        fill.Width = track.ActualWidth * Math.Clamp(percent / 100.0, 0, 1);
    }

    private void OnSourceInitialized(object? sender, EventArgs e)
    {
        var handle = new WindowInteropHelper(this).Handle;
        var style = NativeMethods.GetWindowLongPtr(handle, NativeMethods.GwlExStyle).ToInt64();
        style |= NativeMethods.WsExNoActivate | NativeMethods.WsExToolWindow;
        NativeMethods.SetWindowLongPtr(handle, NativeMethods.GwlExStyle, new IntPtr(style));
    }

    private static (Brush Accent, string Label) StateFor(double used)
    {
        if (used >= 100) return (DangerAccent, "上限到達");
        if (used >= 85) return (WarningAccent, "残りわずか");
        return (NormalAccent, "余裕あり");
    }

    private static StackPanel MakeMetricStack(
        string label,
        TextBlock valueText,
        out Border track,
        out Border fill,
        TextBlock subValue,
        TextBlock caption)
    {
        var stack = new StackPanel();
        stack.Children.Add(new TextBlock
        {
            Text = label,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextSecondary,
        });
        stack.Children.Add(valueText);
        track = MakeBar(out fill);
        stack.Children.Add(track);
        stack.Children.Add(subValue);
        stack.Children.Add(caption);
        return stack;
    }

    private static Border MakeBar(out Border fill)
    {
        fill = new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = NormalAccent,
            HorizontalAlignment = HorizontalAlignment.Left,
            Width = 0,
        };
        return new Border
        {
            Height = 6,
            CornerRadius = new CornerRadius(3),
            Background = TrackBrush,
            Margin = new Thickness(0, 5, 0, 0),
            ClipToBounds = true,
            Child = fill,
        };
    }

    private static TextBlock MakeMetricValue()
    {
        return new TextBlock
        {
            Text = "--%",
            FontFamily = new FontFamily("Segoe UI Variable Display, Segoe UI"),
            FontSize = 26,
            FontWeight = FontWeights.Bold,
            Foreground = TextPrimary,
            Margin = new Thickness(0, 2, 0, 0),
        };
    }

    private static TextBlock MakeMetricSubValue(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 10.5,
            FontWeight = FontWeights.SemiBold,
            Foreground = TextPrimary,
            Margin = new Thickness(0, 5, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
    }

    private static TextBlock MakeMetricCaption(string text)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = 10,
            Foreground = TextMuted,
            Margin = new Thickness(0, 2, 0, 0),
            TextTrimming = TextTrimming.CharacterEllipsis,
        };
    }

    private static TextBlock MakeText(string text, double size, FontWeight weight, Brush foreground)
    {
        return new TextBlock
        {
            Text = text,
            FontSize = size,
            FontWeight = weight,
            Foreground = foreground,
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
