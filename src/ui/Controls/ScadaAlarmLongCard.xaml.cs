using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using WindPark.UI.ViewModels;

namespace WindPark.UI.Controls;

public partial class ScadaAlarmLongCard : UserControl, INotifyPropertyChanged
{
    public static readonly DependencyProperty CardProperty = DependencyProperty.Register(
        nameof(Card),
        typeof(ScadaAlarmCardModel),
        typeof(ScadaAlarmLongCard),
        new PropertyMetadata(null, OnVisualStatePropertyChanged));

    public static readonly DependencyProperty ShowReactivateActionProperty = DependencyProperty.Register(
        nameof(ShowReactivateAction),
        typeof(bool),
        typeof(ScadaAlarmLongCard),
        new PropertyMetadata(false, OnVisualStatePropertyChanged));

    public static readonly DependencyProperty ShowPopOutNoteActionProperty = DependencyProperty.Register(
        nameof(ShowPopOutNoteAction),
        typeof(bool),
        typeof(ScadaAlarmLongCard),
        new PropertyMetadata(false, OnVisualStatePropertyChanged));

    public static readonly DependencyProperty ShowDebugMetadataProperty = DependencyProperty.Register(
        nameof(ShowDebugMetadata),
        typeof(bool),
        typeof(ScadaAlarmLongCard),
        new PropertyMetadata(false, OnVisualStatePropertyChanged));

    public static readonly DependencyProperty SelfAssetIdProperty = DependencyProperty.Register(
        nameof(SelfAssetId),
        typeof(string),
        typeof(ScadaAlarmLongCard),
        new PropertyMetadata(null, OnVisualStatePropertyChanged));

    public static readonly DependencyProperty SelfSensorIdProperty = DependencyProperty.Register(
        nameof(SelfSensorId),
        typeof(string),
        typeof(ScadaAlarmLongCard),
        new PropertyMetadata(null, OnVisualStatePropertyChanged));

    public static readonly RoutedEvent EntityLinkClickedEvent = EventManager.RegisterRoutedEvent(
        nameof(EntityLinkClicked),
        RoutingStrategy.Bubble,
        typeof(RoutedEventHandler),
        typeof(ScadaAlarmLongCard));

    public static readonly RoutedEvent PopOutNoteClickedEvent = EventManager.RegisterRoutedEvent(
        nameof(PopOutNoteClicked),
        RoutingStrategy.Bubble,
        typeof(RoutedEventHandler),
        typeof(ScadaAlarmLongCard));

    public ScadaAlarmLongCard()
    {
        InitializeComponent();
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public event RoutedEventHandler EntityLinkClicked
    {
        add => AddHandler(EntityLinkClickedEvent, value);
        remove => RemoveHandler(EntityLinkClickedEvent, value);
    }

    public event RoutedEventHandler PopOutNoteClicked
    {
        add => AddHandler(PopOutNoteClickedEvent, value);
        remove => RemoveHandler(PopOutNoteClickedEvent, value);
    }

    public ScadaAlarmCardModel? Card
    {
        get => (ScadaAlarmCardModel?)GetValue(CardProperty);
        set => SetValue(CardProperty, value);
    }

    public bool ShowReactivateAction
    {
        get => (bool)GetValue(ShowReactivateActionProperty);
        set => SetValue(ShowReactivateActionProperty, value);
    }

    public bool ShowPopOutNoteAction
    {
        get => (bool)GetValue(ShowPopOutNoteActionProperty);
        set => SetValue(ShowPopOutNoteActionProperty, value);
    }

    public bool ShowDebugMetadata
    {
        get => (bool)GetValue(ShowDebugMetadataProperty);
        set => SetValue(ShowDebugMetadataProperty, value);
    }

    /// <summary>
    /// When hosted inside TurbineDetailWindow, suppresses recursive clicking on the currently open turbine ID.
    /// </summary>
    public string? SelfAssetId
    {
        get => (string?)GetValue(SelfAssetIdProperty);
        set => SetValue(SelfAssetIdProperty, value);
    }

    /// <summary>
    /// When hosted inside SensorDetailWindow, suppresses recursive clicking on the currently open sensor ID.
    /// </summary>
    public string? SelfSensorId
    {
        get => (string?)GetValue(SelfSensorIdProperty);
        set => SetValue(SelfSensorIdProperty, value);
    }

    public AlarmEntityLinkRequest? LastClickedLink { get; private set; }

    public bool IsAssetEffectivelyClickable =>
        Card is not null
        && Card.IsAssetClickable
        && (string.IsNullOrWhiteSpace(SelfAssetId)
            || !string.Equals(Card.AssetDisplay, SelfAssetId.Trim(), StringComparison.OrdinalIgnoreCase));

    public bool IsSourceEffectivelyClickable =>
        Card is not null
        && Card.IsSourceClickable
        && (Card.SourceLinkKind != AlarmEntityLinkKind.SENSOR
            || string.IsNullOrWhiteSpace(SelfSensorId)
            || !string.Equals(Card.SourceLinkEntityId, SelfSensorId.Trim(), StringComparison.OrdinalIgnoreCase));

    public ScadaPriorityTier PriorityTier => Card is null
        ? ScadaPriorityTier.Info
        : ScadaEventRouter.ResolvePriorityTier(Card.Severity, Card.IsLoto);

    public Visibility AssetLinkButtonVisibility => IsAssetEffectivelyClickable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AssetPlainTextVisibility => IsAssetEffectivelyClickable ? Visibility.Collapsed : Visibility.Visible;
    public Visibility SourceLinkButtonVisibility => IsSourceEffectivelyClickable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SourcePlainTextVisibility => IsSourceEffectivelyClickable ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ReactivateButtonVisibility => ShowReactivateAction && Card?.ReactivateCommand is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PopOutNoteButtonVisibility => ShowPopOutNoteAction && Card is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility DebugLineVisibility => ShowDebugMetadata && !string.IsNullOrWhiteSpace(Card?.DebugLineDisplay) ? Visibility.Visible : Visibility.Collapsed;

    public string AssetLinkToolTip => Card is null
        ? string.Empty
        : (Card.AssetDisplay.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
            ? $"Open Turbine Details for {Card.AssetDisplay}"
            : $"Open BESS & Switchyard Console for {Card.AssetDisplay}");

    public string SourceLinkToolTip => Card?.SourceLinkKind switch
    {
        AlarmEntityLinkKind.SENSOR => $"Open Sensor Details for {Card.SourceLinkEntityId}",
        AlarmEntityLinkKind.WORK_ORDER => $"Open Work Order Details for {Card.SourceLinkEntityId}",
        _ => string.Empty
    };

    private static void OnVisualStatePropertyChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
    {
        if (d is ScadaAlarmLongCard card)
        {
            card.NotifyComputedProperties();
        }
    }

    private void NotifyComputedProperties()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PriorityTier)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AssetLinkButtonVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AssetPlainTextVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SourceLinkButtonVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SourcePlainTextVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReactivateButtonVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(PopOutNoteButtonVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DebugLineVisibility)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AssetLinkToolTip)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(SourceLinkToolTip)));
    }

    private void AssetLinkButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsAssetEffectivelyClickable || Card is null) return;
        RaiseEntityLink(new AlarmEntityLinkRequest(AlarmEntityLinkKind.ASSET, Card.AssetDisplay, Card.AssetDisplay));
        e.Handled = true;
    }

    private void SourceLinkButton_Click(object sender, RoutedEventArgs e)
    {
        if (!IsSourceEffectivelyClickable || Card is null || string.IsNullOrWhiteSpace(Card.SourceLinkEntityId)) return;
        RaiseEntityLink(new AlarmEntityLinkRequest(Card.SourceLinkKind, Card.SourceLinkEntityId, Card.AssetDisplay));
        e.Handled = true;
    }

    private void PopOutNoteButton_Click(object sender, RoutedEventArgs e)
    {
        RaiseEvent(new RoutedEventArgs(PopOutNoteClickedEvent, this));
        e.Handled = true;
    }

    private void RaiseEntityLink(AlarmEntityLinkRequest request)
    {
        LastClickedLink = request;
        RaiseEvent(new AlarmEntityLinkRoutedEventArgs(EntityLinkClickedEvent, this, request));
    }
}

public sealed class AlarmEntityLinkRoutedEventArgs : RoutedEventArgs
{
    public AlarmEntityLinkRoutedEventArgs(RoutedEvent routedEvent, object source, AlarmEntityLinkRequest request)
        : base(routedEvent, source)
    {
        Request = request;
    }

    public AlarmEntityLinkRequest Request { get; }
}
