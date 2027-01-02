using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Globalization;
using System.Windows;
using System.Windows.Data;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record TurbineRowItem(
    string TurbineId,
    string ModelId,
    string ArchetypeShort,
    string FeederId,
    string StateLabel,
    string PowerDisplay,
    string WakeDisplay,
    string DerateDisplay,
    string CluesDisplay,
    Brush StatusBrush,
    Brush CluesBrush,
    TurbineUnitState RawState)
{
    public bool Equals(TurbineRowItem? other)
    {
        if (ReferenceEquals(this, other)) return true;
        if (other is null) return false;
        return string.Equals(TurbineId, other.TurbineId, StringComparison.Ordinal)
            && string.Equals(ModelId, other.ModelId, StringComparison.Ordinal)
            && string.Equals(ArchetypeShort, other.ArchetypeShort, StringComparison.Ordinal)
            && string.Equals(FeederId, other.FeederId, StringComparison.Ordinal)
            && string.Equals(StateLabel, other.StateLabel, StringComparison.Ordinal)
            && string.Equals(PowerDisplay, other.PowerDisplay, StringComparison.Ordinal)
            && string.Equals(WakeDisplay, other.WakeDisplay, StringComparison.Ordinal)
            && string.Equals(DerateDisplay, other.DerateDisplay, StringComparison.Ordinal)
            && string.Equals(CluesDisplay, other.CluesDisplay, StringComparison.Ordinal)
            && ReferenceEquals(StatusBrush, other.StatusBrush)
            && ReferenceEquals(CluesBrush, other.CluesBrush);
    }

    public override int GetHashCode()
    {
        var hash = new HashCode();
        hash.Add(TurbineId, StringComparer.Ordinal);
        hash.Add(ModelId, StringComparer.Ordinal);
        hash.Add(ArchetypeShort, StringComparer.Ordinal);
        hash.Add(FeederId, StringComparer.Ordinal);
        hash.Add(StateLabel, StringComparer.Ordinal);
        hash.Add(PowerDisplay, StringComparer.Ordinal);
        hash.Add(WakeDisplay, StringComparer.Ordinal);
        hash.Add(DerateDisplay, StringComparer.Ordinal);
        hash.Add(CluesDisplay, StringComparer.Ordinal);
        hash.Add(StatusBrush);
        hash.Add(CluesBrush);
        return hash.ToHashCode();
    }
}

public sealed class AlarmRowItem : ObservableBase
{
    private static readonly Thickness UnreadBorderThickness = new(2.0);
    private static readonly Thickness ReadBorderThickness = new(1.0);
    // Compensate padding by +1px per edge when Read (1px border vs 2px Unread) so clicking an unread alarm produces 0px list shift.
    private static readonly Thickness UnreadRowPadding = new(6, 5, 6, 5);
    private static readonly Thickness ReadRowPadding = new(7, 6, 7, 6);

    private readonly Brush _unreadBackgroundBrush;
    private readonly Brush _unreadBorderBrush;
    private readonly Brush _unreadCodeForegroundBrush;
    private readonly Brush _unreadTickForegroundBrush;
    private readonly Brush _readBackgroundBrush;
    private readonly Brush _readBorderBrush;
    private readonly Brush _readCodeForegroundBrush;
    private readonly Brush _readTickForegroundBrush;
    private bool _isRead;
    private bool _isExpanded;
    private ScadaAlertMaiModel? _mai;

    public AlarmRowItem(
        string eventId,
        string tickDisplay,
        string alarmCodeDisplay,
        string severityLabel,
        string sourceEngineLabel,
        string sensorSourceDisplay,
        string impactedUnitDisplay,
        string? targetTurbineId,
        string eventType,
        string summary,
        string metadataDisplay,
        Brush unreadBackgroundBrush,
        Brush unreadBorderBrush,
        Brush unreadCodeForegroundBrush,
        Brush unreadTickForegroundBrush,
        Brush readBackgroundBrush,
        Brush readBorderBrush,
        Brush readCodeForegroundBrush,
        Brush readTickForegroundBrush,
        EventEnvelope rawEvent,
        ScadaAlarmCardModel card,
        bool isRead = false,
        ScadaPriorityTier tier = ScadaPriorityTier.Info,
        bool isMessage = false,
        string senderDisplay = "",
        ScadaAlertMaiModel? mai = null,
        string urgencyBadgeText = "")
    {
        EventId = eventId;
        TickDisplay = tickDisplay;
        AlarmCodeDisplay = alarmCodeDisplay;
        SeverityLabel = severityLabel;
        SourceEngineLabel = sourceEngineLabel;
        SensorSourceDisplay = sensorSourceDisplay;
        ImpactedUnitDisplay = impactedUnitDisplay;
        TargetTurbineId = targetTurbineId;
        EventType = eventType;
        Summary = summary;
        MetadataDisplay = metadataDisplay;
        _unreadBackgroundBrush = unreadBackgroundBrush;
        _unreadBorderBrush = unreadBorderBrush;
        _unreadCodeForegroundBrush = unreadCodeForegroundBrush;
        _unreadTickForegroundBrush = unreadTickForegroundBrush;
        _readBackgroundBrush = readBackgroundBrush;
        _readBorderBrush = readBorderBrush;
        _readCodeForegroundBrush = readCodeForegroundBrush;
        _readTickForegroundBrush = readTickForegroundBrush;
        RawEvent = rawEvent;
        Card = card;
        _isRead = isRead;
        Tier = tier;
        IsMessage = isMessage;
        SenderDisplay = string.IsNullOrWhiteSpace(senderDisplay) ? impactedUnitDisplay : senderDisplay;
        UrgencyBadgeText = urgencyBadgeText ?? string.Empty;
        _mai = mai;
    }

    public string EventId { get; }
    public string TickDisplay { get; }
    public string ShortClockDisplay
    {
        get
        {
            int sp = TickDisplay.LastIndexOf(' ');
            return sp >= 0 && sp + 1 < TickDisplay.Length ? TickDisplay[(sp + 1)..] : TickDisplay;
        }
    }
    public string AlarmCodeDisplay { get; }
    public string SeverityLabel { get; }
    public string SourceEngineLabel { get; }
    public string SensorSourceDisplay { get; }
    public string ImpactedUnitDisplay { get; }
    public string? TargetTurbineId { get; }
    public string EventType { get; }
    public string Summary { get; }
    public string MetadataDisplay { get; }
    public EventEnvelope RawEvent { get; }
    public ScadaAlarmCardModel Card { get; }
    public ScadaPriorityTier Tier { get; }
    public bool IsMessage { get; }
    public string SenderDisplay { get; }
    public string UrgencyBadgeText { get; }
    public string AssetTextForRow => IsMessage ? SenderDisplay : ImpactedUnitDisplay;
    public string PrimaryActionLabel => IsMessage ? "Archive" : "Shelve";
    public string AssetChipLabel => IsMessage ? $"FROM: {SenderDisplay}" : $"ASSET: {ImpactedUnitDisplay}";
    public string ControllerChipLabel => $"TIER-3: {Card.ControllerModuleId}";
    public Visibility ControllerChipVisibility => Card.IsControllerClickable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AssetLinkVisibility => Card.IsAssetClickable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility AssetPlainVisibility => Card.IsAssetClickable ? Visibility.Collapsed : Visibility.Visible;
    public Visibility SourceLinkVisibility => Card.IsSourceClickable ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SourcePlainVisibility => Card.IsSourceClickable ? Visibility.Collapsed : Visibility.Visible;

    public Brush TierTextBrush
    {
        get
        {
            var p = ScadaThemeManager.CurrentPalette;
            return Tier switch
            {
                ScadaPriorityTier.Critical => p.Priority1Txt,
                ScadaPriorityTier.Warning => p.Priority2Txt,
                ScadaPriorityTier.Advisory => p.Priority3Txt,
                ScadaPriorityTier.Info => p.Priority4Txt,
                _ => p.LotoBadgeTxt
            };
        }
    }

    public ScadaAlertMaiModel? Mai
    {
        get => _mai;
        set
        {
            if (!Equals(_mai, value))
            {
                _mai = value;
                OnPropertyChanged(nameof(Mai));
                OnPropertyChanged(nameof(HasMai));
                OnPropertyChanged(nameof(MaiContentModel));
            }
        }
    }

    public bool HasMai => _mai is not null;
    public ScadaAlertMaiModel? MaiContentModel => _mai;

    public bool IsExpanded
    {
        get => _isExpanded;
        set => SetProperty(ref _isExpanded, value);
    }

    public AlarmEntityLinkRequest AssetLinkRequest => new(AlarmEntityLinkKind.ASSET, ImpactedUnitDisplay, ImpactedUnitDisplay);
    public AlarmEntityLinkRequest ControllerLinkRequest => new(AlarmEntityLinkKind.CONTROLLER, Card.ControllerModuleId ?? string.Empty, ImpactedUnitDisplay);
    public AlarmEntityLinkRequest SourceLinkRequest => new(Card.SourceLinkKind, Card.SourceLinkEntityId ?? string.Empty, ImpactedUnitDisplay);

    public bool IsRead
    {
        get => _isRead;
        private set
        {
            if (SetProperty(ref _isRead, value))
            {
                OnPropertyChanged(nameof(RowFontWeight));
                OnPropertyChanged(nameof(RowBorderThickness));
                OnPropertyChanged(nameof(RowPadding));
                OnPropertyChanged(nameof(RowBackgroundBrush));
                OnPropertyChanged(nameof(RowBorderBrush));
                OnPropertyChanged(nameof(CodeForegroundBrush));
                OnPropertyChanged(nameof(TickForegroundBrush));
                OnPropertyChanged(nameof(SummaryForegroundBrush));
                OnPropertyChanged(nameof(AckStatusLabel));
            }
        }
    }

    public FontWeight RowFontWeight => IsRead ? FontWeights.Normal : FontWeights.Bold;
    public Thickness RowBorderThickness => IsRead ? ReadBorderThickness : UnreadBorderThickness;
    public Thickness RowPadding => IsRead ? ReadRowPadding : UnreadRowPadding;
    public Brush RowBackgroundBrush => IsRead ? _readBackgroundBrush : _unreadBackgroundBrush;
    public Brush RowBorderBrush => IsRead ? _readBorderBrush : _unreadBorderBrush;
    public Brush RowSeverityBarBrush => _unreadBorderBrush;
    public Brush CodeForegroundBrush => IsRead ? _readCodeForegroundBrush : _unreadCodeForegroundBrush;
    public Brush TickForegroundBrush => IsRead ? _readTickForegroundBrush : _unreadTickForegroundBrush;
    public Brush SummaryForegroundBrush => IsRead ? ScadaThemeManager.CurrentPalette.TextSecondary : ScadaThemeManager.CurrentPalette.TextPrimary;
    public string AckStatusLabel => IsRead ? "READ" : "UNREAD";

    public void MarkRead() => IsRead = true;
}

public sealed record AlarmHistoryRowItem(
    string EventId,
    string RaisedTickDisplay,
    string AckTickDisplay,
    string AlarmCode,
    string Severity,
    string Unit,
    string SensorSource,
    string HeaderLineDisplay,
    string Summary,
    Brush RowBackgroundBrush,
    Brush RowBorderBrush,
    Brush CodeForegroundBrush,
    RelayCommand ReactivateCommand,
    ScadaAlarmCardModel Card,
    long AcknowledgedAtTick = 0,
    EventEnvelope? RawEvent = null,
    ScadaPriorityTier Tier = ScadaPriorityTier.Info,
    string ShortTimeDisplay = "",
    EventChannel Channel = EventChannel.ALERT,
    EventInboxState InboxState = EventInboxState.SHELVED,
    NoticePriority? NoticePriority = null,
    string InboxBadgeText = "SHELVED",
    bool CanRestore = true,
    bool ShowInLeftRailLog = false,
    long SequenceId = 0)
{
    public string DisplayClock => string.IsNullOrWhiteSpace(ShortTimeDisplay) ? RaisedTickDisplay : ShortTimeDisplay;
    public Visibility RestoreButtonVisibility => CanRestore ? Visibility.Visible : Visibility.Collapsed;
    public string CategoryLabel => Severity;
    public Brush CardBorderBrush => RowBorderBrush;
    public string TargetEntityId => Unit;
    public string ShortClockDisplay => DisplayClock;
    public Brush TierTextBrush
    {
        get
        {
            var p = ScadaThemeManager.CurrentPalette;
            return Tier switch
            {
                ScadaPriorityTier.Critical => p.Priority1Txt,
                ScadaPriorityTier.Warning => p.Priority2Txt,
                ScadaPriorityTier.Advisory => p.Priority3Txt,
                ScadaPriorityTier.Info => p.Priority4Txt,
                _ => p.LotoBadgeTxt
            };
        }
    }
    public Brush GutterBrush
    {
        get
        {
            var p = ScadaThemeManager.CurrentPalette;
            return Tier switch
            {
                ScadaPriorityTier.Critical => p.Priority1Bg,
                ScadaPriorityTier.Warning => p.Priority2Bg,
                ScadaPriorityTier.Advisory => p.Priority3Bg,
                ScadaPriorityTier.Info => p.Priority4Bg,
                _ => p.LotoBadgeBg
            };
        }
    }
}

public sealed class ScadaSensorRowItem : ObservableBase
{
    private string _statusLabel;
    private Brush _statusBrush;
    private string _liveValueDisplay;
    private Brush _statusPipBrush;
    private Brush _statusPipFillBrush;
    private Brush _statusPipStrokeBrush;
    private bool _isWatched;
    private string _watchedLabel;
    private Brush _watchedBrush;
    private bool _isAlertOrFault;
    private bool _hasOemAlert;
    private bool _hasUserAlert;
    private bool _hasSilencedAlert;

    public ScadaSensorRowItem(
        string SensorId,
        string Category,
        string LocationDisplay,
        string SensorName,
        string StatusLabel,
        Brush StatusBrush,
        bool IsWatched,
        string WatchedLabel,
        Brush WatchedBrush,
        bool IsAlertOrFault = false,
        string HostEntityId = "",
        string ComponentKey = "",
        string ComponentDisplay = "",
        string ControllerModuleId = "",
        string ControllerDisplayName = "",
        bool HasOemAlert = false,
        bool HasUserAlert = false,
        bool HasSilencedAlert = false,
        string LiveValueDisplay = "",
        Brush? StatusPipBrush = null,
        Brush? StatusPipFillBrush = null,
        Brush? StatusPipStrokeBrush = null)
    {
        this.SensorId = SensorId;
        this.Category = Category;
        this.LocationDisplay = LocationDisplay;
        this.SensorName = SensorName;
        _statusLabel = StatusLabel;
        _statusBrush = StatusBrush;
        _liveValueDisplay = string.IsNullOrWhiteSpace(LiveValueDisplay) ? StatusLabel : LiveValueDisplay;
        _statusPipBrush = StatusPipBrush ?? ScadaThemeManager.CurrentPalette.NominalDot;
        _statusPipFillBrush = StatusPipFillBrush ?? Brushes.Transparent;
        _statusPipStrokeBrush = StatusPipStrokeBrush ?? ScadaThemeManager.CurrentPalette.BorderMajor;
        _isWatched = IsWatched;
        _watchedLabel = WatchedLabel;
        _watchedBrush = WatchedBrush;
        _isAlertOrFault = IsAlertOrFault;
        this.HostEntityId = HostEntityId;
        this.ComponentKey = ComponentKey;
        this.ComponentDisplay = ComponentDisplay;
        this.ControllerModuleId = ControllerModuleId;
        this.ControllerDisplayName = ControllerDisplayName;
        _hasOemAlert = HasOemAlert;
        _hasUserAlert = HasUserAlert;
        _hasSilencedAlert = HasSilencedAlert;
    }

    public string SensorId { get; }
    public string Category { get; }
    public string LocationDisplay { get; }
    public string SensorName { get; }
    public string StatusLabel { get => _statusLabel; private set => SetProperty(ref _statusLabel, value); }
    public Brush StatusBrush { get => _statusBrush; private set => SetProperty(ref _statusBrush, value); }
    public string LiveValueDisplay { get => _liveValueDisplay; private set => SetProperty(ref _liveValueDisplay, value); }
    public Brush StatusPipBrush { get => _statusPipBrush; private set => SetProperty(ref _statusPipBrush, value); }
    public Brush StatusPipFillBrush { get => _statusPipFillBrush; private set => SetProperty(ref _statusPipFillBrush, value); }
    public Brush StatusPipStrokeBrush { get => _statusPipStrokeBrush; private set => SetProperty(ref _statusPipStrokeBrush, value); }
    public bool IsWatched { get => _isWatched; private set => SetProperty(ref _isWatched, value); }
    public string WatchedLabel { get => _watchedLabel; private set => SetProperty(ref _watchedLabel, value); }
    public Brush WatchedBrush { get => _watchedBrush; private set => SetProperty(ref _watchedBrush, value); }
    public bool IsAlertOrFault { get => _isAlertOrFault; private set => SetProperty(ref _isAlertOrFault, value); }
    public string HostEntityId { get; }
    public string ComponentKey { get; }
    public string ComponentDisplay { get; }
    public string ControllerModuleId { get; }
    public string ControllerDisplayName { get; }
    public bool HasOemAlert { get => _hasOemAlert; private set => SetProperty(ref _hasOemAlert, value); }
    public bool HasUserAlert { get => _hasUserAlert; private set => SetProperty(ref _hasUserAlert, value); }
    public bool HasSilencedAlert { get => _hasSilencedAlert; private set => SetProperty(ref _hasSilencedAlert, value); }

    internal (bool StatusChanged, bool WatchedChanged, bool AlertChanged, bool MonitorChanged) UpdateLiveState(
        string statusLabel,
        Brush statusBrush,
        bool isWatched,
        string watchedLabel,
        Brush watchedBrush,
        bool isAlertOrFault,
        bool hasOemAlert,
        bool hasUserAlert,
        bool hasSilencedAlert,
        string liveValueDisplay = "",
        Brush? statusPipBrush = null,
        Brush? statusPipFillBrush = null,
        Brush? statusPipStrokeBrush = null)
    {
        bool statusChanged = false;
        if (!string.Equals(_statusLabel, statusLabel, StringComparison.Ordinal))
        {
            _statusLabel = statusLabel;
            OnPropertyChanged(nameof(StatusLabel));
            statusChanged = true;
        }
        if (!ReferenceEquals(_statusBrush, statusBrush))
        {
            _statusBrush = statusBrush;
            OnPropertyChanged(nameof(StatusBrush));
        }
        string resolvedLive = string.IsNullOrWhiteSpace(liveValueDisplay) ? statusLabel : liveValueDisplay;
        if (!string.Equals(_liveValueDisplay, resolvedLive, StringComparison.Ordinal))
        {
            _liveValueDisplay = resolvedLive;
            OnPropertyChanged(nameof(LiveValueDisplay));
        }
        var resolvedPip = statusPipBrush ?? ScadaThemeManager.CurrentPalette.NominalDot;
        if (!ReferenceEquals(_statusPipBrush, resolvedPip))
        {
            _statusPipBrush = resolvedPip;
            OnPropertyChanged(nameof(StatusPipBrush));
        }
        var resolvedFill = statusPipFillBrush ?? ScadaMainViewModel.TransparentBrush;
        if (!ReferenceEquals(_statusPipFillBrush, resolvedFill))
        {
            _statusPipFillBrush = resolvedFill;
            OnPropertyChanged(nameof(StatusPipFillBrush));
        }
        var resolvedStroke = statusPipStrokeBrush ?? ScadaThemeManager.CurrentPalette.BorderMajor;
        if (!ReferenceEquals(_statusPipStrokeBrush, resolvedStroke))
        {
            _statusPipStrokeBrush = resolvedStroke;
            OnPropertyChanged(nameof(StatusPipStrokeBrush));
        }

        bool watchedChanged = false;
        if (_isWatched != isWatched)
        {
            _isWatched = isWatched;
            OnPropertyChanged(nameof(IsWatched));
            watchedChanged = true;
        }
        if (!string.Equals(_watchedLabel, watchedLabel, StringComparison.Ordinal))
        {
            _watchedLabel = watchedLabel;
            OnPropertyChanged(nameof(WatchedLabel));
        }
        if (!ReferenceEquals(_watchedBrush, watchedBrush))
        {
            _watchedBrush = watchedBrush;
            OnPropertyChanged(nameof(WatchedBrush));
        }

        bool alertChanged = false;
        if (_isAlertOrFault != isAlertOrFault)
        {
            _isAlertOrFault = isAlertOrFault;
            OnPropertyChanged(nameof(IsAlertOrFault));
            alertChanged = true;
        }

        bool monitorChanged = false;
        if (_hasOemAlert != hasOemAlert)
        {
            _hasOemAlert = hasOemAlert;
            OnPropertyChanged(nameof(HasOemAlert));
            monitorChanged = true;
        }
        if (_hasUserAlert != hasUserAlert)
        {
            _hasUserAlert = hasUserAlert;
            OnPropertyChanged(nameof(HasUserAlert));
            monitorChanged = true;
        }
        if (_hasSilencedAlert != hasSilencedAlert)
        {
            _hasSilencedAlert = hasSilencedAlert;
            OnPropertyChanged(nameof(HasSilencedAlert));
            monitorChanged = true;
        }

        return (statusChanged, watchedChanged, alertChanged, monitorChanged);
    }
}

public sealed class WatchlistRowItem : ObservableBase
{
    private string _locationDisplay;
    private string _itemName;
    private string _liveReadingDisplay;
    private string _statusLabel;
    private Brush _statusBrush;
    private string _alertCountDisplay;

    public WatchlistRowItem(
        string EntryId,
        WatchlistEntryKind Kind,
        string TargetId,
        string HostEntityId,
        string TypeLabel,
        string LocationDisplay,
        string ItemName,
        string LiveReadingDisplay,
        string StatusLabel,
        Brush StatusBrush,
        string AlertCountDisplay)
    {
        this.EntryId = EntryId;
        this.Kind = Kind;
        this.TargetId = TargetId;
        this.HostEntityId = HostEntityId;
        this.TypeLabel = TypeLabel;
        _locationDisplay = LocationDisplay;
        _itemName = ItemName;
        _liveReadingDisplay = LiveReadingDisplay;
        _statusLabel = StatusLabel;
        _statusBrush = StatusBrush;
        _alertCountDisplay = AlertCountDisplay;
    }

    public string EntryId { get; }
    public WatchlistEntryKind Kind { get; }
    public string TargetId { get; }
    public string HostEntityId { get; }
    public string TypeLabel { get; }
    public string LocationDisplay { get => _locationDisplay; private set => SetProperty(ref _locationDisplay, value); }
    public string ItemName { get => _itemName; private set => SetProperty(ref _itemName, value); }
    public string LiveReadingDisplay { get => _liveReadingDisplay; private set => SetProperty(ref _liveReadingDisplay, value); }
    public string StatusLabel { get => _statusLabel; private set => SetProperty(ref _statusLabel, value); }
    public Brush StatusBrush { get => _statusBrush; private set => SetProperty(ref _statusBrush, value); }
    public string AlertCountDisplay { get => _alertCountDisplay; private set => SetProperty(ref _alertCountDisplay, value); }

    internal bool UpdateLiveState(
        string locationDisplay,
        string itemName,
        string liveReadingDisplay,
        string statusLabel,
        Brush statusBrush,
        string alertCountDisplay)
    {
        bool changed = false;
        if (!string.Equals(_locationDisplay, locationDisplay, StringComparison.Ordinal))
        {
            _locationDisplay = locationDisplay;
            OnPropertyChanged(nameof(LocationDisplay));
            changed = true;
        }
        if (!string.Equals(_itemName, itemName, StringComparison.Ordinal))
        {
            _itemName = itemName;
            OnPropertyChanged(nameof(ItemName));
            changed = true;
        }
        if (!string.Equals(_liveReadingDisplay, liveReadingDisplay, StringComparison.Ordinal))
        {
            _liveReadingDisplay = liveReadingDisplay;
            OnPropertyChanged(nameof(LiveReadingDisplay));
            changed = true;
        }
        if (!string.Equals(_statusLabel, statusLabel, StringComparison.Ordinal))
        {
            _statusLabel = statusLabel;
            OnPropertyChanged(nameof(StatusLabel));
            changed = true;
        }
        if (!ReferenceEquals(_statusBrush, statusBrush))
        {
            _statusBrush = statusBrush;
            OnPropertyChanged(nameof(StatusBrush));
            changed = true;
        }
        if (!string.Equals(_alertCountDisplay, alertCountDisplay, StringComparison.Ordinal))
        {
            _alertCountDisplay = alertCountDisplay;
            OnPropertyChanged(nameof(AlertCountDisplay));
            changed = true;
        }
        return changed;
    }
}

public sealed record WorkOrderRowItem(
    string WorkOrderId,
    string TitleDisplay,
    string TargetEntityId,
    string ResourceDisplay,
    Brush ResourceBrush,
    string PriorityDisplay,
    Brush PriorityBrush,
    string CrewDisplay,
    Brush CrewBrush,
    string StatusDisplay,
    Brush StatusBrush,
    string EtaDisplay,
    string WorkDisplay,
    string CostDisplay,
    bool IsTerminal,
    string StatusTooltip = "",
    string UnifiedTimeDisplay = "")
{
    public Brush PriorityPipBrush => ScadaMainViewModel.ResolveWorkOrderPriorityPipBrush(PriorityDisplay);
    public string TimeDisplay => string.IsNullOrEmpty(UnifiedTimeDisplay) ? EtaDisplay : UnifiedTimeDisplay;
    public string RowToolTip => string.IsNullOrWhiteSpace(StatusTooltip)
        ? TitleDisplay
        : $"{TitleDisplay}\n{StatusTooltip}";
}

public sealed record InspectionTrackerRowItem(
    string RowKey,
    string LocationDisplay,
    string Description,
    string TypeDisplay,
    Brush TypeBrush,
    string LastTestDisplay,
    string DueDisplay,
    Brush DueBrush,
    FontWeight DueFontWeight,
    double UrgencySortKey,
    double LastTestSortKey,
    string RowToolTip,
    InspectionTrackerRowData Data);

public sealed record ElectricalAssetRowItem(
    string AssetId,
    string DisplayName,
    string VoltageClass,
    string ScopeDisplay,
    string StatusLabel,
    Brush StatusBrush,
    Brush RowBackgroundBrush,
    string IsolateButtonLabel,
    bool CanIsolateOrRestore,
    string LotoButtonLabel,
    bool CanToggleLoto,
    RelayCommand IsolateOrRestoreCommand,
    RelayCommand ToggleLotoCommand);

public sealed record OperationalLogRowItem(
    string EntryId,
    string CategoryLabel,
    Brush CategoryBrush,
    Brush BadgeBackgroundBrush,
    Brush CardBorderBrush,
    string HeaderLineDisplay,
    string Summary,
    bool ShowInLeftRailLog = true,
    string ShortClockDisplay = "",
    string TargetEntityId = "");
