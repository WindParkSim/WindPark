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
    TurbineUnitState RawState);

public sealed class AlarmRowItem : ObservableBase
{
    private static readonly Thickness UnreadBorderThickness = new(2.0);
    private static readonly Thickness ReadBorderThickness = new(1.0);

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

    public bool IsRead
    {
        get => _isRead;
        private set
        {
            if (SetProperty(ref _isRead, value))
            {
                OnPropertyChanged(nameof(RowFontWeight));
                OnPropertyChanged(nameof(RowBorderThickness));
                OnPropertyChanged(nameof(RowBackgroundBrush));
                OnPropertyChanged(nameof(RowBorderBrush));
                OnPropertyChanged(nameof(CodeForegroundBrush));
                OnPropertyChanged(nameof(TickForegroundBrush));
            }
        }
    }

    public FontWeight RowFontWeight => IsRead ? FontWeights.Normal : FontWeights.Bold;
    public Thickness RowBorderThickness => IsRead ? ReadBorderThickness : UnreadBorderThickness;
    public Brush RowBackgroundBrush => IsRead ? _readBackgroundBrush : _unreadBackgroundBrush;
    public Brush RowBorderBrush => IsRead ? _readBorderBrush : _unreadBorderBrush;
    public Brush CodeForegroundBrush => IsRead ? _readCodeForegroundBrush : _unreadCodeForegroundBrush;
    public Brush TickForegroundBrush => IsRead ? _readTickForegroundBrush : _unreadTickForegroundBrush;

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
    RelayCommand ReactivateCommand);

public sealed record ScadaSensorRowItem(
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
    string ControllerDisplayName = "");

public sealed record WatchlistRowItem(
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
    string AlertCountDisplay);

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

public sealed class ScadaMainViewModel : ObservableBase
{
    private static readonly Brush NominalBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush WarningBrush = Freeze(Color.FromRgb(250, 204, 21));
    private static readonly Brush WarningBgBrush = Freeze(Color.FromRgb(54, 42, 12));
    private static readonly Brush InfoAccentBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush LotoBrush = Freeze(Color.FromRgb(156, 163, 175));
    private static readonly Brush LotoSurfaceBgBrush = Freeze(Color.FromRgb(64, 72, 84));
    private static readonly Brush LotoBorderBrush = Freeze(Color.FromRgb(156, 163, 175));
    private static readonly Brush DefaultPanelAltBrush = Freeze(Color.FromRgb(23, 32, 43));
    private static readonly Brush DefaultPanelBorderBrush = Freeze(Color.FromRgb(38, 52, 69));
    private static readonly Brush InfoBgBrush = Freeze(Color.FromRgb(15, 41, 66));
    private static readonly Brush InfoBorderBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush InfoCodeBrush = Freeze(Color.FromRgb(125, 211, 252));
    private static readonly Brush CriticalBrush = Freeze(Color.FromRgb(244, 63, 94));
    private static readonly Brush CriticalBgBrush = Freeze(Color.FromRgb(136, 19, 36));
    private static readonly Brush CriticalTickBrush = Freeze(Color.FromRgb(254, 205, 211));
    private static readonly Brush NeutralRowBgBrush = Freeze(Color.FromRgb(22, 32, 44));
    private static readonly Brush NeutralRowBorderBrush = Freeze(Color.FromRgb(51, 65, 85));
    private static readonly Brush MutedTickBrush = Freeze(Color.FromRgb(148, 163, 184));
    private static readonly Brush PrimaryTextBrush = Freeze(Color.FromRgb(230, 237, 243));
    private static readonly Brush MutedTextBrush = Freeze(Color.FromRgb(139, 158, 176));
    private static readonly Brush WhiteBrush = Freeze(Color.FromRgb(255, 255, 255));
    private static readonly Brush OfflineBrush = Freeze(Color.FromRgb(100, 116, 139));
    private static readonly Brush SkyBlueBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush HeroNeutralBorderBrush = Freeze(Color.FromRgb(35, 51, 70));
    private static readonly Brush HeroTileBgBrush = Freeze(Color.FromRgb(14, 21, 30));
    private static readonly Brush StatusWarnBgBrush = Freeze(Color.FromRgb(34, 28, 17));
    private static readonly Brush StatusWarnFgBrush = Freeze(Color.FromRgb(252, 211, 77));
    private static readonly Brush StatusCritBgBrush = Freeze(Color.FromRgb(42, 18, 25));
    private static readonly Brush StatusCritFgBrush = Freeze(Color.FromRgb(253, 164, 175));
    private static readonly Brush LotoPillBgBrush = Freeze(Color.FromRgb(48, 55, 66));
    private static readonly Brush HazardCritBgBrush = Freeze(Color.FromRgb(74, 17, 29));
    private static readonly Brush HazardWarnBgBrush = Freeze(Color.FromRgb(44, 33, 14));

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
    private bool _canCommandBess = true;
    private Brush _bessAutoBorder = SpeedDefaultBorderBrush;
    private Brush _bessIdleBorder = SpeedActiveBorderBrush;
    private Brush _bessChargeBorder = SpeedDefaultBorderBrush;
    private Brush _bessDischargeBorder = SpeedDefaultBorderBrush;
    private Brush _bessBlackStartBorder = SpeedDefaultBorderBrush;
    private ScadaButtonVisualState _bessAutoVisualState = ScadaButtonVisualState.Normal;
    private ScadaButtonVisualState _bessIdleVisualState = ScadaButtonVisualState.Selected;
    private ScadaButtonVisualState _bessChargeVisualState = ScadaButtonVisualState.Normal;
    private ScadaButtonVisualState _bessDischargeVisualState = ScadaButtonVisualState.Normal;
    private ScadaButtonVisualState _bessBlackStartVisualState = ScadaButtonVisualState.Normal;
    private BessPcsMode? _errorBessMode;
    private static readonly Brush SpeedDefaultBorderBrush = Freeze(Color.FromRgb(51, 70, 92));
    private static readonly Brush SpeedActiveBorderBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush SpeedPauseActiveBorderBrush = SpeedActiveBorderBrush;
    private static readonly Thickness SpeedDefaultThickness = new(1);
    private static readonly Thickness SpeedActiveThickness = new(2);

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
    private ScadaButtonVisualState _speedPauseVisualState = ScadaButtonVisualState.Normal;
    private ScadaButtonVisualState _speed1xVisualState = ScadaButtonVisualState.Selected;
    private ScadaButtonVisualState _speed10xVisualState = ScadaButtonVisualState.Normal;
    private ScadaButtonVisualState _speed50xVisualState = ScadaButtonVisualState.Normal;
    private ScadaButtonVisualState _speed100xVisualState = ScadaButtonVisualState.Normal;

    private string _sensorsFilterText = string.Empty;
    private string _selectedSensorCategory = "All Categories";
    private string _selectedSensorLocation = "All Locations";
    private string _selectedSensorComponent = "All Components";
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
        _turbineModels = LoadTurbineModelsSafe(session.MapId);
        session.PlantNameChanged += newName => MapTitle = newName;
        _debugControlsVisibility = debugModeEnabled ? Visibility.Visible : Visibility.Collapsed;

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
        }, _ => CanCommandBess);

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
                RefreshScadaSensors(_session.CurrentSnapshot);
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
                    RefreshScadaSensors(_session.CurrentSnapshot);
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
        UpdateSpeedHighlight();
        ApplySnapshot(session.CurrentSnapshot);
    }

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

    private string _mapTitle = string.Empty;
    public string MapTitle { get => _mapTitle; private set => SetProperty(ref _mapTitle, value); }
    public Visibility HasCommissionedTurbinesVisibility => _session.CurrentSnapshot.TurbineFleet.Turbines.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility EmptyFleetPlaceholderVisibility => _session.CurrentSnapshot.TurbineFleet.Turbines.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    private Visibility _debugControlsVisibility = Visibility.Collapsed;
    public Visibility DebugControlsVisibility
    {
        get => _debugControlsVisibility;
        private set => SetProperty(ref _debugControlsVisibility, value);
    }

    public void SetDebugModeEnabled(bool enabled)
    {
        DebugControlsVisibility = enabled ? Visibility.Visible : Visibility.Collapsed;
    }
    public IReadOnlyList<WorkOrderSubsystem> WorkSubsystems { get; }
    public IReadOnlyList<WorkSchedulingMode> WorkSchedulingModes { get; }

    public ObservableCollection<TurbineRowItem> Turbines { get; } = new();
    public ObservableCollection<AlarmRowItem> ActiveAlarms { get; } = new();
    public ObservableCollection<AlarmHistoryRowItem> AcknowledgedAlarms { get; } = new();
    public ObservableCollection<OperationalLogRowItem> OperationalLog { get; } = new();
    public ObservableCollection<WorkOrderRowItem> WorkOrders { get; } = new();
    public ObservableCollection<InspectionTrackerRowItem> Inspections { get; } = new();
    public ObservableCollection<ElectricalAssetRowItem> ElectricalAssets { get; } = new();
    public ObservableCollection<ScadaSensorRowItem> ScadaSensors { get; } = new();
    public ObservableCollection<WatchlistRowItem> Watchlist { get; } = new();
    public Visibility WatchlistEmptyVisibility => Watchlist.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public string WatchlistCountDisplay => $"{Watchlist.Count} Pinned";

    private string _turbineMatrixCountDisplay = "0 Turbines";
    public string TurbineMatrixCountDisplay { get => _turbineMatrixCountDisplay; private set => SetProperty(ref _turbineMatrixCountDisplay, value); }

    private string _workOrdersMatchCountDisplay = "0 / 0";
    public string WorkOrdersMatchCountDisplay { get => _workOrdersMatchCountDisplay; private set => SetProperty(ref _workOrdersMatchCountDisplay, value); }

    private Visibility _workOrdersEmptyVisibility = Visibility.Collapsed;
    public Visibility WorkOrdersEmptyVisibility { get => _workOrdersEmptyVisibility; private set => SetProperty(ref _workOrdersEmptyVisibility, value); }

    private string _inspectionsMatchCountDisplay = "0 / 0";
    public string InspectionsMatchCountDisplay { get => _inspectionsMatchCountDisplay; private set => SetProperty(ref _inspectionsMatchCountDisplay, value); }

    private Visibility _inspectionsEmptyVisibility = Visibility.Collapsed;
    public Visibility InspectionsEmptyVisibility { get => _inspectionsEmptyVisibility; private set => SetProperty(ref _inspectionsEmptyVisibility, value); }

    public ICollectionView ScadaSensorsView { get; private set; } = null!;
    public ICollectionView OperationalLogView { get; private set; } = null!;
    public ICollectionView WorkOrdersView { get; private set; } = null!;
    public ICollectionView InspectionsView { get; private set; } = null!;
    public ICollectionView AcknowledgedAlarmsView { get; private set; } = null!;

    public IReadOnlyList<string> InspectionTypeFilters { get; } = ["All Types", "Safety", "Maintenance", "Other"];

    public ObservableCollection<string> SensorCategoryFilters { get; } = ["All Categories"];
    public ObservableCollection<string> SensorLocationFilters { get; } = ["All Locations"];
    public ObservableCollection<string> SensorComponentFilters { get; } = ["All Components"];

    private bool HasActiveSensorFilters =>
        !string.Equals(_selectedSensorCategory, "All Categories", StringComparison.OrdinalIgnoreCase)
        || !string.Equals(_selectedSensorLocation, "All Locations", StringComparison.OrdinalIgnoreCase)
        || !string.Equals(_selectedSensorComponent, "All Components", StringComparison.OrdinalIgnoreCase)
        || _sensorsAlertsOnly
        || _sensorsWatchedOnly
        || !string.IsNullOrWhiteSpace(_sensorsFilterText);

    public string SensorsFilterText
    {
        get => _sensorsFilterText;
        set
        {
            if (SetProperty(ref _sensorsFilterText, value))
            {
                ClearSensorsFilterCommand.RaiseCanExecuteChanged();
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public string SelectedSensorCategory
    {
        get => _selectedSensorCategory;
        set
        {
            if (SetProperty(ref _selectedSensorCategory, string.IsNullOrWhiteSpace(value) ? "All Categories" : value))
            {
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public string SelectedSensorLocation
    {
        get => _selectedSensorLocation;
        set
        {
            if (SetProperty(ref _selectedSensorLocation, string.IsNullOrWhiteSpace(value) ? "All Locations" : value))
            {
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public string SelectedSensorComponent
    {
        get => _selectedSensorComponent;
        set
        {
            if (SetProperty(ref _selectedSensorComponent, string.IsNullOrWhiteSpace(value) ? "All Components" : value))
            {
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public bool SensorsAlertsOnly
    {
        get => _sensorsAlertsOnly;
        set
        {
            if (SetProperty(ref _sensorsAlertsOnly, value))
            {
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public bool SensorsWatchedOnly
    {
        get => _sensorsWatchedOnly;
        set
        {
            if (SetProperty(ref _sensorsWatchedOnly, value))
            {
                ResetSensorsFiltersCommand.RaiseCanExecuteChanged();
                RefreshSensorsViewAndCount();
            }
        }
    }

    public void ResetAllSensorFilters()
    {
        SelectedSensorCategory = "All Categories";
        SelectedSensorLocation = "All Locations";
        SelectedSensorComponent = "All Components";
        SensorsAlertsOnly = false;
        SensorsWatchedOnly = false;
        SensorsFilterText = string.Empty;
    }

    /// <summary>
    /// Applies an equipment-and-component sensor filter emitted by TurbineDetailWindow or any
    /// future equipment detail dialog so WP-TAB-SENSORS immediately focuses on those sensors.
    /// </summary>
    public void ApplyEquipmentSensorFilter(SensorFilterNavigationRequest request)
    {
        string targetCategory = string.IsNullOrWhiteSpace(request.Category)
            ? "All Categories"
            : request.Category.Trim();
        string targetLocation = string.IsNullOrWhiteSpace(request.HostEntityId)
            ? "All Locations"
            : ScadaSensorStatusBuilder.ResolveLocationDisplay(request.HostEntityId);
        string targetComponent = string.IsNullOrWhiteSpace(request.ComponentKey)
            ? "All Components"
            : SensorCatalog.ResolveComponentDisplay(request.ComponentKey);

        EnsureFilterOptionPresent(SensorCategoryFilters, targetCategory);
        EnsureFilterOptionPresent(SensorLocationFilters, targetLocation);
        EnsureFilterOptionPresent(SensorComponentFilters, targetComponent);

        SelectedSensorCategory = targetCategory;
        SelectedSensorLocation = targetLocation;
        SelectedSensorComponent = targetComponent;
        SensorsAlertsOnly = false;
        SensorsWatchedOnly = false;
        SensorsFilterText = request.SearchText?.Trim() ?? string.Empty;
        RefreshSensorsViewAndCount();

        string scopeLabel = string.Equals(targetComponent, "All Components", StringComparison.OrdinalIgnoreCase)
            ? targetLocation
            : $"{targetLocation} / {targetComponent}";
        LastCommandStatus = $"Opened Sensors tab filtered to {scopeLabel} ({SensorsMatchCountDisplay}).";
    }

    private static void EnsureFilterOptionPresent(ObservableCollection<string> options, string value)
    {
        if (!options.Any(o => string.Equals(o, value, StringComparison.OrdinalIgnoreCase)))
        {
            options.Add(value);
        }
    }

    public string SensorsMatchCountDisplay
    {
        get => _sensorsMatchCountDisplay;
        private set => SetProperty(ref _sensorsMatchCountDisplay, value);
    }

    private void RefreshSensorsViewAndCount()
    {
        ScadaSensorsView?.Refresh();
        int visible = ScadaSensorsView?.Cast<object>().Count() ?? ScadaSensors.Count;
        SensorsMatchCountDisplay = $"{visible} / {ScadaSensors.Count}";
    }

    public string OperationalLogFilterText
    {
        get => _operationalLogFilterText;
        set { if (SetProperty(ref _operationalLogFilterText, value)) OperationalLogView?.Refresh(); }
    }

    public string WorkOrdersFilterText
    {
        get => _workOrdersFilterText;
        set
        {
            if (SetProperty(ref _workOrdersFilterText, value))
            {
                ClearWorkOrdersFilterCommand.RaiseCanExecuteChanged();
                RefreshWorkOrdersViewAndCount();
            }
        }
    }

    public bool WorkOrdersHideCompleted
    {
        get => _workOrdersHideCompleted;
        set
        {
            if (SetProperty(ref _workOrdersHideCompleted, value))
            {
                RefreshWorkOrdersViewAndCount();
            }
        }
    }

    private void RefreshWorkOrdersViewAndCount()
    {
        WorkOrdersView?.Refresh();
        int visible = WorkOrdersView?.Cast<object>().Count() ?? WorkOrders.Count;
        WorkOrdersMatchCountDisplay = $"{visible} / {WorkOrders.Count}";
        WorkOrdersEmptyVisibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public string InspectionsFilterText
    {
        get => _inspectionsFilterText;
        set
        {
            if (SetProperty(ref _inspectionsFilterText, value))
            {
                ClearInspectionsFilterCommand.RaiseCanExecuteChanged();
                RefreshInspectionsViewAndCount();
            }
        }
    }

    public string InspectionsTypeFilter
    {
        get => _inspectionsTypeFilter;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? "All Types" : value;
            if (SetProperty(ref _inspectionsTypeFilter, normalized))
            {
                RefreshInspectionsViewAndCount();
            }
        }
    }

    public bool InspectionsGroupFleetSweeps
    {
        get => _inspectionsGroupFleetSweeps;
        set
        {
            if (SetProperty(ref _inspectionsGroupFleetSweeps, value))
            {
                RefreshInspections(_session.CurrentSnapshot);
            }
        }
    }

    public bool InspectionsDueSoonOnly
    {
        get => _inspectionsDueSoonOnly;
        set
        {
            if (SetProperty(ref _inspectionsDueSoonOnly, value))
            {
                RefreshInspectionsViewAndCount();
            }
        }
    }

    private void RefreshInspectionsViewAndCount()
    {
        InspectionsView?.Refresh();
        int visible = InspectionsView?.Cast<object>().Count() ?? Inspections.Count;
        InspectionsMatchCountDisplay = $"{visible} / {Inspections.Count}";
        InspectionsEmptyVisibility = visible == 0 ? Visibility.Visible : Visibility.Collapsed;
    }

    public string AlarmsHistoryFilterText
    {
        get => _alarmsHistoryFilterText;
        set { if (SetProperty(ref _alarmsHistoryFilterText, value)) AcknowledgedAlarmsView?.Refresh(); }
    }

    private void InitializeCollectionViews()
    {
        ScadaSensorsView = CollectionViewSource.GetDefaultView(ScadaSensors);
        ScadaSensorsView.Filter = item =>
        {
            if (item is not ScadaSensorRowItem s) return true;

            if (!string.Equals(_selectedSensorCategory, "All Categories", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(s.Category, _selectedSensorCategory, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!string.Equals(_selectedSensorLocation, "All Locations", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(s.LocationDisplay, _selectedSensorLocation, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (!string.Equals(_selectedSensorComponent, "All Components", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(s.ComponentDisplay, _selectedSensorComponent, StringComparison.OrdinalIgnoreCase)
                && !string.Equals(s.ComponentKey, _selectedSensorComponent, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (_sensorsAlertsOnly && !s.IsAlertOrFault)
            {
                return false;
            }

            if (_sensorsWatchedOnly && !s.IsWatched)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(_sensorsFilterText)) return true;
            string q = _sensorsFilterText.Trim();
            return s.Category.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.LocationDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.ComponentDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.ComponentKey.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.ControllerModuleId.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.ControllerDisplayName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.SensorName.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.SensorId.Contains(q, StringComparison.OrdinalIgnoreCase)
                || s.StatusLabel.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (s.IsWatched && "watched".Contains(q, StringComparison.OrdinalIgnoreCase));
        };

        OperationalLogView = CollectionViewSource.GetDefaultView(OperationalLog);
        OperationalLogView.Filter = item =>
        {
            if (string.IsNullOrWhiteSpace(_operationalLogFilterText)) return true;
            if (item is not OperationalLogRowItem e) return true;
            string q = _operationalLogFilterText.Trim();
            return e.CategoryLabel.Contains(q, StringComparison.OrdinalIgnoreCase)
                || e.HeaderLineDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || e.Summary.Contains(q, StringComparison.OrdinalIgnoreCase);
        };

        WorkOrdersView = CollectionViewSource.GetDefaultView(WorkOrders);
        WorkOrdersView.Filter = item =>
        {
            if (item is not WorkOrderRowItem w) return true;
            if (_workOrdersHideCompleted && w.IsTerminal) return false;
            if (string.IsNullOrWhiteSpace(_workOrdersFilterText)) return true;
            string q = _workOrdersFilterText.Trim();
            return w.WorkOrderId.Contains(q, StringComparison.OrdinalIgnoreCase)
                || w.TitleDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || w.TargetEntityId.Contains(q, StringComparison.OrdinalIgnoreCase)
                || w.ResourceDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || w.PriorityDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || w.CrewDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || w.StatusDisplay.Contains(q, StringComparison.OrdinalIgnoreCase);
        };

        AcknowledgedAlarmsView = CollectionViewSource.GetDefaultView(AcknowledgedAlarms);
        AcknowledgedAlarmsView.Filter = item =>
        {
            if (string.IsNullOrWhiteSpace(_alarmsHistoryFilterText)) return true;
            if (item is not AlarmHistoryRowItem a) return true;
            string q = _alarmsHistoryFilterText.Trim();
            return a.AlarmCode.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.Severity.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.Unit.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.SensorSource.Contains(q, StringComparison.OrdinalIgnoreCase)
                || a.Summary.Contains(q, StringComparison.OrdinalIgnoreCase);
        };

        InspectionsView = CollectionViewSource.GetDefaultView(Inspections);
        InspectionsView.Filter = item =>
        {
            if (item is not InspectionTrackerRowItem row) return true;
            if (!string.Equals(_inspectionsTypeFilter, "All Types", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(row.TypeDisplay, _inspectionsTypeFilter, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            if (_inspectionsDueSoonOnly && row.Data.Urgency == InspectionDueUrgency.NOMINAL)
            {
                return false;
            }

            if (string.IsNullOrWhiteSpace(_inspectionsFilterText)) return true;
            string q = _inspectionsFilterText.Trim();
            return row.LocationDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.Description.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.TypeDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.LastTestDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || row.DueDisplay.Contains(q, StringComparison.OrdinalIgnoreCase)
                || (row.Data.IsCustom && "custom".Contains(q, StringComparison.OrdinalIgnoreCase));
        };
    }

    public void TogglePauseResume()
    {
        int nextSpeed = _session.IsPaused || _session.SpeedMultiplier == 0 ? 1 : 0;
        SetSpeedCommand.Execute(nextSpeed.ToString());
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
    public RelayCommand AcknowledgeSelectedAlarmCommand { get; }
    public RelayCommand SilenceAlarmsCommand { get; }
    public RelayCommand ToggleAudioMuteCommand { get; }

    public string SilenceHornButtonLabel =>
        _audioService is { HasActiveUnsilencedHorn: true, IsIncidentMuted: false } ? "SILENCE!" : "SILENCE";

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
    public string LastCommandStatus { get => _lastCommandStatus; private set => SetProperty(ref _lastCommandStatus, value); }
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
    public Brush BessAutoBorder { get => _bessAutoBorder; private set => SetProperty(ref _bessAutoBorder, value); }
    public Brush BessIdleBorder { get => _bessIdleBorder; private set => SetProperty(ref _bessIdleBorder, value); }
    public Brush BessChargeBorder { get => _bessChargeBorder; private set => SetProperty(ref _bessChargeBorder, value); }
    public Brush BessDischargeBorder { get => _bessDischargeBorder; private set => SetProperty(ref _bessDischargeBorder, value); }
    public Brush BessBlackStartBorder { get => _bessBlackStartBorder; private set => SetProperty(ref _bessBlackStartBorder, value); }
    public ScadaButtonVisualState BessAutoVisualState { get => _bessAutoVisualState; private set => SetProperty(ref _bessAutoVisualState, value); }
    public ScadaButtonVisualState BessIdleVisualState { get => _bessIdleVisualState; private set => SetProperty(ref _bessIdleVisualState, value); }
    public ScadaButtonVisualState BessChargeVisualState { get => _bessChargeVisualState; private set => SetProperty(ref _bessChargeVisualState, value); }
    public ScadaButtonVisualState BessDischargeVisualState { get => _bessDischargeVisualState; private set => SetProperty(ref _bessDischargeVisualState, value); }
    public ScadaButtonVisualState BessBlackStartVisualState { get => _bessBlackStartVisualState; private set => SetProperty(ref _bessBlackStartVisualState, value); }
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
    public Visibility PlantEmergencyBannerVisibility { get => _plantEmergencyBannerVisibility; private set => SetProperty(ref _plantEmergencyBannerVisibility, value); }
    public string PlantEmergencyBannerText { get => _plantEmergencyBannerText; private set => SetProperty(ref _plantEmergencyBannerText, value); }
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
    public ScadaButtonVisualState SpeedPauseVisualState { get => _speedPauseVisualState; private set => SetProperty(ref _speedPauseVisualState, value); }
    public ScadaButtonVisualState Speed1xVisualState { get => _speed1xVisualState; private set => SetProperty(ref _speed1xVisualState, value); }
    public ScadaButtonVisualState Speed10xVisualState { get => _speed10xVisualState; private set => SetProperty(ref _speed10xVisualState, value); }
    public ScadaButtonVisualState Speed50xVisualState { get => _speed50xVisualState; private set => SetProperty(ref _speed50xVisualState, value); }
    public ScadaButtonVisualState Speed100xVisualState { get => _speed100xVisualState; private set => SetProperty(ref _speed100xVisualState, value); }

    private void UpdateSpeedHighlight()
    {
        bool paused = _session.IsPaused || _session.SpeedMultiplier <= 0;
        int spd = paused ? 0 : _session.SpeedMultiplier;

        SpeedPauseBorderBrush = paused ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        SpeedPauseBorderThickness = paused ? SpeedActiveThickness : SpeedDefaultThickness;
        SpeedPauseVisualState = paused ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;

        Speed1xBorderBrush = spd == 1 ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        Speed1xBorderThickness = spd == 1 ? SpeedActiveThickness : SpeedDefaultThickness;
        Speed1xVisualState = spd == 1 ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;

        Speed10xBorderBrush = spd == 10 ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        Speed10xBorderThickness = spd == 10 ? SpeedActiveThickness : SpeedDefaultThickness;
        Speed10xVisualState = spd == 10 ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;

        Speed50xBorderBrush = spd == 50 ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        Speed50xBorderThickness = spd == 50 ? SpeedActiveThickness : SpeedDefaultThickness;
        Speed50xVisualState = spd == 50 ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;

        Speed100xBorderBrush = spd == 100 ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        Speed100xBorderThickness = spd == 100 ? SpeedActiveThickness : SpeedDefaultThickness;
        Speed100xVisualState = spd == 100 ? ScadaButtonVisualState.Selected : ScadaButtonVisualState.Normal;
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

    public void ApplySnapshot(ScadaSnapshot snapshot)
    {
        _session.ActionButtons.ReconcileSnapshot(snapshot, suppressEvent: true);
        // Keep speed indicator & active outline synchronized with the session host (including auto-1X slowdowns).
        if (_session.IsPaused || _session.SpeedMultiplier <= 0)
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

        int mins = Math.Clamp(snapshot.WeatherSite.MinuteOfDay, 0, 1439);
        int hh = mins / 60;
        int mm = mins % 60;
        TickDisplay = _session.IsStandbyMode
            ? "STANDBY // OFFLINE"
            : $"Day {snapshot.WeatherSite.DayNumber} {hh:D2}:{mm:D2} (T+{snapshot.Tick:D4})";
        WindDisplay = $"{snapshot.WeatherSite.FreeStreamWindSpeedMps:F1} m/s @ {snapshot.WeatherSite.WindDirectionDeg:F0}°";
        string skyCode = NwsWeatherBulletinFormatter.FormatSkyCoverCode(snapshot.WeatherSite.CloudCoverPct);
        WeatherSummaryDisplay = $"{snapshot.WeatherSite.AmbientTempC:F1}°C • RH {snapshot.WeatherSite.RelativeHumidityPct:F0}% • {skyCode} {snapshot.WeatherSite.CloudCoverPct:F0}%";

        double precip = snapshot.WeatherSite.PrecipitationMmph;
        if (precip >= 18.0)
        {
            RainDisplay = $"FLOOD {precip:F1} mm/h";
            RainBrush = CriticalBrush;
        }
        else if (precip >= 12.0)
        {
            RainDisplay = $"SEVERE RAIN {precip:F1} mm/h";
            RainBrush = CriticalBrush;
        }
        else if (precip >= 5.0)
        {
            RainDisplay = $"RAIN {precip:F1} mm/h";
            RainBrush = WarningBrush;
        }
        else if (precip >= 1.0)
        {
            RainDisplay = $"LIGHT RAIN {precip:F1} mm/h";
            RainBrush = InfoAccentBrush;
        }
        else
        {
            RainDisplay = $"DRY ({precip:F1} mm/h)";
            RainBrush = OfflineBrush;
        }

        PoiDisplay = snapshot.PlantBessGrid.PoiImportMw > 0.05
            ? $"IMPORT {snapshot.PlantBessGrid.PoiImportMw:F1} / {snapshot.PlantBessGrid.GridDemandMw:F1} MW"
            : $"{snapshot.PlantKpis.TotalOutputMw:F1} / {snapshot.PlantBessGrid.GridDemandMw:F1} MW";
        var pGrid = snapshot.PlantBessGrid;
        int calendarDoy = SeasonalClimateMath.ResolveCalendarDayOfYear(
            snapshot.WeatherSite.DayNumber,
            snapshot.WeatherSite.SeasonStartDayOfYear);
        string seasonLabel = SeasonalClimateMath.ResolveFourSeasonLabel(calendarDoy);
        string baseloadTag = !string.IsNullOrWhiteSpace(pGrid.ActiveBaseloadEventLabel)
            ? $"  •  ISO CALL: {pGrid.ActiveBaseloadEventLabel}"
            : string.Empty;
        string importTag = pGrid.PoiImportMw > 0.05
            ? $"  •  BESS Grid Import: {pGrid.PoiImportMw:F1} MW"
            : string.Empty;
        MarketKpiSummaryDisplay =
            $"Season: {seasonLabel}  •  Demand: {pGrid.GridDemandMw:F1} MW (Wind {pGrid.PoiExportMw:F1} + Ext {pGrid.ExternalGridFeedMw:F1})  •  Spot: ${pGrid.SpotPriceUsdPerMwh:F1}/MWh{importTag}{baseloadTag}";
        string curtCauseLabel = pGrid.ActiveCurtailmentCause switch
        {
            CurtailmentCause.AGC_GRID_ORDER => "AGC ORDER",
            CurtailmentCause.TRANSMISSION_CONGESTION => "TX CONGESTION",
            CurtailmentCause.ECONOMIC_FLOOR => "ECONOMIC FLOOR",
            CurtailmentCause.MANUAL_POI_CAP => "MANUAL CAP",
            _ => "NONE"
        };
        MarketCurtailmentStatusDisplay =
            $"POI Cap: {pGrid.MaxExportMw:F1} MW ({curtCauseLabel})  •  Econ Floor: {(pGrid.EconomicCurtailmentEnabled ? $"${pGrid.EconomicCurtailmentFloorUsdPerMwh:F0}/MWh" : "OFF")}  •  BESS Cap: {pGrid.BessCapturedCurtailmentMwh:F1} MWh  •  Spilled: {pGrid.SpilledExcessMwh:F1} MWh";
        MarketCurtailmentBrush = pGrid.ActiveCurtailmentCause != CurtailmentCause.NONE
            ? WarningBrush
            : (pGrid.SpotPriceUsdPerMwh < 0.0 ? CriticalBrush : NominalBrush);
        MarketMaintenanceHintDisplay = BuildMaintenanceWindowHint(pGrid.SafeForecast24h);
        var cashMetrics = PlantOverviewMetricsCalculator.ComputeCashBalance(snapshot, IsStandbyMode);
        CashDisplay = cashMetrics.FormattedBalance;
        AvailabilityDisplay = $"{snapshot.PlantKpis.PlantAvailabilityPct:F1}%";

        int totalModules = snapshot.SystemHealth.Count;
        int okModules = snapshot.SystemHealth.Count(h => h.HealthState == SupervisionHealthState.ONLINE);
        WatchdogDisplay = totalModules == 0 ? "WATCHDOG: STANDBY" : $"WATCHDOG: {okModules}/{totalModules} OK";
        WatchdogBrush = (totalModules > 0 && okModules < totalModules) ? CriticalBrush : NominalBrush;

        _lastAppliedSnapshot = snapshot;
        var turbineIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var t in snapshot.TurbineFleet.Turbines)
        {
            turbineIds.Add(t.TurbineId);
        }

        int visibleTurbineCap = _bootVisibleTurbineLimit.HasValue
            ? Math.Clamp(_bootVisibleTurbineLimit.Value, 0, snapshot.TurbineFleet.Turbines.Count)
            : snapshot.TurbineFleet.Turbines.Count;

        Turbines.Clear();
        for (int ti = 0; ti < visibleTurbineCap; ti++)
        {
            Turbines.Add(BuildTurbineRowItem(snapshot.TurbineFleet.Turbines[ti], snapshot));
        }

        UpdateTurbineMatrixCountAndSelection(snapshot);

        // Preserve selected alarm and read/seen status across live ticks without acknowledging alarms.
        string? prevAlarmId = _selectedAlarmId;
        var activeAlarmIds = new HashSet<string>(snapshot.ActiveAlarms.Select(static a => a.EventId), StringComparer.OrdinalIgnoreCase);
        _readAlarmEventIds.IntersectWith(activeAlarmIds);

        ActiveAlarms.Clear();
        foreach (var alarm in snapshot.ActiveAlarms)
        {
            ActiveAlarms.Add(BuildAlarmRowItem(alarm, turbineIds, _readAlarmEventIds.Contains(alarm.EventId)));
        }

        _audioService?.ProcessSnapshotAlarms(snapshot.ActiveAlarms);

        _selectedAlarm = prevAlarmId is not null
            ? ActiveAlarms.FirstOrDefault(a => a.EventId == prevAlarmId)
            : null;
        _selectedAlarmId = _selectedAlarm?.EventId;
        OnPropertyChanged(nameof(SelectedAlarm));
        OnPropertyChanged(nameof(AlarmDetailVisibility));
        OnPropertyChanged(nameof(SelectedAlarmHasUnitVisibility));

        AcknowledgedAlarms.Clear();
        if (snapshot.AcknowledgedAlarms is not null)
        {
            foreach (var ack in snapshot.AcknowledgedAlarms)
            {
                string sensorSrc = ResolveSensorSource(ack.Alarm);
                string code = string.IsNullOrWhiteSpace(ack.Alarm.AlarmCode) ? "EVT-000" : ack.Alarm.AlarmCode;
                string unit = string.IsNullOrWhiteSpace(ack.Alarm.TargetEntityId) ? "PLANT-WIDE" : ack.Alarm.TargetEntityId;
                var palette = ResolveAlarmPalette(ack.Alarm, code);
                string capturedEventId = ack.Alarm.EventId;
                string capturedCode = code;

                AcknowledgedAlarms.Add(new AlarmHistoryRowItem(
                    EventId: ack.Alarm.EventId,
                    RaisedTickDisplay: $"T+{ack.Alarm.Tick:D4}",
                    AckTickDisplay: $"T+{ack.AcknowledgedAtTick:D4}",
                    AlarmCode: code,
                    Severity: ack.Alarm.Severity.ToString(),
                    Unit: unit,
                    SensorSource: sensorSrc,
                    HeaderLineDisplay: $"Raised T+{ack.Alarm.Tick:D4}  •  Ack T+{ack.AcknowledgedAtTick:D4}  •  Unit: {unit}  •  {sensorSrc}",
                    Summary: ack.Alarm.Summary,
                    RowBackgroundBrush: palette.UnreadBg,
                    RowBorderBrush: palette.UnreadBorder,
                    CodeForegroundBrush: palette.UnreadCodeFg,
                    ReactivateCommand: new RelayCommand(_ => ReactivateAlarm(capturedEventId, capturedCode))));
            }
        }

        var nextWorkOrders = new List<WorkOrderRowItem>();
        if (snapshot.WorkEmergency.WorkOrders is not null)
        {
            foreach (var wo in snapshot.WorkEmergency.WorkOrders
                .OrderByDescending(static o => o.ArrivalSequence)
                .ThenByDescending(static o => o.CreatedAtTick)
                .ThenByDescending(static o => o.WorkOrderId, StringComparer.OrdinalIgnoreCase))
            {
                nextWorkOrders.Add(BuildWorkOrderRow(
                    wo,
                    snapshot.Tick,
                    snapshot.PlantBessGrid.PlantEmergencyActive,
                    snapshot.PlantBessGrid.PlantEmergencyHoldMinutesRemaining));
            }
        }
        SyncCollectionInPlace(WorkOrders, nextWorkOrders);
        RefreshWorkOrdersViewAndCount();
        RefreshInspections(snapshot);

        RefreshPlantCrewSummary(snapshot);
        RefreshElectricalAssets(snapshot);
        RefreshPlantWideOverview(snapshot);
        RefreshScadaSensors(snapshot);

        OperationalLog.Clear();
        if (snapshot.OperationalLog is not null)
        {
            foreach (var entry in snapshot.OperationalLog)
            {
                OperationalLog.Add(BuildOperationalLogRow(entry));
            }
        }

        RefreshSelectedTurbineDetails(snapshot);
    }

    private static string ResolveSensorSource(EventEnvelope ev)
    {
        if (ev.Metadata is not null
            && ev.Metadata.TryGetValue("sensorSource", out string? explicitSource)
            && !string.IsNullOrWhiteSpace(explicitSource))
        {
            return explicitSource;
        }

        return ev.SourceEngine switch
        {
            EngineId.WEATHER_SITE => "Site Meteorological Monitor",
            EngineId.TURBINE_SUBSYSTEMS => "Turbine SCADA / PLC Telemetry",
            EngineId.PLANT_BESS_GRID => "Plant PPC / Substation Relay",
            EngineId.WORK_FLEET_EMERGENCY => "Operations & Dispatch Log",
            _ => "SCADA System Monitor"
        };
    }

    private readonly record struct AlarmRowPalette(
        Brush UnreadBg,
        Brush UnreadBorder,
        Brush UnreadCodeFg,
        Brush UnreadTickFg,
        Brush ReadBg,
        Brush ReadBorder,
        Brush ReadCodeFg,
        Brush ReadTickFg);

    private static AlarmRowPalette ResolveAlarmPalette(EventEnvelope ev, string code)
    {
        bool isCriticalOrSevere = ev.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY
            || code.StartsWith("ELEC-4", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("SYS-", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("WX-4", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("GEAR-4", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("GEAR-5", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("FIRE-9", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("EMS-9", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("AUTH-4", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("SENS-4", StringComparison.OrdinalIgnoreCase);

        bool isCautionOrWarning = !isCriticalOrSevere
            && (ev.Severity == AlarmSeverity.WARNING
                || code.StartsWith("WX-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("GEAR-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("MAINT-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("AUTH-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("CREW-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("SENS-2", StringComparison.OrdinalIgnoreCase)
                || code.StartsWith("WO-3", StringComparison.OrdinalIgnoreCase)
                || string.Equals(code, "LOTO-200", StringComparison.OrdinalIgnoreCase));

        if (isCriticalOrSevere)
        {
            return new AlarmRowPalette(
                UnreadCriticalBgBrush, UnreadCriticalBorderBrush, WhiteBrush, UnreadCriticalTickBrush,
                ReadCriticalBgBrush, ReadCriticalBorderBrush, ReadCriticalCodeBrush, ReadCriticalTickBrush);
        }
        if (isCautionOrWarning)
        {
            return new AlarmRowPalette(
                UnreadWarningBgBrush, UnreadWarningBorderBrush, UnreadWarningCodeBrush, UnreadWarningTickBrush,
                ReadWarningBgBrush, ReadWarningBorderBrush, ReadWarningCodeBrush, ReadWarningTickBrush);
        }
        if (code.StartsWith("LOTO-", StringComparison.OrdinalIgnoreCase))
        {
            return new AlarmRowPalette(
                UnreadLotoBgBrush, UnreadLotoBorderBrush, WhiteBrush, UnreadLotoTickBrush,
                ReadLotoBgBrush, ReadLotoBorderBrush, ReadLotoCodeBrush, ReadLotoTickBrush);
        }
        if (ev.Severity == AlarmSeverity.INFO
            || code.StartsWith("WX-1", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("MAINT-1", StringComparison.OrdinalIgnoreCase)
            || code.StartsWith("USR-", StringComparison.OrdinalIgnoreCase))
        {
            return new AlarmRowPalette(
                UnreadInfoBgBrush, UnreadInfoBorderBrush, UnreadInfoCodeBrush, UnreadInfoTickBrush,
                ReadInfoBgBrush, ReadInfoBorderBrush, ReadInfoCodeBrush, ReadInfoTickBrush);
        }

        return new AlarmRowPalette(
            UnreadAdvisoryBgBrush, UnreadAdvisoryBorderBrush, UnreadAdvisoryCodeBrush, UnreadAdvisoryTickBrush,
            ReadAdvisoryBgBrush, ReadAdvisoryBorderBrush, ReadAdvisoryCodeBrush, ReadAdvisoryTickBrush);
    }

    private void ReactivateAlarm(string eventId, string alarmCode)
    {
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: null,
            CommandType: CommandType.REACTIVATE_ALARM,
            Payload: new Dictionary<string, string> { ["eventId"] = eventId }));

        LastCommandStatus = res.IsValid
            ? $"Moved alarm [{alarmCode}] back to Active SCADA Alarms for ongoing tracking."
            : (res.RejectionReason ?? "Unable to reactivate alarm.");
    }

    private static AlarmRowItem BuildAlarmRowItem(EventEnvelope ev, HashSet<string> turbineIds, bool isRead)
    {
        string code = string.IsNullOrWhiteSpace(ev.AlarmCode) ? "EVT-000" : ev.AlarmCode;
        var palette = ResolveAlarmPalette(ev, code);

        string sensorSource = ResolveSensorSource(ev);
        var extraMeta = ev.Metadata?
            .Where(kv => !string.Equals(kv.Key, "sensorSource", StringComparison.OrdinalIgnoreCase))
            .Select(kv => $"{kv.Key}: {kv.Value}")
            .ToList();
        string metadataText = extraMeta is { Count: > 0 } ? string.Join(" • ", extraMeta) : "None";

        string? matchingTurbineId = !string.IsNullOrWhiteSpace(ev.TargetEntityId) && turbineIds.Contains(ev.TargetEntityId)
            ? ev.TargetEntityId
            : null;

        return new AlarmRowItem(
            eventId: ev.EventId,
            tickDisplay: $"T+{ev.Tick:D4}",
            alarmCodeDisplay: code,
            severityLabel: ev.Severity.ToString(),
            sourceEngineLabel: ev.SourceEngine.ToString(),
            sensorSourceDisplay: sensorSource,
            impactedUnitDisplay: string.IsNullOrWhiteSpace(ev.TargetEntityId) ? "PLANT-WIDE" : ev.TargetEntityId,
            targetTurbineId: matchingTurbineId,
            eventType: ev.EventType,
            summary: ev.Summary,
            metadataDisplay: metadataText,
            unreadBackgroundBrush: palette.UnreadBg,
            unreadBorderBrush: palette.UnreadBorder,
            unreadCodeForegroundBrush: palette.UnreadCodeFg,
            unreadTickForegroundBrush: palette.UnreadTickFg,
            readBackgroundBrush: palette.ReadBg,
            readBorderBrush: palette.ReadBorder,
            readCodeForegroundBrush: palette.ReadCodeFg,
            readTickForegroundBrush: palette.ReadTickFg,
            rawEvent: ev,
            isRead: isRead);
    }

    private void RefreshSelectedTurbineDetails(ScadaSnapshot snapshot)
    {
        OnPropertyChanged(nameof(HasCommissionedTurbinesVisibility));
        OnPropertyChanged(nameof(EmptyFleetPlaceholderVisibility));

        bool isStandby = snapshot.TurbineFleet.Turbines.Count == 0 && snapshot.PlantBessGrid.SubstationTier <= 0 && snapshot.Tick == 0;
        bool plantEmergActive = snapshot.PlantBessGrid.PlantEmergencyActive;
        var plantEmergPhase = snapshot.PlantBessGrid.PlantEmergencyPhase;
        bool safetyInspPassed = snapshot.PlantBessGrid.PlantSafetyInspectionPassed;
        var activeSafetyInsp = (snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>()).FirstOrDefault(static o =>
            string.Equals(o.TemplateId, "pw-plant-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase)
            && o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED));

        if (_pendingPlantEmergencyTarget.HasValue)
        {
            bool reconciled = _pendingPlantEmergencyTarget.Value
                ? plantEmergActive
                : (!plantEmergActive || plantEmergPhase == PlantEmergencyPhase.STEP_9_SYS_ARMING);
            if (reconciled)
            {
                _pendingPlantEmergencyTarget = null;
            }
        }

        var pausedOrExec = _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;

        if (_pendingPlantEmergencyTarget == true && !plantEmergActive)
        {
            IsPlantEmergencyActive = true;
            IsPlantEmergencyResetReady = false;
            IsPlantEmergencyArming = false;
            PlantEmergencyBannerVisibility = Visibility.Visible;
            PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // GENERAL ALARM: EVACUATION & SEQUENTIAL ISOLATION IN PROGRESS";
            PlantEmergencyButtonLabel = "ISOLATING PLANT...";
            CanPlantEmergencyStop = false;
            PlantEmergencyActionState = pausedOrExec;
            PlantEmergencyStopToolTip = "Plant Emergency Shutdown queued. General alarm, crew evacuation, and sequential isolation starting.";
        }
        else if ((_pendingPlantEmergencyTarget == false || plantEmergPhase == PlantEmergencyPhase.STEP_9_SYS_ARMING) && plantEmergActive)
        {
            IsPlantEmergencyActive = true;
            IsPlantEmergencyResetReady = false;
            IsPlantEmergencyArming = true;
            PlantEmergencyBannerVisibility = Visibility.Visible;
            PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // SYS ARM INTERLOCK VERIFICATION IN PROGRESS...";
            PlantEmergencyButtonLabel = "SYS ARM";
            CanPlantEmergencyStop = false;
            PlantEmergencyActionState = pausedOrExec;
            PlantEmergencyStopToolTip = "Plant Emergency SYS ARM sequence running across substations, BESS, and fleet interlocks.";
        }
        else if (plantEmergActive)
        {
            IsPlantEmergencyActive = true;
            IsPlantEmergencyArming = false;
            PlantEmergencyBannerVisibility = Visibility.Visible;
            bool resetReady = plantEmergPhase == PlantEmergencyPhase.STEP_8_READY_FOR_RESET && safetyInspPassed;
            IsPlantEmergencyResetReady = resetReady;

            if (resetReady)
            {
                PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // SAFETY INSPECTION PASSED • SYS ARM REQUIRED";
                PlantEmergencyButtonLabel = "SYS ARM";
                CanPlantEmergencyStop = true;
                PlantEmergencyActionState = ActionButtonLifecycleState.IDLE;
                PlantEmergencyStopToolTip = "Execute Plant SYS ARM sequence, release contractor shelter-in-place holds, and re-arm plant operations.";
            }
            else if (plantEmergPhase == PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION)
            {
                if (activeSafetyInsp is not null && !string.IsNullOrWhiteSpace(activeSafetyInsp.SafetyInspectionZoneLabel))
                {
                    int areaNum = Math.Clamp(activeSafetyInsp.SafetyInspectionZoneIndex + 1, 1, 7);
                    PlantEmergencyBannerText = $"PLANT EMERGENCY TRIP ACTIVE // SAFETY INSPECTION IN PROGRESS ({activeSafetyInsp.SafetyInspectionZoneLabel} • Area {areaNum}/7)";
                    PlantEmergencyButtonLabel = $"INSPECTING ({areaNum}/7)";
                }
                else if (activeSafetyInsp is not null)
                {
                    PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // SAFETY INSPECTION DISPATCHED (CREW MOBILIZING)";
                    PlantEmergencyButtonLabel = "INSPECTION QUEUED";
                }
                else
                {
                    PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // PLANT-WIDE SAFETY INSPECTION REQUIRED BEFORE SYS ARM";
                    PlantEmergencyButtonLabel = "INSPECTION REQUIRED";
                }
                CanPlantEmergencyStop = false;
                PlantEmergencyActionState = ActionButtonLifecycleState.LOCKED_RED;
                PlantEmergencyStopToolTip = "Plant Emergency Shutdown active. Dispatch and complete a Plant-Wide Safety Inspection (7 areas) via Dispatch Console before SYS ARM unlocks.";
            }
            else
            {
                PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // GENERAL ALARM: EVACUATION & SEQUENTIAL ISOLATION IN PROGRESS";
                PlantEmergencyButtonLabel = "ISOLATING PLANT...";
                CanPlantEmergencyStop = false;
                PlantEmergencyActionState = pausedOrExec;
                PlantEmergencyStopToolTip = "Plant Emergency Shutdown isolation sequence in progress (evacuation -> BESS idle -> turbine spin-down -> switchyard isolation -> fleet normalization).";
            }
        }
        else
        {
            IsPlantEmergencyActive = false;
            IsPlantEmergencyResetReady = false;
            IsPlantEmergencyArming = false;
            PlantEmergencyBannerVisibility = Visibility.Collapsed;
            PlantEmergencyBannerText = string.Empty;
            PlantEmergencyButtonLabel = "PLANT EMERGENCY";
            CanPlantEmergencyStop = !isStandby;
            PlantEmergencyActionState = ActionButtonLifecycleState.IDLE;
            PlantEmergencyStopToolTip = isStandby
                ? "Plant Emergency Shutdown unavailable in standby mode."
                : "Initiate Plant Emergency Shutdown (GENERAL ALARM klaxon, evacuate Plant Crews, shelter contractors, BESS IDLE, Spin-Down / Park turbines, isolate electrical stations, normalize controls). Requires 7-area Plant-Wide Safety Inspection before SYS ARM.";
        }
        PlantEmergencyStopCommand.RaiseCanExecuteChanged();

        var unit = snapshot.TurbineFleet.Turbines.FirstOrDefault(t => t.TurbineId == _selectedTurbineId)
            ?? snapshot.TurbineFleet.Turbines.FirstOrDefault();
        if (unit is null)
        {
            _selectedEval = null;
            CanToggleLoto = false;
            CanRestartSelectedUnit = false;
            CanParkSelectedUnit = false;
            CanRebootSelectedPlc = false;
            CanEmergencyStopSelectedUnit = false;
            DerateTurbineCommand.RaiseCanExecuteChanged();
            ParkTurbineCommand.RaiseCanExecuteChanged();
            ToggleLotoCommand.RaiseCanExecuteChanged();
            RestartTurbineCommand.RaiseCanExecuteChanged();
            RebootControllerCommand.RaiseCanExecuteChanged();
            EmergencyStopTurbineCommand.RaiseCanExecuteChanged();
            SelectedTurbineClueSummary = "No turbines commissioned. Open Construction... to build Pad #1.";
            return;
        }
        if (!string.Equals(_selectedTurbineId, unit.TurbineId, StringComparison.Ordinal))
        {
            _selectedTurbineId = unit.TurbineId;
            OnPropertyChanged(nameof(SelectedTurbineId));
        }

        var tel = unit.SafeTelemetry;
        double wakePct = snapshot.WeatherSite.TurbineWindSamples.TryGetValue(unit.TurbineId, out var sample)
            ? sample.WakeDeficitRatio * 100.0
            : 0.0;
        bool isDirectDrive = unit.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;

        PendingTurbineAction? pendingAction = ResolveAndReconcilePendingTurbineAction(unit, snapshot.Tick);
        var eval = TurbineSupervisoryEligibility.Evaluate(
            unit,
            snapshot.WorkEmergency.ActiveConstructionProject,
            pendingDeratePct: pendingAction?.TargetDeratePct,
            pendingLotoLocked: pendingAction?.TargetLoto,
            pendingEmergencyStop: pendingAction?.IsEmergencyStop == true);
        _selectedEval = eval;
        bool isLoto = eval.IsLotoLocked;

        SelectedTelemetryBoxBackground = isLoto ? LotoSurfaceBgBrush : DefaultPanelAltBrush;
        SelectedTelemetryBoxBorderBrush = isLoto ? LotoBorderBrush : DefaultPanelBorderBrush;
        if (pendingAction?.TargetLoto is bool targetLoto)
        {
            LotoButtonLabel = targetLoto ? "Engaging LOTO..." : "Removing LOTO...";
            CanToggleLoto = false;
        }
        else
        {
            LotoButtonLabel = isLoto ? "Remove LOTO" : "Engage LOTO";
            CanToggleLoto = eval.CanToggleLoto;
        }
        CanRestartSelectedUnit = eval.CanRestart;
        CanParkSelectedUnit = eval.CanPark;
        CanRebootSelectedPlc = eval.CanRebootPlc;
        CanEmergencyStopSelectedUnit = eval.CanEmergencyStop;

        DerateTurbineCommand.RaiseCanExecuteChanged();
        ParkTurbineCommand.RaiseCanExecuteChanged();
        ToggleLotoCommand.RaiseCanExecuteChanged();
        RestartTurbineCommand.RaiseCanExecuteChanged();
        RebootControllerCommand.RaiseCanExecuteChanged();
        EmergencyStopTurbineCommand.RaiseCanExecuteChanged();

        SelectedStateDisplay = isLoto
            ? "LOTO (LOCKED OUT)"
            : unit.TransitionPhase switch
            {
                TurbineTransitionPhase.SPINNING_DOWN_PITCH => "SPINNING DOWN (PITCH)",
                TurbineTransitionPhase.SPINNING_DOWN_BREAKER => "BREAKER TRIPPING",
                TurbineTransitionPhase.SPINNING_DOWN_BRAKE => "ENGAGING BRAKE",
                TurbineTransitionPhase.STARTING_BRAKE_RELEASE => "RELEASING BRAKE",
                TurbineTransitionPhase.STARTING_GRID_SYNC => "SYNCHRONIZING GRID",
                TurbineTransitionPhase.PLC_REBOOTING => "PLC REBOOTING",
                _ => pendingAction is not null ? pendingAction.BadgeText : unit.OperationalState.ToString()
            };
        SelectedStateBrush = isLoto
            ? LotoBrush
            : (unit.TransitionPhase != TurbineTransitionPhase.NONE
                ? InfoAccentBrush
                : (pendingAction is not null
                    ? (pendingAction.IsEmergencyStop ? CriticalBrush : InfoAccentBrush)
                    : GetStateBrush(unit.OperationalState)));
        SelectedPowerHealthDisplay = $"{unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F1} MW";

        (SelectedExposureDisplay, SelectedExposureBrush) = unit.WindExposureTier switch
        {
            WindExposureTier.LEADING_EDGE => ($"LEADING EDGE (Wake -{wakePct:F1}%)", WarningBrush),
            WindExposureTier.MID_ARRAY => ($"MID-ARRAY (Wake -{wakePct:F1}%)", InfoAccentBrush),
            _ => ($"TRAILING WAKE (Wake -{wakePct:F1}%)", NominalBrush)
        };

        // Header: "TURBINE // {ID} - {NAME}" (truncating Name cleanly in XAML)
        _turbineModels.TryGetValue(unit.ModelId, out var modelPreset);
        string resolvedUnitName = !string.IsNullOrWhiteSpace(unit.CustomName)
            ? unit.CustomName.Trim()
            : (modelPreset?.DisplayName ?? unit.ModelId);
        SelectedTurbineHeaderPrefix = $"TURBINE // {unit.TurbineId.ToUpperInvariant()}";
        SelectedTurbineHeaderName = $"- {resolvedUnitName}";

        // Exception-only active unit alarm badge
        int unitAlarmCount = 0;
        bool unitHasCriticalAlarm = false;
        foreach (var alarm in snapshot.ActiveAlarms)
        {
            if (string.Equals(alarm.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase))
            {
                unitAlarmCount++;
                if (alarm.Severity >= AlarmSeverity.CRITICAL)
                {
                    unitHasCriticalAlarm = true;
                }
            }
        }
        SelectedUnitAlarmBadgeText = unitAlarmCount > 0 ? $"⚠ {unitAlarmCount}" : string.Empty;
        SelectedUnitAlarmBadgeVisibility = unitAlarmCount > 0 ? Visibility.Visible : Visibility.Collapsed;
        SelectedUnitAlarmBadgeBrush = unitHasCriticalAlarm ? CriticalBrush : WarningBrush;

        // Active Output vs. Rated Max (NO Health %, NO Wear multiplier)
        bool plcOk = unit.PlcHeartbeatOk;
        bool isFaulted = unit.OperationalState == TurbineOperationalState.FAULT_TRIP
            || unit.CatastrophicFailure
            || unit.NacelleFireActive
            || unit.EmergencyStopLockout
            || !plcOk;
        bool isCapped = plcOk && unit.DerateCapPct < 99.5;
        double ratedMw = Math.Max(0.1, unit.RatedPowerMw);
        int outputPct = (int)Math.Round((unit.ActivePowerMw / ratedMw) * 100.0);

        SelectedActivePowerNumber = plcOk ? $"{unit.ActivePowerMw:F2}" : "---";
        SelectedRatedPowerSuffix = $"/ {unit.RatedPowerMw:F1} MW";
        SelectedActivePowerBrush = isFaulted ? CriticalBrush : WhiteBrush;
        SelectedOutputPctLabel = !plcOk
            ? "NO DATA"
            : (isCapped ? $"CAPPED {unit.DerateCapPct:F0}%" : (outputPct > 100 ? $"BOOST {outputPct}%" : $"{outputPct}% OF RATED"));
        SelectedOutputPctBrush = !plcOk
            ? CriticalBrush
            : (isCapped ? WarningBrush : (outputPct > 100 ? NominalBrush : MutedTextBrush));
        SelectedOutputBarPct = plcOk ? Math.Clamp((unit.ActivePowerMw / ratedMw) * 100.0, 0.0, 100.0) : 0.0;
        SelectedOutputBarBrush = isFaulted ? CriticalBrush : (isCapped ? WarningBrush : NominalBrush);

        double localWindMps = sample?.EffectiveWindSpeedMps ?? snapshot.WeatherSite.FreeStreamWindSpeedMps;
        IsSelectedTransitionExecuting = unit.TransitionPhase != TurbineTransitionPhase.NONE || pendingAction is not null;
        if (pendingAction is not null && unit.TransitionPhase == TurbineTransitionPhase.NONE)
        {
            SelectedStatusBadge = pendingAction.BadgeText;
            SelectedStatusDetailText = pendingAction.StatusText;
            SelectedStatusBannerBrush = pendingAction.IsEmergencyStop ? CriticalBrush : NominalBrush;
            SelectedStatusBadgeBg = pendingAction.IsEmergencyStop ? CriticalBgBrush : InfoBgBrush;
        }
        else
        {
            var statusBanner = TurbineStatusFormatter.Evaluate(unit, localWindMps);
            SelectedStatusBadge = statusBanner.BadgeText;
            SelectedStatusDetailText = statusBanner.StatusText;
            SelectedStatusBannerBrush = statusBanner.AccentBrush;
            SelectedStatusBadgeBg = statusBanner.BadgeBackgroundBrush;
        }

        // Compact 3-metric basic telemetry (Local Wind, Rotor Speed, Blade Pitch)
        SelectedLocalWindDisplay = plcOk ? $"{localWindMps:F1} m/s" : "---";
        SelectedRotorRpmDisplay = plcOk ? $"{tel.RotorRpm:F1} RPM" : "---";
        SelectedBladePitchDisplay = !plcOk
            ? "---"
            : (tel.PitchAngleDeg >= 80.0 ? $"{tel.PitchAngleDeg:F0}° FEATH" : $"{tel.PitchAngleDeg:F1}°");

        // Compact Interlock Pills (quiet slate when normal; highlight ONLY on open/locked/fault)
        if (!plcOk)
        {
            SelectedBreakerPillText = "BRK: UNKNOWN";
            (SelectedBreakerPillBg, SelectedBreakerPillBorder, SelectedBreakerPillFg) = (StatusCritBgBrush, CriticalBrush, StatusCritFgBrush);
        }
        else if (unit.BreakerClosed)
        {
            SelectedBreakerPillText = "BRK: CLOSED";
            (SelectedBreakerPillBg, SelectedBreakerPillBorder, SelectedBreakerPillFg) = (HeroTileBgBrush, HeroNeutralBorderBrush, MutedTextBrush);
        }
        else
        {
            SelectedBreakerPillText = "BRK: OPEN";
            (SelectedBreakerPillBg, SelectedBreakerPillBorder, SelectedBreakerPillFg) = (StatusWarnBgBrush, WarningBrush, StatusWarnFgBrush);
        }

        if (isLoto)
        {
            SelectedLotoPillText = "LOTO: LOCKED";
            (SelectedLotoPillBg, SelectedLotoPillBorder, SelectedLotoPillFg) = (LotoPillBgBrush, LotoBrush, WhiteBrush);
        }
        else
        {
            SelectedLotoPillText = "LOTO: CLEAR";
            (SelectedLotoPillBg, SelectedLotoPillBorder, SelectedLotoPillFg) = (HeroTileBgBrush, HeroNeutralBorderBrush, MutedTextBrush);
        }

        if (plcOk)
        {
            SelectedPlcPillText = "PLC: OK";
            (SelectedPlcPillBg, SelectedPlcPillBorder, SelectedPlcPillFg) = (HeroTileBgBrush, HeroNeutralBorderBrush, MutedTextBrush);
        }
        else
        {
            SelectedPlcPillText = "PLC: FAULT";
            (SelectedPlcPillBg, SelectedPlcPillBorder, SelectedPlcPillFg) = (StatusCritBgBrush, CriticalBrush, StatusCritFgBrush);
        }

        SelectedOilTitleDisplay = isDirectDrive ? "Main Bearing Lube (Direct-Drive)" : "Gearbox Oil Reservoir";
        SelectedOilLevelPct = Math.Clamp(tel.GearboxOilLevelPct, 0.0, 100.0);
        SelectedOilDetailDisplay = $"{tel.GearboxOilLevelPct:F1}%  •  {tel.GearboxOilTempC:F1} °C  •  {tel.GearboxOilPressureBar:F2} bar";
        SelectedOilBrush = (unit.NacelleFireActive || unit.CatastrophicFailure || tel.GearboxOilLevelPct <= 15.0)
            ? CriticalBrush
            : (tel.GearboxOilLevelPct <= 30.0 ? WarningBrush : NominalBrush);

        SelectedComponentTempsDisplay = $"Rotor {tel.RotorRpm:F1} RPM ({tel.PitchAngleDeg:F0}°) • Stator {tel.StatorWindingTempC:F0}°C • Conv {tel.ConverterTempC:F0}°C";
        SelectedProtectionDisplay = $"Breaker: {(unit.BreakerClosed ? "CLOSED" : "OPEN")} • LOTO: {(unit.LotoLocked ? "LOCKED" : "CLEAR")} • PLC: {(unit.PlcHeartbeatOk ? "OK" : "COMMS LOSS")}";

        string structureInfo = unit.InspectedSealIntegrityPct.HasValue
            ? (unit.InspectedSealIntegrityPct.Value < 75.0
                ? $"Defect Found ({unit.InspectedSealIntegrityPct.Value:F0}%)"
                : "Inspected OK")
            : "Nominal";
        SelectedSealDisplay = $"Nacelle Structure: {structureInfo} • Moisture: {(unit.NacelleMoistureAlert ? "ALERT" : "NORMAL")}";

        int lastMin = Math.Clamp(unit.LastServiceMinuteOfDay, 0, 1439);
        string compLabel = unit.LastComplianceInspectionDay == 0 ? "Day 0" : $"Day {unit.LastComplianceInspectionDay}";
        SelectedLastServiceDisplay = $"Service: Day {unit.LastServiceDay} {lastMin / 60:D2}:{lastMin % 60:D2} • Comp: {compLabel} (Due D{unit.NextComplianceDueDay})";

        if (unit.NacelleFireActive)
        {
            SelectedHazardText = "EMERGENCY: NACELLE / GEARBOX FIRE ACTIVE";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardCritBgBrush, CriticalBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (unit.EmergencyStopLockout)
        {
            string insp = unit.EmergencyInspectionCompleted ? "DONE" : "REQ";
            string rep = unit.EmergencyRepairCompleted ? "DONE" : "REQ";
            SelectedHazardText = $"E-STOP CONTROL LOCKOUT | Inspection: {insp} • Mechanical Repair: {rep}";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardCritBgBrush, CriticalBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (unit.CatastrophicFailure)
        {
            SelectedHazardText = "CATASTROPHIC DRIVETRAIN SEIZURE | UNIT OFFLINE";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardCritBgBrush, CriticalBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (!plcOk)
        {
            SelectedHazardText = "CONTROLLER COMMS LOSS: Nacelle PLC is offline. Try a remote PLC Reboot in View Details or dispatch a crew.";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardCritBgBrush, CriticalBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (tel.GearboxOilLevelPct <= 15.0)
        {
            SelectedHazardText = $"CRITICAL OIL LEVEL ({tel.GearboxOilLevelPct:F1}%) | Seizure/Fire Risk";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardCritBgBrush, CriticalBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (tel.GearboxOilLevelPct <= 30.0)
        {
            SelectedHazardText = $"LOW GEAR OIL ({tel.GearboxOilLevelPct:F1}%) | Schedule Lubrication Service";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardWarnBgBrush, WarningBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (unit.NacelleMoistureAlert)
        {
            SelectedHazardText = "NACELLE MOISTURE ALERT | Inspect Enclosure & Weather Seals in View Details";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardWarnBgBrush, WarningBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else if (unit.InspectedSealIntegrityPct.HasValue && unit.InspectedSealIntegrityPct.Value < 75.0)
        {
            SelectedHazardText = $"WEATHER SEAL DEFECT ({unit.InspectedSealIntegrityPct.Value:F0}%) | Schedule Enclosure Reseal";
            (SelectedHazardBgBrush, SelectedHazardBorderBrush) = (HazardWarnBgBrush, WarningBrush);
            SelectedHazardVisibility = Visibility.Visible;
        }
        else
        {
            SelectedHazardText = string.Empty;
            SelectedHazardVisibility = Visibility.Collapsed;
        }

        SelectedTurbineClueSummary =
            $"State: {unit.OperationalState} | Power: {unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F1} MW | " +
            $"Wind: {localWindMps:F1} m/s | Rotor: {tel.RotorRpm:F1} RPM | Pitch: {tel.PitchAngleDeg:F1}°";
    }

    public void RefreshScadaSensors(ScadaSnapshot snapshot)
    {
        var watched = _session.GetWatchedSensorIds();
        var nextSensorRows = new List<ScadaSensorRowItem>();
        foreach (var sensor in ScadaSensorStatusBuilder.BuildAllSensors(snapshot))
        {
            Brush statusBrush = sensor.HealthLevel switch
            {
                ScadaSensorHealthLevel.CRITICAL or ScadaSensorHealthLevel.COMMS_LOSS => CriticalBrush,
                ScadaSensorHealthLevel.WARNING => WarningBrush,
                _ => NominalBrush
            };
            bool isWatched = watched.Contains(sensor.SensorId);
            bool isAlertOrFault = sensor.HealthLevel != ScadaSensorHealthLevel.ONLINE
                || sensor.SoftGlitchActive
                || sensor.HardwareFaultActive
                || sensor.RebootTicksRemaining > 0;
            nextSensorRows.Add(new ScadaSensorRowItem(
                SensorId: sensor.SensorId,
                Category: sensor.Category,
                LocationDisplay: sensor.LocationDisplay,
                SensorName: sensor.SensorName,
                StatusLabel: sensor.StatusLabel,
                StatusBrush: statusBrush,
                IsWatched: isWatched,
                WatchedLabel: isWatched ? "★ YES" : "-",
                WatchedBrush: isWatched ? NominalBrush : MutedTickBrush,
                IsAlertOrFault: isAlertOrFault,
                HostEntityId: sensor.HostEntityId,
                ComponentKey: sensor.ComponentKey,
                ComponentDisplay: sensor.ComponentDisplay,
                ControllerModuleId: sensor.ControllerModuleId,
                ControllerDisplayName: sensor.ControllerDisplayName));
        }
        SyncCollectionInPlace(ScadaSensors, nextSensorRows);
        SyncFilterOptions(
            SensorCategoryFilters,
            "All Categories",
            nextSensorRows.Select(static r => r.Category).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(static c => c, StringComparer.OrdinalIgnoreCase),
            _selectedSensorCategory);
        SyncFilterOptions(
            SensorLocationFilters,
            "All Locations",
            nextSensorRows.Select(static r => r.LocationDisplay).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(static l => l, StringComparer.OrdinalIgnoreCase),
            _selectedSensorLocation);
        SyncFilterOptions(
            SensorComponentFilters,
            "All Components",
            nextSensorRows.Select(static r => r.ComponentDisplay).Where(static c => !string.IsNullOrWhiteSpace(c)).Distinct(StringComparer.OrdinalIgnoreCase).OrderBy(static c => c, StringComparer.OrdinalIgnoreCase),
            _selectedSensorComponent);
        RefreshSensorsViewAndCount();
        RefreshWatchlist(snapshot);
    }

    private static void SyncFilterOptions(ObservableCollection<string> target, string allLabel, IEnumerable<string> values, string? preservedSelection = null)
    {
        var desired = new List<string> { allLabel };
        desired.AddRange(values);
        if (!string.IsNullOrWhiteSpace(preservedSelection)
            && !desired.Any(v => string.Equals(v, preservedSelection, StringComparison.OrdinalIgnoreCase)))
        {
            desired.Add(preservedSelection);
        }
        if (target.Count == desired.Count && target.SequenceEqual(desired, StringComparer.OrdinalIgnoreCase))
        {
            return;
        }
        // Sync incrementally instead of Clear() so WPF ComboBox SelectedItem bindings do not reset to null mid-tick.
        for (int i = target.Count - 1; i >= 0; i--)
        {
            if (!desired.Any(v => string.Equals(v, target[i], StringComparison.OrdinalIgnoreCase)))
            {
                target.RemoveAt(i);
            }
        }
        for (int i = 0; i < desired.Count; i++)
        {
            int existing = -1;
            for (int j = i; j < target.Count; j++)
            {
                if (string.Equals(target[j], desired[i], StringComparison.OrdinalIgnoreCase))
                {
                    existing = j;
                    break;
                }
            }
            if (existing < 0)
            {
                target.Insert(i, desired[i]);
            }
            else if (existing != i)
            {
                target.Move(existing, i);
            }
        }
    }

    public void RefreshWatchlist(ScadaSnapshot snapshot)
    {
        var entries = _session.GetWatchlistEntries();
        if (entries.Count == 0)
        {
            if (Watchlist.Count > 0) Watchlist.Clear();
            OnPropertyChanged(nameof(WatchlistEmptyVisibility));
            return;
        }

        var sensorMap = ScadaSensorStatusBuilder.BuildAllSensors(snapshot)
            .ToDictionary(static s => s.SensorId, StringComparer.OrdinalIgnoreCase);
        var turbineMap = snapshot.TurbineFleet.Turbines
            .ToDictionary(static t => t.TurbineId, StringComparer.OrdinalIgnoreCase);

        var next = new List<WatchlistRowItem>(entries.Count);
        foreach (var entry in entries)
        {
            if (entry.Kind == WatchlistEntryKind.SENSOR)
            {
                sensorMap.TryGetValue(entry.TargetId, out var s);
                Brush sb = s?.HealthLevel switch
                {
                    ScadaSensorHealthLevel.CRITICAL or ScadaSensorHealthLevel.COMMS_LOSS => CriticalBrush,
                    ScadaSensorHealthLevel.WARNING => WarningBrush,
                    _ => NominalBrush
                };
                int alertCount = _session.GetSensorAlertHistory(entry.TargetId).TotalAlertCount;
                next.Add(new WatchlistRowItem(
                    EntryId: entry.EntryId,
                    Kind: WatchlistEntryKind.SENSOR,
                    TargetId: entry.TargetId,
                    HostEntityId: s?.HostEntityId ?? entry.HostEntityId,
                    TypeLabel: "Sensor",
                    LocationDisplay: s?.LocationDisplay ?? ScadaSensorStatusBuilder.ResolveLocationDisplay(entry.HostEntityId),
                    ItemName: s?.SensorName ?? entry.DisplayName,
                    LiveReadingDisplay: s?.CurrentValueDisplay ?? "--",
                    StatusLabel: s?.StatusLabel ?? "ONLINE",
                    StatusBrush: sb,
                    AlertCountDisplay: alertCount.ToString()));
            }
            else
            {
                turbineMap.TryGetValue(entry.HostEntityId, out var u);
                var tel = u?.SafeTelemetry ?? TurbineComponentTelemetry.Default;
                var (reading, status, brush) = ResolveWatchedComponentSummary(entry.TargetId, u, tel);
                next.Add(new WatchlistRowItem(
                    EntryId: entry.EntryId,
                    Kind: WatchlistEntryKind.TURBINE_COMPONENT,
                    TargetId: entry.TargetId,
                    HostEntityId: entry.HostEntityId,
                    TypeLabel: "Component",
                    LocationDisplay: entry.HostEntityId,
                    ItemName: entry.DisplayName,
                    LiveReadingDisplay: reading,
                    StatusLabel: status,
                    StatusBrush: brush,
                    AlertCountDisplay: "--"));
            }
        }

        SyncCollectionInPlace(Watchlist, next);
        OnPropertyChanged(nameof(WatchlistEmptyVisibility));
        OnPropertyChanged(nameof(WatchlistCountDisplay));
    }

    private static (string Reading, string Status, Brush Brush) ResolveWatchedComponentSummary(
        string componentKey,
        TurbineUnitState? unit,
        TurbineComponentTelemetry tel)
    {
        if (unit is null) return ("--", "OFFLINE", OfflineBrush);
        return componentKey switch
        {
            "drivetrain" => (
                $"Oil {tel.GearboxOilLevelPct:F1}% • {tel.GearboxOilTempC:F1}°C • {tel.GearboxVibrationMmS:F2} mm/s",
                unit.CatastrophicFailure || tel.GearboxOilLevelPct <= 15.0 ? "CRITICAL" : (tel.GearboxOilLevelPct <= 30.0 ? "LOW OIL" : "NOMINAL"),
                unit.CatastrophicFailure || tel.GearboxOilLevelPct <= 15.0 ? CriticalBrush : (tel.GearboxOilLevelPct <= 30.0 ? WarningBrush : NominalBrush)),
            "rotor" => (
                $"{tel.RotorRpm:F1} RPM • Pitch {tel.PitchAngleDeg:F1}° • {tel.AcousticNoiseDba:F1} dBA",
                tel.LeadingEdgeErosionPct >= 45.0 ? "EROSION" : "NOMINAL",
                tel.LeadingEdgeErosionPct >= 45.0 ? WarningBrush : NominalBrush),
            "generator" => (
                $"Stator {tel.StatorWindingTempC:F1}°C • Brg {tel.MainBearingTempC:F1}°C",
                tel.StatorWindingTempC >= 105.0 ? "OVER-TEMP" : "NOMINAL",
                tel.StatorWindingTempC >= 105.0 ? CriticalBrush : NominalBrush),
            "braking" => (
                $"Pads {tel.BrakePadWearPct:F0}% • Disc {tel.BrakeDiscTempC:F0}°C",
                tel.BrakePadWearPct >= 65.0 ? "PADS WORN" : (tel.HoldingBrakeEngaged ? "ENGAGED" : "NOMINAL"),
                tel.BrakePadWearPct >= 65.0 ? WarningBrush : NominalBrush),
            "yaw" => (
                $"Yaw {tel.YawAngleDeg:F0}° • Twist {tel.CableTwistTurns:F2}t",
                unit.NacelleFireActive || tel.SmokeDetected ? "FIRE/SMOKE" : "NOMINAL",
                unit.NacelleFireActive || tel.SmokeDetected ? CriticalBrush : NominalBrush),
            "seal" => (
                $"Humidity {tel.NacelleHumidityPct:F0}% • Moisture {(unit.NacelleMoistureAlert ? "WET" : "DRY")}",
                unit.NacelleMoistureAlert ? "MOISTURE" : "NOMINAL",
                unit.NacelleMoistureAlert ? WarningBrush : NominalBrush),
            "converter" => (
                $"Conv {tel.ConverterTempC:F1}°C • PLC {(unit.PlcHeartbeatOk ? "OK" : "LOSS")}",
                unit.GroundFaultAlarm || !unit.PlcHeartbeatOk ? "ELEC FAULT" : "NOMINAL",
                unit.GroundFaultAlarm || !unit.PlcHeartbeatOk ? CriticalBrush : NominalBrush),
            _ => (
                $"Health {unit.OverallHealthPct:F1}% • LPS {(tel.LpsIntact ? "OK" : "CHECK")}",
                !tel.LpsIntact ? "LPS FAULT" : "NOMINAL",
                !tel.LpsIntact ? WarningBrush : NominalBrush)
        };
    }

    private static readonly Brush InspectionOtherBrush = Freeze(Color.FromRgb(203, 213, 225));

    public void RefreshInspectionsFromCurrentSnapshot()
    {
        RefreshInspections(_session.CurrentSnapshot);
    }

    public int AddCustomInspectionTracker(
        string locationId,
        bool applyToAllTurbines,
        string description,
        InspectionTrackerType type,
        int intervalDays,
        string? linkedTemplateId,
        string? notes,
        int? initialLastCompletedDay)
    {
        int added = 0;
        if (applyToAllTurbines)
        {
            var turbineIds = _session.CurrentSnapshot.TurbineFleet.Turbines
                .Select(static t => t.TurbineId)
                .OrderBy(static id => id, StringComparer.OrdinalIgnoreCase)
                .ToList();
            foreach (var turId in turbineIds)
            {
                if (_session.AddCustomInspectionTracker(turId, description, type, intervalDays, linkedTemplateId, notes, initialLastCompletedDay) is not null)
                {
                    added++;
                }
            }
        }
        else
        {
            if (_session.AddCustomInspectionTracker(locationId, description, type, intervalDays, linkedTemplateId, notes, initialLastCompletedDay) is not null)
            {
                added = 1;
            }
        }

        if (added > 0)
        {
            RefreshInspections(_session.CurrentSnapshot);
            LastCommandStatus = added == 1
                ? $"Added custom inspection tracker for {locationId}: {description}."
                : $"Added {added} custom inspection trackers across commissioned turbines: {description}.";
        }
        return added;
    }

    public bool UpdateCustomInspectionTracker(
        string trackerId,
        string locationId,
        string description,
        InspectionTrackerType type,
        int intervalDays,
        string? linkedTemplateId,
        string? notes)
    {
        bool ok = _session.UpdateCustomInspectionTracker(trackerId, locationId, description, type, intervalDays, linkedTemplateId, notes);
        if (ok)
        {
            RefreshInspections(_session.CurrentSnapshot);
            LastCommandStatus = $"Updated custom inspection tracker {trackerId} ({locationId}).";
        }
        return ok;
    }

    public bool MarkCustomInspectionCompletedToday(string trackerId)
    {
        int today = Math.Max(1, _session.CurrentSnapshot.WeatherSite.DayNumber);
        bool ok = _session.MarkCustomInspectionCompleted(trackerId, today);
        if (ok)
        {
            RefreshInspections(_session.CurrentSnapshot);
            LastCommandStatus = $"Recorded inspection tracker {trackerId} completed on Day {today}.";
        }
        return ok;
    }

    public bool DeleteCustomInspectionTracker(string trackerId)
    {
        bool ok = _session.DeleteCustomInspectionTracker(trackerId);
        if (ok)
        {
            RefreshInspections(_session.CurrentSnapshot);
            LastCommandStatus = $"Deleted custom inspection tracker {trackerId}.";
        }
        return ok;
    }

    private void RefreshInspections(ScadaSnapshot snapshot)
    {
        var customTrackers = _session.GetCustomInspectionTrackers();
        var dataRows = InspectionTrackerCatalog.BuildRows(
            snapshot,
            customTrackers,
            _turbineModels,
            groupFleetSweeps: _inspectionsGroupFleetSweeps);

        var nextRows = new List<InspectionTrackerRowItem>(dataRows.Count);
        foreach (var d in dataRows)
        {
            Brush typeBrush = d.TrackerType switch
            {
                InspectionTrackerType.SAFETY => InfoAccentBrush,
                InspectionTrackerType.MAINTENANCE => NominalBrush,
                _ => InspectionOtherBrush
            };
            Brush dueBrush = d.Urgency switch
            {
                InspectionDueUrgency.OVERDUE => CriticalBrush,
                InspectionDueUrgency.DUE_SOON => WarningBrush,
                _ => PrimaryTextBrush
            };
            FontWeight dueWeight = d.Urgency == InspectionDueUrgency.NOMINAL
                ? FontWeights.Normal
                : FontWeights.Bold;

            string tip = $"{d.LocationDisplay} | {d.Description}\nCycle: {d.CycleWindowDisplay}";
            if (!string.IsNullOrWhiteSpace(d.ActiveWorkOrderSummary))
            {
                tip += $"\nOpen Work Order: {d.ActiveWorkOrderSummary}";
            }
            tip += d.IsCustom
                ? "\nDouble-click to edit, log completion, or dispatch crew."
                : "\nDouble-click to inspect details or dispatch crew.";

            nextRows.Add(new InspectionTrackerRowItem(
                RowKey: d.RowKey,
                LocationDisplay: d.LocationDisplay,
                Description: d.Description,
                TypeDisplay: d.TypeDisplay,
                TypeBrush: typeBrush,
                LastTestDisplay: d.LastTestDisplay,
                DueDisplay: d.DueDisplay,
                DueBrush: dueBrush,
                DueFontWeight: dueWeight,
                UrgencySortKey: d.UrgencySortKey,
                LastTestSortKey: d.LastTestSortKey,
                RowToolTip: tip,
                Data: d));
        }

        SyncCollectionInPlace(Inspections, nextRows);
        RefreshInspectionsViewAndCount();
    }

    private static void SyncCollectionInPlace<T>(ObservableCollection<T> target, IReadOnlyList<T> next)
    {
        for (int i = 0; i < next.Count; i++)
        {
            if (i < target.Count)
            {
                if (!EqualityComparer<T>.Default.Equals(target[i], next[i]))
                {
                    target[i] = next[i];
                }
            }
            else
            {
                target.Add(next[i]);
            }
        }

        while (target.Count > next.Count)
        {
            target.RemoveAt(target.Count - 1);
        }
    }

    private void ExecuteToggleLoto()
    {
        var unit = _session.CurrentSnapshot.TurbineFleet.Turbines.FirstOrDefault(t => t.TurbineId == _selectedTurbineId);
        if (unit is null) return;

        if (!unit.LotoLocked)
        {
            DispatchUnitCommand(
                CommandType.ENGAGE_TURBINE_LOTO,
                new Dictionary<string, string>(),
                $"Lock-Out / Tag-Out (LOTO) engaged on {_selectedTurbineId}.");
            return;
        }

        if (ConfirmRemoveLoto is not null && !ConfirmRemoveLoto(_selectedTurbineId))
        {
            LastCommandStatus = $"LOTO removal on {_selectedTurbineId} cancelled.";
            return;
        }

        DispatchUnitCommand(
            CommandType.REMOVE_TURBINE_LOTO,
            new Dictionary<string, string>(),
            $"Lock-Out / Tag-Out (LOTO) removed from {_selectedTurbineId}.");
    }

    private void ExecuteUnitEmergencyStop()
    {
        if (!CanEmergencyStopSelectedUnit) return;
        double windMps = _session.CurrentSnapshot.WeatherSite.FreeStreamWindSpeedMps;
        if (ConfirmUnitEmergencyStop is not null && !ConfirmUnitEmergencyStop(_selectedTurbineId, windMps))
        {
            LastCommandStatus = $"Unit Emergency Stop on {_selectedTurbineId} cancelled.";
            return;
        }

        DispatchUnitCommand(
            CommandType.EMERGENCY_STOP_TURBINE,
            new Dictionary<string, string>(),
            $"Command queued: Unit Emergency Stop sent to {_selectedTurbineId}.");
    }

    private void ExecutePlantEmergencyStop()
    {
        var snap = _session.CurrentSnapshot;
        if (snap.PlantBessGrid.PlantEmergencyActive)
        {
            bool resetReady = snap.PlantBessGrid.PlantEmergencyPhase == PlantEmergencyPhase.STEP_8_READY_FOR_RESET
                && snap.PlantBessGrid.PlantSafetyInspectionPassed;
            if (!resetReady)
            {
                LastCommandStatus = "Emergency system reset locked. Complete a Plant-Wide Safety Inspection (7 areas) first.";
                return;
            }

            var resetReq = new FleetSupervisoryConfirmRequest(
                Action: FleetSupervisoryAction.RESTART,
                DialogTitle: "CONFIRM PLANT SYS ARM",
                TargetLine: "PLANT EMERGENCY SYSTEM  ->  SYS ARM TO NORMAL DISPATCH",
                ImpactSummary: "Execute multi-system Plant SYS ARM verification, release External Contractor jobs from shelter-in-place hold, and unlock turbine starts, breaker closes, and plant crew dispatch. Electrical isolation breakers and parked turbines remain isolated until manually restored.",
                IsHighRisk: false,
                AffectedCount: snap.TurbineFleet.Turbines.Count,
                SkippedCount: 0,
                EligibleTurbineIds: snap.TurbineFleet.Turbines.Select(static t => t.TurbineId).ToList());

            if (ConfirmFleetEmergencyStop is not null && !ConfirmFleetEmergencyStop(resetReq))
            {
                LastCommandStatus = "Plant SYS ARM cancelled.";
                return;
            }

            var resetRes = _session.SubmitAction(new CommandEnvelope(
                CommandId: NextCommandId(),
                IssuedAtTick: snap.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "SUB-001",
                CommandType: CommandType.RESET_PLANT_EMERGENCY,
                Payload: new Dictionary<string, string>(),
                ActionBtnTag: "ACTION_BTN:PLANT:SYS_ARM",
                ActionBtnControlId: "WP_ACT_PLANT_EMERGENCY"));

            if (resetRes.IsValid)
            {
                _pendingPlantEmergencyTarget = false;
                _pendingPlantEmergencyIssuedTick = snap.Tick;
                PlantEmergencyButtonLabel = "SYS ARM";
                CanPlantEmergencyStop = false;
                IsPlantEmergencyResetReady = false;
                IsPlantEmergencyArming = true;
                PlantEmergencyActionState = _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;
                LastCommandStatus = "Command queued: Plant Emergency SYS ARM sequence initiated.";
            }
            else
            {
                LastCommandStatus = resetRes.RejectionReason ?? "Plant SYS ARM rejected.";
            }
            return;
        }

        int totalUnits = snap.TurbineFleet.Turbines.Count;
        int lotoUnits = snap.TurbineFleet.Turbines.Count(static t => t.LotoLocked);
        int affectedUnits = Math.Max(0, totalUnits - lotoUnits);
        double windMps = snap.WeatherSite.FreeStreamWindSpeedMps;
        var eligibleIds = snap.TurbineFleet.Turbines.Where(static t => !t.LotoLocked).Select(static t => t.TurbineId).ToList();
        var confirmReq = new FleetSupervisoryConfirmRequest(
            Action: FleetSupervisoryAction.EMERGENCY_STOP,
            DialogTitle: "CONFIRM PLANT EMERGENCY SHUTDOWN",
            TargetLine: $"PLANT EMERGENCY SHUTDOWN  ->  ALL PLANT SYSTEMS ({affectedUnits} TURBINE(S))",
            ImpactSummary: "Sound GENERAL ALARM evacuation klaxon, evacuate Plant Crews (active projects fail with abandonment damage risk; field crews return to maintenance bay), shelter External Contractors in place (911 responses remain active), then sequentially place BESS in IDLE, Spin-Down / Park all turbines, isolate all electrical stations, and normalize fleet controls while preserving existing LOTO locks. Requires a 7-area Plant-Wide Safety Inspection before reset.",
            IsHighRisk: true,
            AffectedCount: affectedUnits,
            SkippedCount: lotoUnits,
            EligibleTurbineIds: eligibleIds);

        if (ConfirmFleetEmergencyStop is not null)
        {
            if (!ConfirmFleetEmergencyStop(confirmReq))
            {
                LastCommandStatus = "Plant Emergency Shutdown cancelled.";
                return;
            }
        }
        else if (ConfirmPlantEmergencyStop is not null && !ConfirmPlantEmergencyStop(affectedUnits, windMps))
        {
            LastCommandStatus = "Plant Emergency Shutdown cancelled.";
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.PLANT_EMERGENCY_STOP,
            Payload: new Dictionary<string, string>(),
            ActionBtnTag: "ACTION_BTN:PLANT:EMERGENCY_STOP",
            ActionBtnControlId: "WP_ACT_PLANT_EMERGENCY"));

        if (res.IsValid)
        {
            _pendingPlantEmergencyTarget = true;
            _pendingPlantEmergencyIssuedTick = snap.Tick;
            IsPlantEmergencyActive = true;
            IsPlantEmergencyResetReady = false;
            IsPlantEmergencyArming = false;
            PlantEmergencyBannerVisibility = Visibility.Visible;
            PlantEmergencyBannerText = "PLANT EMERGENCY TRIP ACTIVE // GENERAL ALARM: EVACUATION & SEQUENTIAL ISOLATION IN PROGRESS";
            PlantEmergencyButtonLabel = "ISOLATING PLANT...";
            CanPlantEmergencyStop = false;
            PlantEmergencyActionState = _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;
            _audioService?.TriggerImmediateGeneralEvacuationAlarm();
            LastCommandStatus = "GENERAL ALARM: Plant Emergency Shutdown initiated. Crews evacuating; sequential plant isolation in progress.";
        }
        else
        {
            LastCommandStatus = res.RejectionReason ?? "Plant Emergency Shutdown rejected.";
        }
    }

    public void SubmitBuiltDispatchCommand(CommandEnvelope command)
    {
        var res = _session.SubmitCommand(command);
        LastCommandStatus = res.IsValid
            ? $"Dispatch submitted for {command.TargetEntityId ?? "site"} ({command.CommandType})."
            : (res.RejectionReason ?? "Dispatch command rejected.");
    }

    public void AcknowledgeAuthorityFine(string noticeId)
    {
        _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: null,
            CommandType: CommandType.ACKNOWLEDGE_AUTHORITY_FINE,
            Payload: new Dictionary<string, string> { ["noticeId"] = noticeId }));
    }

    private void RefreshPlantCrewSummary(ScadaSnapshot snapshot)
    {
        var roster = snapshot.WorkEmergency.CrewRoster ?? DispatchCatalog.CreateInitialCrewRoster();
        var plantCrews = roster.Where(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE).ToList();
        if (plantCrews.Count == 0)
        {
            PlantCrewSummaryDisplay = "Plant Workforce: No active crews";
            PlantCrewSummaryBrush = OfflineBrush;
            return;
        }

        var primary = plantCrews[0];
        int ready = plantCrews.Count(static c => c.Status == CrewOperationalStatus.NOMINAL);
        string primaryStatusLabel = primary.Status == CrewOperationalStatus.CREW_REST ? "CREW REST" : primary.Status.ToString();
        PlantCrewSummaryDisplay = plantCrews.Count == 1
            ? $"{primary.DisplayName}: {primaryStatusLabel} (Stamina {primary.FatiguePct:F0}%)"
            : $"Plant Crews Ready: {ready}/{plantCrews.Count} (Avg Stamina {snapshot.WorkEmergency.CrewFatiguePct:F0}%)";
        PlantCrewSummaryBrush = primary.Status switch
        {
            CrewOperationalStatus.EMERGENCY => CriticalBrush,
            CrewOperationalStatus.FATIGUED => WarningBrush,
            CrewOperationalStatus.WORKING => InfoAccentBrush,
            CrewOperationalStatus.UNAVAILABLE or CrewOperationalStatus.CREW_REST => LotoBrush,
            _ => NominalBrush
        };
    }

    private void RefreshElectricalAssets(ScadaSnapshot snapshot)
    {
        var assets = snapshot.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets();
        var rows = new List<ElectricalAssetRowItem>(assets.Count);
        foreach (var a in assets)
        {
            string capturedId = a.AssetId;
            string capturedName = a.DisplayName;
            bool isLoto = a.LotoLocked;
            bool isIsolated = !a.BreakerClosed;

            // Reconcile pending breaker or Electrical LOTO transitions strictly on engine confirmation, interlock block, or tracker rejection.
            bool? pendingBreakerTarget = null;
            if (_pendingBreakerTargets.TryGetValue(a.AssetId, out var pb))
            {
                bool blocked = snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED
                    || (pb.TargetClosed && (a.LotoLocked || a.Faulted || a.EmergencyLockout || a.FireActive));
                if (a.BreakerClosed == pb.TargetClosed || blocked)
                {
                    _pendingBreakerTargets.Remove(a.AssetId);
                }
                else
                {
                    pendingBreakerTarget = pb.TargetClosed;
                }
            }

            bool? pendingLotoTarget = null;
            if (_pendingElectricalLotoTargets.TryGetValue(a.AssetId, out var pl))
            {
                bool blocked = snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED;
                if (a.LotoLocked == pl.TargetLocked || blocked)
                {
                    _pendingElectricalLotoTargets.Remove(a.AssetId);
                }
                else
                {
                    pendingLotoTarget = pl.TargetLocked;
                }
            }

            var (statusLabel, statusBrush, rowBg) = a.FireActive
                ? ("FIRE!", CriticalBrush, CriticalBgBrush)
                : (a.Faulted || a.EmergencyLockout
                    ? ("FAULT LOCKOUT", CriticalBrush, NeutralRowBgBrush)
                    : (pendingLotoTarget.HasValue
                        ? (pendingLotoTarget.Value ? ("LOCKING LOTO...", InfoAccentBrush, InfoBgBrush) : ("REMOVING LOTO...", InfoAccentBrush, InfoBgBrush))
                        : (pendingBreakerTarget.HasValue
                            ? (pendingBreakerTarget.Value ? ("CLOSING...", InfoAccentBrush, InfoBgBrush) : ("OPENING...", InfoAccentBrush, InfoBgBrush))
                            : (isLoto
                                ? ("LOTO (LOCKED)", LotoBrush, LotoSurfaceBgBrush)
                                : (isIsolated
                                    ? ("ISOLATED", WarningBrush, Brushes.Transparent)
                                    : ("ENERGIZED", NominalBrush, Brushes.Transparent))))));

            string isolateBtnLabel = pendingBreakerTarget.HasValue
                ? (pendingBreakerTarget.Value ? "Closing..." : "Opening...")
                : (a.BreakerClosed ? "Isolate / Open" : "Restore / Close");
            bool canIsolateOrRestore = !pendingBreakerTarget.HasValue
                && !pendingLotoTarget.HasValue
                && (a.BreakerClosed || (!a.LotoLocked && !a.Faulted && !a.EmergencyLockout && !a.FireActive));

            string lotoBtnLabel = pendingLotoTarget.HasValue
                ? (pendingLotoTarget.Value ? "Engaging LOTO..." : "Removing LOTO...")
                : (isLoto ? "Remove LOTO" : "Engage LOTO");
            bool canToggleLoto = !pendingLotoTarget.HasValue
                && !pendingBreakerTarget.HasValue
                && (isLoto || isIsolated);

            rows.Add(new ElectricalAssetRowItem(
                AssetId: a.AssetId,
                DisplayName: a.DisplayName,
                VoltageClass: a.VoltageClass,
                ScopeDisplay: a.LinkedFeederOrScope,
                StatusLabel: statusLabel,
                StatusBrush: statusBrush,
                RowBackgroundBrush: rowBg,
                IsolateButtonLabel: isolateBtnLabel,
                CanIsolateOrRestore: canIsolateOrRestore,
                LotoButtonLabel: lotoBtnLabel,
                CanToggleLoto: canToggleLoto,
                IsolateOrRestoreCommand: new RelayCommand(_ => ToggleElectricalIsolation(capturedId, a.BreakerClosed)),
                ToggleLotoCommand: new RelayCommand(_ => ToggleElectricalLoto(capturedId, capturedName, isLoto))));
        }

        SyncCollectionInPlace(ElectricalAssets, rows);

        // Update quick System-Level Grid Breaker & BESS controls in WP-DETAIL-CARD (with immediate pending feedback).
        (string Label, Brush Brush) FormatQuickBreaker(string prefix, ElectricalAssetState? a)
        {
            if (a is null) return ($"{prefix}: CLOSED", NominalBrush);
            if (a.FireActive) return ($"{prefix}: FIRE!", CriticalBrush);
            if (a.Faulted || a.EmergencyLockout) return ($"{prefix}: FAULT", CriticalBrush);
            if (_pendingElectricalLotoTargets.TryGetValue(a.AssetId, out var pl))
            {
                return (pl.TargetLocked ? $"{prefix}: LOCKING..." : $"{prefix}: UNLOCKING...", InfoAccentBrush);
            }
            if (_pendingBreakerTargets.TryGetValue(a.AssetId, out var pb))
            {
                return (pb.TargetClosed ? $"{prefix}: CLOSING..." : $"{prefix}: OPENING...", InfoAccentBrush);
            }
            if (a.LotoLocked) return ($"{prefix}: LOTO", LotoBrush);
            return a.BreakerClosed ? ($"{prefix}: CLOSED", NominalBrush) : ($"{prefix}: OPEN", WarningBrush);
        }

        var sub = assets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
        var fa = assets.FirstOrDefault(a => string.Equals(a.AssetId, "FDR-001", StringComparison.OrdinalIgnoreCase));
        var fb = assets.FirstOrDefault(a => string.Equals(a.AssetId, "FDR-002", StringComparison.OrdinalIgnoreCase));
        var bess = assets.FirstOrDefault(a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));

        (SubstationBreakerLabel, SubstationBreakerBrush) = FormatQuickBreaker("138kV POI", sub);
        (FeederABreakerLabel, FeederABreakerBrush) = FormatQuickBreaker("Feeder A", fa);
        (FeederBBreakerLabel, FeederBBreakerBrush) = FormatQuickBreaker("Feeder B", fb);
        (BessBreakerLabel, BessBreakerBrush) = FormatQuickBreaker("BESS Brk", bess);

        var plant = snapshot.PlantBessGrid;
        bool bessAvailable = plant.AuxBusSource != AuxBusSource.DE_ENERGIZED
            && (bess is null || (bess.BreakerClosed && !bess.LotoLocked && !bess.Faulted && !bess.EmergencyLockout));
        CanCommandBess = bessAvailable;

        // Reconcile pending BESS PCS mode strictly once the engine confirms, locks out, or rejects.
        if (_pendingBessMode.HasValue)
        {
            string pendingBessTag = $"ACTION_BTN:BESS:PCS_MODE:{_pendingBessMode.Value.ToString().ToUpperInvariant()}";
            var trackerState = _session.ActionButtons.ResolveState(
                pendingBessTag,
                "BES-001",
                isConfirmedOnSnapshot: plant.BessPcsMode == _pendingBessMode.Value);
            bool trackerRejected = trackerState == ActionButtonLifecycleState.REJECTED;
            if (!bessAvailable || plant.BessPcsMode == _pendingBessMode.Value || trackerRejected)
            {
                _pendingBessMode = null;
            }
        }

        string auxShort = plant.AuxBusSource switch
        {
            AuxBusSource.BESS_ISLANDED_PCS => "BESS ISLAND",
            AuxBusSource.BACKUP_DIESEL_GENERATOR => "DIESEL GEN",
            AuxBusSource.UPS_BATTERY => "UPS",
            AuxBusSource.DE_ENERGIZED => "DEAD BUS",
            _ => "GRID AUX"
        };

        bool bessSwitching = _pendingBessMode.HasValue && _pendingBessMode.Value != plant.BessPcsMode;
        BessPcsMode displayBessMode = _pendingBessMode ?? plant.BessPcsMode;

        string modeShort = bessSwitching
            ? $"SWITCHING → {FormatBessModeShort(_pendingBessMode!.Value)}..."
            : plant.BessPcsMode switch
            {
                BessPcsMode.AUTO_PLANT_BALANCE => $"AUTO ({plant.AutoBalanceSubState})",
                BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT => plant.PoiImportMw > 0.05
                    ? $"CHARGING (GRID IMPORT {plant.PoiImportMw:0.#} MW)"
                    : $"CHARGING (-{plant.BessRatedPowerMw:0.#} MW)",
                BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE => $"DISCHARGING (+{plant.BessRatedPowerMw:0.#} MW)",
                BessPcsMode.ISLANDED_BLACK_START => "BLACK-START AUX",
                BessPcsMode.FAULT_ISOLATED => "ISOLATED / LOTO",
                _ => "IDLE STANDBY"
            };
        bool hasBess = plant.BessCapacityMwh > 0.01 && plant.BessRatedPowerMw > 0.01;
        BessSystemSummaryDisplay = !hasBess
            ? (plant.SubstationTier <= 0
                ? "NO SUBSTATION / NO BESS INSTALLED • Open Construction..."
                : $"NO BESS INSTALLED • Open Construction... to add BESS • {auxShort}")
            : $"BESS {plant.BessSocPct:F1}% ({plant.BessRatedPowerMw:F0}MW/{plant.BessCapacityMwh:F0}MWh) • {modeShort} • {auxShort}";
        BessSystemBrush = !hasBess
            ? MutedTickBrush
            : (!bessAvailable
                ? (bess?.LotoLocked == true ? LotoBrush : WarningBrush)
                : (bessSwitching
                    ? InfoAccentBrush
                    : (plant.BessPcsMode == BessPcsMode.AUTO_PLANT_BALANCE && plant.AutoBalanceSubState == BessAutoBalanceSubState.INHIBITED
                        ? WarningBrush
                        : (plant.BessSocPct < 20.0 ? WarningBrush : (plant.BessPcsMode == BessPcsMode.IDLE ? InfoAccentBrush : NominalBrush)))));

        bool autoActive = displayBessMode == BessPcsMode.AUTO_PLANT_BALANCE;
        bool idleActive = displayBessMode == BessPcsMode.IDLE;
        bool chargeActive = displayBessMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT;
        bool dischargeActive = displayBessMode is BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE;
        bool blkStartActive = displayBessMode == BessPcsMode.ISLANDED_BLACK_START;

        BessAutoBorder = autoActive ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        BessIdleBorder = idleActive ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        BessChargeBorder = chargeActive ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        BessDischargeBorder = dischargeActive ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;
        BessBlackStartBorder = blkStartActive ? SpeedActiveBorderBrush : SpeedDefaultBorderBrush;

        ScadaButtonVisualState activeState = bessSwitching ? ScadaButtonVisualState.Executing : ScadaButtonVisualState.Selected;
        BessAutoVisualState = _errorBessMode == BessPcsMode.AUTO_PLANT_BALANCE
            ? ScadaButtonVisualState.Error
            : (autoActive ? activeState : ScadaButtonVisualState.Normal);
        BessIdleVisualState = _errorBessMode == BessPcsMode.IDLE
            ? ScadaButtonVisualState.Error
            : (idleActive ? activeState : ScadaButtonVisualState.Normal);
        BessChargeVisualState = _errorBessMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT
            ? ScadaButtonVisualState.Error
            : (chargeActive ? activeState : ScadaButtonVisualState.Normal);
        BessDischargeVisualState = _errorBessMode is BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE
            ? ScadaButtonVisualState.Error
            : (dischargeActive ? activeState : ScadaButtonVisualState.Normal);
        BessBlackStartVisualState = _errorBessMode == BessPcsMode.ISLANDED_BLACK_START
            ? ScadaButtonVisualState.Error
            : (blkStartActive ? activeState : ScadaButtonVisualState.Normal);
        _errorBessMode = null;
    }

    private void RefreshPlantWideOverview(ScadaSnapshot snapshot)
    {
        var plant = snapshot.PlantBessGrid;
        var wx = snapshot.WeatherSite;
        var turbines = snapshot.TurbineFleet.Turbines;
        var kpis = snapshot.PlantKpis;

        int totalUnits = turbines.Count;
        int onlineUnits = turbines.Count(static t =>
            t.OperationalState is TurbineOperationalState.NOMINAL
                or TurbineOperationalState.POWER_MAX
                or TurbineOperationalState.DERATED
                or TurbineOperationalState.CURTAILMENT);
        int curtailedUnits = turbines.Count(static t => t.OperationalState == TurbineOperationalState.CURTAILMENT);
        int lotoUnits = turbines.Count(static t => t.LotoLocked || t.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE);
        int faultUnits = turbines.Count(static t =>
            t.OperationalState == TurbineOperationalState.FAULT_TRIP
            || t.CatastrophicFailure
            || t.NacelleFireActive
            || t.EmergencyStopLockout);
        double fleetRatedMw = turbines.Sum(static t => t.RatedPowerMw);

        PlantOverviewBadgeDisplay = plant.SubstationTier <= 0
            ? $"NO SUBSTATION (TIER 0)  •  {onlineUnits}/{totalUnits} ONLINE"
            : $"SUB TIER {plant.SubstationTier}  •  {onlineUnits}/{totalUnits} ONLINE";
        PlantOverviewBadgeBrush = faultUnits > 0 || plant.UtilityBlackoutActive
            ? CriticalBrush
            : (lotoUnits > 0 || curtailedUnits > 0 ? WarningBrush : NominalBrush);

        PlantStatGenValue = $"{kpis.TotalOutputMw:F1} / {fleetRatedMw:F0} MW";
        PlantStatGenSub = $"Avail {kpis.PlantAvailabilityPct:F0}% • CF {kpis.CapacityFactorPct:F0}%";

        PlantStatDemandValue = $"{plant.GridDemandMw:F1} MW";
        PlantStatDemandSub = $"Cap {plant.MaxExportMw:F0} • Ext {plant.ExternalGridFeedMw:F1} MW";

        double netPerHourUsd = (plant.TickRevenueUsd - plant.TickOpexUsd) * 60.0;
        string netSign = netPerHourUsd >= 0.0 ? "+" : "-";
        PlantStatMarketValue = $"${plant.SpotPriceUsdPerMwh:F1}/MWh";
        PlantStatMarketSub = $"Net {netSign}${Math.Abs(netPerHourUsd):N0}/hr • PPA {plant.PpaShareRatio * 100.0:F0}%";
        PlantStatMarketBrush = plant.SpotPriceUsdPerMwh < 0.0
            ? CriticalBrush
            : (plant.SpotPriceUsdPerMwh < 15.0 ? WarningBrush : NominalBrush);

        PlantStatFleetValue = $"{onlineUnits} / {totalUnits} Online";
        PlantStatFleetSub = $"Curt {curtailedUnits} • LOTO {lotoUnits} • Flt {faultUnits}";
        PlantStatFleetBrush = faultUnits > 0
            ? CriticalBrush
            : (lotoUnits > 0 || curtailedUnits > 0 ? WarningBrush : NominalBrush);

        string auxShort = plant.AuxBusSource switch
        {
            AuxBusSource.BESS_ISLANDED_PCS => "BESS ISL",
            AuxBusSource.BACKUP_DIESEL_GENERATOR => "DIESEL",
            AuxBusSource.UPS_BATTERY => "UPS",
            AuxBusSource.DE_ENERGIZED => "DEAD BUS",
            _ => "GRID AUX"
        };
        bool hasInstalledBess = plant.BessCapacityMwh > 0.01 && plant.BessRatedPowerMw > 0.01;
        PlantStatBessValue = hasInstalledBess
            ? $"{plant.BessSocPct:F0}% ({plant.BessRatedPowerMw:F0} MW)"
            : "Not Built";
        PlantStatBessSub = hasInstalledBess
            ? $"SoH {plant.BessSohPct:F1}% • {auxShort}"
            : "Use Construction...";
        PlantStatBessBrush = !hasInstalledBess
            ? MutedTickBrush
            : (plant.BessOffGasDetected || plant.BessThermalLockoutActive || plant.AuxBusSource == AuxBusSource.DE_ENERGIZED
                ? CriticalBrush
                : (plant.BessHvacFaulted || plant.BessSocPct < 20.0 ? WarningBrush : NominalBrush));

        string curtShort = plant.ActiveCurtailmentCause switch
        {
            CurtailmentCause.AGC_GRID_ORDER => "AGC",
            CurtailmentCause.TRANSMISSION_CONGESTION => "CONG",
            CurtailmentCause.ECONOMIC_FLOOR => "ECON",
            CurtailmentCause.MANUAL_POI_CAP => "MANUAL",
            _ => (wx.WildlifeCurtailmentActive ? "WILDLIFE"
                : (wx.ShadowFlickerWindowActive && wx.ShadowFlickerCurtailmentEnabled ? "FLICKER" : "NONE"))
        };
        PlantStatWeatherValue = $"{wx.AmbientTempC:F1}°C • {wx.FreeStreamWindSpeedMps:F1} m/s";
        PlantStatWeatherSub = $"WO {snapshot.WorkEmergency.ActiveWorkOrderCount} • Curt: {curtShort}";

        var assets = plant.ElectricalAssets is { Count: > 0 }
            ? plant.ElectricalAssets
            : DispatchPricingPolicy.CreateDefaultElectricalAssets();
        var abnormal = new List<string>();
        bool anyCritical = plant.UtilityBlackoutActive;
        bool anyLotoOnly = false;
        foreach (var a in assets)
        {
            if (a.FireActive) { abnormal.Add($"{a.AssetId}[FIRE]"); anyCritical = true; }
            else if (a.Faulted || a.EmergencyLockout) { abnormal.Add($"{a.AssetId}[FAULT]"); anyCritical = true; }
            else if (a.LotoLocked) { abnormal.Add($"{a.AssetId}[LOTO]"); anyLotoOnly = true; }
            else if (!a.BreakerClosed) { abnormal.Add($"{a.AssetId}[OPEN]"); }
        }

        if (plant.UtilityBlackoutActive)
        {
            PlantSwitchyardSummary = abnormal.Count > 0
                ? $"138kV UTILITY BLACKOUT  •  {string.Join(", ", abnormal)}"
                : "138 kV UTILITY BLACKOUT | Aux Bus and Ramp-In available in BESS & Switchyard";
            PlantSwitchyardBrush = CriticalBrush;
        }
        else if (abnormal.Count > 0)
        {
            PlantSwitchyardSummary = $"Switchyard Isolation: {string.Join(", ", abnormal)}  •  Manage in BESS & Switchyard";
            PlantSwitchyardBrush = anyCritical ? CriticalBrush : (anyLotoOnly ? LotoBrush : WarningBrush);
        }
        else
        {
            int feederCount = assets.Count(static a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase));
            PlantSwitchyardSummary = $"Switchyard: ALL BREAKERS CLOSED (POI, BESS, {feederCount} Feeders)  •  Alarm Rail: {kpis.ActiveAlarmCount} active";
            PlantSwitchyardBrush = NominalBrush;
        }

        // Compute BL-068 / BL-086 Hero KPIs, Hybrid 1 Moving-Pip Power Balance, Split-Color Price & Calm Status Strip
        var balance = PlantOverviewMetricsCalculator.ComputePowerBalance(snapshot);
        var price = PlantOverviewMetricsCalculator.ComputeMarketPrice(snapshot);
        var strip = PlantOverviewMetricsCalculator.ComputeStatusStrip(snapshot);
        var cash = PlantOverviewMetricsCalculator.ComputeCashBalance(snapshot, IsStandbyMode);
        _latestPowerBalance = balance;
        _latestMarketPrice = price;

        PlantOverviewFleetBadgeText = strip.FleetBadgeText;
        PlantOverviewBadgeBrush = strip.FleetBadgeSeverity switch
        {
            OverviewStatusSeverity.CRITICAL => CriticalBrush,
            OverviewStatusSeverity.WARNING => WarningBrush,
            _ => NominalBrush
        };

        PlantHeroGenNumber = $"{balance.GenerationMw:F1}";
        PlantHeroGenBrush = balance.IsBlackout
            ? CriticalBrush
            : (balance.IsCurtailed ? WarningBrush : WhiteBrush);
        PlantHeroGenPipBrush = balance.ZoneKind == PowerBalanceZoneKind.SURPLUS_NEGATIVE_LOSS || balance.IsBlackout
            ? CriticalBrush
            : (balance.IsCurtailed ? WarningBrush : NominalBrush);
        PlantHeroGenBorderBrush = balance.IsBlackout
            ? CriticalBrush
            : (balance.IsCurtailed ? WarningBrush : HeroNeutralBorderBrush);

        PlantHeroDemandNumber = $"{balance.GridDemandMw:F1}";
        PlantHeroCashRateText = cash.FormattedNetPerHour;
        PlantHeroCashRateBrush = IsStandbyMode
            ? MutedTextBrush
            : (cash.IsNegativeCashflow ? CriticalBrush : NominalBrush);
        (PlantHeroCashBgBrush, PlantHeroCashBorderBrush, PlantHeroCashValueBrush) = cash.Severity switch
        {
            OverviewStatusSeverity.CRITICAL => (StatusCritBgBrush, CriticalBrush, StatusCritFgBrush),
            OverviewStatusSeverity.WARNING => (StatusWarnBgBrush, WarningBrush, StatusWarnFgBrush),
            _ => (HeroTileBgBrush, HeroNeutralBorderBrush, WhiteBrush)
        };
        PlantBalanceHeaderText = balance.HeaderContextText;
        PlantBalanceBadgeText = balance.BalanceBadgeText;
        PlantBalanceBadgeBrush = balance.ZoneKind switch
        {
            PowerBalanceZoneKind.SURPLUS_NEGATIVE_LOSS or PowerBalanceZoneKind.BLACKOUT_OFFLINE => CriticalBrush,
            PowerBalanceZoneKind.DEFICIT_EXTERNAL => SkyBlueBrush,
            _ => NominalBrush
        };

        PlantHeroPriceNumber = price.FormattedPrice;
        PlantHeroPriceTierLabel = price.TierLabel;
        PlantHeroPriceBrush = price.Tier switch
        {
            MarketPriceTier.NEGATIVE => CriticalBrush,
            MarketPriceTier.LOW or MarketPriceTier.HIGH => WarningBrush,
            MarketPriceTier.GRID_OFFLINE => OfflineBrush,
            _ => NominalBrush
        };
        // Restrained exception border: ONLY Market Price card border turns red on negative LMP (or amber on high >= $85).
        PlantHeroPriceBorderBrush = price.ShowRedCardBorder
            ? CriticalBrush
            : (price.ShowAmberCardBorder ? WarningBrush : HeroNeutralBorderBrush);

        PlantStatusStripText = strip.SummaryText;
        (PlantStatusStripBgBrush, PlantStatusStripBorderBrush, PlantStatusStripFgBrush) = strip.Severity switch
        {
            OverviewStatusSeverity.CRITICAL => (StatusCritBgBrush, CriticalBrush, StatusCritFgBrush),
            OverviewStatusSeverity.WARNING => (StatusWarnBgBrush, WarningBrush, StatusWarnFgBrush),
            _ => (HeroTileBgBrush, HeroNeutralBorderBrush, MutedTextBrush)
        };
    }

    private static string FormatBessModeShort(BessPcsMode mode) => mode switch
    {
        BessPcsMode.AUTO_PLANT_BALANCE => "AUTO",
        BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT => "CHARGE",
        BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE => "DISCHARGE",
        BessPcsMode.ISLANDED_BLACK_START => "BLACK-START",
        BessPcsMode.FAULT_ISOLATED => "ISOLATED",
        _ => "IDLE"
    };

    private void ToggleElectricalIsolation(string assetId, bool currentlyClosed)
    {
        if (_pendingBreakerTargets.ContainsKey(assetId))
        {
            return;
        }

        var snap = _session.CurrentSnapshot;
        var cmdType = currentlyClosed ? CommandType.ISOLATE_ELECTRICAL_ASSET : CommandType.RESTORE_ELECTRICAL_ASSET;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: assetId,
            CommandType: cmdType,
            Payload: new Dictionary<string, string>()));
        if (res.IsValid)
        {
            _audioService?.PlayBreakerSwitchCue();
            _pendingBreakerTargets[assetId] = (TargetClosed: !currentlyClosed, IssuedTick: snap.Tick);
            RefreshElectricalAssets(snap);
        }
        LastCommandStatus = res.IsValid
            ? (currentlyClosed ? $"Ordered breaker OPEN / isolation for {assetId} (switchgear actuating)." : $"Ordered breaker CLOSE / restore for {assetId} (switchgear actuating).")
            : (res.RejectionReason ?? "Command rejected.");
    }

    private void ToggleElectricalLoto(string assetId, string displayName, bool currentlyLocked)
    {
        if (_pendingElectricalLotoTargets.ContainsKey(assetId))
        {
            return;
        }

        if (currentlyLocked)
        {
            if (ConfirmRemoveElectricalLoto is not null && !ConfirmRemoveElectricalLoto(assetId))
            {
                LastCommandStatus = $"Electrical LOTO removal on {assetId} cancelled.";
                return;
            }
        }

        var snap = _session.CurrentSnapshot;
        var cmdType = currentlyLocked ? CommandType.REMOVE_ELECTRICAL_LOTO : CommandType.ENGAGE_ELECTRICAL_LOTO;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: assetId,
            CommandType: cmdType,
            Payload: new Dictionary<string, string>()));
        if (res.IsValid)
        {
            _audioService?.PlayBreakerSwitchCue();
            _pendingElectricalLotoTargets[assetId] = (TargetLocked: !currentlyLocked, IssuedTick: snap.Tick);
            RefreshElectricalAssets(snap);
        }
        LastCommandStatus = res.IsValid
            ? (currentlyLocked ? $"Ordered Electrical LOTO removal on {displayName} (awaiting confirmation)." : $"Ordered Electrical LOTO engagement on {displayName} (awaiting confirmation).")
            : (res.RejectionReason ?? "Command rejected.");
    }

    public void SetStatusMessage(string message)
    {
        if (!string.IsNullOrWhiteSpace(message))
        {
            LastCommandStatus = message;
        }
    }

    /// <summary>
    /// Purely UI-layer boot reveal helper: progressively exposes turbine matrix rows without
    /// mutating simulation state, auto-selecting the first available turbine once built.
    /// Pass null to restore normal full-fleet display.
    /// </summary>
    public void SetBootVisibleTurbineLimit(int? maxVisibleTurbines)
    {
        _bootVisibleTurbineLimit = maxVisibleTurbines;
        var snapshot = _lastAppliedSnapshot ?? _session.CurrentSnapshot;
        var allUnits = snapshot.TurbineFleet.Turbines;
        int targetCount = maxVisibleTurbines.HasValue
            ? Math.Clamp(maxVisibleTurbines.Value, 0, allUnits.Count)
            : allUnits.Count;

        if (targetCount < Turbines.Count)
        {
            while (Turbines.Count > targetCount)
            {
                Turbines.RemoveAt(Turbines.Count - 1);
            }
        }
        else if (targetCount > Turbines.Count)
        {
            for (int ti = Turbines.Count; ti < targetCount; ti++)
            {
                Turbines.Add(BuildTurbineRowItem(allUnits[ti], snapshot));
            }
        }

        UpdateTurbineMatrixCountAndSelection(snapshot);
    }

    private TurbineRowItem BuildTurbineRowItem(TurbineUnitState t, ScadaSnapshot snapshot)
    {
        double wakePct = snapshot.WeatherSite.TurbineWindSamples.TryGetValue(t.TurbineId, out var sample)
            ? sample.WakeDeficitRatio * 100.0
            : 0.0;

        var clues = new List<string>();
        if (t.NacelleFireActive) clues.Add("FIRE!");
        else if (t.EmergencyStopLockout) clues.Add("E-LOCKOUT");
        else if (t.CatastrophicFailure) clues.Add("SEIZURE");
        if (t.SafeTelemetry.GearboxOilLevelPct <= 15.0) clues.Add("CRIT-OIL");
        else if (t.SafeTelemetry.GearboxOilLevelPct <= 30.0) clues.Add("LOW-OIL");
        if (t.ComplianceFineLeviedForCycle) clues.Add("FINE");
        else if (t.ComplianceRequestRaisedDay is not null) clues.Add("MAINT-DUE");
        if (t.GroundFaultAlarm) clues.Add("ELEC-402");
        if (t.NacelleMoistureAlert) clues.Add("MOISTURE");
        if (t.LotoLocked) clues.Add("LOTO");
        if (!t.PlcHeartbeatOk) clues.Add("PLC-LOSS");

        bool isLoto = t.LotoLocked || t.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE;
        return new TurbineRowItem(
            TurbineId: t.TurbineId,
            ModelId: t.ModelId,
            ArchetypeShort: t.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? "Direct-Drive" : "Geared DFIG",
            FeederId: t.FeederId,
            StateLabel: isLoto ? "LOTO" : t.OperationalState.ToString(),
            PowerDisplay: $"{t.ActivePowerMw:F2} MW",
            WakeDisplay: $"{wakePct:F1}%",
            DerateDisplay: $"{t.DerateCapPct:F0}%",
            CluesDisplay: clues.Count > 0 ? string.Join(", ", clues) : "Nominal",
            StatusBrush: isLoto ? LotoBrush : GetStateBrush(t.OperationalState),
            CluesBrush: clues.Count > 0 ? PrimaryTextBrush : MutedTextBrush,
            RawState: t);
    }

    private void UpdateTurbineMatrixCountAndSelection(ScadaSnapshot snapshot)
    {
        int matrixTotal = snapshot.TurbineFleet.Turbines.Count;
        if (_bootVisibleTurbineLimit.HasValue && matrixTotal > 0 && Turbines.Count < matrixTotal)
        {
            TurbineMatrixCountDisplay = $"Syncing {Turbines.Count} / {matrixTotal}...";
        }
        else
        {
            int matrixOnline = snapshot.TurbineFleet.Turbines.Count(static t =>
                t.OperationalState is TurbineOperationalState.NOMINAL
                    or TurbineOperationalState.POWER_MAX
                    or TurbineOperationalState.DERATED
                    or TurbineOperationalState.CURTAILMENT);
            TurbineMatrixCountDisplay = matrixTotal == 0
                ? "0 Turbines"
                : $"{matrixOnline} / {matrixTotal} Online";
        }

        string? prevSelectedId = _selectedTurbine?.TurbineId;
        _selectedTurbine = Turbines.FirstOrDefault(t => t.TurbineId == _selectedTurbineId) ?? Turbines.FirstOrDefault();
        if (_selectedTurbine is not null)
        {
            bool idChanged = !string.Equals(_selectedTurbineId, _selectedTurbine.TurbineId, StringComparison.Ordinal);
            _selectedTurbineId = _selectedTurbine.TurbineId;
            if (idChanged || !string.Equals(prevSelectedId, _selectedTurbine.TurbineId, StringComparison.Ordinal))
            {
                OnPropertyChanged(nameof(SelectedTurbineId));
            }
        }
        OnPropertyChanged(nameof(SelectedTurbine));
    }

    public void AddOperationalLogNote(string targetEntityId, string noteText)
    {
        if (string.IsNullOrWhiteSpace(noteText)) return;
        string? normalizedTarget = string.Equals(targetEntityId, "PLANT-WIDE", StringComparison.OrdinalIgnoreCase)
            ? null
            : targetEntityId;

        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: normalizedTarget,
            CommandType: CommandType.ADD_OPERATIONAL_LOG_NOTE,
            Payload: new Dictionary<string, string> { ["note"] = noteText.Trim() }));

        LastCommandStatus = res.IsValid
            ? $"Added operator note to Operational Log ({targetEntityId})."
            : (res.RejectionReason ?? "Unable to save note.");
    }

    private static WorkOrderRowItem BuildWorkOrderRow(
        WorkOrderRecord wo,
        long currentTick,
        bool plantEmergencyActive = false,
        int plantEmergencyHoldMinutes = 0)
    {
        string resourceAbbrev = DispatchPricingPolicy.ResolveResourcePrefix(wo);
        Brush resBrush = wo.IsCapitalExpansion
            ? InfoAccentBrush
            : wo.ResourceType switch
            {
                DispatchResourceType.EXTERNAL_CONTRACTOR => InfoAccentBrush,
                DispatchResourceType.EMERGENCY_SERVICES => CriticalBrush,
                _ => NominalBrush
            };

        Brush priBrush = wo.Priority switch
        {
            DispatchPriority.EMERGENCY => CriticalBrush,
            DispatchPriority.NORMAL => WarningBrush,
            _ => NominalBrush
        };

        var statusPres = WorkOrderStatusFormatter.Format(wo, plantEmergencyActive, plantEmergencyHoldMinutes);
        Brush statusBrush = statusPres.ForegroundBrush;

        string etaDisplay;
        int totalMobTicks = wo.RemainingStagingTicks + wo.RemainingTravelTicks;
        if (wo.Status == WorkOrderStatus.SCHEDULED && wo.ScheduledArrivalTick.HasValue)
        {
            long remTicks = Math.Max(0, wo.ScheduledArrivalTick.Value - currentTick);
            etaDisplay = remTicks >= 1440
                ? $"{remTicks / 1440.0:F1}d"
                : $"{remTicks / 60.0:F1}h";
        }
        else if (wo.Status == WorkOrderStatus.DEMOBILIZING)
        {
            int rem = wo.RemainingDemobTicks + wo.RemainingReturnTicks;
            etaDisplay = rem >= 120 ? $"{rem / 60.0:F1}h" : $"{rem}m";
        }
        else if (wo.Status == WorkOrderStatus.RETURNING)
        {
            etaDisplay = wo.RemainingReturnTicks >= 120 ? $"{wo.RemainingReturnTicks / 60.0:F1}h" : $"{wo.RemainingReturnTicks}m";
        }
        else if (totalMobTicks > 0)
        {
            etaDisplay = totalMobTicks >= 120
                ? $"{totalMobTicks / 60.0:F1}h"
                : $"{totalMobTicks}m";
        }
        else
        {
            etaDisplay = "--";
        }

        string costDisplay = wo.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
            ? "$0 (911)"
            : (wo.IsCapitalExpansion && !wo.IsMasterWorkOrder
                ? "(In Master)"
                : $"${wo.EstimatedCostUsd:N0}");

        string baseTitle = wo.DisplayTitle ?? $"{wo.WorkType} ({wo.TargetSubsystem})";
        string titleDisplay = wo.IsMasterWorkOrder
            ? $"[MASTER] {baseTitle}"
            : baseTitle;

        bool hasAssignedUnit = !wo.IsMasterWorkOrder && !string.IsNullOrWhiteSpace(wo.AssignedUnitCallsign);
        string assignedUnitDisplay = hasAssignedUnit ? wo.AssignedUnitCallsign! : "Pending";
        Brush assignedUnitBrush = hasAssignedUnit ? PrimaryTextBrush : MutedTextBrush;

        bool isTerminal = wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED;

        string statusDisplay = statusPres.GridLabel;
        string statusTooltip = statusPres.DetailTooltip;

        string workDisplay = wo.Status switch
        {
            WorkOrderStatus.DEMOBILIZING => $"Demob {wo.RemainingDemobTicks}m",
            WorkOrderStatus.RETURNING => "To Bay",
            _ => wo.RemainingWorkTicks >= 120
                ? $"{wo.RemainingWorkTicks / 60.0:F1}h"
                : (wo.RemainingWorkTicks > 0 ? $"{wo.RemainingWorkTicks}m" : "--")
        };

        return new WorkOrderRowItem(
            WorkOrderId: wo.WorkOrderId,
            TitleDisplay: titleDisplay,
            TargetEntityId: wo.TargetEntityId,
            ResourceDisplay: resourceAbbrev,
            ResourceBrush: resBrush,
            PriorityDisplay: wo.IsCapitalExpansion ? "CAPEX" : wo.Priority.ToString(),
            PriorityBrush: priBrush,
            CrewDisplay: assignedUnitDisplay,
            CrewBrush: assignedUnitBrush,
            StatusDisplay: statusDisplay,
            StatusBrush: statusBrush,
            EtaDisplay: etaDisplay,
            WorkDisplay: workDisplay,
            CostDisplay: costDisplay,
            IsTerminal: isTerminal,
            StatusTooltip: statusTooltip);
    }

    private static OperationalLogRowItem BuildOperationalLogRow(OperationalLogEntry entry)
    {
        var (label, fg, bg, border) = entry.Category switch
        {
            OperationalLogCategory.EMERGENCY => ("EMERGENCY", WhiteBrush, CriticalBgBrush, CriticalBrush),
            OperationalLogCategory.PLANT_POSTURE => ("POSTURE", WarningBrush, WarningBgBrush, WarningBrush),
            OperationalLogCategory.ADJUSTMENT => ("ADJUST", InfoCodeBrush, InfoBgBrush, InfoBorderBrush),
            OperationalLogCategory.WORK_ORDER => ("WORK ORDER", InfoAccentBrush, InfoBgBrush, InfoAccentBrush),
            OperationalLogCategory.OPERATOR_NOTE => ("OP NOTE", NominalBrush, Freeze(Color.FromRgb(12, 42, 44)), NominalBrush),
            OperationalLogCategory.SYSTEM_MILESTONE => ("MILESTONE", MutedTickBrush, NeutralRowBgBrush, NeutralRowBorderBrush),
            _ => ("COMMAND", NominalBrush, NeutralRowBgBrush, NeutralRowBorderBrush)
        };

        int mins = Math.Clamp(entry.MinuteOfDay, 0, 1439);
        string clock = $"Day {entry.DayNumber} {mins / 60:D2}:{mins % 60:D2} (T+{entry.Tick:D4})";
        return new OperationalLogRowItem(
            EntryId: entry.EntryId,
            CategoryLabel: label,
            CategoryBrush: fg,
            BadgeBackgroundBrush: bg,
            CardBorderBrush: border,
            HeaderLineDisplay: $"{clock}  •  {entry.Actor}  •  Target: {entry.TargetEntityId}",
            Summary: entry.Summary);
    }

    private void DispatchUnitCommand(CommandType type, Dictionary<string, string> payload, string okText)
    {
        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _selectedTurbineId,
            CommandType: type,
            Payload: payload));
        if (res.IsValid)
        {
            if (type is CommandType.ENGAGE_TURBINE_LOTO
                or CommandType.REMOVE_TURBINE_LOTO
                or CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK
                or CommandType.COMMAND_TURBINE_RESTART)
            {
                _audioService?.PlayBreakerSwitchCue();
            }

            PendingTurbineAction? pending = BuildPendingTurbineAction(type, payload, snap.Tick);
            if (pending is not null)
            {
                _pendingTurbineActions[_selectedTurbineId] = pending;
                RefreshSelectedTurbineDetails(snap);
            }
        }
        LastCommandStatus = res.IsValid ? okText : (res.RejectionReason ?? "Command rejected.");
    }

    private static PendingTurbineAction? BuildPendingTurbineAction(CommandType type, Dictionary<string, string> payload, long tick) => type switch
    {
        CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK => new("SPIN-DOWN ORDERED", "Command queued: Spin-down and park sent. Awaiting PLC blade feathering.", tick),
        CommandType.COMMAND_TURBINE_RESTART => new("RESTART ORDERED", "Command queued: Restart and grid sync sent. Awaiting brake release.", tick),
        CommandType.ENGAGE_TURBINE_LOTO => new("LOCKING LOTO", "Command queued: Engage LOTO sent. Awaiting interlock confirmation.", tick, TargetLoto: true),
        CommandType.REMOVE_TURBINE_LOTO => new("REMOVING LOTO", "Command queued: Remove LOTO sent. Awaiting interlock confirmation.", tick, TargetLoto: false),
        CommandType.REBOOT_TURBINE_CONTROLLER => new("REBOOTING PLC", "Command queued: Remote PLC reboot sent. Awaiting controller cycle.", tick),
        CommandType.EMERGENCY_STOP_TURBINE => new("E-STOP ORDERED", "Command queued: Unit Emergency Stop sent. Engaging emergency brake and lockout.", tick, IsEmergencyStop: true),
        CommandType.SET_TURBINE_DERATE_CAP when payload.TryGetValue("derateCapPct", out string? raw)
            && double.TryParse(raw, CultureInfo.InvariantCulture, out double pct)
            => new($"DERATE -> {pct:F0}%", $"Command queued: Derate cap {pct:F0}% sent. Awaiting PLC ramp.", tick, TargetDeratePct: pct),
        _ => null
    };

    private PendingTurbineAction? ResolveAndReconcilePendingTurbineAction(TurbineUnitState unit, long currentTick)
    {
        if (!_pendingTurbineActions.TryGetValue(unit.TurbineId, out var pending))
        {
            return null;
        }

        bool confirmed = unit.TransitionPhase != TurbineTransitionPhase.NONE
            || (pending.TargetLoto.HasValue && unit.LotoLocked == pending.TargetLoto.Value)
            || (pending.TargetDeratePct.HasValue && (Math.Abs(unit.DerateCapPct - pending.TargetDeratePct.Value) < 0.5 || unit.TargetDerateCapPct.HasValue))
            || (pending.IsEmergencyStop && unit.EmergencyStopLockout)
            || !unit.PlcHeartbeatOk;

        if (confirmed)
        {
            _pendingTurbineActions.Remove(unit.TurbineId);
            return null;
        }

        return pending;
    }

    public void DetachAudioHandlers()
    {
        if (_audioService is not null)
        {
            _audioService.StateChanged -= RefreshAudioButtonStates;
        }
    }

    private void RefreshAudioButtonStates()
    {
        OnPropertyChanged(nameof(SilenceHornButtonLabel));
        OnPropertyChanged(nameof(SilenceHornBorderBrush));
        OnPropertyChanged(nameof(SilenceHornForegroundBrush));
        OnPropertyChanged(nameof(AudioMuteButtonLabel));
        OnPropertyChanged(nameof(AudioMuteBorderBrush));
        OnPropertyChanged(nameof(AudioMuteForegroundBrush));
    }

    private void DispatchWorkCommand(CommandType type, Dictionary<string, string> payload, string okText)
    {
        var res = _session.SubmitCommand(new CommandEnvelope(
            CommandId: NextCommandId(),
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _selectedTurbineId,
            CommandType: type,
            Payload: payload));
        LastCommandStatus = res.IsValid ? okText : (res.RejectionReason ?? "Command rejected.");
    }

    private string NextCommandId() => $"ui-cmd-{Interlocked.Increment(ref _commandCounter)}";

    public static string BuildMaintenanceWindowHint(IReadOnlyList<MarketForecastSlot> forecast)
    {
        if (forecast is null || forecast.Count == 0)
        {
            return "Maintenance Window Hint: 24-hour regional market forecast pending.";
        }

        var nextGood = forecast.FirstOrDefault(static s => s.IsGoodMaintenanceWindow);
        if (nextGood is not null)
        {
            string reason = nextGood.ForecastSpotPriceUsdPerMwh < 0.0
                ? $"Negative Spot ${nextGood.ForecastSpotPriceUsdPerMwh:F1}/MWh"
                : nextGood.ExpectedCurtailmentCause != CurtailmentCause.NONE
                    ? $"Curtailed ({nextGood.ExpectedCurtailmentCause}), Spot ${nextGood.ForecastSpotPriceUsdPerMwh:F1}/MWh"
                    : $"Off-Peak Spot ${nextGood.ForecastSpotPriceUsdPerMwh:F1}/MWh";
            return nextGood.HourOffset == 0
                ? $"Off-Peak Maintenance Window ACTIVE ({nextGood.HourOfDay:00}:00 • {reason})."
                : $"Next Off-Peak Maintenance Window: +{nextGood.HourOffset}h ({nextGood.HourOfDay:00}:00 • {reason}).";
        }

        var lowest = forecast.OrderBy(static s => s.ForecastSpotPriceUsdPerMwh).First();
        return $"Elevated 24h Market: lowest forecasted spot ${lowest.ForecastSpotPriceUsdPerMwh:F1}/MWh at {lowest.HourOfDay:00}:00 (+{lowest.HourOffset}h).";
    }

    public static Brush GetStateBrush(TurbineOperationalState state) => state switch
    {
        TurbineOperationalState.POWER_MAX or TurbineOperationalState.NOMINAL => NominalBrush,
        TurbineOperationalState.DERATED or TurbineOperationalState.CURTAILMENT or TurbineOperationalState.YAW_CABLE_UNTWIST => WarningBrush,
        TurbineOperationalState.LOTO_MAINTENANCE => LotoBrush,
        TurbineOperationalState.FAULT_TRIP or TurbineOperationalState.HIGH_WIND_WARN => CriticalBrush,
        _ => OfflineBrush
    };

    private static IReadOnlyDictionary<string, TurbineModelPreset> LoadTurbineModelsSafe(string mapId)
    {
        try
        {
            return MapCatalogAdapter.LoadMapBundle(mapId).TurbineModels;
        }
        catch
        {
            return new Dictionary<string, TurbineModelPreset>(StringComparer.OrdinalIgnoreCase);
        }
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}
