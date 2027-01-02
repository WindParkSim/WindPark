using System.Windows;
using System.Windows.Input;
using WindPark.Adapters.Catalog;
using WindPark.Contracts.Common;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;

namespace WindPark.UI;

/// <summary>
/// Lightweight, draggable reminder note card detached from the left alarm details inspector.
/// Lets operators keep important active or acknowledged alerts visible anywhere on screen
/// with an optional scratch memo, separate from dedicated View -&gt; Pop-Outs consoles.
/// </summary>
public partial class AlarmStickyNoteWindow : Window
{
    private readonly EventEnvelope _rawEvent;
    private readonly Action<AlarmEntityLinkRequest>? _onEntityLinkClicked;
    private readonly Func<MessageCatalog>? _resolveCatalog;
    private ScadaSnapshot _latestSnapshot;
    private ScadaAlarmCardModel? _latestCard;

    private const double CollapsedMinHeight = 200.0;
    private const double MemoExpandedDeltaHeight = 86.0;
    private const double ExpandedMinHeight = 286.0;

    public string EventId => _rawEvent.EventId;

    public bool IsMemoExpanded { get; private set; }

    public string MemoText
    {
        get => WP_STICKY_MEMO_BOX.Text;
        set
        {
            WP_STICKY_MEMO_BOX.Text = value;
            UpdateMemoHint();
        }
    }

    public bool IsAlarmStillActive { get; private set; }

    public void SetMemoExpanded(bool expanded)
    {
        if (IsMemoExpanded == expanded) return;
        IsMemoExpanded = expanded;
        double baseH = ActualHeight > 1.0 ? ActualHeight : Height;
        WP_STICKY_MEMO_CONTAINER.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        WP_STICKY_MEMO_BOX.Visibility = expanded ? Visibility.Visible : Visibility.Collapsed;
        WP_STICKY_MEMO_ROW.Height = expanded ? new GridLength(MemoExpandedDeltaHeight) : new GridLength(0.0);
        WP_STICKY_MEMO_ARROW_ROTATE.Angle = expanded ? 90.0 : 0.0;
        MinHeight = expanded ? ExpandedMinHeight : CollapsedMinHeight;
        Height = expanded
            ? Math.Max(ExpandedMinHeight, baseH + MemoExpandedDeltaHeight)
            : Math.Max(CollapsedMinHeight, baseH - MemoExpandedDeltaHeight);
        InvalidateMeasure();
        UpdateMemoHint();
        if (expanded && IsVisible)
        {
            Helpers.UiDispatcher.Post(Dispatcher, () =>
            {
                Activate();
                WP_STICKY_MEMO_BOX.Focus();
                Keyboard.Focus(WP_STICKY_MEMO_BOX);
                WP_STICKY_MEMO_BOX.CaretIndex = WP_STICKY_MEMO_BOX.Text.Length;
            }, priority: System.Windows.Threading.DispatcherPriority.Input);
        }
    }

    private void UpdateMemoHint()
    {
        WP_STICKY_MEMO_HINT.Text = !IsMemoExpanded && !string.IsNullOrWhiteSpace(WP_STICKY_MEMO_BOX.Text)
            ? "(has note)"
            : string.Empty;
    }

    private void MemoToggleButton_Click(object sender, RoutedEventArgs e)
    {
        SetMemoExpanded(!IsMemoExpanded);
    }

    private void MemoBox_TextChanged(object sender, System.Windows.Controls.TextChangedEventArgs e)
    {
        UpdateMemoHint();
    }

    public AlarmStickyNoteWindow(
        EventEnvelope rawEvent,
        ScadaSnapshot initialSnapshot,
        Action<AlarmEntityLinkRequest>? onEntityLinkClicked = null,
        Func<MessageCatalog>? resolveCatalog = null)
    {
        InitializeComponent();
        _rawEvent = rawEvent ?? throw new ArgumentNullException(nameof(rawEvent));
        _latestSnapshot = initialSnapshot ?? throw new ArgumentNullException(nameof(initialSnapshot));
        _onEntityLinkClicked = onEntityLinkClicked;
        _resolveCatalog = resolveCatalog;

        ScadaThemeManager.ThemeChanged += OnThemeChanged;
        Closed += (_, _) => ScadaThemeManager.ThemeChanged -= OnThemeChanged;

        RefreshFromSnapshot(initialSnapshot);
    }

    private void OnThemeChanged(UiThemeMode _)
    {
        if (!Dispatcher.CheckAccess())
        {
            if (!Dispatcher.HasShutdownStarted && !Dispatcher.HasShutdownFinished)
            {
                Dispatcher.BeginInvoke(() => RefreshFromSnapshot(_latestSnapshot));
            }
            return;
        }
        RefreshFromSnapshot(_latestSnapshot);
    }

    public void RefreshFromSnapshot(ScadaSnapshot snapshot)
    {
        _latestSnapshot = snapshot;
        bool isActive = snapshot.SafeActiveAlerts.Any(a =>
                string.Equals(a.EventId, _rawEvent.EventId, StringComparison.OrdinalIgnoreCase))
            || snapshot.SafeActiveMessages.Any(m =>
                string.Equals(m.EventId, _rawEvent.EventId, StringComparison.OrdinalIgnoreCase))
            || snapshot.ActiveAlarms.Any(a =>
                string.Equals(a.EventId, _rawEvent.EventId, StringComparison.OrdinalIgnoreCase));
        IsAlarmStillActive = isActive;

        var card = ScadaAlarmPresentation.FromEventEnvelope(_rawEvent, snapshot, messageCatalog: _resolveCatalog?.Invoke());
        _latestCard = card;

        Title = $"Alert Note - {card.AlarmCode}";
        WP_STICKY_SEV_BAR.Fill = card.AccentBrush;
        WP_STICKY_HEADER.Background = card.InfoHeaderBackgroundBrush;
        WP_STICKY_HEADER.BorderBrush = ScadaThemeManager.CurrentPalette.BorderMajor;

        WP_STICKY_PRIORITY_BADGE.Tier = ScadaEventRouter.ResolvePriorityTier(_rawEvent, card.IsLoto);
        WP_STICKY_CODE.Text = card.AlarmCode;
        WP_STICKY_CODE.Foreground = card.CodeForegroundBrush;
        WP_STICKY_SEVERITY.Text = card.SeverityLabel;
        WP_STICKY_SEVERITY.Foreground = card.AccentBrush;

        var theme = ScadaThemeManager.CurrentPalette;
        if (isActive)
        {
            WP_STICKY_STATE_TEXT.Text = "ACTIVE";
            WP_STICKY_STATE_TEXT.Foreground = card.AccentBrush;
            WP_STICKY_STATE_BADGE.Background = card.BadgeBackgroundBrush;
            WP_STICKY_STATE_BADGE.BorderBrush = card.AccentBrush;
        }
        else
        {
            WP_STICKY_STATE_TEXT.Text = "CLEARED / ACK";
            WP_STICKY_STATE_TEXT.Foreground = theme.TextMuted;
            WP_STICKY_STATE_BADGE.Background = theme.BgWell;
            WP_STICKY_STATE_BADGE.BorderBrush = theme.BorderMajor;
        }

        WP_STICKY_ASSET_BTN.Content = card.AssetDisplay;
        WP_STICKY_ASSET_BTN.ToolTip = card.AssetLinkToolTip;
        WP_STICKY_ASSET_BTN.Visibility = card.AssetLinkVisibility;
        WP_STICKY_ASSET_TEXT.Text = card.AssetDisplay;
        WP_STICKY_ASSET_TEXT.Visibility = card.AssetPlainVisibility;

        WP_STICKY_CTRL_BTN.Content = card.ControllerModuleId;
        WP_STICKY_CTRL_BTN.ToolTip = card.ControllerLinkToolTip;
        WP_STICKY_CTRL_BTN.Visibility = card.ControllerLinkVisibility;
        WP_STICKY_CTRL_TEXT.Text = card.ControllerModuleId;
        WP_STICKY_CTRL_TEXT.Visibility = card.ControllerPlainVisibility;

        WP_STICKY_SOURCE_BTN.Content = card.SourceDisplay;
        WP_STICKY_SOURCE_BTN.ToolTip = card.SourceLinkToolTip;
        WP_STICKY_SOURCE_BTN.Visibility = card.SourceLinkVisibility;
        WP_STICKY_SOURCE_TEXT.Text = card.SourceDisplay;
        WP_STICKY_SOURCE_TEXT.Visibility = card.SourcePlainVisibility;

        WP_STICKY_TIME_TEXT.Text = card.LongTimeDisplay;
        WP_STICKY_READ_LBL.Visibility = card.ReadingVisibility;
        WP_STICKY_READ_TEXT.Visibility = card.ReadingVisibility;
        WP_STICKY_READ_TEXT.Text = card.ReadingDisplay;
        WP_STICKY_SUMMARY.Text = card.Summary;
    }

    private void Header_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed && e.OriginalSource is not System.Windows.Controls.Button)
        {
            try
            {
                DragMove();
            }
            catch (InvalidOperationException)
            {
                // Ignore DragMove calls if mouse button was released before dispatch.
            }
        }
    }

    private void CloseButton_Click(object sender, RoutedEventArgs e) => Close();

    private void AssetLinkButton_Click(object sender, RoutedEventArgs e)
    {
        if (_latestCard is not { IsAssetClickable: true } card) return;
        _onEntityLinkClicked?.Invoke(new AlarmEntityLinkRequest(AlarmEntityLinkKind.ASSET, card.AssetDisplay, card.AssetDisplay));
    }

    private void ControllerLinkButton_Click(object sender, RoutedEventArgs e)
    {
        if (_latestCard is not { IsControllerClickable: true } card || string.IsNullOrWhiteSpace(card.ControllerModuleId)) return;
        _onEntityLinkClicked?.Invoke(new AlarmEntityLinkRequest(AlarmEntityLinkKind.CONTROLLER, card.ControllerModuleId, card.AssetDisplay));
    }

    private void SourceLinkButton_Click(object sender, RoutedEventArgs e)
    {
        if (_latestCard is not { IsSourceClickable: true } card || string.IsNullOrWhiteSpace(card.SourceLinkEntityId)) return;
        _onEntityLinkClicked?.Invoke(new AlarmEntityLinkRequest(card.SourceLinkKind, card.SourceLinkEntityId, card.AssetDisplay));
    }
}
