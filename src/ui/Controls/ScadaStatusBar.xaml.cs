using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;

namespace WindPark.UI.Controls;

public enum ScadaStatusBarVariant
{
    CompactInline = 0,
    TwoLineBanner = 1
}

public enum ScadaStatusSeverity
{
    Nominal = 0,
    Info = 1,
    Warning = 2,
    Critical = 3,
    Loto = 4,
    Offline = 5
}

/// <summary>
/// Unified reusable SCADA operational status bar (BL-092).
/// Provides fixed anti-jitter heights (30 px CompactInline, 48 px TwoLineBanner),
/// canonical UI Style Guide semantic severity chrome, and strictly static visual
/// updates (zero pulsing per the frozen button-only motion rule).
/// </summary>
public partial class ScadaStatusBar : UserControl
{
    public const double CompactInlineHeight = 30.0;
    public const double TwoLineBannerHeight = 48.0;

    private static readonly FontFamily ConsolasFont = new("Consolas");
    private static readonly FontFamily SegoeUiFont = new("Segoe UI");

    // Canonical semantic palette tokens (UI Style Guide Section 2)
    private static readonly Brush NominalBg = Freeze(Color.FromRgb(14, 21, 30));        // #0E151E
    private static readonly Brush NominalBorder = Freeze(Color.FromRgb(38, 52, 69));    // #263445 (quiet neutral at rest)
    private static readonly Brush NominalBadgeBg = Freeze(Color.FromRgb(12, 38, 41));   // #0C2629
    private static readonly Brush NominalAccent = Freeze(Color.FromRgb(45, 212, 191));  // #2DD4BF
    private static readonly Brush NominalText = Freeze(Color.FromRgb(230, 237, 243));   // #E6EDF3

    private static readonly Brush InfoBg = Freeze(Color.FromRgb(21, 34, 49));           // #152231
    private static readonly Brush InfoBorder = Freeze(Color.FromRgb(56, 189, 248));     // #38BDF8
    private static readonly Brush InfoBadgeBg = Freeze(Color.FromRgb(14, 21, 30));      // #0E151E
    private static readonly Brush InfoText = Freeze(Color.FromRgb(248, 250, 252));      // #F8FAFC

    private static readonly Brush WarningBg = Freeze(Color.FromRgb(29, 24, 15));        // #1D180F
    private static readonly Brush WarningBorder = Freeze(Color.FromRgb(245, 158, 11));  // #F59E0B
    private static readonly Brush WarningBadgeBg = Freeze(Color.FromRgb(45, 33, 11));   // #2D210B
    private static readonly Brush WarningText = Freeze(Color.FromRgb(254, 243, 199));   // #FEF3C7
    private static readonly Brush WarningAccent = Freeze(Color.FromRgb(252, 211, 77));  // #FCD34D

    private static readonly Brush CriticalBg = Freeze(Color.FromRgb(153, 27, 27));      // #991B1B
    private static readonly Brush CriticalBorder = Freeze(Color.FromRgb(244, 63, 94));  // #F43F5E
    private static readonly Brush CriticalBadgeBg = Freeze(Color.FromRgb(69, 10, 10));  // #450A0A
    private static readonly Brush CriticalBadgeBorder = Freeze(Color.FromRgb(252, 165, 165)); // #FCA5A5
    private static readonly Brush PureWhite = Freeze(Colors.White);

    private static readonly Brush LotoBg = Freeze(Color.FromRgb(26, 31, 38));           // #1A1F26
    private static readonly Brush LotoBorder = Freeze(Color.FromRgb(156, 163, 175));    // #9CA3AF
    private static readonly Brush LotoBadgeBg = Freeze(Color.FromRgb(38, 44, 54));      // #262C36
    private static readonly Brush LotoText = Freeze(Color.FromRgb(229, 231, 235));      // #E5E7EB

    private static readonly Brush OfflineBg = Freeze(Color.FromRgb(30, 42, 56));        // #1E2A38
    private static readonly Brush OfflineBorder = Freeze(Color.FromRgb(203, 213, 225)); // #CBD5E1
    private static readonly Brush OfflineBadgeBg = Freeze(Color.FromRgb(14, 21, 30));   // #0E151E
    private static readonly Brush OfflineBadgeBorder = Freeze(Color.FromRgb(226, 232, 240)); // #E2E8F0

    public static readonly DependencyProperty VariantProperty = DependencyProperty.Register(
        nameof(Variant),
        typeof(ScadaStatusBarVariant),
        typeof(ScadaStatusBar),
        new PropertyMetadata(ScadaStatusBarVariant.CompactInline, OnVisualInputChanged));

    public static readonly DependencyProperty SeverityProperty = DependencyProperty.Register(
        nameof(Severity),
        typeof(ScadaStatusSeverity),
        typeof(ScadaStatusBar),
        new PropertyMetadata(ScadaStatusSeverity.Nominal, OnVisualInputChanged));

    public static readonly DependencyProperty BadgeTextProperty = DependencyProperty.Register(
        nameof(BadgeText),
        typeof(string),
        typeof(ScadaStatusBar),
        new PropertyMetadata(string.Empty, OnVisualInputChanged));

    public static readonly DependencyProperty BadgeWidthProperty = DependencyProperty.Register(
        nameof(BadgeWidth),
        typeof(double),
        typeof(ScadaStatusBar),
        new PropertyMetadata(double.NaN));

    public static readonly DependencyProperty MessageTextProperty = DependencyProperty.Register(
        nameof(MessageText),
        typeof(string),
        typeof(ScadaStatusBar),
        new PropertyMetadata(string.Empty));

    public static readonly DependencyProperty AccentTextProperty = DependencyProperty.Register(
        nameof(AccentText),
        typeof(string),
        typeof(ScadaStatusBar),
        new PropertyMetadata(string.Empty, OnVisualInputChanged));

    public static readonly DependencyProperty UseMonospaceMessageProperty = DependencyProperty.Register(
        nameof(UseMonospaceMessage),
        typeof(bool),
        typeof(ScadaStatusBar),
        new PropertyMetadata(false, OnVisualInputChanged));

    public static readonly DependencyProperty BorderBrushOverrideProperty = DependencyProperty.Register(
        nameof(BorderBrushOverride),
        typeof(Brush),
        typeof(ScadaStatusBar),
        new PropertyMetadata(null, OnVisualInputChanged));

    public static readonly DependencyProperty BadgeBackgroundOverrideProperty = DependencyProperty.Register(
        nameof(BadgeBackgroundOverride),
        typeof(Brush),
        typeof(ScadaStatusBar),
        new PropertyMetadata(null, OnVisualInputChanged));

    public static readonly DependencyProperty BadgeForegroundOverrideProperty = DependencyProperty.Register(
        nameof(BadgeForegroundOverride),
        typeof(Brush),
        typeof(ScadaStatusBar),
        new PropertyMetadata(null, OnVisualInputChanged));

    public static readonly DependencyProperty MessageForegroundOverrideProperty = DependencyProperty.Register(
        nameof(MessageForegroundOverride),
        typeof(Brush),
        typeof(ScadaStatusBar),
        new PropertyMetadata(null, OnVisualInputChanged));

    // Computed presentation DPs (bound inside ScadaStatusBar.xaml)
    private static readonly DependencyPropertyKey EffectiveBackgroundPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveBackground), typeof(Brush), typeof(ScadaStatusBar), new PropertyMetadata(NominalBg));
    public static readonly DependencyProperty EffectiveBackgroundProperty = EffectiveBackgroundPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveBorderBrushPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveBorderBrush), typeof(Brush), typeof(ScadaStatusBar), new PropertyMetadata(NominalBorder));
    public static readonly DependencyProperty EffectiveBorderBrushProperty = EffectiveBorderBrushPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveBorderThicknessPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveBorderThickness), typeof(Thickness), typeof(ScadaStatusBar), new PropertyMetadata(new Thickness(1)));
    public static readonly DependencyProperty EffectiveBorderThicknessProperty = EffectiveBorderThicknessPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveCornerRadiusPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveCornerRadius), typeof(CornerRadius), typeof(ScadaStatusBar), new PropertyMetadata(new CornerRadius(3)));
    public static readonly DependencyProperty EffectiveCornerRadiusProperty = EffectiveCornerRadiusPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectivePaddingPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectivePadding), typeof(Thickness), typeof(ScadaStatusBar), new PropertyMetadata(new Thickness(8, 3, 8, 3)));
    public static readonly DependencyProperty EffectivePaddingProperty = EffectivePaddingPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveBadgeBackgroundPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveBadgeBackground), typeof(Brush), typeof(ScadaStatusBar), new PropertyMetadata(NominalBadgeBg));
    public static readonly DependencyProperty EffectiveBadgeBackgroundProperty = EffectiveBadgeBackgroundPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveBadgeBorderBrushPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveBadgeBorderBrush), typeof(Brush), typeof(ScadaStatusBar), new PropertyMetadata(NominalAccent));
    public static readonly DependencyProperty EffectiveBadgeBorderBrushProperty = EffectiveBadgeBorderBrushPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveBadgeForegroundPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveBadgeForeground), typeof(Brush), typeof(ScadaStatusBar), new PropertyMetadata(NominalAccent));
    public static readonly DependencyProperty EffectiveBadgeForegroundProperty = EffectiveBadgeForegroundPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveBadgePaddingPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveBadgePadding), typeof(Thickness), typeof(ScadaStatusBar), new PropertyMetadata(new Thickness(6, 2, 6, 2)));
    public static readonly DependencyProperty EffectiveBadgePaddingProperty = EffectiveBadgePaddingPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveBadgeFontSizePropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveBadgeFontSize), typeof(double), typeof(ScadaStatusBar), new PropertyMetadata(10.5));
    public static readonly DependencyProperty EffectiveBadgeFontSizeProperty = EffectiveBadgeFontSizePropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey BadgeVisibilityPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(BadgeVisibility), typeof(Visibility), typeof(ScadaStatusBar), new PropertyMetadata(Visibility.Collapsed));
    public static readonly DependencyProperty BadgeVisibilityProperty = BadgeVisibilityPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveMessageForegroundPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveMessageForeground), typeof(Brush), typeof(ScadaStatusBar), new PropertyMetadata(NominalText));
    public static readonly DependencyProperty EffectiveMessageForegroundProperty = EffectiveMessageForegroundPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveAccentForegroundPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveAccentForeground), typeof(Brush), typeof(ScadaStatusBar), new PropertyMetadata(InfoBorder));
    public static readonly DependencyProperty EffectiveAccentForegroundProperty = EffectiveAccentForegroundPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveMessageFontFamilyPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveMessageFontFamily), typeof(FontFamily), typeof(ScadaStatusBar), new PropertyMetadata(SegoeUiFont));
    public static readonly DependencyProperty EffectiveMessageFontFamilyProperty = EffectiveMessageFontFamilyPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveMessageFontSizePropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveMessageFontSize), typeof(double), typeof(ScadaStatusBar), new PropertyMetadata(11.0));
    public static readonly DependencyProperty EffectiveMessageFontSizeProperty = EffectiveMessageFontSizePropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveMessageFontWeightPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveMessageFontWeight), typeof(FontWeight), typeof(ScadaStatusBar), new PropertyMetadata(FontWeights.SemiBold));
    public static readonly DependencyProperty EffectiveMessageFontWeightProperty = EffectiveMessageFontWeightPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey EffectiveMessageWrappingPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(EffectiveMessageWrapping), typeof(TextWrapping), typeof(ScadaStatusBar), new PropertyMetadata(TextWrapping.NoWrap));
    public static readonly DependencyProperty EffectiveMessageWrappingProperty = EffectiveMessageWrappingPropertyKey.DependencyProperty;

    private static readonly DependencyPropertyKey FormattedAccentTextPropertyKey = DependencyProperty.RegisterReadOnly(
        nameof(FormattedAccentText), typeof(string), typeof(ScadaStatusBar), new PropertyMetadata(string.Empty));
    public static readonly DependencyProperty FormattedAccentTextProperty = FormattedAccentTextPropertyKey.DependencyProperty;

    public ScadaStatusBar()
    {
        InitializeComponent();
        Loaded += (_, _) =>
        {
            Theme.ScadaThemeManager.ThemeChanged += OnThemeChanged;
            ApplyVisualState();
        };
        Unloaded += (_, _) => Theme.ScadaThemeManager.ThemeChanged -= OnThemeChanged;
        ApplyVisualState();
    }

    private void OnThemeChanged(Audio.UiThemeMode _)
    {
        if (Dispatcher.CheckAccess())
        {
            ApplyVisualState();
        }
        else
        {
            Dispatcher.BeginInvoke(ApplyVisualState);
        }
    }

    public ScadaStatusBarVariant Variant
    {
        get => (ScadaStatusBarVariant)GetValue(VariantProperty);
        set => SetValue(VariantProperty, value);
    }

    public ScadaStatusSeverity Severity
    {
        get => (ScadaStatusSeverity)GetValue(SeverityProperty);
        set => SetValue(SeverityProperty, value);
    }

    public string BadgeText
    {
        get => (string)GetValue(BadgeTextProperty);
        set => SetValue(BadgeTextProperty, value);
    }

    public double BadgeWidth
    {
        get => (double)GetValue(BadgeWidthProperty);
        set => SetValue(BadgeWidthProperty, value);
    }

    public string MessageText
    {
        get => (string)GetValue(MessageTextProperty);
        set => SetValue(MessageTextProperty, value);
    }

    public string AccentText
    {
        get => (string)GetValue(AccentTextProperty);
        set => SetValue(AccentTextProperty, value);
    }

    public bool UseMonospaceMessage
    {
        get => (bool)GetValue(UseMonospaceMessageProperty);
        set => SetValue(UseMonospaceMessageProperty, value);
    }

    public Brush? BorderBrushOverride
    {
        get => (Brush?)GetValue(BorderBrushOverrideProperty);
        set => SetValue(BorderBrushOverrideProperty, value);
    }

    public Brush? BadgeBackgroundOverride
    {
        get => (Brush?)GetValue(BadgeBackgroundOverrideProperty);
        set => SetValue(BadgeBackgroundOverrideProperty, value);
    }

    public Brush? BadgeForegroundOverride
    {
        get => (Brush?)GetValue(BadgeForegroundOverrideProperty);
        set => SetValue(BadgeForegroundOverrideProperty, value);
    }

    public Brush? MessageForegroundOverride
    {
        get => (Brush?)GetValue(MessageForegroundOverrideProperty);
        set => SetValue(MessageForegroundOverrideProperty, value);
    }

    public Brush EffectiveBackground => (Brush)GetValue(EffectiveBackgroundProperty);
    public Brush EffectiveBorderBrush => (Brush)GetValue(EffectiveBorderBrushProperty);
    public Thickness EffectiveBorderThickness => (Thickness)GetValue(EffectiveBorderThicknessProperty);
    public CornerRadius EffectiveCornerRadius => (CornerRadius)GetValue(EffectiveCornerRadiusProperty);
    public Thickness EffectivePadding => (Thickness)GetValue(EffectivePaddingProperty);
    public Brush EffectiveBadgeBackground => (Brush)GetValue(EffectiveBadgeBackgroundProperty);
    public Brush EffectiveBadgeBorderBrush => (Brush)GetValue(EffectiveBadgeBorderBrushProperty);
    public Brush EffectiveBadgeForeground => (Brush)GetValue(EffectiveBadgeForegroundProperty);
    public Thickness EffectiveBadgePadding => (Thickness)GetValue(EffectiveBadgePaddingProperty);
    public double EffectiveBadgeFontSize => (double)GetValue(EffectiveBadgeFontSizeProperty);
    public Visibility BadgeVisibility => (Visibility)GetValue(BadgeVisibilityProperty);
    public Brush EffectiveMessageForeground => (Brush)GetValue(EffectiveMessageForegroundProperty);
    public Brush EffectiveAccentForeground => (Brush)GetValue(EffectiveAccentForegroundProperty);
    public FontFamily EffectiveMessageFontFamily => (FontFamily)GetValue(EffectiveMessageFontFamilyProperty);
    public double EffectiveMessageFontSize => (double)GetValue(EffectiveMessageFontSizeProperty);
    public FontWeight EffectiveMessageFontWeight => (FontWeight)GetValue(EffectiveMessageFontWeightProperty);
    public TextWrapping EffectiveMessageWrapping => (TextWrapping)GetValue(EffectiveMessageWrappingProperty);
    public string FormattedAccentText => (string)GetValue(FormattedAccentTextProperty);

    private static void OnVisualInputChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScadaStatusBar bar)
        {
            bar.ApplyVisualState();
        }
    }

    private double? _lastManagedHeight;

    private void ApplyVisualState()
    {
        bool isTwoLine = Variant == ScadaStatusBarVariant.TwoLineBanner;
        double targetHeight = isTwoLine ? TwoLineBannerHeight : CompactInlineHeight;

        // Enforce fixed anti-jitter height unless the caller explicitly pinned a custom Height.
        if (double.IsNaN(Height) || (_lastManagedHeight.HasValue && Math.Abs(Height - _lastManagedHeight.Value) < 0.01))
        {
            Height = targetHeight;
            _lastManagedHeight = targetHeight;
        }

        var (bg, border, badgeBg, badgeBorder, badgeFg, msgFg, accentFg) = ResolvePalette(Severity);

        Brush resolvedBorder = BorderBrushOverride ?? border;
        Brush resolvedBadgeBg = BadgeBackgroundOverride ?? badgeBg;
        Brush resolvedBadgeFg = BadgeForegroundOverride ?? badgeFg;
        Brush resolvedBadgeBorder = BadgeForegroundOverride ?? BorderBrushOverride ?? badgeBorder;
        Brush resolvedMsgFg = MessageForegroundOverride ?? msgFg;

        bool hasAccentBottomBorder = Severity is ScadaStatusSeverity.Critical or ScadaStatusSeverity.Offline;
        SetValue(EffectiveBackgroundPropertyKey, bg);
        SetValue(EffectiveBorderBrushPropertyKey, resolvedBorder);
        SetValue(EffectiveBorderThicknessPropertyKey, hasAccentBottomBorder
            ? new Thickness(1, 1, 1, 1.5)
            : new Thickness(1));
        SetValue(EffectiveCornerRadiusPropertyKey, new CornerRadius(0));
        // Compensate bottom padding by 0.5px when bottom border is 1.5px so inner text baseline stays strictly motionless.
        SetValue(EffectivePaddingPropertyKey, isTwoLine
            ? new Thickness(7, 4, 7, hasAccentBottomBorder ? 3.5 : 4)
            : new Thickness(8, 3, 8, hasAccentBottomBorder ? 2.5 : 3));

        SetValue(EffectiveBadgeBackgroundPropertyKey, resolvedBadgeBg);
        SetValue(EffectiveBadgeBorderBrushPropertyKey, resolvedBadgeBorder);
        SetValue(EffectiveBadgeForegroundPropertyKey, resolvedBadgeFg);
        SetValue(EffectiveBadgePaddingPropertyKey, isTwoLine ? new Thickness(6, 2, 6, 2) : new Thickness(7, 1.5, 7, 1.5));
        SetValue(EffectiveBadgeFontSizePropertyKey, isTwoLine ? 10.0 : 10.5);
        SetValue(BadgeVisibilityPropertyKey, string.IsNullOrWhiteSpace(BadgeText) ? Visibility.Collapsed : Visibility.Visible);

        SetValue(EffectiveMessageForegroundPropertyKey, resolvedMsgFg);
        SetValue(EffectiveAccentForegroundPropertyKey, accentFg);
        SetValue(EffectiveMessageFontFamilyPropertyKey, UseMonospaceMessage ? ConsolasFont : SegoeUiFont);
        SetValue(EffectiveMessageFontSizePropertyKey, UseMonospaceMessage ? 11.5 : 11.0);
        SetValue(EffectiveMessageFontWeightPropertyKey, Severity is ScadaStatusSeverity.Critical or ScadaStatusSeverity.Offline
            ? FontWeights.Bold
            : FontWeights.SemiBold);
        SetValue(EffectiveMessageWrappingPropertyKey, isTwoLine ? TextWrapping.Wrap : TextWrapping.NoWrap);

        string accent = AccentText ?? string.Empty;
        SetValue(FormattedAccentTextPropertyKey, string.IsNullOrWhiteSpace(accent) ? string.Empty : " " + accent.TrimStart());
    }

    public static (Brush Bg, Brush Border, Brush BadgeBg, Brush BadgeBorder, Brush BadgeFg, Brush MsgFg, Brush AccentFg)
        ResolvePalette(ScadaStatusSeverity severity)
    {
        var p = Theme.ScadaThemeManager.CurrentPalette;
        return severity switch
        {
            ScadaStatusSeverity.Info => (p.AccentInfoBg, p.AccentInfoBar, p.BgWell, p.AccentInfoBar, p.AccentInfo, p.TextPrimary, p.AccentInfo),
            ScadaStatusSeverity.Warning => (p.AccentWarnBg, p.AccentWarnBar, p.BgWell, p.AccentWarnBar, p.AccentWarn, p.TextPrimary, p.AccentWarn),
            ScadaStatusSeverity.Critical => (p.EstopBg, p.EstopBorder, p.AccentCritBg, p.EstopBorder, p.EstopText, p.EstopText, p.EstopText),
            ScadaStatusSeverity.Loto => (p.AccentLotoBg, p.AccentLotoBar, p.BgWell, p.AccentLotoBar, p.AccentLoto, p.TextPrimary, p.AccentLoto),
            ScadaStatusSeverity.Offline => (p.BgSectionHdr, p.BorderMajor, p.BgWell, p.BorderMajor, p.TextSecondary, p.TextPrimary, p.AccentInfo),
            _ => (p.BgPanel, p.BorderMajor, p.AccentNomBg, p.AccentNominal, p.AccentNominal, p.TextPrimary, p.AccentSteel)
        };
    }

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
