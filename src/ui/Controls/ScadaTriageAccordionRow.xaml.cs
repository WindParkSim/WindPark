using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Shapes;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.Controls;

/// <summary>
/// Locked Rev 6 flat borderless Triage Accordion row for ALERTS and MESSAGES.
/// Pulse animation lives strictly on the narrow 6px unread left gutter bar, stops on read/unload,
/// and disables automatically under OS reduced-motion (SystemParameters.ClientAreaAnimation == false).
/// </summary>
public partial class ScadaTriageAccordionRow : UserControl
{
    private bool _themeSubscribed;
    private Window? _hostWindow;
    private bool _isPulsing;

    public static readonly DependencyProperty TierProperty = DependencyProperty.Register(
        nameof(Tier), typeof(ScadaPriorityTier), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(ScadaPriorityTier.Critical, OnVisualChanged));
    public static readonly DependencyProperty TimestampTextProperty = DependencyProperty.Register(
        nameof(TimestampText), typeof(string), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(string.Empty, OnVisualChanged));
    public static readonly DependencyProperty AssetTextProperty = DependencyProperty.Register(
        nameof(AssetText), typeof(string), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(string.Empty, OnVisualChanged));
    public static readonly DependencyProperty SummaryTextProperty = DependencyProperty.Register(
        nameof(SummaryText), typeof(string), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(string.Empty, OnVisualChanged));
    public static readonly DependencyProperty IsReadProperty = DependencyProperty.Register(
        nameof(IsRead), typeof(bool), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(false, OnVisualChanged));
    public static readonly DependencyProperty IsExpandedProperty = DependencyProperty.Register(
        nameof(IsExpanded), typeof(bool), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(false, OnVisualChanged));
    public static readonly DependencyProperty IsMessageLayoutProperty = DependencyProperty.Register(
        nameof(IsMessageLayout), typeof(bool), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(false, OnVisualChanged));
    public static readonly DependencyProperty UrgencyBadgeTextProperty = DependencyProperty.Register(
        nameof(UrgencyBadgeText), typeof(string), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(string.Empty, OnVisualChanged));
    public static readonly DependencyProperty HasMaiProperty = DependencyProperty.Register(
        nameof(HasMai), typeof(bool), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(false, OnVisualChanged));
    public static readonly DependencyProperty MaiContentProperty = DependencyProperty.Register(
        nameof(MaiContent), typeof(object), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(null));
    public static readonly DependencyProperty ChipsContentProperty = DependencyProperty.Register(
        nameof(ChipsContent), typeof(object), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(null));
    public static readonly DependencyProperty PrimaryActionLabelProperty = DependencyProperty.Register(
        nameof(PrimaryActionLabel), typeof(string), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata("Shelve"));
    public static readonly DependencyProperty ToggleExpandCommandProperty = DependencyProperty.Register(
        nameof(ToggleExpandCommand), typeof(ICommand), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(null));
    public static readonly DependencyProperty PrimaryActionCommandProperty = DependencyProperty.Register(
        nameof(PrimaryActionCommand), typeof(ICommand), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(null));
    public static readonly DependencyProperty PopOutCommandProperty = DependencyProperty.Register(
        nameof(PopOutCommand), typeof(ICommand), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(null));
    public static readonly DependencyProperty CommandParameterProperty = DependencyProperty.Register(
        nameof(CommandParameter), typeof(object), typeof(ScadaTriageAccordionRow),
        new PropertyMetadata(null));

    public ScadaPriorityTier Tier { get => (ScadaPriorityTier)GetValue(TierProperty); set => SetValue(TierProperty, value); }
    public string TimestampText { get => (string)GetValue(TimestampTextProperty); set => SetValue(TimestampTextProperty, value); }
    public string AssetText { get => (string)GetValue(AssetTextProperty); set => SetValue(AssetTextProperty, value); }
    public string SummaryText { get => (string)GetValue(SummaryTextProperty); set => SetValue(SummaryTextProperty, value); }
    public bool IsRead { get => (bool)GetValue(IsReadProperty); set => SetValue(IsReadProperty, value); }
    public bool IsExpanded { get => (bool)GetValue(IsExpandedProperty); set => SetValue(IsExpandedProperty, value); }
    public bool IsMessageLayout { get => (bool)GetValue(IsMessageLayoutProperty); set => SetValue(IsMessageLayoutProperty, value); }
    public string UrgencyBadgeText { get => (string)GetValue(UrgencyBadgeTextProperty); set => SetValue(UrgencyBadgeTextProperty, value); }
    public bool HasMai { get => (bool)GetValue(HasMaiProperty); set => SetValue(HasMaiProperty, value); }
    public object? MaiContent { get => GetValue(MaiContentProperty); set => SetValue(MaiContentProperty, value); }
    public object? ChipsContent { get => GetValue(ChipsContentProperty); set => SetValue(ChipsContentProperty, value); }
    public string PrimaryActionLabel { get => (string)GetValue(PrimaryActionLabelProperty); set => SetValue(PrimaryActionLabelProperty, value); }
    public ICommand? ToggleExpandCommand { get => (ICommand?)GetValue(ToggleExpandCommandProperty); set => SetValue(ToggleExpandCommandProperty, value); }
    public ICommand? PrimaryActionCommand { get => (ICommand?)GetValue(PrimaryActionCommandProperty); set => SetValue(PrimaryActionCommandProperty, value); }
    public ICommand? PopOutCommand { get => (ICommand?)GetValue(PopOutCommandProperty); set => SetValue(PopOutCommandProperty, value); }
    public object? CommandParameter { get => GetValue(CommandParameterProperty); set => SetValue(CommandParameterProperty, value); }

    public ScadaTriageAccordionRow()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        PART_HeaderButton.ApplyTemplate();
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        if (!_themeSubscribed)
        {
            ScadaThemeManager.ThemeChanged += OnThemeChanged;
            _themeSubscribed = true;
        }
        var win = Window.GetWindow(this);
        if (!ReferenceEquals(_hostWindow, win))
        {
            if (_hostWindow is not null) _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = win;
            if (_hostWindow is not null) _hostWindow.Closed += OnHostWindowClosed;
        }
        ApplyVisualState();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachSubscriptions();
        StopGutterPulse();
    }

    private void OnHostWindowClosed(object? sender, EventArgs e)
    {
        DetachSubscriptions();
        StopGutterPulse();
    }

    private void DetachSubscriptions()
    {
        if (_themeSubscribed)
        {
            ScadaThemeManager.ThemeChanged -= OnThemeChanged;
            _themeSubscribed = false;
        }
        if (_hostWindow is not null)
        {
            _hostWindow.Closed -= OnHostWindowClosed;
            _hostWindow = null;
        }
    }

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(Dispatcher, ApplyVisualState);

    private static void OnVisualChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScadaTriageAccordionRow row) row.ApplyVisualState();
    }

    private void ApplyVisualState()
    {
        var p = ScadaThemeManager.CurrentPalette;
        PART_RowOuter.Background = IsExpanded ? Brushes.Transparent : (IsRead ? p.AlertReadBg : p.AlertUnreadBg);
        PART_RowOuter.BorderBrush = p.BorderMinor;

        var accent = Tier switch
        {
            ScadaPriorityTier.Critical => p.Priority1Bg,
            ScadaPriorityTier.Warning => p.Priority2Bg,
            ScadaPriorityTier.Advisory => p.Priority3Bg,
            ScadaPriorityTier.Info => p.Priority4Bg,
            _ => p.LotoBadgeBg
        };

        PART_ChildDrawer.Visibility = IsExpanded ? Visibility.Visible : Visibility.Collapsed;
        PART_ChildDrawer.Background = p.AlertExpandBg;
        PART_ChildDrawer.BorderBrush = accent;
        PART_ChildDrawer.BorderThickness = new Thickness(3, 1, 0, 0);
        PART_MaiHost.Visibility = HasMai ? Visibility.Visible : Visibility.Collapsed;

        // Access template parts inside header button
        if (!PART_HeaderButton.ApplyTemplate() && PART_HeaderButton.Template is null) return;
        var tpl = PART_HeaderButton.Template;
        var col3 = tpl.FindName("PART_Col3", PART_HeaderButton) as ColumnDefinition;
        var col5 = tpl.FindName("PART_Col5", PART_HeaderButton) as ColumnDefinition;
        var pill = tpl.FindName("PART_GutterPill", PART_HeaderButton) as Rectangle;
        var chevron = tpl.FindName("PART_Chevron", PART_HeaderButton) as TextBlock;
        var badge = tpl.FindName("PART_PriorityBadge", PART_HeaderButton) as ScadaPriorityBadge;
        var senderTb = tpl.FindName("PART_SenderText", PART_HeaderButton) as TextBlock;
        var timeTb = tpl.FindName("PART_TimeText", PART_HeaderButton) as TextBlock;
        var assetCell = tpl.FindName("PART_AssetCell", PART_HeaderButton) as Border;
        var assetTb = tpl.FindName("PART_AssetText", PART_HeaderButton) as TextBlock;
        var urgencyPill = tpl.FindName("PART_UrgencyPill", PART_HeaderButton) as Border;
        var urgencyTb = tpl.FindName("PART_UrgencyText", PART_HeaderButton) as TextBlock;
        var summaryTb = tpl.FindName("PART_SummaryText", PART_HeaderButton) as TextBlock;

        if (col3 is not null) col3.Width = new GridLength(IsMessageLayout ? 92 : 42);
        if (col5 is not null) col5.Width = new GridLength(IsMessageLayout ? 0 : 72);
        if (badge is not null)
        {
            badge.Visibility = IsMessageLayout ? Visibility.Collapsed : Visibility.Visible;
            badge.Tier = Tier;
            badge.IsReadDimmed = IsRead;
        }
        if (senderTb is not null)
        {
            senderTb.Visibility = IsMessageLayout ? Visibility.Visible : Visibility.Collapsed;
            senderTb.Text = AssetText;
        }
        if (assetCell is not null) assetCell.Visibility = IsMessageLayout ? Visibility.Collapsed : Visibility.Visible;
        if (assetTb is not null) assetTb.Text = AssetText;
        if (timeTb is not null) timeTb.Text = TimestampText;
        if (chevron is not null)
        {
            chevron.Text = IsExpanded ? "▾" : "▸";
            chevron.Foreground = IsExpanded ? p.TextPrimary : p.TextSecondary;
        }
        if (urgencyPill is not null && urgencyTb is not null)
        {
            bool showUrgency = IsMessageLayout && !string.IsNullOrWhiteSpace(UrgencyBadgeText);
            urgencyPill.Visibility = showUrgency ? Visibility.Visible : Visibility.Collapsed;
            if (showUrgency)
            {
                bool isUrgent = string.Equals(UrgencyBadgeText, "URGENT", StringComparison.OrdinalIgnoreCase);
                urgencyPill.Background = isUrgent ? p.Priority1Bg : p.Priority2Bg;
                urgencyTb.Foreground = isUrgent ? p.Priority1Fg : p.Priority2Fg;
                urgencyTb.Text = UrgencyBadgeText;
            }
        }
        if (summaryTb is not null)
        {
            summaryTb.Text = SummaryText;
            summaryTb.FontWeight = IsRead ? FontWeights.Normal : FontWeights.SemiBold;
            summaryTb.Foreground = IsRead ? p.AlertReadText : p.TextPrimary;
            summaryTb.TextWrapping = IsExpanded ? TextWrapping.Wrap : TextWrapping.NoWrap;
            summaryTb.TextTrimming = IsExpanded ? TextTrimming.None : TextTrimming.CharacterEllipsis;
        }

        if (pill is not null)
        {
            pill.Fill = accent;
            UpdateGutterPulse(pill);
        }
    }

    private void UpdateGutterPulse(Rectangle pill)
    {
        bool shouldPulse = !IsRead
                           && Tier != ScadaPriorityTier.Loto
                           && IsLoaded
                           && SystemParameters.ClientAreaAnimation;
        if (!shouldPulse)
        {
            if (_isPulsing)
            {
                pill.BeginAnimation(OpacityProperty, null);
                _isPulsing = false;
            }
            pill.Opacity = 1.0;
            return;
        }

        var (durationSec, minOpacity) = Tier switch
        {
            ScadaPriorityTier.Critical => (1.2, 0.28),
            ScadaPriorityTier.Warning => (2.0, 0.28),
            ScadaPriorityTier.Advisory => (3.0, 0.30),
            _ => (2.4, 0.22)
        };

        var anim = new DoubleAnimation(1.0, minOpacity, TimeSpan.FromSeconds(durationSec * 0.5))
        {
            AutoReverse = true,
            RepeatBehavior = RepeatBehavior.Forever,
            EasingFunction = new SineEase { EasingMode = EasingMode.EaseInOut }
        };
        pill.BeginAnimation(OpacityProperty, anim);
        _isPulsing = true;
    }

    private void StopGutterPulse()
    {
        if (PART_HeaderButton.Template?.FindName("PART_GutterPill", PART_HeaderButton) is Rectangle pill)
        {
            pill.BeginAnimation(OpacityProperty, null);
            pill.Opacity = 1.0;
        }
        _isPulsing = false;
    }
}
