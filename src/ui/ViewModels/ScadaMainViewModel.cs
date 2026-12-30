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
        bool isRead = false)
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
    }

    public string EventId { get; }
    public string TickDisplay { get; }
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
    EventEnvelope? RawEvent = null);

public sealed class ScadaSensorRowItem : ObservableBase
{
    private string _statusLabel;
    private Brush _statusBrush;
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
        bool HasSilencedAlert = false)
    {
        this.SensorId = SensorId;
        this.Category = Category;
        this.LocationDisplay = LocationDisplay;
        this.SensorName = SensorName;
        _statusLabel = StatusLabel;
        _statusBrush = StatusBrush;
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
        bool hasSilencedAlert)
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
    string StatusTooltip = "")
{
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
    string Summary);

public sealed partial class ScadaMainViewModel : ObservableBase, IDisposable
{
    private static Brush NominalBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush WarningBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush WarningBgBrush => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush InfoAccentBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush LotoBrush => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush LotoSurfaceBgBrush => ScadaThemeManager.CurrentPalette.AccentLotoBg;
    private static Brush LotoBorderBrush => ScadaThemeManager.CurrentPalette.AccentLotoBar;
    private static Brush DefaultPanelAltBrush => ScadaThemeManager.CurrentPalette.BgTableZebra;
    private static Brush DefaultPanelBorderBrush => ScadaThemeManager.CurrentPalette.BorderMinor;
    private static Brush InfoBgBrush => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush InfoBorderBrush => ScadaThemeManager.CurrentPalette.AccentInfoBar;
    private static Brush InfoCodeBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush CriticalBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush CriticalBgBrush => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush CriticalTickBrush => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush NeutralRowBgBrush => ScadaThemeManager.CurrentPalette.BgWell;
    private static Brush NeutralRowBorderBrush => ScadaThemeManager.CurrentPalette.BorderMajor;
    private static Brush MutedTickBrush => ScadaThemeManager.CurrentPalette.TextSecondary;
    private static Brush PrimaryTextBrush => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush MutedTextBrush => ScadaThemeManager.CurrentPalette.TextMuted;
    private static Brush WhiteBrush => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush OfflineBrush => ScadaThemeManager.CurrentPalette.Offline;
    private static Brush SkyBlueBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush HeroNeutralBorderBrush => ScadaThemeManager.CurrentPalette.BorderMinor;
    private static Brush HeroTileBgBrush => ScadaThemeManager.CurrentPalette.BgWell;
    private static Brush StatusWarnBgBrush => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush StatusWarnFgBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush StatusCritBgBrush => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush StatusCritFgBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush LotoPillBgBrush => ScadaThemeManager.CurrentPalette.AccentLotoBg;
    private static Brush HazardCritBgBrush => ScadaThemeManager.CurrentPalette.EstopBg;
    private static Brush HazardWarnBgBrush => ScadaThemeManager.CurrentPalette.AccentWarnBg;

    // Unread (vivid color-matched 2px outline) vs. Read (substantially dimmed) SCADA alarm palettes
    private static readonly Brush UnreadCriticalBgBrush = Freeze(Color.FromRgb(110, 16, 32));
    private static readonly Brush UnreadCriticalBorderBrush = Freeze(Color.FromRgb(255, 77, 109));
    private static readonly Brush UnreadCriticalTickBrush = Freeze(Color.FromRgb(255, 228, 230));
    private static readonly Brush ReadCriticalBgBrush = Freeze(Color.FromRgb(30, 12, 16));
    private static readonly Brush ReadCriticalBorderBrush = Freeze(Color.FromRgb(76, 29, 36));
    private static readonly Brush ReadCriticalCodeBrush = Freeze(Color.FromRgb(159, 107, 116));
    private static readonly Brush ReadCriticalTickBrush = Freeze(Color.FromRgb(122, 79, 87));

    private static readonly Brush UnreadWarningBgBrush = Freeze(Color.FromRgb(66, 51, 9));
    private static readonly Brush UnreadWarningBorderBrush = Freeze(Color.FromRgb(250, 204, 21));
    private static readonly Brush UnreadWarningCodeBrush = Freeze(Color.FromRgb(253, 224, 71));
    private static readonly Brush UnreadWarningTickBrush = Freeze(Color.FromRgb(254, 240, 138));
    private static readonly Brush ReadWarningBgBrush = Freeze(Color.FromRgb(26, 23, 10));
    private static readonly Brush ReadWarningBorderBrush = Freeze(Color.FromRgb(77, 65, 23));
    private static readonly Brush ReadWarningCodeBrush = Freeze(Color.FromRgb(140, 126, 69));
    private static readonly Brush ReadWarningTickBrush = Freeze(Color.FromRgb(110, 99, 55));

    private static readonly Brush UnreadInfoBgBrush = Freeze(Color.FromRgb(14, 47, 77));
    private static readonly Brush UnreadInfoBorderBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush UnreadInfoCodeBrush = Freeze(Color.FromRgb(186, 230, 253));
    private static readonly Brush UnreadInfoTickBrush = Freeze(Color.FromRgb(224, 242, 254));
    private static readonly Brush ReadInfoBgBrush = Freeze(Color.FromRgb(12, 23, 34));
    private static readonly Brush ReadInfoBorderBrush = Freeze(Color.FromRgb(30, 58, 82));
    private static readonly Brush ReadInfoCodeBrush = Freeze(Color.FromRgb(92, 126, 153));
    private static readonly Brush ReadInfoTickBrush = Freeze(Color.FromRgb(72, 100, 122));

    private static readonly Brush UnreadLotoBgBrush = Freeze(Color.FromRgb(59, 67, 80));
    private static readonly Brush UnreadLotoBorderBrush = Freeze(Color.FromRgb(203, 213, 225));
    private static readonly Brush UnreadLotoTickBrush = Freeze(Color.FromRgb(226, 232, 240));
    private static readonly Brush ReadLotoBgBrush = Freeze(Color.FromRgb(23, 27, 33));
    private static readonly Brush ReadLotoBorderBrush = Freeze(Color.FromRgb(51, 59, 71));
    private static readonly Brush ReadLotoCodeBrush = Freeze(Color.FromRgb(115, 125, 140));
    private static readonly Brush ReadLotoTickBrush = Freeze(Color.FromRgb(91, 100, 114));

    private static readonly Brush UnreadAdvisoryBgBrush = Freeze(Color.FromRgb(15, 52, 53));
    private static readonly Brush UnreadAdvisoryBorderBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush UnreadAdvisoryCodeBrush = Freeze(Color.FromRgb(94, 234, 212));
    private static readonly Brush UnreadAdvisoryTickBrush = Freeze(Color.FromRgb(204, 251, 241));
    private static readonly Brush ReadAdvisoryBgBrush = Freeze(Color.FromRgb(13, 25, 26));
    private static readonly Brush ReadAdvisoryBorderBrush = Freeze(Color.FromRgb(29, 64, 61));
    private static readonly Brush ReadAdvisoryCodeBrush = Freeze(Color.FromRgb(82, 128, 122));
    private static readonly Brush ReadAdvisoryTickBrush = Freeze(Color.FromRgb(65, 102, 97));

    private readonly ISimulationSessionHost _session;
    private readonly IReadOnlyDictionary<string, TurbineModelPreset> _turbineModels;
    private readonly ScadaAudioService? _audioService;
    private int _commandCounter;

    private sealed record PendingTurbineAction(
        string BadgeText,
        string StatusText,
        long IssuedTick,
        bool? TargetLoto = null,
        double? TargetDeratePct = null,
        bool IsEmergencyStop = false);

    // Immediate UI pending-command states (reconciled automatically once engine snapshots confirm delayed execution).
    private BessPcsMode? _pendingBessMode;
    private long _pendingBessIssuedTick;
    private readonly Dictionary<string, (bool TargetClosed, long IssuedTick)> _pendingBreakerTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (bool TargetLocked, long IssuedTick)> _pendingElectricalLotoTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, PendingTurbineAction> _pendingTurbineActions = new(StringComparer.OrdinalIgnoreCase);

    private string _selectedTurbineId = "TUR-001";
    private int? _bootVisibleTurbineLimit;
    private ScadaSnapshot? _lastAppliedSnapshot;
    private TurbineRowItem? _selectedTurbine;
    private string? _selectedAlarmId;
    private AlarmRowItem? _selectedAlarm;
    private readonly HashSet<string> _readAlarmEventIds = new(StringComparer.OrdinalIgnoreCase);
    private WorkOrderSubsystem _selectedWorkSubsystem = WorkOrderSubsystem.CONVERTER_ELECTRICAL;
    private WorkSchedulingMode _selectedWorkMode = WorkSchedulingMode.PLANNED_WINDOW;

    private string _tickDisplay = "Day 1 06:00 (T+0000)";
    private string _windDisplay = "0.0 m/s @ 240°";
    private string _weatherSummaryDisplay = "18.0°C • RH 48% • SCT 25%";
    private string _rainDisplay = "DRY (0.0 mm/h)";
    private Brush _rainBrush = OfflineBrush;
    private string _poiDisplay = "0.0 / 12.0 MW";
    private string _marketKpiSummaryDisplay = "Season: SPRING/FALL  •  Demand: 12.0 MW (Wind 0.0 + Ext 12.0)  •  Spot: $42.0/MWh";
    private string _marketCurtailmentStatusDisplay = "POI Cap: 145.0 MW (NONE)  •  BESS Captured: 0.0 MWh  •  Spilled: 0.0 MWh";
    private Brush _marketCurtailmentBrush = NominalBrush;
    private string _marketMaintenanceHintDisplay = "Upcoming Off-Peak Maintenance Window: evaluating 24-hour market forecast...";
    private string _cashDisplay = "$2,500,000";
    private string _availabilityDisplay = "100.0%";
    private string _plantOverviewBadgeDisplay = "TIER 1  •  0/0 ONLINE";
    private Brush _plantOverviewBadgeBrush = NominalBrush;
    private string _plantStatGenValue = "0.0 / 0 MW";
    private string _plantStatGenSub = "Avail 100% • CF 0%";
    private string _plantStatDemandValue = "12.0 MW";
    private string _plantStatDemandSub = "Cap 145 • Ext 12.0 MW";
    private string _plantStatMarketValue = "$42.0/MWh";
    private string _plantStatMarketSub = "Net $0/hr • PPA 60%";
    private Brush _plantStatMarketBrush = NominalBrush;
    private string _plantStatFleetValue = "0 / 0 Online";
    private string _plantStatFleetSub = "Curt 0 • LOTO 0 • Flt 0";
    private Brush _plantStatFleetBrush = NominalBrush;
    private string _plantStatBessValue = "50% (4 MW)";
    private string _plantStatBessSub = "SoH 100.0% • GRID AUX";
    private Brush _plantStatBessBrush = NominalBrush;
    private string _plantStatWeatherValue = "15.0°C • 0.0 m/s";
    private string _plantStatWeatherSub = "WO 0 • Curt: NONE";
    private string _plantSwitchyardSummary = "Switchyard: ALL BREAKERS CLOSED • Manage Breakers & LOTO in BESS & Switchyard";
    private Brush _plantSwitchyardBrush = NominalBrush;
    // Redesigned Hero KPI & Live Power Balance properties (BL-068)
    private string _plantOverviewFleetBadgeText = "0/0 ONLINE";
    private string _plantHeroGenNumber = "0.0";
    private Brush _plantHeroGenBrush = WhiteBrush;
    private Brush _plantHeroGenPipBrush = NominalBrush;
    private Brush _plantHeroGenBorderBrush = HeroNeutralBorderBrush;
    private string _plantHeroDemandNumber = "12.0";
    private string _plantHeroCashRateText = "+$0/hr";
    private Brush _plantHeroCashRateBrush = NominalBrush;
    private Brush _plantHeroCashBgBrush = HeroTileBgBrush;
    private Brush _plantHeroCashBorderBrush = HeroNeutralBorderBrush;
    private Brush _plantHeroCashValueBrush = WhiteBrush;
    private string _plantBalanceHeaderText = "LIVE POWER BALANCE";
    private string _plantBalanceBadgeText = "BALANCED (±0.0 MW)";
    private Brush _plantBalanceBadgeBrush = NominalBrush;
    private string _plantHeroPriceNumber = "$42.0";
    private string _plantHeroPriceTierLabel = "NOMINAL";
    private Brush _plantHeroPriceBrush = NominalBrush;
    private Brush _plantHeroPriceBorderBrush = HeroNeutralBorderBrush;
    private string _plantStatusStripText = "Switchyard Nominal  •  BESS 50% (Standby)  •  GRID AUX";
    private Brush _plantStatusStripBgBrush = HeroTileBgBrush;
    private Brush _plantStatusStripBorderBrush = HeroNeutralBorderBrush;
    private Brush _plantStatusStripFgBrush = MutedTextBrush;
    private PowerBalanceMetrics? _latestPowerBalance;
    private MarketPriceMetrics? _latestMarketPrice;
    private string _watchdogDisplay = "MODULES: INIT";
    private Brush _watchdogBrush = NominalBrush;
    private string _speedStatusDisplay = "1X LIVE";
    private bool _wasAutoSlowedTo1x;
    private string _lastCommandStatus = "Ready. Click a turbine or alarm to inspect details.";
    private string _selectedTurbineClueSummary = "Select a turbine to inspect subsystem telemetry and clues.";
    private string _selectedStateDisplay = "NOMINAL";
    private Brush _selectedStateBrush = NominalBrush;
    private string _selectedPowerHealthDisplay = "0.00 / 3.0 MW • Health 100.0%";
    private string _selectedExposureDisplay = "LEADING EDGE • Wear 1.22x (Wake -0.0%)";
    private Brush _selectedExposureBrush = WarningBrush;
    private string _selectedStatusBadge = "NOMINAL";
    private string _selectedStatusDetailText = "Generating power normally. Breaker closed, interlocks clear.";
    private Brush _selectedStatusBannerBrush = NominalBrush;
    private Brush _selectedStatusBadgeBg = Freeze(Color.FromRgb(12, 42, 44));
    private string _selectedOilTitleDisplay = "Gearbox Oil Reservoir";
    private double _selectedOilLevelPct = 92.0;
    private string _selectedOilDetailDisplay = "92.0% • 58.0 °C • 3.25 bar";
    private Brush _selectedOilBrush = NominalBrush;
    private string _selectedComponentTempsDisplay = "Rotor 11.4 RPM • Stator 68 °C • Conv 48 °C";
    private string _selectedProtectionDisplay = "Breaker: CLOSED • LOTO: CLEAR • PLC: OK";
    private string _selectedSealDisplay = "Nacelle Structure: Nominal • Moisture: NORMAL";
    private string _selectedLastServiceDisplay = "Last Service: Day 1 06:00";
    private string _selectedHazardText = string.Empty;
    private Visibility _selectedHazardVisibility = Visibility.Collapsed;
    private Brush _selectedHazardBgBrush = HazardCritBgBrush;
    private Brush _selectedHazardBorderBrush = CriticalBrush;
    private Brush _selectedTelemetryBoxBackground = DefaultPanelAltBrush;
    private Brush _selectedTelemetryBoxBorderBrush = DefaultPanelBorderBrush;
    // Redesigned WP-DETAIL-CARD properties (BL-084)
    private string _selectedTurbineHeaderPrefix = "TURBINE // TUR-001";
    private string _selectedTurbineHeaderName = "- Turbine";
    private string _selectedUnitAlarmBadgeText = string.Empty;
    private Visibility _selectedUnitAlarmBadgeVisibility = Visibility.Collapsed;
    private Brush _selectedUnitAlarmBadgeBrush = WarningBrush;
    private string _selectedActivePowerNumber = "0.00";
    private string _selectedRatedPowerSuffix = "/ 3.0 MW";
    private Brush _selectedActivePowerBrush = WhiteBrush;
    private string _selectedOutputPctLabel = "0% OF RATED";
    private Brush _selectedOutputPctBrush = MutedTextBrush;
    private double _selectedOutputBarPct;
    private Brush _selectedOutputBarBrush = NominalBrush;
    private bool _isSelectedTransitionExecuting;
    private string _selectedLocalWindDisplay = "0.0 m/s";
    private string _selectedRotorRpmDisplay = "0.0 RPM";
    private string _selectedBladePitchDisplay = "0.0°";
    private string _selectedBreakerPillText = "BRK: CLOSED";
    private Brush _selectedBreakerPillBg = HeroTileBgBrush;
    private Brush _selectedBreakerPillBorder = HeroNeutralBorderBrush;
    private Brush _selectedBreakerPillFg = MutedTextBrush;
    private string _selectedLotoPillText = "LOTO: CLEAR";
    private Brush _selectedLotoPillBg = HeroTileBgBrush;
    private Brush _selectedLotoPillBorder = HeroNeutralBorderBrush;
    private Brush _selectedLotoPillFg = MutedTextBrush;
    private string _selectedPlcPillText = "PLC: OK";
    private Brush _selectedPlcPillBg = HeroTileBgBrush;
    private Brush _selectedPlcPillBorder = HeroNeutralBorderBrush;
    private Brush _selectedPlcPillFg = MutedTextBrush;
    private string _lotoButtonLabel = "Engage LOTO";
    private bool _canToggleLoto;
    private bool _canRestartSelectedUnit = true;
    private TurbineSupervisoryEvaluation? _selectedEval;
    private bool _canParkSelectedUnit;
    private bool _canRebootSelectedPlc;
    private bool _canEmergencyStopSelectedUnit;
    private bool _canPlantEmergencyStop;
    private string _plantEmergencyButtonLabel = "PLANT EMERGENCY";
    private bool _isPlantEmergencyActive;
    private bool _isPlantEmergencyResetReady;
    private bool _isPlantEmergencyArming;
    private ActionButtonLifecycleState _plantEmergencyActionState = ActionButtonLifecycleState.IDLE;
    private Visibility _plantEmergencyBannerVisibility = Visibility.Collapsed;
    private string _plantEmergencyBannerText = string.Empty;
    private bool _isBootHydrating;
    private string? _bootHydrationBannerDetail;
    private bool _isLoadingCareer;
    private bool _isLoadingCareerResume;
    private bool? _pendingPlantEmergencyTarget;
    private long _pendingPlantEmergencyIssuedTick;
    private string _plantEmergencyStopToolTip = string.Empty;
    private string _plantCrewSummaryDisplay = "Plant Field Crew Alpha: NOMINAL (Ready)";
    private Brush _plantCrewSummaryBrush = NominalBrush;
    private string _substationBreakerLabel = "138kV POI: CLOSED";
    private Brush _substationBreakerBrush = NominalBrush;
    private string _feederABreakerLabel = "Feeder A: CLOSED";
    private Brush _feederABreakerBrush = NominalBrush;
    private string _feederBBreakerLabel = "Feeder B: CLOSED";
    private Brush _feederBBreakerBrush = NominalBrush;
    private string _bessBreakerLabel = "BESS Brk: CLOSED";
    private Brush _bessBreakerBrush = NominalBrush;
    private string _bessSystemSummaryDisplay = "BESS 50.0% SoC • IDLE • Aux: GRID";
    private Brush _bessSystemBrush = NominalBrush;
    private string _switchyardRailSummaryDisplay = "AUX: UNBUILT • POI: TIER 0 • CB: 0/0";
    private Brush _switchyardRailBrush = MutedTickBrush;
    private bool _canCommandBess = true;
    private bool _canCommandBessEmergencyCapableModes = true;
    private bool _canCommandBessNormalModes = true;
    private Brush _bessAutoBorder = SpeedDefaultBorderBrush;
    private Brush _bessIdleBorder = SpeedActiveBorderBrush;
    private Brush _bessChargeBorder = SpeedDefaultBorderBrush;
    private Brush _bessDischargeBorder = SpeedDefaultBorderBrush;
    private Brush _bessBlackStartBorder = SpeedDefaultBorderBrush;
    private ActionButtonLifecycleState _bessAutoActionState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _bessIdleActionState = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    private ActionButtonLifecycleState _bessChargeActionState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _bessDischargeActionState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _bessBlackStartActionState = ActionButtonLifecycleState.IDLE;
    private BessPcsMode? _errorBessMode;
    private static Brush SpeedDefaultBorderBrush => ScadaThemeManager.CurrentPalette.BorderMajor;
    private static Brush SpeedActiveBorderBrush => ScadaThemeManager.CurrentPalette.AccentSteel;
    private static Brush SpeedPauseActiveBorderBrush => SpeedActiveBorderBrush;
    private static readonly Thickness SpeedDefaultThickness = new(1);
    private static readonly Thickness SpeedActiveThickness = new(2);
    private bool _debugModeEnabled;
    private readonly object _collectionSync = new();
    private volatile bool _disposed;
    private System.Windows.Threading.Dispatcher? _ownerDispatcher;
    private string? _contextualHintText;
    private readonly HashSet<string> _selectedAlarmBuckets = new(StringComparer.OrdinalIgnoreCase);
    private int _critAlarmCount;
    private int _warnAlarmCount;
    private int _advAlarmCount;
    private int _infoAlarmCount;
    private int _lotoAlarmCount;
    private string _alarmsHeaderCountDisplay = "0 ACT / 0 UNREAD";
    private string _ackVisibleAlarmsButtonLabel = "ACK VISIBLE ALARMS";
    private string _crewReadyDisplay = "—";
    private string _crewStaminaSubDisplay = "No active crews";
    private string _openWorkOrderCountDisplay = "0 OPEN WOs";
    private string _openWorkOrderSubDisplay = "0 Emergency • 0 Active";
    private string _switchyardPoiDisplay = "CLOSED";
    private string _switchyardPoiSubDisplay = "138 kV POI";
    private Brush _switchyardPoiBrush = NominalBrush;
    private string _switchyardAuxDisplay = "GRID 480V";
    private string _switchyardAuxSubDisplay = "ATS AUTO • 350 kW";
    private Brush _switchyardAuxBrush = NominalBrush;
    private string _rightPanelBessEnergyDisplay = "0.0 / 0.0 MWh";
    private string _rightPanelBessEnergySubDisplay = "No BESS";
    private Brush _rightPanelBessEnergyBrush = MutedTickBrush;
    private string _rightPanelBessRateDisplay = "OFFLINE";
    private string _rightPanelBessRateSubDisplay = "Not Installed";
    private Brush _rightPanelBessRateBrush = MutedTickBrush;

    private Brush _speedPauseBorderBrush = SpeedDefaultBorderBrush;
    private Thickness _speedPauseBorderThickness = SpeedDefaultThickness;
    private Brush _speed1xBorderBrush = SpeedActiveBorderBrush;
    private Thickness _speed1xBorderThickness = SpeedActiveThickness;
    private Brush _speed10xBorderBrush = SpeedDefaultBorderBrush;
    private Thickness _speed10xBorderThickness = SpeedDefaultThickness;
    private Brush _speed50xBorderBrush = SpeedDefaultBorderBrush;
    private Thickness _speed50xBorderThickness = SpeedDefaultThickness;
    private Brush _speed100xBorderBrush = SpeedDefaultBorderBrush;
    private Thickness _speed100xBorderThickness = SpeedDefaultThickness;
    private ActionButtonLifecycleState _speedPauseActionState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _speed1xActionState = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    private ActionButtonLifecycleState _speed10xActionState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _speed50xActionState = ActionButtonLifecycleState.IDLE;
    private ActionButtonLifecycleState _speed100xActionState = ActionButtonLifecycleState.IDLE;

    private string _sensorsFilterText = string.Empty;
    private string _selectedSensorCategory = "All Categories";
    private string _selectedSensorLocation = "All Locations";
    private string _selectedSensorComponent = "All Components";
    private string _selectedSensorAlertFilter = SensorAlertFilterOff;
    private bool _sensorsAlertsOnly;
    private bool _sensorsWatchedOnly;
    private string _sensorsMatchCountDisplay = "0 / 0";
    private string _operationalLogFilterText = string.Empty;
    private string _workOrdersFilterText = string.Empty;
    private bool _workOrdersHideCompleted = true;
    private string _inspectionsFilterText = string.Empty;
    private string _inspectionsTypeFilter = "All Types";
    private bool _inspectionsGroupFleetSweeps;
    private bool _inspectionsDueSoonOnly;
    private string _alarmsHistoryFilterText = string.Empty;

    public ScadaMainViewModel(
        ISimulationSessionHost session,
        bool debugModeEnabled = false,
        ScadaAudioService? audioService = null)
    {
        _session = session;
        _audioService = audioService;
        if (_audioService is not null)
        {
            _audioService.StateChanged += RefreshAudioButtonStates;
        }
        _mapTitle = session.EffectivePlantName;
        _turbineModels = MapCatalogAdapter.LoadTurbineModelsSafe(session.MapId);
        session.PlantNameChanged += OnPlantNameChanged;
        session.UserAlarmRulesChanged += OnSensorAlertConfigChanged;
        session.SilencedSensorAlertsChanged += OnSensorAlertConfigChanged;
        _debugModeEnabled = debugModeEnabled;
        _debugControlsVisibility = debugModeEnabled ? Visibility.Visible : Visibility.Collapsed;
        ScadaThemeManager.ThemeChanged += OnThemeChanged;

        WorkSubsystems =
        [
            WorkOrderSubsystem.CONVERTER_ELECTRICAL,
            WorkOrderSubsystem.NACELLE_HOUSING_SEAL,
            WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            WorkOrderSubsystem.ROTOR_BLADES_PITCH,
            WorkOrderSubsystem.GENERATOR_STATOR,
            WorkOrderSubsystem.BRAKING_SPEED,
            WorkOrderSubsystem.YAW_TOWER_NACELLE,
            WorkOrderSubsystem.CMS_ANCILLARY
        ];
        WorkSchedulingModes =
        [
            WorkSchedulingMode.PLANNED_WINDOW,
            WorkSchedulingMode.EMERGENCY_EXPEDITED
        ];

        SetSpeedCommand = new RelayCommand(p =>
        {
            if (p is string s && int.TryParse(s, out int speed))
            {
                _wasAutoSlowedTo1x = false;
                _session.SetSpeedMultiplier(speed);
                _audioService?.SetSimulationPaused(speed <= 0);
                SpeedStatusDisplay = speed == 0 ? "PAUSED" : $"{_session.SpeedMultiplier}X LIVE";
                UpdateSpeedHighlight();
            }
        });

        DerateTurbineCommand = new RelayCommand(p =>
        {
            if (_selectedEval is null || !_selectedEval.CanSelectDerateChoice) return;
            if (p is string raw && double.TryParse(raw, CultureInfo.InvariantCulture, out double pct))
            {
                if (!_selectedEval.CanDerateTo(pct)) return;
                DispatchUnitCommand(CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string>
                {
                    ["derateCapPct"] = pct.ToString(CultureInfo.InvariantCulture)
                }, $"Set derate cap to {pct:F0}% on {_selectedTurbineId}");
            }
        }, _ => _selectedEval?.CanSelectDerateChoice == true);

        ParkTurbineCommand = new RelayCommand(
            _ => DispatchUnitCommand(CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>(), $"Spin-down & park issued for {_selectedTurbineId}"),
            _ => CanParkSelectedUnit);

        ToggleLotoCommand = new RelayCommand(_ => ExecuteToggleLoto(), _ => CanToggleLoto);

        ToggleSystemBreakerCommand = new RelayCommand(p =>
        {
            if (p is string assetId && !string.IsNullOrWhiteSpace(assetId))
            {
                var assets = _session.CurrentSnapshot.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets();
                var found = assets.FirstOrDefault(a => string.Equals(a.AssetId, assetId, StringComparison.OrdinalIgnoreCase));
                if (found is null) return;
                if (!found.BreakerClosed && (found.LotoLocked || found.Faulted || found.EmergencyLockout || found.FireActive))
                {
                    LastCommandStatus = $"Cannot close {found.DisplayName}: {(found.LotoLocked ? "Electrical LOTO engaged" : "Fault/Fire lockout active")}.";
                    return;
                }
                ToggleElectricalIsolation(found.AssetId, found.BreakerClosed);
            }
        });

        SetBessModeCommand = new RelayCommand(p =>
        {
            if (p is string rawMode && Enum.TryParse<BessPcsMode>(rawMode, true, out var mode))
            {
                var snap = _session.CurrentSnapshot;
                string? controlId = mode switch
                {
                    BessPcsMode.AUTO_PLANT_BALANCE => "WP_SYS_BESS_AUTO",
                    BessPcsMode.IDLE => "WP_SYS_BESS_IDLE",
                    BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT => "WP_SYS_BESS_CHARGE",
                    BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE => "WP_SYS_BESS_DISCHARGE",
                    BessPcsMode.ISLANDED_BLACK_START => "WP_SYS_BESS_BLKSTART",
                    _ => null
                };
                var res = _session.SubmitAction(new CommandEnvelope(
                    CommandId: NextCommandId(),
                    IssuedAtTick: snap.Tick,
                    Issuer: CommandIssuer.PLAYER_OPERATOR,
                    TargetEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "BES-001",
                    CommandType: CommandType.SET_BESS_PCS_MODE,
                    Payload: new Dictionary<string, string> { ["mode"] = mode.ToString() },
                    ActionBtnControlId: controlId));
                if (res.IsValid)
                {
                    _errorBessMode = null;
                    _pendingBessMode = mode;
                    _pendingBessIssuedTick = snap.Tick;
                    RefreshElectricalAssets(snap);
                    LastCommandStatus = $"Ordered BESS PCS mode → {FormatBessModeShort(mode)} (switching inverter; SCADA confirmation pending).";
                }
                else
                {
                    _errorBessMode = mode;
                    RefreshElectricalAssets(snap);
                    LastCommandStatus = res.RejectionReason ?? "BESS command rejected.";
                }
            }
        }, p => p is string rawMode && Enum.TryParse<BessPcsMode>(rawMode, true, out var parsedMode)
            ? (parsedMode == BessPcsMode.ISLANDED_BLACK_START
                ? CanCommandBess
                : (parsedMode is BessPcsMode.IDLE or BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT
                    ? CanCommandBessEmergencyCapableModes
                    : CanCommandBessNormalModes))
            : CanCommandBess);

        EmergencyStopTurbineCommand = new RelayCommand(_ => ExecuteUnitEmergencyStop(), _ => CanEmergencyStopSelectedUnit);
        PlantEmergencyStopCommand = new RelayCommand(_ => ExecutePlantEmergencyStop(), _ => CanPlantEmergencyStop);

        RestartTurbineCommand = new RelayCommand(
            _ => DispatchUnitCommand(CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>(), $"Restart issued for {_selectedTurbineId}"),
            _ => CanRestartSelectedUnit);

        RebootControllerCommand = new RelayCommand(
            _ => DispatchUnitCommand(CommandType.REBOOT_TURBINE_CONTROLLER, new Dictionary<string, string>(), $"PLC controller reboot issued for {_selectedTurbineId}"),
            _ => CanRebootSelectedPlc);

        DispatchWorkOrderCommand = new RelayCommand(_ =>
        {
            DispatchWorkCommand(CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = SelectedWorkSubsystem.ToString(),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["schedulingMode"] = SelectedWorkMode.ToString()
            }, $"Dispatched {SelectedWorkMode} repair on {_selectedTurbineId} ({SelectedWorkSubsystem})");
        });

        BookInspectionCommand = new RelayCommand(_ =>
        {
            DispatchWorkCommand(CommandType.BOOK_INSPECTION_SERVICE, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.LONGEVITY_INSPECTION),
                ["schedulingMode"] = nameof(WorkSchedulingMode.PLANNED_WINDOW)
            }, $"Booked nacelle/CMS inspection on {_selectedTurbineId}");
        });

        AcknowledgeAllAlarmsCommand = new RelayCommand(_ =>
        {
            var res = _session.SubmitCommand(new CommandEnvelope(
                CommandId: NextCommandId(),
                IssuedAtTick: _session.CurrentSnapshot.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: null,
                CommandType: CommandType.ACKNOWLEDGE_ALARM,
                Payload: new Dictionary<string, string>()));
            SelectedAlarm = null;
            if (res.IsValid)
            {
                _audioService?.NotifyAlarmsAcknowledged(null);
            }
            LastCommandStatus = res.IsValid ? "All active alarms acknowledged and moved to Alarms History." : (res.RejectionReason ?? "Command rejected.");
        });

        AcknowledgeVisibleAlarmsCommand = new RelayCommand(
            _ => ExecuteAcknowledgeVisibleAlarms(),
            _ => GetVisibleAlarmItems().Count > 0);

        AcknowledgeSelectedAlarmCommand = new RelayCommand(_ =>
        {
            if (SelectedAlarm is null) return;
            string code = SelectedAlarm.AlarmCodeDisplay;
            string eventId = SelectedAlarm.EventId;
            var res = _session.SubmitCommand(new CommandEnvelope(
                CommandId: NextCommandId(),
                IssuedAtTick: _session.CurrentSnapshot.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: null,
                CommandType: CommandType.ACKNOWLEDGE_ALARM,
                Payload: new Dictionary<string, string> { ["eventId"] = eventId }));
            SelectedAlarm = null;
            if (res.IsValid)
            {
                _audioService?.NotifyAlarmsAcknowledged([eventId]);
            }
            LastCommandStatus = res.IsValid ? $"Acknowledged alarm {code} (moved to Alarms History)." : (res.RejectionReason ?? "Command rejected.");
        });

        SilenceAlarmsCommand = new RelayCommand(_ =>
        {
            if (_audioService is null) return;
            _audioService.SilenceActiveHorns();
            LastCommandStatus = "Silenced active SCADA alarm horns (alarms remain listed; new alarms will still ring).";
        });

        ToggleAudioMuteCommand = new RelayCommand(_ =>
        {
            if (_audioService is null) return;
            _audioService.ToggleIncidentMute();
            LastCommandStatus = _audioService.IsIncidentMuted
                ? "Alarm mute ENGAGED (Ctrl+M). Channel A tones held silent."
                : "Alarm audio RESTORED (Ctrl+M). SCADA annunciator active.";
        });

        CloseAlarmDetailCommand = new RelayCommand(_ => SelectedAlarm = null);
        ToggleAlarmBucketFilterCommand = new RelayCommand(p =>
        {
            if (p is string bucket && !string.IsNullOrWhiteSpace(bucket))
            {
                ToggleAlarmBucketFilter(bucket);
            }
        });
        ClearAlarmBucketFiltersCommand = new RelayCommand(_ => ClearAlarmBucketFilters());

        SelectImpactedUnitCommand = new RelayCommand(_ =>
        {
            if (!string.IsNullOrWhiteSpace(SelectedAlarm?.TargetTurbineId))
            {
                string targetId = SelectedAlarm.TargetTurbineId;
                SelectTurbineById(targetId);
                LastCommandStatus = $"Selected impacted unit {targetId} from alarm {SelectedAlarm.AlarmCodeDisplay} and opened Turbine Detail.";
                OpenTurbineDetailRequested?.Invoke(targetId);
            }
        });

        DebugSetWeatherCommand = new RelayCommand(p =>
        {
            if (p is not string preset) return;
            var res = _session.SubmitCommand(new CommandEnvelope(
                CommandId: NextCommandId(),
                IssuedAtTick: _session.CurrentSnapshot.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.WEATHER_SITE,
                TargetEntityId: null,
                CommandType: CommandType.DEBUG_SET_WEATHER,
                Payload: new Dictionary<string, string> { ["preset"] = preset }));
            LastCommandStatus = res.IsValid ? $"[DEBUG] Weather preset '{preset}' dispatched." : (res.RejectionReason ?? "Rejected.");
        });

        DebugInjectFaultCommand = new RelayCommand(p =>
        {
            if (p is not string faultType) return;
            DispatchUnitCommand(CommandType.DEBUG_INJECT_TURBINE_FAULT, new Dictionary<string, string>
            {
                ["faultType"] = faultType
            }, $"[DEBUG] Injected '{faultType}' on {_selectedTurbineId}.");
        });

        DebugClearUnitFaultsCommand = new RelayCommand(p =>
        {
            bool allUnits = string.Equals(p as string, "ALL", StringComparison.OrdinalIgnoreCase);
            var res = _session.SubmitCommand(new CommandEnvelope(
                CommandId: NextCommandId(),
                IssuedAtTick: _session.CurrentSnapshot.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: allUnits ? null : _selectedTurbineId,
                CommandType: CommandType.DEBUG_CLEAR_TURBINE_FAULTS,
                Payload: new Dictionary<string, string>()));
            LastCommandStatus = res.IsValid
                ? (allUnits ? "[DEBUG] Cleared all turbine faults & restored 100% health." : $"[DEBUG] Cleared faults & restored 100% health on {_selectedTurbineId}.")
                : (res.RejectionReason ?? "Rejected.");
        });

        ToggleWatchSensorCommand = new RelayCommand(p =>
        {
            if (p is string sensorId && !string.IsNullOrWhiteSpace(sensorId))
            {
                bool next = !_session.IsSensorWatched(sensorId);
                _session.SetSensorWatched(sensorId, next);
                var snap = _session.CurrentSnapshot;
                RefreshScadaSensors(snap);
                RefreshWatchlist(snap);
                LastCommandStatus = next
                    ? $"Added sensor '{sensorId}' to Watchlist."
                    : $"Removed sensor '{sensorId}' from Watchlist.";
            }
        });

        RemoveWatchlistEntryCommand = new RelayCommand(p =>
        {
            if (p is string entryId && !string.IsNullOrWhiteSpace(entryId))
            {
                if (_session.RemoveWatchlistEntry(entryId))
                {
                    var snap = _session.CurrentSnapshot;
                    RefreshScadaSensors(snap);
                    RefreshWatchlist(snap);
                    LastCommandStatus = "Removed item from Watchlist.";
                }
            }
        });

        ClearSensorsFilterCommand = new RelayCommand(
            _ => SensorsFilterText = string.Empty,
            _ => !string.IsNullOrEmpty(SensorsFilterText));

        ClearWorkOrdersFilterCommand = new RelayCommand(
            _ => WorkOrdersFilterText = string.Empty,
            _ => !string.IsNullOrEmpty(WorkOrdersFilterText));

        ClearInspectionsFilterCommand = new RelayCommand(
            _ => InspectionsFilterText = string.Empty,
            _ => !string.IsNullOrEmpty(InspectionsFilterText));

        ResetSensorsFiltersCommand = new RelayCommand(
            _ => ResetAllSensorFilters(),
            _ => HasActiveSensorFilters);

        InitializeCollectionViews();
        _ownerDispatcher = UiDispatcher.CaptureOwner(
            ActiveAlarmsView,
            ScadaSensorsView,
            OperationalLogView,
            WorkOrdersView,
            AcknowledgedAlarmsView,
            InspectionsView);
        UpdateSpeedHighlight();
        _audioService?.SetSimulationPaused(_session.IsPaused || _session.SpeedMultiplier <= 0);
        ApplySnapshot(session.CurrentSnapshot);
    }

    public bool IsDebugUiEnabled => _session.DebugUiEnabled;
    public Visibility DebugUiVisibility => _session.DebugUiEnabled ? Visibility.Visible : Visibility.Collapsed;
    public Action<AlarmEntityLinkRequest>? OpenAlarmEntityRequested { get; set; }
    public Func<string, double, bool>? ConfirmUnitEmergencyStop { get; set; }
    public Func<int, double, bool>? ConfirmPlantEmergencyStop { get; set; }
    public Func<FleetSupervisoryConfirmRequest, bool>? ConfirmFleetEmergencyStop { get; set; }
    public Func<string, bool>? ConfirmRemoveLoto { get; set; }
    public Func<string, bool>? ConfirmRemoveElectricalLoto { get; set; }
    public Action<string>? OpenTurbineDetailRequested { get; set; }

    public void NotifySpeedAutoResetTo1x(EventEnvelope triggerAlarm)
    {
        _wasAutoSlowedTo1x = true;
        SpeedStatusDisplay = "1X LIVE (ALERT)";
        UpdateSpeedHighlight();
        string code = string.IsNullOrWhiteSpace(triggerAlarm.AlarmCode) ? "ALERT" : triggerAlarm.AlarmCode;
        LastCommandStatus = $"Auto-set speed to 1X due to {triggerAlarm.Severity} alert [{code}]: {triggerAlarm.Summary}";
    }

    public void TogglePauseResume()
    {
        int nextSpeed = _session.IsPaused || _session.SpeedMultiplier == 0 ? 1 : 0;
        SetSpeedCommand.Execute(nextSpeed.ToString());
    }

    /// <summary>
    /// Synchronizes speed/pause button highlights and status text immediately with the session host
    /// (e.g., when boot hydration or the UI walkthrough pauses/resumes between 1X ticks).
    /// </summary>
    public void SyncPlaybackState()
    {
        bool isPaused = _session.IsPaused || _session.SpeedMultiplier <= 0;
        _audioService?.SetSimulationPaused(isPaused);
        if (isPaused)
        {
            if (!SpeedStatusDisplay.StartsWith("PAUSED", StringComparison.Ordinal))
            {
                SpeedStatusDisplay = "PAUSED";
            }
        }
        else if (!_wasAutoSlowedTo1x || _session.SpeedMultiplier != 1)
        {
            _wasAutoSlowedTo1x = false;
            SpeedStatusDisplay = $"{_session.SpeedMultiplier}X LIVE";
        }
        UpdateSpeedHighlight();
    }

    public RelayCommand SetSpeedCommand { get; }
    public RelayCommand DerateTurbineCommand { get; }
    public RelayCommand ParkTurbineCommand { get; }
    public RelayCommand ToggleLotoCommand { get; }
    public RelayCommand ToggleSystemBreakerCommand { get; }
    public RelayCommand SetBessModeCommand { get; }
    public RelayCommand EmergencyStopTurbineCommand { get; }
    public RelayCommand PlantEmergencyStopCommand { get; }
    public RelayCommand RestartTurbineCommand { get; }
    public RelayCommand RebootControllerCommand { get; }
    public RelayCommand DispatchWorkOrderCommand { get; }
    public RelayCommand BookInspectionCommand { get; }
    public RelayCommand AcknowledgeAllAlarmsCommand { get; }
    public RelayCommand AcknowledgeVisibleAlarmsCommand { get; }
    public RelayCommand AcknowledgeSelectedAlarmCommand { get; }
    public RelayCommand SilenceAlarmsCommand { get; }
    public RelayCommand ToggleAudioMuteCommand { get; }

    public string SilenceHornButtonLabel =>
        _audioService is { HasActiveUnsilencedHorn: true, IsIncidentMuted: false } ? "SILENCE HORN! (F9)" : "SILENCE HORN (F9)";

    public bool IsAudioMuted => _audioService?.IsIncidentMuted == true;

    public Brush SilenceHornBorderBrush =>
        _audioService is { HasActiveUnsilencedHorn: true, IsIncidentMuted: false } ? CriticalBrush : NeutralRowBorderBrush;

    public Brush SilenceHornForegroundBrush =>
        _audioService is { HasActiveUnsilencedHorn: true, IsIncidentMuted: false } ? CriticalTickBrush : WhiteBrush;

    public string AudioMuteButtonLabel =>
        _audioService?.IsIncidentMuted == true ? "AUDIO: MUTED" : "MUTE ALARMS";

    public Brush AudioMuteBorderBrush =>
        _audioService?.IsIncidentMuted == true ? WarningBrush : NeutralRowBorderBrush;

    public Brush AudioMuteForegroundBrush =>
        _audioService?.IsIncidentMuted == true ? WarningBrush : WhiteBrush;
    public RelayCommand CloseAlarmDetailCommand { get; }
    public RelayCommand ToggleAlarmBucketFilterCommand { get; }
    public RelayCommand ClearAlarmBucketFiltersCommand { get; }
    public RelayCommand SelectImpactedUnitCommand { get; }
    public RelayCommand DebugSetWeatherCommand { get; }
    public RelayCommand DebugInjectFaultCommand { get; }
    public RelayCommand DebugClearUnitFaultsCommand { get; }
    public RelayCommand ToggleWatchSensorCommand { get; }
    public RelayCommand RemoveWatchlistEntryCommand { get; }
    public RelayCommand ClearSensorsFilterCommand { get; }
    public RelayCommand ClearWorkOrdersFilterCommand { get; }
    public RelayCommand ClearInspectionsFilterCommand { get; }
    public RelayCommand ResetSensorsFiltersCommand { get; }

    public string SelectedTurbineId
    {
        get => _selectedTurbineId;
        set
        {
            if (SetProperty(ref _selectedTurbineId, value))
            {
                RefreshSelectedTurbineDetails(_session.CurrentSnapshot);
            }
        }
    }

    public TurbineRowItem? SelectedTurbine
    {
        get => _selectedTurbine;
        set
        {
            if (SetProperty(ref _selectedTurbine, value) && value is not null)
            {
                SelectedTurbineId = value.TurbineId;
            }
        }
    }

    public AlarmRowItem? SelectedAlarm
    {
        get => _selectedAlarm;
        set
        {
            if (SetProperty(ref _selectedAlarm, value))
            {
                _selectedAlarmId = value?.EventId;
                if (value is not null)
                {
                    _readAlarmEventIds.Add(value.EventId);
                    value.MarkRead();
                    RefreshAlarmCounts();
                }
                OnPropertyChanged(nameof(AlarmDetailVisibility));
                OnPropertyChanged(nameof(SelectedAlarmHasUnitVisibility));
            }
        }
    }

    public Visibility AlarmDetailVisibility => _selectedAlarm is not null ? Visibility.Visible : Visibility.Collapsed;
    public Visibility SelectedAlarmHasUnitVisibility => !string.IsNullOrWhiteSpace(_selectedAlarm?.TargetTurbineId) ? Visibility.Visible : Visibility.Collapsed;

    public WorkOrderSubsystem SelectedWorkSubsystem
    {
        get => _selectedWorkSubsystem;
        set => SetProperty(ref _selectedWorkSubsystem, value);
    }

    public WorkSchedulingMode SelectedWorkMode
    {
        get => _selectedWorkMode;
        set => SetProperty(ref _selectedWorkMode, value);
    }

    public bool IsStandbyMode => _session.IsStandbyMode;
    public string TickDisplay { get => _tickDisplay; private set => SetProperty(ref _tickDisplay, value); }
    public string WindDisplay { get => _windDisplay; private set => SetProperty(ref _windDisplay, value); }
    public string WeatherSummaryDisplay { get => _weatherSummaryDisplay; private set => SetProperty(ref _weatherSummaryDisplay, value); }
    public string RainDisplay { get => _rainDisplay; private set => SetProperty(ref _rainDisplay, value); }
    public Brush RainBrush { get => _rainBrush; private set => SetProperty(ref _rainBrush, value); }
    public string PoiDisplay { get => _poiDisplay; private set => SetProperty(ref _poiDisplay, value); }
    public string MarketKpiSummaryDisplay { get => _marketKpiSummaryDisplay; private set => SetProperty(ref _marketKpiSummaryDisplay, value); }
    public string MarketCurtailmentStatusDisplay { get => _marketCurtailmentStatusDisplay; private set => SetProperty(ref _marketCurtailmentStatusDisplay, value); }
    public Brush MarketCurtailmentBrush { get => _marketCurtailmentBrush; private set => SetProperty(ref _marketCurtailmentBrush, value); }
    public string MarketMaintenanceHintDisplay { get => _marketMaintenanceHintDisplay; private set => SetProperty(ref _marketMaintenanceHintDisplay, value); }
    public string CashDisplay { get => _cashDisplay; private set => SetProperty(ref _cashDisplay, value); }
    public string AvailabilityDisplay { get => _availabilityDisplay; private set => SetProperty(ref _availabilityDisplay, value); }
    public string WatchdogDisplay { get => _watchdogDisplay; private set => SetProperty(ref _watchdogDisplay, value); }
    public Brush WatchdogBrush { get => _watchdogBrush; private set => SetProperty(ref _watchdogBrush, value); }
    public string SpeedStatusDisplay { get => _speedStatusDisplay; private set => SetProperty(ref _speedStatusDisplay, value); }
    public string LastCommandStatus
    {
        get => _lastCommandStatus;
        private set
        {
            if (SetProperty(ref _lastCommandStatus, value))
            {
                OnPropertyChanged(nameof(FooterStatusOrHintDisplay));
            }
        }
    }

    public string FooterStatusOrHintDisplay =>
        !string.IsNullOrWhiteSpace(_contextualHintText) ? _contextualHintText! : _lastCommandStatus;

    public void SetContextualHint(string? hint)
    {
        string? normalized = string.IsNullOrWhiteSpace(hint) ? null : hint.Trim();
        if (!string.Equals(_contextualHintText, normalized, StringComparison.Ordinal))
        {
            _contextualHintText = normalized;
            OnPropertyChanged(nameof(FooterStatusOrHintDisplay));
        }
    }

    public bool ThemeDarkChecked => ScadaThemeManager.CurrentMode == UiThemeMode.GraphiteDark;
    public bool ThemeLightChecked => ScadaThemeManager.CurrentMode == UiThemeMode.WinCcLight;

    public int CritAlarmCount { get => _critAlarmCount; private set => SetProperty(ref _critAlarmCount, value); }
    public int WarnAlarmCount { get => _warnAlarmCount; private set => SetProperty(ref _warnAlarmCount, value); }
    public int AdvAlarmCount { get => _advAlarmCount; private set => SetProperty(ref _advAlarmCount, value); }
    public int InfoAlarmCount { get => _infoAlarmCount; private set => SetProperty(ref _infoAlarmCount, value); }
    public int LotoAlarmCount { get => _lotoAlarmCount; private set => SetProperty(ref _lotoAlarmCount, value); }
    public string AlarmsHeaderCountDisplay { get => _alarmsHeaderCountDisplay; private set => SetProperty(ref _alarmsHeaderCountDisplay, value); }
    public string AckVisibleAlarmsButtonLabel { get => _ackVisibleAlarmsButtonLabel; private set => SetProperty(ref _ackVisibleAlarmsButtonLabel, value); }

    private bool MatchesActiveAlarmBuckets(AlarmRowItem alarm) =>
        _selectedAlarmBuckets.Count == 0 || _selectedAlarmBuckets.Contains(ClassifyAlarmCounterBucket(alarm));

    private List<AlarmRowItem> GetVisibleAlarmItems()
    {
        lock (_collectionSync)
        {
            return ActiveAlarms.Where(MatchesActiveAlarmBuckets).ToList();
        }
    }

    private void RefreshAckVisibleButtonState()
    {
        int visibleCount = GetVisibleAlarmItems().Count;
        AckVisibleAlarmsButtonLabel = visibleCount > 0
            ? $"ACK VISIBLE ALARMS ({visibleCount})"
            : "ACK VISIBLE ALARMS";
        if (UiDispatcher.IsOnOwnerThread(_ownerDispatcher))
        {
            AcknowledgeVisibleAlarmsCommand?.RaiseCanExecuteChanged();
        }
        else
        {
            UiDispatcher.Marshal(
                _ownerDispatcher,
                () => AcknowledgeVisibleAlarmsCommand?.RaiseCanExecuteChanged(),
                () => _disposed);
        }
    }

    private void ExecuteAcknowledgeVisibleAlarms()
    {
        var visible = GetVisibleAlarmItems();
        if (visible.Count == 0)
        {
            return;
        }

        var visibleIds = visible.Select(static a => a.EventId).ToList();
        int totalActive = ActiveAlarms.Count;
        bool clearingAll = visibleIds.Count >= totalActive && _selectedAlarmBuckets.Count == 0;
        var payload = clearingAll
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { ["eventIds"] = string.Join(",", visibleIds) };

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: null,
            CommandType: CommandType.ACKNOWLEDGE_ALARM,
            Payload: payload));
        if (!res.IsValid)
        {
            LastCommandStatus = res.RejectionReason ?? "Command rejected.";
            return;
        }

        var ackSet = visibleIds.ToHashSet(StringComparer.Ordinal);
        if (SelectedAlarm is not null && ackSet.Contains(SelectedAlarm.EventId))
        {
            SelectedAlarm = null;
        }

        _audioService?.NotifyAlarmsAcknowledged(clearingAll ? null : visibleIds);
        int hiddenRemaining = Math.Max(0, totalActive - visibleIds.Count);
        LastCommandStatus = hiddenRemaining > 0
            ? $"Acknowledged {visibleIds.Count} visible alarm(s) ({hiddenRemaining} hidden active alarm(s) remain)."
            : $"Acknowledged {visibleIds.Count} visible alarm(s) (moved to Alarms History).";
    }

    /// <summary>
    /// Acknowledges the currently selected SCADA alarm and advances selection to the next visible
    /// alarm below it (or the new bottom row if acknowledging the last visible alarm).
    /// </summary>
    public bool TryAcknowledgeSelectedAlarmAndAdvance()
    {
        var current = SelectedAlarm;
        if (current is null)
        {
            return false;
        }

        var visible = GetVisibleAlarmItems();
        int idx = visible.IndexOf(current);
        string? nextEventId = null;
        if (idx >= 0 && idx + 1 < visible.Count)
        {
            nextEventId = visible[idx + 1].EventId;
        }
        else if (idx > 0)
        {
            nextEventId = visible[idx - 1].EventId;
        }

        string code = current.AlarmCodeDisplay;
        string eventId = current.EventId;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: null,
            CommandType: CommandType.ACKNOWLEDGE_ALARM,
            Payload: new Dictionary<string, string> { ["eventId"] = eventId }));
        if (!res.IsValid)
        {
            LastCommandStatus = res.RejectionReason ?? "Command rejected.";
            return false;
        }

        _audioService?.NotifyAlarmsAcknowledged([eventId]);

        AlarmRowItem? nextSelection = null;
        if (nextEventId is not null)
        {
            nextSelection = GetVisibleAlarmItems()
                .FirstOrDefault(a => string.Equals(a.EventId, nextEventId, StringComparison.Ordinal));
        }

        SelectedAlarm = nextSelection;
        LastCommandStatus = $"Acknowledged alarm {code} (moved to Alarms History).";
        return true;
    }

    public bool IsCritAlarmFilterActive => _selectedAlarmBuckets.Contains("CRIT");
    public bool IsWarnAlarmFilterActive => _selectedAlarmBuckets.Contains("WARN");
    public bool IsAdvAlarmFilterActive => _selectedAlarmBuckets.Contains("ADV");
    public bool IsInfoAlarmFilterActive => _selectedAlarmBuckets.Contains("INFO");
    public bool IsLotoAlarmFilterActive => _selectedAlarmBuckets.Contains("LOTO");
    public bool HasAlarmBucketFilter => _selectedAlarmBuckets.Count > 0;

    public static string ClassifyAlarmCounterBucket(AlarmRowItem item)
    {
        if (item.Card.IsLoto) return "LOTO";
        return item.RawEvent.Severity switch
        {
            AlarmSeverity.EMERGENCY or AlarmSeverity.CRITICAL => "CRIT",
            AlarmSeverity.WARNING => "WARN",
            AlarmSeverity.ADVISORY => "ADV",
            _ => "INFO"
        };
    }

    public void ToggleAlarmBucketFilter(string bucket)
    {
        string normalized = bucket.Trim().ToUpperInvariant();
        if (normalized is not ("CRIT" or "WARN" or "ADV" or "INFO" or "LOTO")) return;
        if (!_selectedAlarmBuckets.Remove(normalized))
        {
            _selectedAlarmBuckets.Add(normalized);
        }
        NotifyAlarmBucketFiltersChanged();
    }

    public void ClearAlarmBucketFilters()
    {
        if (_selectedAlarmBuckets.Count == 0) return;
        _selectedAlarmBuckets.Clear();
        NotifyAlarmBucketFiltersChanged();
    }

    private void NotifyAlarmBucketFiltersChanged()
    {
        OnPropertyChanged(nameof(IsCritAlarmFilterActive));
        OnPropertyChanged(nameof(IsWarnAlarmFilterActive));
        OnPropertyChanged(nameof(IsAdvAlarmFilterActive));
        OnPropertyChanged(nameof(IsInfoAlarmFilterActive));
        OnPropertyChanged(nameof(IsLotoAlarmFilterActive));
        OnPropertyChanged(nameof(HasAlarmBucketFilter));
        UiDispatcher.Marshal(_ownerDispatcher, () =>
        {
            lock (_collectionSync)
            {
                ActiveAlarmsView?.Refresh();
            }
            RefreshAckVisibleButtonState();
        }, () => _disposed);
    }

    public string CrewReadyDisplay { get => _crewReadyDisplay; private set => SetProperty(ref _crewReadyDisplay, value); }
    public string CrewStaminaSubDisplay { get => _crewStaminaSubDisplay; private set => SetProperty(ref _crewStaminaSubDisplay, value); }
    public string OpenWorkOrderCountDisplay { get => _openWorkOrderCountDisplay; private set => SetProperty(ref _openWorkOrderCountDisplay, value); }
    public string OpenWorkOrderSubDisplay { get => _openWorkOrderSubDisplay; private set => SetProperty(ref _openWorkOrderSubDisplay, value); }

    public string SwitchyardPoiDisplay { get => _switchyardPoiDisplay; private set => SetProperty(ref _switchyardPoiDisplay, value); }
    public string SwitchyardPoiSubDisplay { get => _switchyardPoiSubDisplay; private set => SetProperty(ref _switchyardPoiSubDisplay, value); }
    public Brush SwitchyardPoiBrush { get => _switchyardPoiBrush; private set => SetProperty(ref _switchyardPoiBrush, value); }
    public string SwitchyardAuxDisplay { get => _switchyardAuxDisplay; private set => SetProperty(ref _switchyardAuxDisplay, value); }
    public string SwitchyardAuxSubDisplay { get => _switchyardAuxSubDisplay; private set => SetProperty(ref _switchyardAuxSubDisplay, value); }
    public Brush SwitchyardAuxBrush { get => _switchyardAuxBrush; private set => SetProperty(ref _switchyardAuxBrush, value); }
    public string RightPanelBessEnergyDisplay { get => _rightPanelBessEnergyDisplay; private set => SetProperty(ref _rightPanelBessEnergyDisplay, value); }
    public string RightPanelBessEnergySubDisplay { get => _rightPanelBessEnergySubDisplay; private set => SetProperty(ref _rightPanelBessEnergySubDisplay, value); }
    public Brush RightPanelBessEnergyBrush { get => _rightPanelBessEnergyBrush; private set => SetProperty(ref _rightPanelBessEnergyBrush, value); }
    public string RightPanelBessRateDisplay { get => _rightPanelBessRateDisplay; private set => SetProperty(ref _rightPanelBessRateDisplay, value); }
    public string RightPanelBessRateSubDisplay { get => _rightPanelBessRateSubDisplay; private set => SetProperty(ref _rightPanelBessRateSubDisplay, value); }
    public Brush RightPanelBessRateBrush { get => _rightPanelBessRateBrush; private set => SetProperty(ref _rightPanelBessRateBrush, value); }

    public string PostureShortLabel => _session.IsStandbyMode
        ? "STANDBY"
        : (TopPlantStatusSeverity == ScadaStatusSeverity.Critical
            ? "ALARM ACTIVE"
            : (TopPlantStatusSeverity == ScadaStatusSeverity.Warning
                ? "ADVISORY"
                : (_session.IsPaused || _session.SpeedMultiplier <= 0 ? "PAUSED" : "SYSTEM READY")));

    public Brush PostureDotBrush => _session.IsStandbyMode
        ? OfflineBrush
        : (TopPlantStatusSeverity == ScadaStatusSeverity.Critical
            ? CriticalBrush
            : (TopPlantStatusSeverity == ScadaStatusSeverity.Warning
                ? WarningBrush
                : (_session.IsPaused || _session.SpeedMultiplier <= 0 ? InfoAccentBrush : NominalBrush)));

    private void OnPlantNameChanged(string newName) =>
        UiDispatcher.Marshal(_ownerDispatcher, () => MapTitle = newName, () => _disposed);

    private void OnThemeChanged(UiThemeMode _) =>
        UiDispatcher.Marshal(_ownerDispatcher, RefreshThemeProperties, () => _disposed);

    public void RefreshThemeProperties()
    {
        if (_disposed) return;
        OnPropertyChanged(nameof(ThemeDarkChecked));
        OnPropertyChanged(nameof(ThemeLightChecked));
        OnPropertyChanged(nameof(PostureDotBrush));
        UpdateSpeedHighlight();
        RefreshAudioButtonStatesCore();
        if (_lastAppliedSnapshot is not null)
        {
            lock (_collectionSync)
            {
                // Preserve the operator's currently selected alarm across theme-palette rebuilds.
                string? prevSelectedAlarmId = _selectedAlarmId;
                ActiveAlarms.Clear();
                if (!_isMatrixTabVisible)
                {
                    _matrixRefreshDeferred = true;
                }
                ApplySnapshot(_lastAppliedSnapshot);
                if (!string.IsNullOrWhiteSpace(prevSelectedAlarmId))
                {
                    SelectedAlarm = ActiveAlarms.FirstOrDefault(a => string.Equals(a.EventId, prevSelectedAlarmId, StringComparison.OrdinalIgnoreCase));
                }
            }
        }
    }
    public string SelectedTurbineClueSummary { get => _selectedTurbineClueSummary; private set => SetProperty(ref _selectedTurbineClueSummary, value); }
    public string SelectedStateDisplay { get => _selectedStateDisplay; private set => SetProperty(ref _selectedStateDisplay, value); }
    public Brush SelectedStateBrush { get => _selectedStateBrush; private set => SetProperty(ref _selectedStateBrush, value); }
    public string SelectedPowerHealthDisplay { get => _selectedPowerHealthDisplay; private set => SetProperty(ref _selectedPowerHealthDisplay, value); }
    public string SelectedExposureDisplay { get => _selectedExposureDisplay; private set => SetProperty(ref _selectedExposureDisplay, value); }
    public Brush SelectedExposureBrush { get => _selectedExposureBrush; private set => SetProperty(ref _selectedExposureBrush, value); }
    public string SelectedStatusBadge { get => _selectedStatusBadge; private set => SetProperty(ref _selectedStatusBadge, value); }
    public string SelectedStatusDetailText { get => _selectedStatusDetailText; private set => SetProperty(ref _selectedStatusDetailText, value); }
    public Brush SelectedStatusBannerBrush { get => _selectedStatusBannerBrush; private set => SetProperty(ref _selectedStatusBannerBrush, value); }
    public Brush SelectedStatusBadgeBg { get => _selectedStatusBadgeBg; private set => SetProperty(ref _selectedStatusBadgeBg, value); }
    public string SelectedOilTitleDisplay { get => _selectedOilTitleDisplay; private set => SetProperty(ref _selectedOilTitleDisplay, value); }
    public double SelectedOilLevelPct { get => _selectedOilLevelPct; private set => SetProperty(ref _selectedOilLevelPct, value); }
    public string SelectedOilDetailDisplay { get => _selectedOilDetailDisplay; private set => SetProperty(ref _selectedOilDetailDisplay, value); }
    public Brush SelectedOilBrush { get => _selectedOilBrush; private set => SetProperty(ref _selectedOilBrush, value); }
    public string SelectedComponentTempsDisplay { get => _selectedComponentTempsDisplay; private set => SetProperty(ref _selectedComponentTempsDisplay, value); }
    public string SelectedProtectionDisplay { get => _selectedProtectionDisplay; private set => SetProperty(ref _selectedProtectionDisplay, value); }
    public string SelectedSealDisplay { get => _selectedSealDisplay; private set => SetProperty(ref _selectedSealDisplay, value); }
    public string SelectedLastServiceDisplay { get => _selectedLastServiceDisplay; private set => SetProperty(ref _selectedLastServiceDisplay, value); }
    public string SelectedHazardText { get => _selectedHazardText; private set => SetProperty(ref _selectedHazardText, value); }
    public Visibility SelectedHazardVisibility { get => _selectedHazardVisibility; private set => SetProperty(ref _selectedHazardVisibility, value); }
    public Brush SelectedHazardBgBrush { get => _selectedHazardBgBrush; private set => SetProperty(ref _selectedHazardBgBrush, value); }
    public Brush SelectedHazardBorderBrush { get => _selectedHazardBorderBrush; private set => SetProperty(ref _selectedHazardBorderBrush, value); }
    public Brush SelectedTelemetryBoxBackground { get => _selectedTelemetryBoxBackground; private set => SetProperty(ref _selectedTelemetryBoxBackground, value); }
    public Brush SelectedTelemetryBoxBorderBrush { get => _selectedTelemetryBoxBorderBrush; private set => SetProperty(ref _selectedTelemetryBoxBorderBrush, value); }

    // Redesigned WP-DETAIL-CARD properties (BL-084)
    public string SelectedTurbineHeaderPrefix { get => _selectedTurbineHeaderPrefix; private set => SetProperty(ref _selectedTurbineHeaderPrefix, value); }
    public string SelectedTurbineHeaderName { get => _selectedTurbineHeaderName; private set => SetProperty(ref _selectedTurbineHeaderName, value); }
    public string SelectedUnitAlarmBadgeText { get => _selectedUnitAlarmBadgeText; private set => SetProperty(ref _selectedUnitAlarmBadgeText, value); }
    public Visibility SelectedUnitAlarmBadgeVisibility { get => _selectedUnitAlarmBadgeVisibility; private set => SetProperty(ref _selectedUnitAlarmBadgeVisibility, value); }
    public Brush SelectedUnitAlarmBadgeBrush { get => _selectedUnitAlarmBadgeBrush; private set => SetProperty(ref _selectedUnitAlarmBadgeBrush, value); }
    public string SelectedActivePowerNumber { get => _selectedActivePowerNumber; private set => SetProperty(ref _selectedActivePowerNumber, value); }
    public string SelectedRatedPowerSuffix { get => _selectedRatedPowerSuffix; private set => SetProperty(ref _selectedRatedPowerSuffix, value); }
    public Brush SelectedActivePowerBrush { get => _selectedActivePowerBrush; private set => SetProperty(ref _selectedActivePowerBrush, value); }
    public string SelectedOutputPctLabel { get => _selectedOutputPctLabel; private set => SetProperty(ref _selectedOutputPctLabel, value); }
    public Brush SelectedOutputPctBrush { get => _selectedOutputPctBrush; private set => SetProperty(ref _selectedOutputPctBrush, value); }
    public double SelectedOutputBarPct { get => _selectedOutputBarPct; private set => SetProperty(ref _selectedOutputBarPct, value); }
    public Brush SelectedOutputBarBrush { get => _selectedOutputBarBrush; private set => SetProperty(ref _selectedOutputBarBrush, value); }
    public bool IsSelectedTransitionExecuting { get => _isSelectedTransitionExecuting; private set => SetProperty(ref _isSelectedTransitionExecuting, value); }
    public string SelectedLocalWindDisplay { get => _selectedLocalWindDisplay; private set => SetProperty(ref _selectedLocalWindDisplay, value); }
    public string SelectedRotorRpmDisplay { get => _selectedRotorRpmDisplay; private set => SetProperty(ref _selectedRotorRpmDisplay, value); }
    public string SelectedBladePitchDisplay { get => _selectedBladePitchDisplay; private set => SetProperty(ref _selectedBladePitchDisplay, value); }
    public string SelectedBreakerPillText { get => _selectedBreakerPillText; private set => SetProperty(ref _selectedBreakerPillText, value); }
    public Brush SelectedBreakerPillBg { get => _selectedBreakerPillBg; private set => SetProperty(ref _selectedBreakerPillBg, value); }
    public Brush SelectedBreakerPillBorder { get => _selectedBreakerPillBorder; private set => SetProperty(ref _selectedBreakerPillBorder, value); }
    public Brush SelectedBreakerPillFg { get => _selectedBreakerPillFg; private set => SetProperty(ref _selectedBreakerPillFg, value); }
    public string SelectedLotoPillText { get => _selectedLotoPillText; private set => SetProperty(ref _selectedLotoPillText, value); }
    public Brush SelectedLotoPillBg { get => _selectedLotoPillBg; private set => SetProperty(ref _selectedLotoPillBg, value); }
    public Brush SelectedLotoPillBorder { get => _selectedLotoPillBorder; private set => SetProperty(ref _selectedLotoPillBorder, value); }
    public Brush SelectedLotoPillFg { get => _selectedLotoPillFg; private set => SetProperty(ref _selectedLotoPillFg, value); }
    public string SelectedPlcPillText { get => _selectedPlcPillText; private set => SetProperty(ref _selectedPlcPillText, value); }
    public Brush SelectedPlcPillBg { get => _selectedPlcPillBg; private set => SetProperty(ref _selectedPlcPillBg, value); }
    public Brush SelectedPlcPillBorder { get => _selectedPlcPillBorder; private set => SetProperty(ref _selectedPlcPillBorder, value); }
    public Brush SelectedPlcPillFg { get => _selectedPlcPillFg; private set => SetProperty(ref _selectedPlcPillFg, value); }
    public string PlantCrewSummaryDisplay { get => _plantCrewSummaryDisplay; private set => SetProperty(ref _plantCrewSummaryDisplay, value); }
    public Brush PlantCrewSummaryBrush { get => _plantCrewSummaryBrush; private set => SetProperty(ref _plantCrewSummaryBrush, value); }

    // Expanded Plant-Wide Stats View (above WP-DETAIL-TELEMETRY-BOX)
    public string PlantOverviewBadgeDisplay { get => _plantOverviewBadgeDisplay; private set => SetProperty(ref _plantOverviewBadgeDisplay, value); }
    public Brush PlantOverviewBadgeBrush { get => _plantOverviewBadgeBrush; private set => SetProperty(ref _plantOverviewBadgeBrush, value); }
    public string PlantStatGenValue { get => _plantStatGenValue; private set => SetProperty(ref _plantStatGenValue, value); }
    public string PlantStatGenSub { get => _plantStatGenSub; private set => SetProperty(ref _plantStatGenSub, value); }
    public string PlantStatDemandValue { get => _plantStatDemandValue; private set => SetProperty(ref _plantStatDemandValue, value); }
    public string PlantStatDemandSub { get => _plantStatDemandSub; private set => SetProperty(ref _plantStatDemandSub, value); }
    public string PlantStatMarketValue { get => _plantStatMarketValue; private set => SetProperty(ref _plantStatMarketValue, value); }
    public string PlantStatMarketSub { get => _plantStatMarketSub; private set => SetProperty(ref _plantStatMarketSub, value); }
    public Brush PlantStatMarketBrush { get => _plantStatMarketBrush; private set => SetProperty(ref _plantStatMarketBrush, value); }
    public string PlantStatFleetValue { get => _plantStatFleetValue; private set => SetProperty(ref _plantStatFleetValue, value); }
    public string PlantStatFleetSub { get => _plantStatFleetSub; private set => SetProperty(ref _plantStatFleetSub, value); }
    public Brush PlantStatFleetBrush { get => _plantStatFleetBrush; private set => SetProperty(ref _plantStatFleetBrush, value); }
    public string PlantStatBessValue { get => _plantStatBessValue; private set => SetProperty(ref _plantStatBessValue, value); }
    public string PlantStatBessSub { get => _plantStatBessSub; private set => SetProperty(ref _plantStatBessSub, value); }
    public Brush PlantStatBessBrush { get => _plantStatBessBrush; private set => SetProperty(ref _plantStatBessBrush, value); }
    public string PlantStatWeatherValue { get => _plantStatWeatherValue; private set => SetProperty(ref _plantStatWeatherValue, value); }
    public string PlantStatWeatherSub { get => _plantStatWeatherSub; private set => SetProperty(ref _plantStatWeatherSub, value); }
    public string PlantSwitchyardSummary { get => _plantSwitchyardSummary; private set => SetProperty(ref _plantSwitchyardSummary, value); }
    public Brush PlantSwitchyardBrush { get => _plantSwitchyardBrush; private set => SetProperty(ref _plantSwitchyardBrush, value); }

    // Redesigned Hero KPI & Live Power Balance properties (BL-068)
    public string PlantOverviewFleetBadgeText { get => _plantOverviewFleetBadgeText; private set => SetProperty(ref _plantOverviewFleetBadgeText, value); }
    public string PlantHeroGenNumber { get => _plantHeroGenNumber; private set => SetProperty(ref _plantHeroGenNumber, value); }
    public Brush PlantHeroGenBrush { get => _plantHeroGenBrush; private set => SetProperty(ref _plantHeroGenBrush, value); }
    public Brush PlantHeroGenPipBrush { get => _plantHeroGenPipBrush; private set => SetProperty(ref _plantHeroGenPipBrush, value); }
    public Brush PlantHeroGenBorderBrush { get => _plantHeroGenBorderBrush; private set => SetProperty(ref _plantHeroGenBorderBrush, value); }
    public string PlantHeroDemandNumber { get => _plantHeroDemandNumber; private set => SetProperty(ref _plantHeroDemandNumber, value); }
    public string PlantHeroCashRateText { get => _plantHeroCashRateText; private set => SetProperty(ref _plantHeroCashRateText, value); }
    public Brush PlantHeroCashRateBrush { get => _plantHeroCashRateBrush; private set => SetProperty(ref _plantHeroCashRateBrush, value); }
    public Brush PlantHeroCashBgBrush { get => _plantHeroCashBgBrush; private set => SetProperty(ref _plantHeroCashBgBrush, value); }
    public Brush PlantHeroCashBorderBrush { get => _plantHeroCashBorderBrush; private set => SetProperty(ref _plantHeroCashBorderBrush, value); }
    public Brush PlantHeroCashValueBrush { get => _plantHeroCashValueBrush; private set => SetProperty(ref _plantHeroCashValueBrush, value); }
    public string PlantBalanceHeaderText { get => _plantBalanceHeaderText; private set => SetProperty(ref _plantBalanceHeaderText, value); }
    public string PlantBalanceBadgeText { get => _plantBalanceBadgeText; private set => SetProperty(ref _plantBalanceBadgeText, value); }
    public Brush PlantBalanceBadgeBrush { get => _plantBalanceBadgeBrush; private set => SetProperty(ref _plantBalanceBadgeBrush, value); }
    public string PlantHeroPriceNumber { get => _plantHeroPriceNumber; private set => SetProperty(ref _plantHeroPriceNumber, value); }
    public string PlantHeroPriceTierLabel { get => _plantHeroPriceTierLabel; private set => SetProperty(ref _plantHeroPriceTierLabel, value); }
    public Brush PlantHeroPriceBrush { get => _plantHeroPriceBrush; private set => SetProperty(ref _plantHeroPriceBrush, value); }
    public Brush PlantHeroPriceBorderBrush { get => _plantHeroPriceBorderBrush; private set => SetProperty(ref _plantHeroPriceBorderBrush, value); }
    public string PlantStatusStripText { get => _plantStatusStripText; private set => SetProperty(ref _plantStatusStripText, value); }
    public Brush PlantStatusStripBgBrush { get => _plantStatusStripBgBrush; private set => SetProperty(ref _plantStatusStripBgBrush, value); }
    public Brush PlantStatusStripBorderBrush { get => _plantStatusStripBorderBrush; private set => SetProperty(ref _plantStatusStripBorderBrush, value); }
    public Brush PlantStatusStripFgBrush { get => _plantStatusStripFgBrush; private set => SetProperty(ref _plantStatusStripFgBrush, value); }
    public PowerBalanceMetrics? LatestPowerBalance => _latestPowerBalance;
    public MarketPriceMetrics? LatestMarketPrice => _latestMarketPrice;

    public string SubstationBreakerLabel { get => _substationBreakerLabel; private set => SetProperty(ref _substationBreakerLabel, value); }
    public Brush SubstationBreakerBrush { get => _substationBreakerBrush; private set => SetProperty(ref _substationBreakerBrush, value); }
    public string FeederABreakerLabel { get => _feederABreakerLabel; private set => SetProperty(ref _feederABreakerLabel, value); }
    public Brush FeederABreakerBrush { get => _feederABreakerBrush; private set => SetProperty(ref _feederABreakerBrush, value); }
    public string FeederBBreakerLabel { get => _feederBBreakerLabel; private set => SetProperty(ref _feederBBreakerLabel, value); }
    public Brush FeederBBreakerBrush { get => _feederBBreakerBrush; private set => SetProperty(ref _feederBBreakerBrush, value); }
    public string BessBreakerLabel { get => _bessBreakerLabel; private set => SetProperty(ref _bessBreakerLabel, value); }
    public Brush BessBreakerBrush { get => _bessBreakerBrush; private set => SetProperty(ref _bessBreakerBrush, value); }
    public string BessSystemSummaryDisplay { get => _bessSystemSummaryDisplay; private set => SetProperty(ref _bessSystemSummaryDisplay, value); }
    public Brush BessSystemBrush { get => _bessSystemBrush; private set => SetProperty(ref _bessSystemBrush, value); }
    public string SwitchyardRailSummaryDisplay { get => _switchyardRailSummaryDisplay; private set => SetProperty(ref _switchyardRailSummaryDisplay, value); }
    public Brush SwitchyardRailBrush { get => _switchyardRailBrush; private set => SetProperty(ref _switchyardRailBrush, value); }
    public Brush BessAutoBorder { get => _bessAutoBorder; private set => SetProperty(ref _bessAutoBorder, value); }
    public Brush BessIdleBorder { get => _bessIdleBorder; private set => SetProperty(ref _bessIdleBorder, value); }
    public Brush BessChargeBorder { get => _bessChargeBorder; private set => SetProperty(ref _bessChargeBorder, value); }
    public Brush BessDischargeBorder { get => _bessDischargeBorder; private set => SetProperty(ref _bessDischargeBorder, value); }
    public Brush BessBlackStartBorder { get => _bessBlackStartBorder; private set => SetProperty(ref _bessBlackStartBorder, value); }
    public ActionButtonLifecycleState BessAutoActionState { get => _bessAutoActionState; private set => SetProperty(ref _bessAutoActionState, value); }
    public ActionButtonLifecycleState BessIdleActionState { get => _bessIdleActionState; private set => SetProperty(ref _bessIdleActionState, value); }
    public ActionButtonLifecycleState BessChargeActionState { get => _bessChargeActionState; private set => SetProperty(ref _bessChargeActionState, value); }
    public ActionButtonLifecycleState BessDischargeActionState { get => _bessDischargeActionState; private set => SetProperty(ref _bessDischargeActionState, value); }
    public ActionButtonLifecycleState BessBlackStartActionState { get => _bessBlackStartActionState; private set => SetProperty(ref _bessBlackStartActionState, value); }
    public bool IsBessModeAuto => _bessAutoActionState is ActionButtonLifecycleState.CONFIRMED_SELECTED or ActionButtonLifecycleState.EXECUTING or ActionButtonLifecycleState.QUEUED_PAUSED;
    public bool IsBessModeIdle => _bessIdleActionState is ActionButtonLifecycleState.CONFIRMED_SELECTED or ActionButtonLifecycleState.EXECUTING or ActionButtonLifecycleState.QUEUED_PAUSED;
    public bool IsBessModeCharge => _bessChargeActionState is ActionButtonLifecycleState.CONFIRMED_SELECTED or ActionButtonLifecycleState.EXECUTING or ActionButtonLifecycleState.QUEUED_PAUSED;
    public bool IsBessModeDischarge => _bessDischargeActionState is ActionButtonLifecycleState.CONFIRMED_SELECTED or ActionButtonLifecycleState.EXECUTING or ActionButtonLifecycleState.QUEUED_PAUSED;
    public bool IsBessModeBlackStart => _bessBlackStartActionState is ActionButtonLifecycleState.CONFIRMED_SELECTED or ActionButtonLifecycleState.EXECUTING or ActionButtonLifecycleState.QUEUED_PAUSED;
    public bool CanCommandBess
    {
        get => _canCommandBess;
        private set
        {
            if (SetProperty(ref _canCommandBess, value))
            {
                SetBessModeCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanCommandBessEmergencyCapableModes
    {
        get => _canCommandBessEmergencyCapableModes;
        private set
        {
            if (SetProperty(ref _canCommandBessEmergencyCapableModes, value))
            {
                SetBessModeCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public bool CanCommandBessNormalModes
    {
        get => _canCommandBessNormalModes;
        private set
        {
            if (SetProperty(ref _canCommandBessNormalModes, value))
            {
                SetBessModeCommand.RaiseCanExecuteChanged();
            }
        }
    }
    public string LotoButtonLabel { get => _lotoButtonLabel; private set => SetProperty(ref _lotoButtonLabel, value); }
    public bool CanToggleLoto
    {
        get => _canToggleLoto;
        private set
        {
            if (SetProperty(ref _canToggleLoto, value))
            {
                ToggleLotoCommand.RaiseCanExecuteChanged();
            }
        }
    }
    public bool CanRestartSelectedUnit
    {
        get => _canRestartSelectedUnit;
        private set
        {
            if (SetProperty(ref _canRestartSelectedUnit, value))
            {
                RestartTurbineCommand.RaiseCanExecuteChanged();
            }
        }
    }
    public bool CanParkSelectedUnit { get => _canParkSelectedUnit; private set => SetProperty(ref _canParkSelectedUnit, value); }
    public bool CanRebootSelectedPlc { get => _canRebootSelectedPlc; private set => SetProperty(ref _canRebootSelectedPlc, value); }
    public bool CanEmergencyStopSelectedUnit { get => _canEmergencyStopSelectedUnit; private set => SetProperty(ref _canEmergencyStopSelectedUnit, value); }
    public bool CanPlantEmergencyStop
    {
        get => _canPlantEmergencyStop;
        private set
        {
            if (SetProperty(ref _canPlantEmergencyStop, value))
            {
                PlantEmergencyStopCommand.RaiseCanExecuteChanged();
            }
        }
    }
    public string PlantEmergencyStopToolTip { get => _plantEmergencyStopToolTip; private set => SetProperty(ref _plantEmergencyStopToolTip, value); }
    public string PlantEmergencyButtonLabel { get => _plantEmergencyButtonLabel; private set => SetProperty(ref _plantEmergencyButtonLabel, value); }
    public bool IsPlantEmergencyActive { get => _isPlantEmergencyActive; private set => SetProperty(ref _isPlantEmergencyActive, value); }
    public bool IsPlantEmergencyResetReady { get => _isPlantEmergencyResetReady; private set => SetProperty(ref _isPlantEmergencyResetReady, value); }
    public bool IsPlantEmergencyArming { get => _isPlantEmergencyArming; private set => SetProperty(ref _isPlantEmergencyArming, value); }
    public ActionButtonLifecycleState PlantEmergencyActionState { get => _plantEmergencyActionState; private set => SetProperty(ref _plantEmergencyActionState, value); }
    public Visibility PlantEmergencyBannerVisibility
    {
        get => _plantEmergencyBannerVisibility;
        private set
        {
            if (SetProperty(ref _plantEmergencyBannerVisibility, value))
            {
                NotifyTopPlantStatusChanged();
            }
        }
    }

    public string PlantEmergencyBannerText
    {
        get => _plantEmergencyBannerText;
        private set
        {
            if (SetProperty(ref _plantEmergencyBannerText, value))
            {
                NotifyTopPlantStatusChanged();
            }
        }
    }
    public Visibility StandbyStatusBannerVisibility => (IsStandbyMode || _isLoadingCareer || _isBootHydrating) ? Visibility.Visible : Visibility.Collapsed;
    public string StandbyStatusBannerBadgeText => _isLoadingCareer
        ? "LOADING"
        : (_isBootHydrating ? "LINKING ONLINE" : "OFFLINE STANDBY");
    public string StandbyStatusBannerText => _isLoadingCareer
        ? (_isLoadingCareerResume
            ? "SCADA LOADING // LOADING SAVED WIND POWER PLANT AND INITIALIZING DATA ACQUISITION SYSTEMS. "
            : "SCADA LOADING // LOADING MAP DATA AND INITIALIZING DATA ACQUISITION SYSTEMS. ")
        : (_isBootHydrating
            ? (string.IsNullOrWhiteSpace(_bootHydrationBannerDetail)
                ? "SCADA TELEMETRY COMING ONLINE // SYNCHRONIZING PLANT NETWORK CHANNELS..."
                : $"SCADA TELEMETRY COMING ONLINE // {_bootHydrationBannerDetail.Trim().ToUpperInvariant()}")
            : "SCADA CONTROL CONSOLE IN OFFLINE STANDBY // SELECT OR CREATE A WIND POWER PLANT TO BRING TELEMETRY ONLINE");

    public string StandbyStatusBannerAccentText => _isLoadingCareer ? "PLEASE WAIT..." : string.Empty;

    private ScadaStatusSeverity _onlinePlantStatusSeverity = ScadaStatusSeverity.Nominal;
    private string _onlinePlantStatusBadgeText = "PLANT ONLINE";
    private string _onlinePlantStatusMessageText = "ALL PLANT SYSTEMS NOMINAL";

    public ScadaStatusSeverity TopPlantStatusSeverity =>
        PlantEmergencyBannerVisibility == Visibility.Visible
            ? ScadaStatusSeverity.Critical
            : (StandbyStatusBannerVisibility == Visibility.Visible
                ? (_isBootHydrating ? ScadaStatusSeverity.Info : ScadaStatusSeverity.Offline)
                : _onlinePlantStatusSeverity);

    public string TopPlantStatusBadgeText =>
        PlantEmergencyBannerVisibility == Visibility.Visible
            ? "GENERAL ALARM"
            : (StandbyStatusBannerVisibility == Visibility.Visible
                ? StandbyStatusBannerBadgeText
                : _onlinePlantStatusBadgeText);

    public string TopPlantStatusMessageText =>
        PlantEmergencyBannerVisibility == Visibility.Visible
            ? PlantEmergencyBannerText
            : (StandbyStatusBannerVisibility == Visibility.Visible
                ? StandbyStatusBannerText.TrimEnd()
                : _onlinePlantStatusMessageText);

    public string TopPlantStatusAccentText =>
        PlantEmergencyBannerVisibility == Visibility.Visible
            ? string.Empty
            : (StandbyStatusBannerVisibility == Visibility.Visible
                ? StandbyStatusBannerAccentText
                : string.Empty);

    private void NotifyTopPlantStatusChanged()
    {
        OnPropertyChanged(nameof(TopPlantStatusSeverity));
        OnPropertyChanged(nameof(TopPlantStatusBadgeText));
        OnPropertyChanged(nameof(TopPlantStatusMessageText));
        OnPropertyChanged(nameof(TopPlantStatusAccentText));
        OnPropertyChanged(nameof(PostureShortLabel));
        OnPropertyChanged(nameof(PostureDotBrush));
    }

    private void UpdateOnlinePlantStatusBar(ScadaSnapshot snapshot)
    {
        int totalUnits = snapshot.TurbineFleet.Turbines.Count;
        int onlineUnits = snapshot.TurbineFleet.Turbines.Count(t =>
            t.OperationalState is TurbineOperationalState.NOMINAL
            or TurbineOperationalState.POWER_MAX
            or TurbineOperationalState.DERATED
            or TurbineOperationalState.CURTAILMENT
            or TurbineOperationalState.HIGH_WIND_WARN);
        var pGrid = snapshot.PlantBessGrid;
        var wx = snapshot.WeatherSite;

        bool atsDeEnergized = (pGrid.IsAtsBuilt || pGrid.SubstationTier >= 1) && pGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED;

        var unitEmergencyIds = snapshot.TurbineFleet.Turbines
            .Where(static t => (t.TransitionPhase != TurbineTransitionPhase.NONE && t.SpinDownEmergencyBraking) || t.EmergencyStopLockout)
            .Select(static t => t.TurbineId)
            .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var fireAssetIds = (pGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
            .Where(static a => a.FireActive)
            .Select(static a => a.AssetId)
            .Concat(snapshot.TurbineFleet.Turbines
                .Where(static t => t.NacelleFireActive)
                .Select(static t => t.TurbineId))
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();

        static string FormatIdSummary(IReadOnlyList<string> ids) =>
            ids.Count <= 3
                ? string.Join(", ", ids)
                : $"{string.Join(", ", ids.Take(3))} +{ids.Count - 3}";

        var faultTripIds = snapshot.TurbineFleet.Turbines
            .Where(static t => t.OperationalState == TurbineOperationalState.FAULT_TRIP || t.CatastrophicFailure)
            .Select(static t => t.TurbineId)
            .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
            .ToList();
        int activeCriticalAlarmCount = snapshot.ActiveAlarms?.Count(static a =>
            a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY) ?? 0;
        int activeWarningAlarmCount = snapshot.ActiveAlarms?.Count(static a =>
            a.Severity == AlarmSeverity.WARNING) ?? 0;
        bool severeAmbientHeat = wx.AmbientTempC >= WeatherAndSecuritySensorDescriptors.AmbientTempHotWarnC;
        bool smokePlumeActive = (wx.SmokePlumeDensityRatio * 100.0) >= WeatherAndSecuritySensorDescriptors.SmokePlumeWarnPct;
        bool dustStormActive = (wx.DustStormIntensityRatio * 100.0) >= WeatherAndSecuritySensorDescriptors.DustStormWarnPct;

        if (unitEmergencyIds.Count > 0)
        {
            _onlinePlantStatusSeverity = ScadaStatusSeverity.Critical;
            _onlinePlantStatusBadgeText = "UNIT EMERGENCY";
            string unitList = FormatIdSummary(unitEmergencyIds);
            _onlinePlantStatusMessageText = fireAssetIds.Count > 0
                ? $"UNIT EMERGENCY STOP ACTIVE // {unitList} • FIRE ACTIVE: {FormatIdSummary(fireAssetIds)}"
                : $"UNIT EMERGENCY STOP ACTIVE // {unitList} • {onlineUnits}/{totalUnits} UNITS ONLINE";
        }
        else if (fireAssetIds.Count > 0)
        {
            _onlinePlantStatusSeverity = ScadaStatusSeverity.Critical;
            _onlinePlantStatusBadgeText = "FIRE ACTIVE";
            _onlinePlantStatusMessageText = $"{FormatIdSummary(fireAssetIds)}: FIRE ACTIVE // CALL 911 AND DISPATCH FIRE RESPONSE TEAMS";
        }
        else if (atsDeEnergized)
        {
            _onlinePlantStatusSeverity = ScadaStatusSeverity.Critical;
            _onlinePlantStatusBadgeText = "PLANT BLACKOUT";
            _onlinePlantStatusMessageText = pGrid.UtilityBlackoutActive
                ? "PLANT BLACKOUT (AUX-403) // POWER TO ATS-001 BUS AT 0 V • 138 kV UTILITY GRID OFFLINE • REMOTE SCADA SWITCHING LOCKED"
                : "PLANT BLACKOUT (AUX-403) // POWER TO ATS-001 BUS AT 0 V • REMOTE SCADA SWITCHING LOCKED";
        }
        else if (pGrid.UtilityBlackoutActive)
        {
            _onlinePlantStatusSeverity = ScadaStatusSeverity.Warning;
            _onlinePlantStatusBadgeText = "GRID OUTAGE";
            _onlinePlantStatusMessageText = $"138 kV UTILITY GRID OFFLINE // AUX BUS: {pGrid.AuxBusSource} • BESS SOC {pGrid.BessSocPct:F0}%";
        }
        else if (pGrid.BessThermalLockoutActive)
        {
            _onlinePlantStatusSeverity = ScadaStatusSeverity.Warning;
            _onlinePlantStatusBadgeText = "BESS LOCKOUT";
            _onlinePlantStatusMessageText = $"BESS THERMAL LOCKOUT ACTIVE // RACK TEMP {pGrid.BessRackTempC:F1}°C • BATTERY YARD ISOLATED";
        }
        else if (wx.FreeStreamWindSpeedMps >= WeatherAndSecuritySensorDescriptors.SevereWindGaleMps
                 || wx.PrecipitationMmph >= WeatherAndSecuritySensorDescriptors.RainCriticalMmph
                 || severeAmbientHeat
                 || smokePlumeActive
                 || dustStormActive)
        {
            _onlinePlantStatusSeverity = wx.AmbientTempC >= WeatherAndSecuritySensorDescriptors.AmbientTempHotCritC
                ? ScadaStatusSeverity.Critical
                : ScadaStatusSeverity.Warning;
            _onlinePlantStatusBadgeText = "SEVERE WEATHER";
            var wxParts = new List<string>(4) { $"WIND {wx.FreeStreamWindSpeedMps:F1} m/s" };
            if (wx.PrecipitationMmph >= WeatherAndSecuritySensorDescriptors.RainCriticalMmph) wxParts.Add($"PRECIP {wx.PrecipitationMmph:F1} mm/h");
            if (severeAmbientHeat) wxParts.Add($"TEMP {wx.AmbientTempC:F1} °C");
            if (smokePlumeActive) wxParts.Add($"SMOKE {wx.SmokePlumeDensityRatio * 100.0:F0}%");
            if (dustStormActive) wxParts.Add($"DUST {wx.DustStormIntensityRatio * 100.0:F0}%");
            _onlinePlantStatusMessageText = $"PLANT WEATHER ALERT // {string.Join(" • ", wxParts)} • {onlineUnits}/{totalUnits} UNITS ONLINE";
        }
        else if (pGrid.ActiveCurtailmentCause != CurtailmentCause.NONE)
        {
            string cause = pGrid.ActiveCurtailmentCause switch
            {
                CurtailmentCause.AGC_GRID_ORDER => "AGC ORDER",
                CurtailmentCause.TRANSMISSION_CONGESTION => "TX CONGESTION",
                CurtailmentCause.ECONOMIC_FLOOR => "ECONOMIC FLOOR",
                CurtailmentCause.MANUAL_POI_CAP => "MANUAL CAP",
                _ => "ACTIVE"
            };
            _onlinePlantStatusSeverity = ScadaStatusSeverity.Warning;
            _onlinePlantStatusBadgeText = "CURTAILMENT";
            _onlinePlantStatusMessageText = $"POI EXPORT CAP {pGrid.EffectivePoiCapMw:F1} MW ({cause}) // {onlineUnits}/{totalUnits} UNITS ONLINE • AVAILABILITY {snapshot.PlantKpis.PlantAvailabilityPct:F1}%";
        }
        else if (faultTripIds.Count > 0 || activeCriticalAlarmCount > 0)
        {
            _onlinePlantStatusSeverity = ScadaStatusSeverity.Critical;
            _onlinePlantStatusBadgeText = faultTripIds.Count > 0 ? "UNIT FAULT" : "CRITICAL ALARMS";
            string faultDetail = faultTripIds.Count > 0
                ? $"FAULT TRIP: {FormatIdSummary(faultTripIds)} • "
                : string.Empty;
            _onlinePlantStatusMessageText = $"{faultDetail}{activeCriticalAlarmCount} CRITICAL / {activeWarningAlarmCount} WARNING ACTIVE • {onlineUnits}/{totalUnits} UNITS ONLINE";
        }
        else if (activeWarningAlarmCount > 0)
        {
            _onlinePlantStatusSeverity = ScadaStatusSeverity.Warning;
            _onlinePlantStatusBadgeText = "PLANT WARNINGS";
            _onlinePlantStatusMessageText = $"{MapTitle.ToUpperInvariant()} // {activeWarningAlarmCount} WARNING ALARM(S) ACTIVE • {onlineUnits}/{totalUnits} UNITS ONLINE • AVAILABILITY {snapshot.PlantKpis.PlantAvailabilityPct:F1}%";
        }
        else if (totalUnits == 0)
        {
            _onlinePlantStatusSeverity = ScadaStatusSeverity.Nominal;
            _onlinePlantStatusBadgeText = "PLANT ONLINE";
            string auxNote = (!pGrid.IsAtsBuilt && pGrid.SubstationTier == 0)
                ? "STATION AUXILIARY UNBUILT"
                : "STATION AUXILIARY ONLINE";
            _onlinePlantStatusMessageText = $"{MapTitle.ToUpperInvariant()} // SITE DEVELOPMENT ACTIVE (0 UNITS COMMISSIONED) • {auxNote}";
        }
        else
        {
            _onlinePlantStatusSeverity = ScadaStatusSeverity.Nominal;
            _onlinePlantStatusBadgeText = "PLANT ONLINE";
            _onlinePlantStatusMessageText = $"{MapTitle.ToUpperInvariant()} // {onlineUnits}/{totalUnits} UNITS ONLINE • AVAILABILITY {snapshot.PlantKpis.PlantAvailabilityPct:F1}% • ALL PLANT SYSTEMS NOMINAL";
        }

        NotifyTopPlantStatusChanged();
    }

    public void SetLoadingBannerState(bool isLoading, bool isResuming = false)
    {
        _isLoadingCareer = isLoading;
        _isLoadingCareerResume = isResuming;
        if (isLoading)
        {
            LastCommandStatus = isResuming
                ? "Loading saved wind power plant and initializing data acquisition systems. Please wait..."
                : "Loading map data and initializing data acquisition systems. Please wait...";
        }
        OnPropertyChanged(nameof(StandbyStatusBannerVisibility));
        OnPropertyChanged(nameof(StandbyStatusBannerBadgeText));
        OnPropertyChanged(nameof(StandbyStatusBannerText));
        OnPropertyChanged(nameof(StandbyStatusBannerAccentText));
        NotifyTopPlantStatusChanged();
    }

    public void SetBootHydrationBannerState(bool isHydrating, string? liveDetail = null)
    {
        if (isHydrating)
        {
            _isLoadingCareer = false;
        }
        _isBootHydrating = isHydrating;
        _bootHydrationBannerDetail = isHydrating ? liveDetail : null;
        OnPropertyChanged(nameof(StandbyStatusBannerVisibility));
        OnPropertyChanged(nameof(StandbyStatusBannerBadgeText));
        OnPropertyChanged(nameof(StandbyStatusBannerText));
        OnPropertyChanged(nameof(StandbyStatusBannerAccentText));
        NotifyTopPlantStatusChanged();
    }
    public FleetSupervisoryPlan GetPlantEmergencyPlan() =>
        TurbineSupervisoryEligibility.BuildFleetPlan(_session.CurrentSnapshot, FleetSupervisoryAction.EMERGENCY_STOP);
    public Brush SpeedPauseBorderBrush { get => _speedPauseBorderBrush; private set => SetProperty(ref _speedPauseBorderBrush, value); }
    public Thickness SpeedPauseBorderThickness { get => _speedPauseBorderThickness; private set => SetProperty(ref _speedPauseBorderThickness, value); }
    public Brush Speed1xBorderBrush { get => _speed1xBorderBrush; private set => SetProperty(ref _speed1xBorderBrush, value); }
    public Thickness Speed1xBorderThickness { get => _speed1xBorderThickness; private set => SetProperty(ref _speed1xBorderThickness, value); }
    public Brush Speed10xBorderBrush { get => _speed10xBorderBrush; private set => SetProperty(ref _speed10xBorderBrush, value); }
    public Thickness Speed10xBorderThickness { get => _speed10xBorderThickness; private set => SetProperty(ref _speed10xBorderThickness, value); }
    public Brush Speed50xBorderBrush { get => _speed50xBorderBrush; private set => SetProperty(ref _speed50xBorderBrush, value); }
    public Thickness Speed50xBorderThickness { get => _speed50xBorderThickness; private set => SetProperty(ref _speed50xBorderThickness, value); }
    public Brush Speed100xBorderBrush { get => _speed100xBorderBrush; private set => SetProperty(ref _speed100xBorderBrush, value); }
    public Thickness Speed100xBorderThickness { get => _speed100xBorderThickness; private set => SetProperty(ref _speed100xBorderThickness, value); }
    public ActionButtonLifecycleState SpeedPauseActionState { get => _speedPauseActionState; private set => SetProperty(ref _speedPauseActionState, value); }
    public ActionButtonLifecycleState Speed1xActionState { get => _speed1xActionState; private set => SetProperty(ref _speed1xActionState, value); }
    public ActionButtonLifecycleState Speed10xActionState { get => _speed10xActionState; private set => SetProperty(ref _speed10xActionState, value); }
    public ActionButtonLifecycleState Speed50xActionState { get => _speed50xActionState; private set => SetProperty(ref _speed50xActionState, value); }
    public ActionButtonLifecycleState Speed100xActionState { get => _speed100xActionState; private set => SetProperty(ref _speed100xActionState, value); }

    private void UpdateSpeedHighlight()
    {
        bool paused = _session.IsPaused || _session.SpeedMultiplier <= 0;
        int spd = paused ? 0 : _session.SpeedMultiplier;

        SpeedPauseBorderBrush = paused ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        SpeedPauseBorderThickness = paused ? SpeedActiveThickness : SpeedDefaultThickness;
        SpeedPauseActionState = ActionButtonDispatch.ResolveInstantToggle(paused);

        Speed1xBorderBrush = spd == 1 ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        Speed1xBorderThickness = spd == 1 ? SpeedActiveThickness : SpeedDefaultThickness;
        Speed1xActionState = ActionButtonDispatch.ResolveInstantToggle(spd == 1);

        Speed10xBorderBrush = spd == 10 ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        Speed10xBorderThickness = spd == 10 ? SpeedActiveThickness : SpeedDefaultThickness;
        Speed10xActionState = ActionButtonDispatch.ResolveInstantToggle(spd == 10);

        Speed50xBorderBrush = spd == 50 ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        Speed50xBorderThickness = spd == 50 ? SpeedActiveThickness : SpeedDefaultThickness;
        Speed50xActionState = ActionButtonDispatch.ResolveInstantToggle(spd == 50);

        Speed100xBorderBrush = spd == 100 ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        Speed100xBorderThickness = spd == 100 ? SpeedActiveThickness : SpeedDefaultThickness;
        Speed100xActionState = ActionButtonDispatch.ResolveInstantToggle(spd == 100);
        OnPropertyChanged(nameof(PostureShortLabel));
        OnPropertyChanged(nameof(PostureDotBrush));
    }

    public void SelectTurbineById(string turbineId)
    {
        SelectedTurbineId = turbineId;
        var match = Turbines.FirstOrDefault(t => t.TurbineId == turbineId);
        if (match is not null)
        {
            _selectedTurbine = match;
            OnPropertyChanged(nameof(SelectedTurbine));
        }
    }

}
