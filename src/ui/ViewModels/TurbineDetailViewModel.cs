using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Media;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record TurbineSensorRowItem(
    string SensorId,
    string Category,
    string ComponentKey,
    string ComponentDisplay,
    string SensorName,
    string ReadingDisplay,
    string StatusLabel,
    Brush StatusBrush,
    bool IsWatched,
    string WatchedLabel,
    Brush WatchedBrush,
    RelayCommand ToggleWatchCommand);

public sealed record TurbineActiveAlarmRowItem(
    string EventId,
    string AlarmCode,
    string SeverityLabel,
    Brush SeverityBrush,
    string Summary,
    string TimeDisplay,
    ScadaAlarmCardModel Card);

public sealed record TurbineWorkOrderRowItem(
    string WorkOrderId,
    string Title,
    string StatusLabel,
    Brush StatusBrush,
    string PriorityLabel,
    string ResourceLabel);

public sealed record TurbineMaintenanceLedgerRowItem(
    string SystemName,
    string LastServicedDisplay,
    string IntervalCadenceDisplay,
    string StatusLabel,
    Brush StatusBrush);

public sealed record TurbineRetrofitItemViewModel(
    string RetrofitId,
    string DisplayName,
    string BenefitSummary,
    string CostDisplay,
    string StatusLabel,
    Brush StatusBrush,
    bool CanOrder,
    string OrderButtonText,
    RelayCommand OrderCommand,
    ActionButtonLifecycleState OrderActionState = ActionButtonLifecycleState.IDLE);

public sealed class TurbineComponentDetailRow : ObservableBase
{
    private string _componentKey;
    private string _componentName;
    private string _controllerModuleId;
    private string _controllerBadgeText;
    private Brush _controllerHealthBrush;
    private Brush _controllerBadgeBackground;
    private WorkOrderSubsystem _targetSubsystem;
    private string _statusLabel;
    private Brush _statusBrush;
    private Brush _statusBadgeBackground;
    private Brush _cardBorderBrush;
    private string _sensorReadingsDisplay;
    private string _expectedWearDisplay;
    private string _lastServiceDisplay;
    private string _serviceActionLabel;
    private ActionButtonLifecycleState _inspectActionState;
    private ActionButtonLifecycleState _serviceActionState;
    private bool _serviceUrgent;

    public TurbineComponentDetailRow(
        string componentKey,
        string componentName,
        string controllerModuleId,
        string controllerBadgeText,
        Brush controllerHealthBrush,
        Brush controllerBadgeBackground,
        WorkOrderSubsystem targetSubsystem,
        string statusLabel,
        Brush statusBrush,
        Brush statusBadgeBackground,
        Brush cardBorderBrush,
        string sensorReadingsDisplay,
        string expectedWearDisplay,
        string lastServiceDisplay,
        string serviceActionLabel,
        bool serviceUrgent,
        Action<TurbineComponentDetailRow> onViewSensors,
        Action<TurbineComponentDetailRow> onInspect,
        Action<TurbineComponentDetailRow> onService,
        ActionButtonLifecycleState inspectActionState = ActionButtonLifecycleState.IDLE,
        ActionButtonLifecycleState serviceActionState = ActionButtonLifecycleState.IDLE)
    {
        _componentKey = componentKey;
        _componentName = componentName;
        _controllerModuleId = controllerModuleId;
        _controllerBadgeText = controllerBadgeText;
        _controllerHealthBrush = controllerHealthBrush;
        _controllerBadgeBackground = controllerBadgeBackground;
        _targetSubsystem = targetSubsystem;
        _statusLabel = statusLabel;
        _statusBrush = statusBrush;
        _statusBadgeBackground = statusBadgeBackground;
        _cardBorderBrush = cardBorderBrush;
        _sensorReadingsDisplay = sensorReadingsDisplay;
        _expectedWearDisplay = expectedWearDisplay;
        _lastServiceDisplay = lastServiceDisplay;
        _serviceActionLabel = serviceActionLabel;
        _serviceUrgent = serviceUrgent;
        _inspectActionState = inspectActionState;
        _serviceActionState = serviceActionState;

        ViewSensorsCommand = new RelayCommand(_ => onViewSensors(this));
        InspectCommand = new RelayCommand(_ => onInspect(this));
        ServiceCommand = new RelayCommand(_ => onService(this));
    }

    public string ComponentKey { get => _componentKey; private set => SetProperty(ref _componentKey, value); }
    public string ComponentName { get => _componentName; private set => SetProperty(ref _componentName, value); }
    public string ControllerModuleId { get => _controllerModuleId; private set => SetProperty(ref _controllerModuleId, value); }
    public string ControllerBadgeText { get => _controllerBadgeText; private set => SetProperty(ref _controllerBadgeText, value); }
    public Brush ControllerHealthBrush { get => _controllerHealthBrush; private set => SetProperty(ref _controllerHealthBrush, value); }
    public Brush ControllerBadgeBackground { get => _controllerBadgeBackground; private set => SetProperty(ref _controllerBadgeBackground, value); }
    public WorkOrderSubsystem TargetSubsystem { get => _targetSubsystem; private set => SetProperty(ref _targetSubsystem, value); }
    public string StatusLabel { get => _statusLabel; private set => SetProperty(ref _statusLabel, value); }
    public Brush StatusBrush { get => _statusBrush; private set => SetProperty(ref _statusBrush, value); }
    public Brush StatusBadgeBackground { get => _statusBadgeBackground; private set => SetProperty(ref _statusBadgeBackground, value); }
    public Brush CardBorderBrush { get => _cardBorderBrush; private set => SetProperty(ref _cardBorderBrush, value); }
    public string SensorReadingsDisplay { get => _sensorReadingsDisplay; private set => SetProperty(ref _sensorReadingsDisplay, value); }
    public string ExpectedWearDisplay { get => _expectedWearDisplay; private set => SetProperty(ref _expectedWearDisplay, value); }
    public string LastServiceDisplay { get => _lastServiceDisplay; private set => SetProperty(ref _lastServiceDisplay, value); }
    public string ServiceActionLabel { get => _serviceActionLabel; private set => SetProperty(ref _serviceActionLabel, value); }
    public bool ServiceUrgent { get => _serviceUrgent; private set => _serviceUrgent = value; }
    public ActionButtonLifecycleState InspectActionState { get => _inspectActionState; private set => SetProperty(ref _inspectActionState, value); }
    public ActionButtonLifecycleState ServiceActionState { get => _serviceActionState; private set => SetProperty(ref _serviceActionState, value); }

    public RelayCommand ViewSensorsCommand { get; }
    public RelayCommand InspectCommand { get; }
    public RelayCommand ServiceCommand { get; }

    public void UpdateFrom(TurbineComponentDetailRow next)
    {
        ComponentKey = next.ComponentKey;
        ComponentName = next.ComponentName;
        ControllerModuleId = next.ControllerModuleId;
        ControllerBadgeText = next.ControllerBadgeText;
        ControllerHealthBrush = next.ControllerHealthBrush;
        ControllerBadgeBackground = next.ControllerBadgeBackground;
        TargetSubsystem = next.TargetSubsystem;
        StatusLabel = next.StatusLabel;
        StatusBrush = next.StatusBrush;
        StatusBadgeBackground = next.StatusBadgeBackground;
        CardBorderBrush = next.CardBorderBrush;
        SensorReadingsDisplay = next.SensorReadingsDisplay;
        ExpectedWearDisplay = next.ExpectedWearDisplay;
        LastServiceDisplay = next.LastServiceDisplay;
        ServiceActionLabel = next.ServiceActionLabel;
        ServiceUrgent = next.ServiceUrgent;
        InspectActionState = next.InspectActionState;
        ServiceActionState = next.ServiceActionState;
    }
}

/// <summary>
/// Live SCADA ViewModel for the Detailed Turbine Inspection Window ("View Details").
/// Displays all sensor readings, last service &amp; compliance dates, expected wear levels,
/// leading-edge exposure, gearbox oil reservoir health, 30-day Routine Compliance ordering
/// (including +20% early and +50% emergency safety), and inline Inspect / Service Crew buttons.
/// </summary>
public sealed partial class TurbineDetailViewModel : ObservableBase
{
    private const double RoutineBaseCostUsd = 1_800.0;
    private const double RoutineEarlyCostUsd = 2_160.0;
    private const double EmergencySafetyCostUsd = 2_700.0;

    private static Brush NominalBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush NominalBgBrush => ScadaThemeManager.CurrentPalette.AccentNomBg;
    private static Brush WarningBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush WarningBgBrush => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush CriticalBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush CriticalBgBrush => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush InfoBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush InfoBgBrush => ScadaThemeManager.CurrentPalette.AccentInfoBg;
    private static Brush ActiveGreenBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush NeutralBorderBrush => ScadaThemeManager.CurrentPalette.BorderMinor;
    private static Brush DefaultCardBgBrush => ScadaThemeManager.CurrentPalette.BgPanel;
    private static Brush LotoSurfaceBgBrush => ScadaThemeManager.CurrentPalette.AccentLotoBg;
    private static Brush LotoBorderBrush => ScadaThemeManager.CurrentPalette.AccentLoto;

    private readonly ISimulationSessionHost _session;
    private readonly object _snapshotSync = new();
    private System.Windows.Threading.Dispatcher? _ownerDispatcher = System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread);
    private readonly IReadOnlyDictionary<string, TurbineModelPreset> _turbineModels;
    private readonly MapPreset? _mapPreset;
    private string _estimatedRepowerSalvageDisplay = "$0";
    private string _activeRetrofitSummaryText = string.Empty;
    private bool _hasActiveRetrofit;
    private bool _hasNoInstalledRetrofits = true;
    private int _commandSeq;
    private string _turbineId;
    public const int OverviewTabIndex = 0;
    public const int SwitchingTabIndex = 1;
    public const int PowerTabIndex = 2;
    public const int PositionTabIndex = 3;
    public const int EcsTabIndex = 4;
    public const int CoolingTabIndex = EcsTabIndex;
    public const int ThermalTabIndex = EcsTabIndex;
    public const int DrivetrainTabIndex = 5;
    public const int ControllersTabIndex = 6;
    public const int ComponentsTabIndex = ControllersTabIndex;
    public const int SensorsTabIndex = ControllersTabIndex;
    public const int MaintenanceTabIndex = 7;
    public const int WorkOrdersTabIndex = MaintenanceTabIndex;
    public const int AlarmsTabIndex = 8;

    private ScadaSnapshot _lastSnapshot;
    private int _selectedTabIndex;
    private bool _hideAlarmHistory = true;
    private bool _isEditingCustomName;
    private string _customNameDraft = string.Empty;
    private string? _pendingCustomName;
    private bool _hasPendingCustomName;
    private string _headerPrefix = "TURBINE TUR-001 // ";
    private string _customNameDisplay = string.Empty;
    private string _modelIdentityBadge = string.Empty;
    private string _fleetPositionDisplay = "1 / 1";
    private bool _canNavigateFleet;
    private string _kpiActivePowerDisplay = "0.00 / 3.0 MW";
    private string _kpiReactivePowerDisplay = "0.00 MVAr";
    private string _kpiLocalWindDisplay = "0.0 m/s";
    private string _kpiRotorPitchDisplay = "0.0 RPM • 0.0°";
    private string _kpiHealthDisplay = "100.0%";
    private string _kpiInterlockPlcDisplay = "BRK CLOSED • PLC OK";
    private Brush _kpiInterlockPlcBrush = NominalBrush;
    private string _kpiServiceComplianceDisplay = "Svc D1 • Comp D30";
    private int _activeUnitAlarmCount;
    private string _activeUnitAlarmBadgeText = "0 ALARMS";
    private Brush _activeUnitAlarmBadgeBrush = NominalBrush;
    private TurbineModelPreset? _activeModelPreset;
    private double _curveLocalWindMps;
    private double? _curveHwrtRampStartMps;
    private double? _curveHwrtFinalCutOutMps;
    private HighWindOperationMode? _pendingHighWindMode;
    private bool _supportsHwrt;
    private string _highWindStatusText = string.Empty;
    private string _hwrtDisabledToolTip = string.Empty;
    private ReactivePowerMode? _pendingReactiveMode;
    private bool _supportsOnlineReactive;
    private bool _supportsStoppedRotorStatcom;
    private string _reactiveStatusText = string.Empty;
    private Brush _reactiveStatusBrush = NominalBrush;
    private string _reactiveToolTip = string.Empty;
    private string _statcomToolTip = string.Empty;
    private Brush _highWindStatusBrush = NominalBrush;
    private double _curveActivePowerMw;
    private double _curveRatedPowerMw = 3.0;
    private double _curveDerateCapPct = 100.0;
    private bool _curveThermalDerateActive;
    private Brush _curveOperatingDotBrush = NominalBrush;
    private string _curveExpectedPowerDisplay = string.Empty;
    private string _curveEnvelopeSummary = string.Empty;
    private string _overviewModesSummary = string.Empty;
    private string _installedCapabilitiesSummary = string.Empty;
    private bool _hasBladeHeaterHardware = true;
    private bool _supportsIntakeDamper = true;
    private bool _hasActiveHvacHardware = true;
    private HvacCoolingMode? _pendingHvacCoolingMode;
    private string _bladeHeaterHardwareNote = string.Empty;
    private string _nacelleCoolingHardwareNote = string.Empty;
    private string _turbineSensorsCountDisplay = "0 Sensors";
    private Visibility _powerTabAlertVisibility = Visibility.Collapsed;
    private Brush _powerTabAlertBrush = WarningBrush;
    private Visibility _thermalTabAlertVisibility = Visibility.Collapsed;
    private Brush _thermalTabAlertBrush = WarningBrush;
    private Visibility _componentsTabAlertVisibility = Visibility.Collapsed;
    private Brush _componentsTabAlertBrush = WarningBrush;
    private Visibility _sensorsTabAlertVisibility = Visibility.Collapsed;
    private Brush _sensorsTabAlertBrush = WarningBrush;
    private Visibility _maintenanceTabAlertVisibility = Visibility.Collapsed;
    private Brush _maintenanceTabAlertBrush = WarningBrush;

    private string _windowTitle = "Turbine Inspection";
    private string _headerTitle = "TURBINE DETAIL";
    private string _headerSubtitle = string.Empty;
    private string _stateLabel = "ONLINE";
    private Brush _stateBrush = NominalBrush;
    private string _windExposureTitle = "LEADING EDGE";
    private string _windExposureNote = string.Empty;
    private Brush _windExposureBrush = WarningBrush;
    private string _activeCommandBadge = "NOMINAL";
    private string _activeCommandStatusText = "Generating power normally. Breaker closed, interlocks clear.";
    private Brush _activeCommandBrush = NominalBrush;
    private Brush _activeCommandBadgeBg = NominalBgBrush;
    private string _unitControlBadgeText = "READY";
    private Brush _unitControlBadgeBrush = NominalBrush;
    private Brush _unitControlBadgeBg = NominalBgBrush;
    private string _lastOverallServiceDisplay = "Day 1 06:00";
    private string _lastComplianceHeaderDisplay = "Day 0 (Due Day 30)";
    private string _oilReservoirTitle = "GEARBOX OIL RESERVOIR";
    private double _oilLevelPct = 90.0;
    private string _oilLevelText = "90.0%";
    private string _oilSensorSummary = string.Empty;
    private string _cmsOilDebrisDisplay = "14.0 ppm";
    private Brush _cmsOilDebrisBrush = NominalBrush;
    private string _cmsFilterDpDisplay = "0.45 bar";
    private Brush _cmsFilterDpBrush = NominalBrush;
    private string _cmsVibrationDisplay = "1.40 mm/s";
    private Brush _cmsVibrationBrush = NominalBrush;
    private string _cmsPredictiveStatusText = "NOMINAL";
    private Brush _cmsPredictiveStatusBrush = NominalBrush;
    private string _oilStatusText = "NOMINAL";
    private Brush _oilBrush = NominalBrush;
    private Brush _oilBadgeBackground = NominalBgBrush;

    private string _complianceStatusText = "COMPLIANT";
    private Brush _complianceBrush = NominalBrush;
    private Brush _complianceBadgeBackground = NominalBgBrush;
    private string _complianceDatesSummary = string.Empty;
    private string _complianceGateSummary = string.Empty;
    private string _routineOrderButtonText = "Order Early ($2,160 +20%)";
    private bool _canOrderEarlyCompliance = true;
    private PitchFeatherAlgorithm _selectedPitchAlgorithm = PitchFeatherAlgorithm.BALANCED_NOMINAL;
    private PitchFeatherAlgorithm? _pendingPitchAlgorithm;

    private sealed record PendingUnitAction(
        CommandType ActionType,
        string BadgeText,
        string StatusText,
        long IssuedTick,
        bool? TargetLoto = null,
        double? TargetDeratePct = null,
        bool IsEmergencyStop = false);

    private PendingUnitAction? _pendingUnitAction;
    private bool _isTransitionExecuting;
    private bool _isFeatheringTransitioning;
    private string _featherActuationStatusText = "ACTIVE: Balanced Nominal (OEM Default)";
    private Brush _featherActuationBrush = ActiveGreenBrush;
    private bool _suppressPitchDispatch;
    private string _featherBadgeText = "NOMINAL";
    private Brush _featherBrush = NominalBrush;
    private Brush _featherBadgeBackground = NominalBgBrush;
    private string _featherSummaryText = string.Empty;
    private bool _controlsUnlocked = true;
    private Brush _headerBackgroundBrush = DefaultCardBgBrush;
    private Brush _headerBorderBrush = NeutralBorderBrush;
    private string _lotoButtonLabel = "Engage LOTO";
    private bool _canToggleLoto;
    private bool _canEngageLoto;
    private bool _canRemoveLoto;
    private TurbineSupervisoryEvaluation? _lastEval;
    private bool _canDerate50;
    private bool _canDerate70;
    private bool _canDerate85;
    private bool _canFull100;
    private bool _canBoost105;
    private bool _canBoost110;
    private string _derate50ToolTip = string.Empty;
    private string _derate85ToolTip = string.Empty;
    private string _boost105ToolTip = string.Empty;
    private string _boost110ToolTip = string.Empty;
    private string _powerRatingSummaryText = string.Empty;
    private bool _canPark;
    private bool _canRestart;
    private bool _canRebootPlc;
    private bool _canUnitEmergencyStop;
    private string _derate70ToolTip = string.Empty;
    private string _full100ToolTip = string.Empty;
    private string _parkToolTip = string.Empty;
    private string _lotoToolTip = string.Empty;
    private string _engageLotoToolTip = string.Empty;
    private string _removeLotoToolTip = string.Empty;
    private string _restartToolTip = string.Empty;
    private string _rebootPlcToolTip = string.Empty;
    private string _unitEmergencyStopToolTip = string.Empty;
    private BladeHeaterMode? _pendingHeaterMode;
    private string _bladeHeaterStatusText = "Blade Heaters: AUTO (OFF, 0 kW) • Blade Ice: 0.0%";
    private Brush _bladeHeaterStatusBrush = NominalBrush;
    private Brush _heaterAutoBorder = ActiveGreenBrush;
    private Brush _heaterOnBorder = NeutralBorderBrush;
    private Brush _heaterOffBorder = NeutralBorderBrush;
    private HvacRecirculationMode? _pendingHvacMode;
    private string _hvacStatusText = "Nacelle HVAC: FRESH_AIR • Intake Fouling: 0% (60 Pa)";
    private Brush _hvacStatusBrush = NominalBrush;
    private Brush _hvacFreshBorder = ActiveGreenBrush;
    private Brush _hvacRecircBorder = NeutralBorderBrush;
    private double? _pendingYawOffsetDeg;
    private string _yawStatusText = "Yaw Wake Steering: 0°  •  Cable Twist: 0.00 turns";
    private Brush _yawStatusBrush = NominalBrush;
    private string _yawBackupBatteryStatusText = string.Empty;
    private Brush _yawBackupBatteryStatusBrush = NominalBrush;
    private string _envOverrideStatusText = string.Empty;
    private Brush _envOverrideStatusBrush = NominalBrush;
    private bool _envOverrideCustomEnabled;
    private bool _canChangePitchProfile = true;
    private bool _canChangeYawOffset = true;
    private bool _canYawUntwist = true;
    private bool _canSetHighWindStd = true;
    private bool _canSetHighWindHwrt = true;
    private bool _canSetReactiveUnity = true;
    private bool _canSetReactiveOnline = true;
    private bool _canSetReactiveStatcom = true;
    private bool _canControlBladeHeaters = true;
    private bool _canControlIntakeDamper = true;
    private bool _canControlActiveChiller = true;
    private bool _canChangeEnvOverrides = true;
    private bool _canChangeEnvCustomOverrides;
    private string _pitchProfileToolTip = string.Empty;
    private string _yawOffsetToolTip = string.Empty;
    private string _yawUntwistToolTip = string.Empty;
    private string _highWindStdToolTip = string.Empty;
    private string _reactiveUnityToolTip = string.Empty;
    private string _bladeHeaterControlToolTip = string.Empty;
    private string _intakeDamperControlToolTip = string.Empty;
    private string _activeChillerControlToolTip = string.Empty;
    private string _envOverridesToolTip = string.Empty;

    private string _hazardBannerText = string.Empty;
    private Visibility _hazardBannerVisibility = Visibility.Collapsed;
    private string _dispatchStatus = "Double-click rows to inspect details, or use Open Dispatch... for crew scheduling.";

    public TurbineDetailViewModel(ISimulationSessionHost session, string turbineId)
    {
        _session = session;
        _turbineId = turbineId;
        _lastSnapshot = session.CurrentSnapshot;
        var (loadedMap, loadedModels) = LoadMapBundleSafe(session.MapId);
        _turbineModels = loadedModels;
        _mapPreset = loadedMap;

        PreviousTurbineCommand = new RelayCommand(_ => StepTurbine(-1), _ => CanNavigateFleet);
        NextTurbineCommand = new RelayCommand(_ => StepTurbine(+1), _ => CanNavigateFleet);
        BeginRenameCommand = new RelayCommand(_ => BeginRename());
        SaveRenameCommand = new RelayCommand(_ => SaveRename());
        CancelRenameCommand = new RelayCommand(_ => CancelRename());
        OpenUnitDispatchCommand = new RelayCommand(_ => OpenGeneralUnitDispatch());
        OpenAllUnitSensorsCommand = new RelayCommand(_ =>
        {
            OpenFilteredSensorsRequested?.Invoke(new SensorFilterNavigationRequest(_turbineId, null));
            DispatchStatus = $"Opened Sensors tab filtered to {_turbineId}.";
        });
        ToggleWatchSensorCommand = new RelayCommand(p => ToggleWatchSensor(p?.ToString()));
        JumpToAlarmsOverviewCommand = new RelayCommand(_ => SelectedTabIndex = AlarmsTabIndex);

        _session.WatchedSensorsChanged += OnWatchedSensorsChanged;
        _session.ActionButtons.StatesChanged += OnActionButtonStatesChanged;
        _session.PlaybackStateChanged += OnPlaybackStateChanged;
        InitializeTabViews();
        _ownerDispatcher ??= System.Windows.Threading.Dispatcher.FromThread(Thread.CurrentThread)
            ?? (UnitInspectionsView as System.Windows.Threading.DispatcherObject)?.Dispatcher
            ?? (UnitWorkOrdersView as System.Windows.Threading.DispatcherObject)?.Dispatcher;
        InitializeBl166Commands();

        ServiceOilCommand = new RelayCommand(_ => DispatchComponentService(
            WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            isUrgent: OilLevelPct <= 15.0 || HazardBannerVisibility == Visibility.Visible));
        InspectOilCommand = new RelayCommand(_ => DispatchComponentInspection(WorkOrderSubsystem.DRIVETRAIN_GEARBOX));
        OrderRoutineComplianceCommand = new RelayCommand(
            _ => DispatchRoutineCompliance(emergencySafety: false),
            _ => CanOrderEarlyCompliance);
        OrderEmergencySafetyCommand = new RelayCommand(_ => DispatchRoutineCompliance(emergencySafety: true));
        DerateCommand = new RelayCommand(p =>
        {
            if (_lastEval is null || !_lastEval.CanSelectDerateChoice) return;
            if (p is string raw && double.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out double pct))
            {
                var unitNow = _lastSnapshot.TurbineFleet.Turbines.FirstOrDefault(t => string.Equals(t.TurbineId, _turbineId, StringComparison.OrdinalIgnoreCase));
                double currentEff = _pendingUnitAction?.TargetDeratePct ?? unitNow?.TargetDerateCapPct ?? unitNow?.DerateCapPct ?? 100.0;
                if (Math.Abs(currentEff - pct) < 0.5)
                {
                    // Choice button is already active (repeat-click guard)
                    return;
                }
                if (!CanSelectPowerStep(pct))
                {
                    return;
                }
                DispatchDirectUnitCommand(CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string>
                {
                    ["derateCapPct"] = pct.ToString(System.Globalization.CultureInfo.InvariantCulture)
                }, pct > 100.0
                    ? $"Engaged Power Boost ({pct:F0}%) on {_turbineId}."
                    : $"Set active power rating cap to {pct:F0}% on {_turbineId}.");
            }
        }, _ => _lastEval?.CanSelectDerateChoice == true);
        ParkCommand = new RelayCommand(_ =>
        {
            if (_lastEval is null || !_lastEval.CanPark) return;
            DispatchDirectUnitCommand(CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>(), $"Spin-down & park issued for {_turbineId}.");
        }, _ => CanPark);
        ToggleLotoCommand = new RelayCommand(_ => ExecuteToggleLoto(), _ => CanToggleLoto);
        EngageLotoCommand = new RelayCommand(_ => ExecuteEngageLoto(), _ => CanEngageLoto);
        RemoveLotoCommand = new RelayCommand(_ => ExecuteRemoveLoto(), _ => CanRemoveLoto);
        RestartCommand = new RelayCommand(_ =>
        {
            if (_lastEval is null || !_lastEval.CanRestart) return;
            DispatchDirectUnitCommand(CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>(), $"Spin-Up / Run command issued for {_turbineId}.");
        }, _ => CanRestart);
        RebootPlcCommand = new RelayCommand(_ =>
        {
            if (_lastEval is null || !_lastEval.CanRebootPlc) return;
            DispatchDirectUnitCommand(CommandType.REBOOT_TURBINE_CONTROLLER, new Dictionary<string, string>(), $"PLC controller reboot issued for {_turbineId}.");
        }, _ => CanRebootPlc);
        UnitEmergencyStopCommand = new RelayCommand(_ => ExecuteUnitEmergencyStop(), _ => CanUnitEmergencyStop);
        UnitSysArmCommand = new RelayCommand(_ => ExecuteUnitSysArm(), _ => CanUnitSysArm);
        SetBladeHeaterModeCommand = new RelayCommand(p => SetBladeHeaterMode(p?.ToString()), _ => CanControlBladeHeaters);
        SetHvacModeCommand = new RelayCommand(p => SetHvacMode(p?.ToString()), _ => CanControlIntakeDamper);
        SetHvacCoolingModeCommand = new RelayCommand(p => SetHvacCoolingMode(p?.ToString()), _ => CanControlActiveChiller);
        SetHighWindModeCommand = new RelayCommand(p => SetHighWindMode(p?.ToString()), p => string.Equals(p?.ToString(), nameof(HighWindOperationMode.HIGH_WIND_RIDE_THROUGH), StringComparison.OrdinalIgnoreCase) ? CanSetHighWindHwrt : CanSetHighWindStd);
        SetReactiveModeCommand = new RelayCommand(p => SetReactiveMode(p?.ToString()), p =>
        {
            string? m = p?.ToString();
            if (string.Equals(m, nameof(ReactivePowerMode.STOPPED_ROTOR_STATCOM), StringComparison.OrdinalIgnoreCase)) return CanSetReactiveStatcom;
            if (string.Equals(m, nameof(ReactivePowerMode.UNITY_PF), StringComparison.OrdinalIgnoreCase)) return CanSetReactiveUnity;
            return CanSetReactiveOnline;
        });
        SetEnvInheritCommand = new RelayCommand(p => SetEnvOverride(inheritFleet: string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)), _ => CanChangeEnvOverrides);
        SetNightLowNoiseCommand = new RelayCommand(p => SetEnvOverride(nightLowNoise: string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)), _ => CanChangeEnvOverrides);
        SetShadowOverrideCommand = new RelayCommand(p => SetEnvOverride(shadowOverride: p?.ToString()), _ => CanChangeEnvCustomOverrides);
        SetBatOverrideCommand = new RelayCommand(p => SetEnvOverride(batOverride: p?.ToString()), _ => CanChangeEnvCustomOverrides);
        SetYawOffsetCommand = new RelayCommand(p => SetYawOffset(p?.ToString()), _ => CanChangeYawOffset);
        YawUntwistCommand = new RelayCommand(_ => ExecuteYawUntwist(), _ => CanYawUntwist);
        InitializePhase4Commands();

        ApplySnapshot(session.CurrentSnapshot);
    }

    public Func<string, double, bool>? ConfirmUnitEmergencyStop { get; set; }
    public Func<string, bool>? ConfirmRemoveLoto { get; set; }
    public Func<string, double, double, bool>? ConfirmYawUntwistOffline { get; set; }
    public Action<DispatchPrepopulateRequest>? OpenDispatchDialogRequested { get; set; }
    public Action<SensorFilterNavigationRequest>? OpenFilteredSensorsRequested { get; set; }
    public Action<string>? OpenSensorDetailRequested { get; set; }
    public Action<string>? OpenWorkOrderDetailRequested { get; set; }
    public Action<string>? ActiveTurbineChanged { get; set; }
    public IReadOnlyList<PitchAlgorithmSpec> AvailablePitchAlgorithms => PitchAlgorithmCatalog.All;

    public string TurbineId => _turbineId;
    public bool IsDebugUiEnabled => _session.DebugUiEnabled;
    public Visibility DebugUiVisibility => _session.DebugUiEnabled ? Visibility.Visible : Visibility.Collapsed;
    public ObservableCollection<TurbineComponentDetailRow> Components { get; } = new();
    public ObservableCollection<TurbineSensorRowItem> TurbineSensors { get; } = new();
    public ObservableCollection<TurbineActiveAlarmRowItem> UnitActiveAlarms { get; } = new();
    public ObservableCollection<TurbineWorkOrderRowItem> UnitOpenWorkOrders { get; } = new();
    public ObservableCollection<TurbineMaintenanceLedgerRowItem> UnitMaintenanceLedger { get; } = new();
    public ObservableCollection<TurbineRetrofitItemViewModel> AvailableRetrofits { get; } = new();
    public ObservableCollection<string> InstalledRetrofitPills { get; } = new();
    public ObservableCollection<string> FactoryOemPills { get; } = new();
    public string EstimatedRepowerSalvageDisplay { get => _estimatedRepowerSalvageDisplay; private set => SetProperty(ref _estimatedRepowerSalvageDisplay, value); }
    public string ActiveRetrofitSummaryText { get => _activeRetrofitSummaryText; private set => SetProperty(ref _activeRetrofitSummaryText, value); }
    public bool HasActiveRetrofit { get => _hasActiveRetrofit; private set => SetProperty(ref _hasActiveRetrofit, value); }
    public bool HasNoInstalledRetrofits { get => _hasNoInstalledRetrofits; private set => SetProperty(ref _hasNoInstalledRetrofits, value); }
    public RelayCommand SetEnvInheritCommand { get; }
    public RelayCommand SetNightLowNoiseCommand { get; }
    public RelayCommand SetShadowOverrideCommand { get; }
    public RelayCommand SetBatOverrideCommand { get; }
    public string EnvOverrideStatusText { get => _envOverrideStatusText; private set => SetProperty(ref _envOverrideStatusText, value); }
    public Brush EnvOverrideStatusBrush { get => _envOverrideStatusBrush; private set => SetProperty(ref _envOverrideStatusBrush, value); }
    public bool EnvOverrideCustomEnabled { get => _envOverrideCustomEnabled; private set => SetProperty(ref _envOverrideCustomEnabled, value); }
    public bool CanChangePitchProfile { get => _canChangePitchProfile; private set => SetProperty(ref _canChangePitchProfile, value); }
    public bool CanChangeYawOffset { get => _canChangeYawOffset; private set { if (SetProperty(ref _canChangeYawOffset, value)) SetYawOffsetCommand.RaiseCanExecuteChanged(); } }
    public bool CanYawUntwist { get => _canYawUntwist; private set { if (SetProperty(ref _canYawUntwist, value)) YawUntwistCommand.RaiseCanExecuteChanged(); } }
    public bool CanSetHighWindStd { get => _canSetHighWindStd; private set { if (SetProperty(ref _canSetHighWindStd, value)) SetHighWindModeCommand.RaiseCanExecuteChanged(); } }
    public bool CanSetHighWindHwrt { get => _canSetHighWindHwrt; private set { if (SetProperty(ref _canSetHighWindHwrt, value)) SetHighWindModeCommand.RaiseCanExecuteChanged(); } }
    public bool CanSetReactiveUnity { get => _canSetReactiveUnity; private set { if (SetProperty(ref _canSetReactiveUnity, value)) SetReactiveModeCommand.RaiseCanExecuteChanged(); } }
    public bool CanSetReactiveOnline { get => _canSetReactiveOnline; private set { if (SetProperty(ref _canSetReactiveOnline, value)) SetReactiveModeCommand.RaiseCanExecuteChanged(); } }
    public bool CanSetReactiveStatcom { get => _canSetReactiveStatcom; private set { if (SetProperty(ref _canSetReactiveStatcom, value)) SetReactiveModeCommand.RaiseCanExecuteChanged(); } }
    public bool CanControlBladeHeaters { get => _canControlBladeHeaters; private set { if (SetProperty(ref _canControlBladeHeaters, value)) SetBladeHeaterModeCommand.RaiseCanExecuteChanged(); } }
    public bool CanControlIntakeDamper { get => _canControlIntakeDamper; private set { if (SetProperty(ref _canControlIntakeDamper, value)) SetHvacModeCommand.RaiseCanExecuteChanged(); } }
    public bool CanControlActiveChiller { get => _canControlActiveChiller; private set { if (SetProperty(ref _canControlActiveChiller, value)) SetHvacCoolingModeCommand.RaiseCanExecuteChanged(); } }
    public bool CanChangeEnvOverrides { get => _canChangeEnvOverrides; private set { if (SetProperty(ref _canChangeEnvOverrides, value)) { SetEnvInheritCommand.RaiseCanExecuteChanged(); SetNightLowNoiseCommand.RaiseCanExecuteChanged(); } } }
    public bool CanChangeEnvCustomOverrides { get => _canChangeEnvCustomOverrides; private set { if (SetProperty(ref _canChangeEnvCustomOverrides, value)) { SetShadowOverrideCommand.RaiseCanExecuteChanged(); SetBatOverrideCommand.RaiseCanExecuteChanged(); } } }
    public string PitchProfileToolTip { get => _pitchProfileToolTip; private set => SetProperty(ref _pitchProfileToolTip, value); }
    public string YawOffsetToolTip { get => _yawOffsetToolTip; private set => SetProperty(ref _yawOffsetToolTip, value); }
    public string YawUntwistToolTip { get => _yawUntwistToolTip; private set => SetProperty(ref _yawUntwistToolTip, value); }
    public string HighWindStdToolTip { get => _highWindStdToolTip; private set => SetProperty(ref _highWindStdToolTip, value); }
    public string ReactiveUnityToolTip { get => _reactiveUnityToolTip; private set => SetProperty(ref _reactiveUnityToolTip, value); }
    public string BladeHeaterControlToolTip { get => _bladeHeaterControlToolTip; private set => SetProperty(ref _bladeHeaterControlToolTip, value); }
    public string IntakeDamperControlToolTip { get => _intakeDamperControlToolTip; private set => SetProperty(ref _intakeDamperControlToolTip, value); }
    public string ActiveChillerControlToolTip { get => _activeChillerControlToolTip; private set => SetProperty(ref _activeChillerControlToolTip, value); }
    public string EnvOverridesToolTip { get => _envOverridesToolTip; private set => SetProperty(ref _envOverridesToolTip, value); }
    public ActionButtonLifecycleState EnvInheritActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState EnvCustomActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState NightNoiseOnActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState NightNoiseOffActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState ShadowOnActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ShadowOffActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState BatOnActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState BatOffActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ScadaButtonVisualState EnvInheritVisualState => ActionButtonDispatch.ToLegacy(EnvInheritActionState);
    public ScadaButtonVisualState EnvCustomVisualState => ActionButtonDispatch.ToLegacy(EnvCustomActionState);
    public ScadaButtonVisualState NightNoiseOnVisualState => ActionButtonDispatch.ToLegacy(NightNoiseOnActionState);
    public ScadaButtonVisualState NightNoiseOffVisualState => ActionButtonDispatch.ToLegacy(NightNoiseOffActionState);
    public ScadaButtonVisualState ShadowOnVisualState => ActionButtonDispatch.ToLegacy(ShadowOnActionState);
    public ScadaButtonVisualState ShadowOffVisualState => ActionButtonDispatch.ToLegacy(ShadowOffActionState);
    public ScadaButtonVisualState BatOnVisualState => ActionButtonDispatch.ToLegacy(BatOnActionState);
    public ScadaButtonVisualState BatOffVisualState => ActionButtonDispatch.ToLegacy(BatOffActionState);
    public ObservableCollection<string> InstalledCapabilityBadges { get; } = new();
    public RelayCommand PreviousTurbineCommand { get; }
    public RelayCommand NextTurbineCommand { get; }
    public RelayCommand BeginRenameCommand { get; }
    public RelayCommand SaveRenameCommand { get; }
    public RelayCommand CancelRenameCommand { get; }
    public RelayCommand OpenUnitDispatchCommand { get; }
    public RelayCommand OpenAllUnitSensorsCommand { get; }
    public RelayCommand ToggleWatchSensorCommand { get; }
    public RelayCommand JumpToAlarmsOverviewCommand { get; }

    public int SelectedTabIndex { get => _selectedTabIndex; set => SetProperty(ref _selectedTabIndex, value); }
    public string HeaderPrefix { get => _headerPrefix; private set => SetProperty(ref _headerPrefix, value); }
    public string CustomNameDisplay { get => _customNameDisplay; private set => SetProperty(ref _customNameDisplay, value); }
    public string ModelIdentityBadge { get => _modelIdentityBadge; private set => SetProperty(ref _modelIdentityBadge, value); }
    public string FleetPositionDisplay { get => _fleetPositionDisplay; private set => SetProperty(ref _fleetPositionDisplay, value); }
    public bool CanNavigateFleet
    {
        get => _canNavigateFleet;
        private set
        {
            if (SetProperty(ref _canNavigateFleet, value))
            {
                PreviousTurbineCommand.RaiseCanExecuteChanged();
                NextTurbineCommand.RaiseCanExecuteChanged();
            }
        }
    }
    public bool IsEditingCustomName
    {
        get => _isEditingCustomName;
        private set
        {
            if (SetProperty(ref _isEditingCustomName, value))
            {
                OnPropertyChanged(nameof(RenameReadVisibility));
                OnPropertyChanged(nameof(RenameEditVisibility));
            }
        }
    }
    public Visibility RenameReadVisibility => IsEditingCustomName ? Visibility.Collapsed : Visibility.Visible;
    public Visibility RenameEditVisibility => IsEditingCustomName ? Visibility.Visible : Visibility.Collapsed;
    public string CustomNameDraft { get => _customNameDraft; set => SetProperty(ref _customNameDraft, value); }
    public string KpiActivePowerDisplay { get => _kpiActivePowerDisplay; private set => SetProperty(ref _kpiActivePowerDisplay, value); }
    public string KpiReactivePowerDisplay { get => _kpiReactivePowerDisplay; private set => SetProperty(ref _kpiReactivePowerDisplay, value); }
    public string KpiLocalWindDisplay { get => _kpiLocalWindDisplay; private set => SetProperty(ref _kpiLocalWindDisplay, value); }
    public string KpiRotorPitchDisplay { get => _kpiRotorPitchDisplay; private set => SetProperty(ref _kpiRotorPitchDisplay, value); }
    public string KpiHealthDisplay { get => _kpiHealthDisplay; private set => SetProperty(ref _kpiHealthDisplay, value); }
    public string KpiInterlockPlcDisplay { get => _kpiInterlockPlcDisplay; private set => SetProperty(ref _kpiInterlockPlcDisplay, value); }
    public Brush KpiInterlockPlcBrush { get => _kpiInterlockPlcBrush; private set => SetProperty(ref _kpiInterlockPlcBrush, value); }
    public string KpiServiceComplianceDisplay { get => _kpiServiceComplianceDisplay; private set => SetProperty(ref _kpiServiceComplianceDisplay, value); }
    public int ActiveUnitAlarmCount { get => _activeUnitAlarmCount; private set => SetProperty(ref _activeUnitAlarmCount, value); }
    public string ActiveUnitAlarmBadgeText { get => _activeUnitAlarmBadgeText; private set => SetProperty(ref _activeUnitAlarmBadgeText, value); }
    public Brush ActiveUnitAlarmBadgeBrush { get => _activeUnitAlarmBadgeBrush; private set => SetProperty(ref _activeUnitAlarmBadgeBrush, value); }
    public int OpenUnitWorkOrderCount => UnitOpenWorkOrders.Count;
    public bool HideAlarmHistory
    {
        get => _hideAlarmHistory;
        set
        {
            if (SetProperty(ref _hideAlarmHistory, value))
            {
                OnPropertyChanged(nameof(UnitAlarmsEmptyText));
                var unit = _lastSnapshot.TurbineFleet.Turbines.FirstOrDefault(t => string.Equals(t.TurbineId, _turbineId, StringComparison.OrdinalIgnoreCase));
                if (unit is not null)
                {
                    RefreshUnitAlarmsAndWorkOrders(_lastSnapshot, unit);
                }
            }
        }
    }
    public string AlarmsTabHeader => ActiveUnitAlarmCount > 0 ? $"Alarms ({ActiveUnitAlarmCount})" : "Alarms";
    public string WorkOrdersTabHeader => UnitOpenWorkOrders.Count > 0 ? $"Work Orders ({UnitOpenWorkOrders.Count})" : "Work Orders";
    public Visibility AlarmsTabAlertVisibility => ActiveUnitAlarmCount > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Brush AlarmsTabAlertBrush => ActiveUnitAlarmBadgeBrush;
    public Visibility UnitAlarmsEmptyVisibility => UnitActiveAlarms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public string UnitAlarmsEmptyText => _hideAlarmHistory
        ? "No active SCADA alarms on this turbine."
        : "No active or historical SCADA alarms on this turbine.";
    public Visibility UnitWorkOrdersEmptyVisibility => UnitOpenWorkOrders.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
    public TurbineModelPreset? ActiveModelPreset { get => _activeModelPreset; private set => SetProperty(ref _activeModelPreset, value); }
    public double CurveLocalWindMps { get => _curveLocalWindMps; private set => SetProperty(ref _curveLocalWindMps, value); }
    public double? CurveHwrtRampStartMps { get => _curveHwrtRampStartMps; private set => SetProperty(ref _curveHwrtRampStartMps, value); }
    public double? CurveHwrtFinalCutOutMps { get => _curveHwrtFinalCutOutMps; private set => SetProperty(ref _curveHwrtFinalCutOutMps, value); }
    public bool SupportsHwrt { get => _supportsHwrt; private set => SetProperty(ref _supportsHwrt, value); }
    public string HighWindStatusText { get => _highWindStatusText; private set => SetProperty(ref _highWindStatusText, value); }
    public string HwrtDisabledToolTip { get => _hwrtDisabledToolTip; private set => SetProperty(ref _hwrtDisabledToolTip, value); }
    public RelayCommand SetReactiveModeCommand { get; }
    public bool SupportsOnlineReactive { get => _supportsOnlineReactive; private set => SetProperty(ref _supportsOnlineReactive, value); }
    public bool SupportsStoppedRotorStatcom { get => _supportsStoppedRotorStatcom; private set => SetProperty(ref _supportsStoppedRotorStatcom, value); }
    public string ReactiveStatusText { get => _reactiveStatusText; private set => SetProperty(ref _reactiveStatusText, value); }
    public Brush ReactiveStatusBrush { get => _reactiveStatusBrush; private set => SetProperty(ref _reactiveStatusBrush, value); }
    public string ReactiveToolTip { get => _reactiveToolTip; private set => SetProperty(ref _reactiveToolTip, value); }
    public string StatcomToolTip { get => _statcomToolTip; private set => SetProperty(ref _statcomToolTip, value); }
    public ActionButtonLifecycleState ReactiveUnityActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState ReactiveAutoQActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ReactiveManualActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ReactiveStatcomActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ScadaButtonVisualState ReactiveUnityVisualState => ActionButtonDispatch.ToLegacy(ReactiveUnityActionState);
    public ScadaButtonVisualState ReactiveAutoQVisualState => ActionButtonDispatch.ToLegacy(ReactiveAutoQActionState);
    public ScadaButtonVisualState ReactiveManualVisualState => ActionButtonDispatch.ToLegacy(ReactiveManualActionState);
    public ScadaButtonVisualState ReactiveStatcomVisualState => ActionButtonDispatch.ToLegacy(ReactiveStatcomActionState);
    public Brush HighWindStatusBrush { get => _highWindStatusBrush; private set => SetProperty(ref _highWindStatusBrush, value); }
    public ActionButtonLifecycleState HighWindStdActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState HighWindHwrtActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ScadaButtonVisualState HighWindStdVisualState => ActionButtonDispatch.ToLegacy(HighWindStdActionState);
    public ScadaButtonVisualState HighWindHwrtVisualState => ActionButtonDispatch.ToLegacy(HighWindHwrtActionState);
    public double CurveActivePowerMw { get => _curveActivePowerMw; private set => SetProperty(ref _curveActivePowerMw, value); }
    public double CurveRatedPowerMw { get => _curveRatedPowerMw; private set => SetProperty(ref _curveRatedPowerMw, value); }
    public double CurveDerateCapPct { get => _curveDerateCapPct; private set => SetProperty(ref _curveDerateCapPct, value); }
    public bool CurveThermalDerateActive { get => _curveThermalDerateActive; private set => SetProperty(ref _curveThermalDerateActive, value); }
    public Brush CurveOperatingDotBrush { get => _curveOperatingDotBrush; private set => SetProperty(ref _curveOperatingDotBrush, value); }
    public string CurveExpectedPowerDisplay { get => _curveExpectedPowerDisplay; private set => SetProperty(ref _curveExpectedPowerDisplay, value); }
    public string CurveEnvelopeSummary { get => _curveEnvelopeSummary; private set => SetProperty(ref _curveEnvelopeSummary, value); }
    public string OverviewModesSummary { get => _overviewModesSummary; private set => SetProperty(ref _overviewModesSummary, value); }
    public string InstalledCapabilitiesSummary { get => _installedCapabilitiesSummary; private set => SetProperty(ref _installedCapabilitiesSummary, value); }
    public bool HasBladeHeaterHardware { get => _hasBladeHeaterHardware; private set => SetProperty(ref _hasBladeHeaterHardware, value); }
    public bool SupportsIntakeDamper { get => _supportsIntakeDamper; private set => SetProperty(ref _supportsIntakeDamper, value); }
    public bool HasActiveHvacHardware { get => _hasActiveHvacHardware; private set => SetProperty(ref _hasActiveHvacHardware, value); }
    public string BladeHeaterHardwareNote { get => _bladeHeaterHardwareNote; private set => SetProperty(ref _bladeHeaterHardwareNote, value); }
    public string NacelleCoolingHardwareNote { get => _nacelleCoolingHardwareNote; private set => SetProperty(ref _nacelleCoolingHardwareNote, value); }
    public string TurbineSensorsCountDisplay { get => _turbineSensorsCountDisplay; private set => SetProperty(ref _turbineSensorsCountDisplay, value); }
    public Visibility PowerTabAlertVisibility { get => _powerTabAlertVisibility; private set => SetProperty(ref _powerTabAlertVisibility, value); }
    public Brush PowerTabAlertBrush { get => _powerTabAlertBrush; private set => SetProperty(ref _powerTabAlertBrush, value); }
    public Visibility ThermalTabAlertVisibility { get => _thermalTabAlertVisibility; private set => SetProperty(ref _thermalTabAlertVisibility, value); }
    public Brush ThermalTabAlertBrush { get => _thermalTabAlertBrush; private set => SetProperty(ref _thermalTabAlertBrush, value); }
    public Visibility ComponentsTabAlertVisibility { get => _componentsTabAlertVisibility; private set => SetProperty(ref _componentsTabAlertVisibility, value); }
    public Brush ComponentsTabAlertBrush { get => _componentsTabAlertBrush; private set => SetProperty(ref _componentsTabAlertBrush, value); }
    public Visibility SensorsTabAlertVisibility { get => _sensorsTabAlertVisibility; private set => SetProperty(ref _sensorsTabAlertVisibility, value); }
    public Brush SensorsTabAlertBrush { get => _sensorsTabAlertBrush; private set => SetProperty(ref _sensorsTabAlertBrush, value); }
    public Visibility MaintenanceTabAlertVisibility { get => _maintenanceTabAlertVisibility; private set => SetProperty(ref _maintenanceTabAlertVisibility, value); }
    public Brush MaintenanceTabAlertBrush { get => _maintenanceTabAlertBrush; private set => SetProperty(ref _maintenanceTabAlertBrush, value); }

    private volatile bool _cleanedUp;
    private int _lastKnownSpeedMultiplier = 1;

    public bool IsSimulationPaused => _session.IsPaused;
    public int SimulationSpeedMultiplier => Math.Max(1, _session.SpeedMultiplier);

    public void Cleanup()
    {
        _cleanedUp = true;
        _session.WatchedSensorsChanged -= OnWatchedSensorsChanged;
        _session.ActionButtons.StatesChanged -= OnActionButtonStatesChanged;
        _session.PlaybackStateChanged -= OnPlaybackStateChanged;
        _session.CustomInspectionTrackersChanged -= OnCustomInspectionTrackersChanged;
    }

    private void OnPlaybackStateChanged()
    {
        if (_cleanedUp) return;
        var disp = _ownerDispatcher;
        if (disp is not null && !disp.CheckAccess())
        {
            if (disp.HasShutdownStarted || disp.HasShutdownFinished) return;
            disp.BeginInvoke(() =>
            {
                if (!_cleanedUp)
                {
                    _lastKnownSpeedMultiplier = SimulationSpeedMultiplier;
                    OnPropertyChanged(nameof(IsSimulationPaused));
                    OnPropertyChanged(nameof(SimulationSpeedMultiplier));
                }
            });
            return;
        }
        _lastKnownSpeedMultiplier = SimulationSpeedMultiplier;
        OnPropertyChanged(nameof(IsSimulationPaused));
        OnPropertyChanged(nameof(SimulationSpeedMultiplier));
    }

    private void OnActionButtonStatesChanged()
    {
        if (_cleanedUp) return;
        var disp = _ownerDispatcher;
        if (disp is not null && !disp.CheckAccess())
        {
            if (disp.HasShutdownStarted || disp.HasShutdownFinished) return;
            disp.BeginInvoke(() =>
            {
                if (!_cleanedUp)
                {
                    ApplySnapshot(_lastSnapshot);
                }
            });
            return;
        }
        ApplySnapshot(_lastSnapshot);
    }

    public RelayCommand ServiceOilCommand { get; }
    public RelayCommand InspectOilCommand { get; }
    public RelayCommand OrderRoutineComplianceCommand { get; }
    public RelayCommand OrderEmergencySafetyCommand { get; }
    public RelayCommand DerateCommand { get; }
    public RelayCommand ParkCommand { get; }
    public RelayCommand ToggleLotoCommand { get; }
    public RelayCommand EngageLotoCommand { get; }
    public RelayCommand RemoveLotoCommand { get; }
    public RelayCommand RestartCommand { get; }
    public RelayCommand RebootPlcCommand { get; }
    public RelayCommand UnitEmergencyStopCommand { get; }
    public RelayCommand UnitSysArmCommand { get; }
    public bool CanUnitSysArm { get; private set; }
    public Visibility ShowUnitEmergencyButton { get; private set; } = Visibility.Visible;
    public Visibility ShowUnitSysArmButton { get; private set; } = Visibility.Collapsed;
    public string UnitEmergencyButtonLabel { get; private set; } = "UNIT EMERGENCY";
    public string UnitSysArmToolTip { get; private set; } = "Re-arm turbine emergency interlocks after mandatory inspection and brake repair complete.";
    public ActionButtonLifecycleState UnitEmergencyActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState UnitSysArmActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState RoutineComplianceActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState EmergencySafetyActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public RelayCommand SetBladeHeaterModeCommand { get; }
    public RelayCommand SetHvacModeCommand { get; }
    public RelayCommand SetHvacCoolingModeCommand { get; }
    public ActionButtonLifecycleState HvacCoolAutoActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState HvacCoolEcoOffActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ScadaButtonVisualState HvacCoolAutoVisualState => ActionButtonDispatch.ToLegacy(HvacCoolAutoActionState);
    public ScadaButtonVisualState HvacCoolEcoOffVisualState => ActionButtonDispatch.ToLegacy(HvacCoolEcoOffActionState);
    public RelayCommand SetHighWindModeCommand { get; }
    public RelayCommand SetYawOffsetCommand { get; }
    public RelayCommand YawUntwistCommand { get; }

    public string YawStatusText { get => _yawStatusText; private set => SetProperty(ref _yawStatusText, value); }
    public Brush YawStatusBrush { get => _yawStatusBrush; private set => SetProperty(ref _yawStatusBrush, value); }
    public string YawBackupBatteryStatusText { get => _yawBackupBatteryStatusText; private set => SetProperty(ref _yawBackupBatteryStatusText, value); }
    public Brush YawBackupBatteryStatusBrush { get => _yawBackupBatteryStatusBrush; private set => SetProperty(ref _yawBackupBatteryStatusBrush, value); }

    public string BladeHeaterStatusText { get => _bladeHeaterStatusText; private set => SetProperty(ref _bladeHeaterStatusText, value); }
    public Brush BladeHeaterStatusBrush { get => _bladeHeaterStatusBrush; private set => SetProperty(ref _bladeHeaterStatusBrush, value); }
    public Brush HeaterAutoBorder { get => _heaterAutoBorder; private set => SetProperty(ref _heaterAutoBorder, value); }
    public Brush HeaterOnBorder { get => _heaterOnBorder; private set => SetProperty(ref _heaterOnBorder, value); }
    public Brush HeaterOffBorder { get => _heaterOffBorder; private set => SetProperty(ref _heaterOffBorder, value); }
    public ActionButtonLifecycleState HeaterAutoActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState HeaterOnActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState HeaterOffActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ScadaButtonVisualState HeaterAutoVisualState => ActionButtonDispatch.ToLegacy(HeaterAutoActionState);
    public ScadaButtonVisualState HeaterOnVisualState => ActionButtonDispatch.ToLegacy(HeaterOnActionState);
    public ScadaButtonVisualState HeaterOffVisualState => ActionButtonDispatch.ToLegacy(HeaterOffActionState);
    public string HvacStatusText { get => _hvacStatusText; private set => SetProperty(ref _hvacStatusText, value); }
    public Brush HvacStatusBrush { get => _hvacStatusBrush; private set => SetProperty(ref _hvacStatusBrush, value); }
    public Brush HvacFreshBorder { get => _hvacFreshBorder; private set => SetProperty(ref _hvacFreshBorder, value); }
    public Brush HvacRecircBorder { get => _hvacRecircBorder; private set => SetProperty(ref _hvacRecircBorder, value); }
    public ActionButtonLifecycleState HvacFreshActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState HvacRecircActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState Derate50ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState Derate70ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState Derate85ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState Derate100ActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState Boost105ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState Boost110ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ScadaButtonVisualState HvacFreshVisualState => ActionButtonDispatch.ToLegacy(HvacFreshActionState);
    public ScadaButtonVisualState HvacRecircVisualState => ActionButtonDispatch.ToLegacy(HvacRecircActionState);
    public ScadaButtonVisualState Derate50VisualState => ActionButtonDispatch.ToLegacy(Derate50ActionState);
    public ScadaButtonVisualState Derate70VisualState => ActionButtonDispatch.ToLegacy(Derate70ActionState);
    public ScadaButtonVisualState Derate85VisualState => ActionButtonDispatch.ToLegacy(Derate85ActionState);
    public ScadaButtonVisualState Derate100VisualState => ActionButtonDispatch.ToLegacy(Derate100ActionState);
    public ScadaButtonVisualState Boost105VisualState => ActionButtonDispatch.ToLegacy(Boost105ActionState);
    public ScadaButtonVisualState Boost110VisualState => ActionButtonDispatch.ToLegacy(Boost110ActionState);
    public bool CanDerate50 { get => _canDerate50; private set => SetProperty(ref _canDerate50, value); }
    public bool CanDerate85 { get => _canDerate85; private set => SetProperty(ref _canDerate85, value); }
    public bool CanBoost105 { get => _canBoost105; private set => SetProperty(ref _canBoost105, value); }
    public bool CanBoost110 { get => _canBoost110; private set => SetProperty(ref _canBoost110, value); }
    public string Derate50ToolTip { get => _derate50ToolTip; private set => SetProperty(ref _derate50ToolTip, value); }
    public string Derate85ToolTip { get => _derate85ToolTip; private set => SetProperty(ref _derate85ToolTip, value); }
    public string Boost105ToolTip { get => _boost105ToolTip; private set => SetProperty(ref _boost105ToolTip, value); }
    public string Boost110ToolTip { get => _boost110ToolTip; private set => SetProperty(ref _boost110ToolTip, value); }
    public string PowerRatingSummaryText { get => _powerRatingSummaryText; private set => SetProperty(ref _powerRatingSummaryText, value); }

    private bool CanSelectPowerStep(double pct) => pct switch
    {
        <= 55.0 => CanDerate50,
        <= 75.0 => CanDerate70,
        <= 90.0 => CanDerate85,
        <= 101.0 => CanFull100,
        <= 106.0 => CanBoost105,
        _ => CanBoost110
    };
    public ActionButtonLifecycleState ParkActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState LotoActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState EngageLotoActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState RemoveLotoActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState RestartActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState RebootPlcActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState YawM15ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState YawM10ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState YawZeroActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState YawP10ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState YawP15ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState YawUntwistActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ScadaButtonVisualState ParkVisualState => ActionButtonDispatch.ToLegacy(ParkActionState);
    public ScadaButtonVisualState LotoVisualState => ActionButtonDispatch.ToLegacy(LotoActionState);
    public ScadaButtonVisualState EngageLotoVisualState => ActionButtonDispatch.ToLegacy(EngageLotoActionState);
    public ScadaButtonVisualState RemoveLotoVisualState => ActionButtonDispatch.ToLegacy(RemoveLotoActionState);
    public ScadaButtonVisualState RestartVisualState => ActionButtonDispatch.ToLegacy(RestartActionState);
    public ScadaButtonVisualState RebootPlcVisualState => ActionButtonDispatch.ToLegacy(RebootPlcActionState);
    public ScadaButtonVisualState YawM15VisualState => ActionButtonDispatch.ToLegacy(YawM15ActionState);
    public ScadaButtonVisualState YawM10VisualState => ActionButtonDispatch.ToLegacy(YawM10ActionState);
    public ScadaButtonVisualState YawZeroVisualState => ActionButtonDispatch.ToLegacy(YawZeroActionState);
    public ScadaButtonVisualState YawP10VisualState => ActionButtonDispatch.ToLegacy(YawP10ActionState);
    public ScadaButtonVisualState YawP15VisualState => ActionButtonDispatch.ToLegacy(YawP15ActionState);
    public ScadaButtonVisualState YawUntwistVisualState => ActionButtonDispatch.ToLegacy(YawUntwistActionState);
    public Brush UnitActionsCardBorderBrush { get; private set; } = NeutralBorderBrush;
    public Brush FeatherCardBorderBrush { get; private set; } = NeutralBorderBrush;
    public Brush ComplianceCardBorderBrush { get; private set; } = NeutralBorderBrush;

    public string WindowTitle { get => _windowTitle; private set => SetProperty(ref _windowTitle, value); }
    public string HeaderTitle { get => _headerTitle; private set => SetProperty(ref _headerTitle, value); }
    public string HeaderSubtitle { get => _headerSubtitle; private set => SetProperty(ref _headerSubtitle, value); }
    public string StateLabel { get => _stateLabel; private set => SetProperty(ref _stateLabel, value); }
    public Brush StateBrush { get => _stateBrush; private set => SetProperty(ref _stateBrush, value); }
    public string WindExposureTitle { get => _windExposureTitle; private set => SetProperty(ref _windExposureTitle, value); }
    public string WindExposureNote { get => _windExposureNote; private set => SetProperty(ref _windExposureNote, value); }
    public Brush WindExposureBrush { get => _windExposureBrush; private set => SetProperty(ref _windExposureBrush, value); }
    public string ActiveCommandBadge { get => _activeCommandBadge; private set => SetProperty(ref _activeCommandBadge, value); }
    public string ActiveCommandStatusText { get => _activeCommandStatusText; private set => SetProperty(ref _activeCommandStatusText, value); }
    public Brush ActiveCommandBrush { get => _activeCommandBrush; private set => SetProperty(ref _activeCommandBrush, value); }
    public Brush ActiveCommandBadgeBg { get => _activeCommandBadgeBg; private set => SetProperty(ref _activeCommandBadgeBg, value); }
    public string UnitControlBadgeText { get => _unitControlBadgeText; private set => SetProperty(ref _unitControlBadgeText, value); }
    public Brush UnitControlBadgeBrush { get => _unitControlBadgeBrush; private set => SetProperty(ref _unitControlBadgeBrush, value); }
    public Brush UnitControlBadgeBg { get => _unitControlBadgeBg; private set => SetProperty(ref _unitControlBadgeBg, value); }
    public string LastOverallServiceDisplay { get => _lastOverallServiceDisplay; private set => SetProperty(ref _lastOverallServiceDisplay, value); }
    public string LastComplianceHeaderDisplay { get => _lastComplianceHeaderDisplay; private set => SetProperty(ref _lastComplianceHeaderDisplay, value); }
    public string OilReservoirTitle { get => _oilReservoirTitle; private set => SetProperty(ref _oilReservoirTitle, value); }
    public double OilLevelPct { get => _oilLevelPct; private set => SetProperty(ref _oilLevelPct, value); }
    public string OilLevelText { get => _oilLevelText; private set => SetProperty(ref _oilLevelText, value); }
    public string OilSensorSummary { get => _oilSensorSummary; private set => SetProperty(ref _oilSensorSummary, value); }
    public string CmsOilDebrisDisplay { get => _cmsOilDebrisDisplay; private set => SetProperty(ref _cmsOilDebrisDisplay, value); }
    public Brush CmsOilDebrisBrush { get => _cmsOilDebrisBrush; private set => SetProperty(ref _cmsOilDebrisBrush, value); }
    public string CmsFilterDpDisplay { get => _cmsFilterDpDisplay; private set => SetProperty(ref _cmsFilterDpDisplay, value); }
    public Brush CmsFilterDpBrush { get => _cmsFilterDpBrush; private set => SetProperty(ref _cmsFilterDpBrush, value); }
    public string CmsVibrationDisplay { get => _cmsVibrationDisplay; private set => SetProperty(ref _cmsVibrationDisplay, value); }
    public Brush CmsVibrationBrush { get => _cmsVibrationBrush; private set => SetProperty(ref _cmsVibrationBrush, value); }
    public string CmsPredictiveStatusText { get => _cmsPredictiveStatusText; private set => SetProperty(ref _cmsPredictiveStatusText, value); }
    public Brush CmsPredictiveStatusBrush { get => _cmsPredictiveStatusBrush; private set => SetProperty(ref _cmsPredictiveStatusBrush, value); }
    public string OilStatusText { get => _oilStatusText; private set => SetProperty(ref _oilStatusText, value); }
    public Brush OilBrush { get => _oilBrush; private set => SetProperty(ref _oilBrush, value); }
    public Brush OilBadgeBackground { get => _oilBadgeBackground; private set => SetProperty(ref _oilBadgeBackground, value); }
    public string ComplianceStatusText { get => _complianceStatusText; private set => SetProperty(ref _complianceStatusText, value); }
    public Brush ComplianceBrush { get => _complianceBrush; private set => SetProperty(ref _complianceBrush, value); }
    public Brush ComplianceBadgeBackground { get => _complianceBadgeBackground; private set => SetProperty(ref _complianceBadgeBackground, value); }
    public string ComplianceDatesSummary { get => _complianceDatesSummary; private set => SetProperty(ref _complianceDatesSummary, value); }
    public string ComplianceGateSummary { get => _complianceGateSummary; private set => SetProperty(ref _complianceGateSummary, value); }
    public string RoutineOrderButtonText { get => _routineOrderButtonText; private set => SetProperty(ref _routineOrderButtonText, value); }
    public bool CanOrderEarlyCompliance
    {
        get => _canOrderEarlyCompliance;
        private set
        {
            if (SetProperty(ref _canOrderEarlyCompliance, value))
            {
                OrderRoutineComplianceCommand.RaiseCanExecuteChanged();
            }
        }
    }
    public string HazardBannerText { get => _hazardBannerText; private set => SetProperty(ref _hazardBannerText, value); }
    public Visibility HazardBannerVisibility { get => _hazardBannerVisibility; private set => SetProperty(ref _hazardBannerVisibility, value); }
    public string DispatchStatus { get => _dispatchStatus; private set => SetProperty(ref _dispatchStatus, value); }
    public string FeatherBadgeText { get => _featherBadgeText; private set => SetProperty(ref _featherBadgeText, value); }
    public Brush FeatherBrush { get => _featherBrush; private set => SetProperty(ref _featherBrush, value); }
    public Brush FeatherBadgeBackground { get => _featherBadgeBackground; private set => SetProperty(ref _featherBadgeBackground, value); }
    public string FeatherSummaryText { get => _featherSummaryText; private set => SetProperty(ref _featherSummaryText, value); }
    public bool IsTransitionExecuting { get => _isTransitionExecuting; private set => SetProperty(ref _isTransitionExecuting, value); }
    public bool IsFeatheringTransitioning { get => _isFeatheringTransitioning; private set => SetProperty(ref _isFeatheringTransitioning, value); }
    public string FeatherActuationStatusText { get => _featherActuationStatusText; private set => SetProperty(ref _featherActuationStatusText, value); }
    public Brush FeatherActuationBrush { get => _featherActuationBrush; private set => SetProperty(ref _featherActuationBrush, value); }
    public Brush HeaderBackgroundBrush { get => _headerBackgroundBrush; private set => SetProperty(ref _headerBackgroundBrush, value); }
    public Brush HeaderBorderBrush { get => _headerBorderBrush; private set => SetProperty(ref _headerBorderBrush, value); }
    public string LotoButtonLabel { get => _lotoButtonLabel; private set => SetProperty(ref _lotoButtonLabel, value); }
    public TurbineSupervisoryEvaluation? SupervisoryEvaluation => _lastEval;
    public bool CanDerate70 { get => _canDerate70; private set => SetProperty(ref _canDerate70, value); }
    public bool CanFull100 { get => _canFull100; private set => SetProperty(ref _canFull100, value); }
    public bool CanPark { get => _canPark; private set => SetProperty(ref _canPark, value); }
    public bool CanEngageLoto { get => _canEngageLoto; private set => SetProperty(ref _canEngageLoto, value); }
    public bool CanRemoveLoto { get => _canRemoveLoto; private set => SetProperty(ref _canRemoveLoto, value); }
    public bool CanRestart { get => _canRestart; private set => SetProperty(ref _canRestart, value); }
    public bool CanRebootPlc { get => _canRebootPlc; private set => SetProperty(ref _canRebootPlc, value); }
    public bool CanUnitEmergencyStop { get => _canUnitEmergencyStop; private set => SetProperty(ref _canUnitEmergencyStop, value); }
    public string Derate70ToolTip { get => _derate70ToolTip; private set => SetProperty(ref _derate70ToolTip, value); }
    public string Full100ToolTip { get => _full100ToolTip; private set => SetProperty(ref _full100ToolTip, value); }
    public string ParkToolTip { get => _parkToolTip; private set => SetProperty(ref _parkToolTip, value); }
    public string LotoToolTip { get => _lotoToolTip; private set => SetProperty(ref _lotoToolTip, value); }
    public string EngageLotoToolTip { get => _engageLotoToolTip; private set => SetProperty(ref _engageLotoToolTip, value); }
    public string RemoveLotoToolTip { get => _removeLotoToolTip; private set => SetProperty(ref _removeLotoToolTip, value); }
    public string RestartToolTip { get => _restartToolTip; private set => SetProperty(ref _restartToolTip, value); }
    public string RebootPlcToolTip { get => _rebootPlcToolTip; private set => SetProperty(ref _rebootPlcToolTip, value); }
    public string UnitEmergencyStopToolTip { get => _unitEmergencyStopToolTip; private set => SetProperty(ref _unitEmergencyStopToolTip, value); }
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
    public bool ControlsUnlocked
    {
        get => _controlsUnlocked;
        private set
        {
            if (SetProperty(ref _controlsUnlocked, value))
            {
                SetYawOffsetCommand.RaiseCanExecuteChanged();
                YawUntwistCommand.RaiseCanExecuteChanged();
            }
        }
    }

    public PitchAlgorithmSpec SelectedPitchAlgorithmSpec
    {
        get => PitchAlgorithmCatalog.Get(_selectedPitchAlgorithm);
        set
        {
            if (value is null || value.Algorithm == _selectedPitchAlgorithm) return;
            if (!_suppressPitchDispatch && !CanChangePitchProfile) return;
            _selectedPitchAlgorithm = value.Algorithm;
            OnPropertyChanged();
            if (!_suppressPitchDispatch)
            {
                _pendingPitchAlgorithm = value.Algorithm;
                IsFeatheringTransitioning = true;
                IsTransitionExecuting = true;
                FeatherActuationStatusText = $"SLEWING HYDRAULICS → {value.DisplayName}...";
                FeatherActuationBrush = InfoBrush;
                FeatherSummaryText = $"{value.OperationalSummary}  (Wake Width {value.WakeWidthScale:F2}x, Depth {value.WakeDepthScale:F2}x)";
                DispatchDirectUnitCommand(
                    CommandType.SET_TURBINE_PITCH_ALGORITHM,
                    new Dictionary<string, string> { ["algorithm"] = value.Algorithm.ToString() },
                    $"Command queued: {_turbineId} blade pitch profile set to '{value.DisplayName}' (slewing pitch actuators).");

                // Immediately update status banner to reflect the feathering change before the next simulation tick arrives!
                var unit = _session.CurrentSnapshot.TurbineFleet.Turbines.FirstOrDefault(t => t.TurbineId == _turbineId);
                if (unit is not null)
                {
                    double localWind = _session.CurrentSnapshot.WeatherSite.TurbineWindSamples.TryGetValue(unit.TurbineId, out var s)
                        ? s.EffectiveWindSpeedMps
                        : _session.CurrentSnapshot.WeatherSite.FreeStreamWindSpeedMps;
                    ApplyStatusBanner(TurbineStatusFormatter.Evaluate(unit, localWind, _pendingPitchAlgorithm, _session.CurrentSnapshot.PlantBessGrid.PlantEmergencyActive));
                }
            }
        }
    }

    public void SwitchTurbine(string turbineId, ScadaSnapshot snapshot)
    {
        _turbineId = turbineId;
        _pendingPitchAlgorithm = null;
        _pendingUnitAction = null;
        _pendingHeaterMode = null;
        _pendingHvacMode = null;
        _pendingHighWindMode = null;
        _pendingYawOffsetDeg = null;
        _hasPendingCustomName = false;
        _pendingCustomName = null;
        IsEditingCustomName = false;
        OnPropertyChanged(nameof(TurbineId));
        ApplySnapshot(snapshot);
        ActiveTurbineChanged?.Invoke(turbineId);
    }

    private void StepTurbine(int delta)
    {
        var list = _lastSnapshot.TurbineFleet.Turbines;
        if (list.Count <= 1) return;
        int idx = -1;
        for (int i = 0; i < list.Count; i++)
        {
            if (string.Equals(list[i].TurbineId, _turbineId, StringComparison.OrdinalIgnoreCase))
            {
                idx = i;
                break;
            }
        }
        int nextIdx = idx < 0 ? 0 : (idx + delta + list.Count) % list.Count;
        SwitchTurbine(list[nextIdx].TurbineId, _session.CurrentSnapshot);
    }

    private void BeginRename()
    {
        var unit = _lastSnapshot.TurbineFleet.Turbines.FirstOrDefault(t => string.Equals(t.TurbineId, _turbineId, StringComparison.OrdinalIgnoreCase));
        CustomNameDraft = (_hasPendingCustomName ? _pendingCustomName : unit?.CustomName) ?? string.Empty;
        IsEditingCustomName = true;
    }

    private void CancelRename()
    {
        IsEditingCustomName = false;
    }

    private void SaveRename()
    {
        string? sanitized = TurbineUnitState.SanitizeCustomName(CustomNameDraft);
        IsEditingCustomName = false;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-rename-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.RENAME_TURBINE,
            Payload: new Dictionary<string, string> { ["customName"] = sanitized ?? string.Empty },
            ActionBtnTag: "ACTION_BTN:TURBINE:RENAME",
            ActionBtnControlId: "WP_TDET_RENAME_SAVE_BTN"));

        if (res.IsValid)
        {
            _hasPendingCustomName = true;
            _pendingCustomName = sanitized;
            DispatchStatus = sanitized is null
                ? $"[{_turbineId}] Cleared custom name (reverted to OEM model display name)."
                : $"[{_turbineId}] Display name updated to '{sanitized}'.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "Rename command rejected.";
        }
    }

    private void OpenGeneralUnitDispatch()
    {
        if (OpenDispatchDialogRequested is not null)
        {
            OpenDispatchDialogRequested(new DispatchPrepopulateRequest(
                ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                TemplateId: "pw-nacelle-inspection",
                LocationId: _turbineId,
                Priority: DispatchPriority.SCHEDULE,
                ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays,
                SourceContextBadge: $"From {_turbineId} Detail"));
            DispatchStatus = $"Opened Dispatch Console scoped to {_turbineId}.";
        }
    }

    private void ToggleWatchSensor(string? sensorId)
    {
        if (string.IsNullOrWhiteSpace(sensorId)) return;
        bool next = !_session.IsSensorWatched(sensorId);
        _session.SetSensorWatched(sensorId, next);
        DispatchStatus = next
            ? $"Added sensor '{sensorId}' to Watchlist."
            : $"Removed sensor '{sensorId}' from Watchlist.";
        RefreshTurbineSensors(_lastSnapshot);
    }

    private void OnWatchedSensorsChanged()
    {
        if (_cleanedUp) return;
        var disp = _ownerDispatcher;
        if (disp is not null && !disp.CheckAccess())
        {
            if (disp.HasShutdownStarted || disp.HasShutdownFinished) return;
            disp.BeginInvoke(() =>
            {
                if (!_cleanedUp)
                {
                    RefreshTurbineSensors(_lastSnapshot);
                }
            });
            return;
        }
        RefreshTurbineSensors(_lastSnapshot);
    }

    // Persistent Right Status Readout Rail (BL-138 3C — strictly neutral, zero warning/error brush logic)
    private string _railActivePowerText = "0.00 MW";
    private double _railActivePowerPct;
    private string _railActivePowerPctText = "0% rated";
    private string _railRatedPowerText = "Max 0.00 MW";
    private string _railReactiveText = "0.00 MVAr";
    private string _railPowerFactorText = "1.000";
    private string _railBreakerText = "OPEN";
    private string _railPlcCountText = "8/8 OK";
    private string _railLocalWindText = "0.0 m/s";
    private string _railWindDirText = "Dir 0°";
    private string _railWakeText = "Wake -0.0%";
    private string _railRotorRpmText = "0.0 RPM";
    private string _railBladePitchText = "0.0°";
    private string _railYawErrorText = "0.0°";
    private string _railYawAzimuthText = "Az 0°";
    private string _railYawTwistText = "Twist 0.00t";
    private double _railYawErrorBarLeft = 50.0;
    private double _railYawErrorBarWidth;
    private string _railYawBrakePadText = "18.0 mm";
    private double _railYawBrakePadPct = 100.0;
    private string _railYawMotorTempText = "26.0 °C";
    private double _railYawMotorTempPct = 21.7;
    private string _railYawSystemStateText = "Holding";
    private string _railDrivetrainTempLabel = "Drivetrain";
    private string _railDrivetrainTempText = "0.0 °C";
    private string _railConverterTempText = "0.0 °C";
    private string _railLastServiceText = "Day 1";
    private string _railComplianceDueText = "Day 30 (29d)";
    private string _railYawBrakeDueText = "Day 181 (180d)";

    // Bidirectional _Settings menu IsChecked sync flags
    private bool _isEnvInheritSelected = true;
    private bool _isEnvNightLowNoiseSelected;
    private bool _isEnvShadowSelected;
    private bool _isEnvBatSelected;
    private bool _isBladeHeaterAutoSelected = true;
    private bool _isBladeHeaterForceOnSelected;
    private bool _isBladeHeaterOffSelected;
    private bool _isHvacFreshSelected = true;
    private bool _isHvacRecircSelected;
    private bool _isHvacCoolingAutoSelected = true;
    private bool _isHvacCoolingEcoSelected;
    private bool _isReactiveUnitySelected = true;
    private bool _isReactiveAutoQSelected;
    private bool _isReactiveManualSelected;
    private bool _isReactiveStatcomSelected;
    private bool _isHighWindStdSelected = true;
    private bool _isHighWindHwrtSelected;
    private bool _isWakeSteerMinus10Selected;
    private bool _isWakeSteerZeroSelected = true;
    private bool _isWakeSteerPlus10Selected;

    public string RailActivePowerText { get => _railActivePowerText; private set => SetProperty(ref _railActivePowerText, value); }
    public double RailActivePowerPct { get => _railActivePowerPct; private set => SetProperty(ref _railActivePowerPct, value); }
    public string RailActivePowerPctText { get => _railActivePowerPctText; private set => SetProperty(ref _railActivePowerPctText, value); }
    public string RailRatedPowerText { get => _railRatedPowerText; private set => SetProperty(ref _railRatedPowerText, value); }
    public string RailReactiveText { get => _railReactiveText; private set => SetProperty(ref _railReactiveText, value); }
    public string RailPowerFactorText { get => _railPowerFactorText; private set => SetProperty(ref _railPowerFactorText, value); }
    public string RailBreakerText { get => _railBreakerText; private set => SetProperty(ref _railBreakerText, value); }
    public string RailPlcCountText { get => _railPlcCountText; private set => SetProperty(ref _railPlcCountText, value); }
    public string RailLocalWindText { get => _railLocalWindText; private set => SetProperty(ref _railLocalWindText, value); }
    public string RailWindDirText { get => _railWindDirText; private set => SetProperty(ref _railWindDirText, value); }
    public string RailWakeText { get => _railWakeText; private set => SetProperty(ref _railWakeText, value); }
    public string RailRotorRpmText { get => _railRotorRpmText; private set => SetProperty(ref _railRotorRpmText, value); }
    public string RailBladePitchText { get => _railBladePitchText; private set => SetProperty(ref _railBladePitchText, value); }
    public string RailYawErrorText { get => _railYawErrorText; private set => SetProperty(ref _railYawErrorText, value); }
    public string RailYawAzimuthText { get => _railYawAzimuthText; private set => SetProperty(ref _railYawAzimuthText, value); }
    public string RailYawTwistText { get => _railYawTwistText; private set => SetProperty(ref _railYawTwistText, value); }
    public double RailYawErrorBarLeft { get => _railYawErrorBarLeft; private set => SetProperty(ref _railYawErrorBarLeft, value); }
    public double RailYawErrorBarWidth { get => _railYawErrorBarWidth; private set => SetProperty(ref _railYawErrorBarWidth, value); }
    public string RailYawBrakePadText { get => _railYawBrakePadText; private set => SetProperty(ref _railYawBrakePadText, value); }
    public double RailYawBrakePadPct { get => _railYawBrakePadPct; private set => SetProperty(ref _railYawBrakePadPct, value); }
    public string RailYawMotorTempText { get => _railYawMotorTempText; private set => SetProperty(ref _railYawMotorTempText, value); }
    public double RailYawMotorTempPct { get => _railYawMotorTempPct; private set => SetProperty(ref _railYawMotorTempPct, value); }
    public string RailYawSystemStateText { get => _railYawSystemStateText; private set => SetProperty(ref _railYawSystemStateText, value); }
    public string RailDrivetrainTempLabel { get => _railDrivetrainTempLabel; private set => SetProperty(ref _railDrivetrainTempLabel, value); }
    public string RailDrivetrainTempText { get => _railDrivetrainTempText; private set => SetProperty(ref _railDrivetrainTempText, value); }
    public string RailConverterTempText { get => _railConverterTempText; private set => SetProperty(ref _railConverterTempText, value); }
    public string RailLastServiceText { get => _railLastServiceText; private set => SetProperty(ref _railLastServiceText, value); }
    public string RailComplianceDueText { get => _railComplianceDueText; private set => SetProperty(ref _railComplianceDueText, value); }
    public string RailYawBrakeDueText { get => _railYawBrakeDueText; private set => SetProperty(ref _railYawBrakeDueText, value); }

    public bool IsEnvInheritSelected { get => _isEnvInheritSelected; private set => SetProperty(ref _isEnvInheritSelected, value); }
    public bool IsEnvNightLowNoiseSelected { get => _isEnvNightLowNoiseSelected; private set => SetProperty(ref _isEnvNightLowNoiseSelected, value); }
    public bool IsEnvShadowSelected { get => _isEnvShadowSelected; private set => SetProperty(ref _isEnvShadowSelected, value); }
    public bool IsEnvBatSelected { get => _isEnvBatSelected; private set => SetProperty(ref _isEnvBatSelected, value); }
    public bool IsBladeHeaterAutoSelected { get => _isBladeHeaterAutoSelected; private set => SetProperty(ref _isBladeHeaterAutoSelected, value); }
    public bool IsBladeHeaterForceOnSelected { get => _isBladeHeaterForceOnSelected; private set => SetProperty(ref _isBladeHeaterForceOnSelected, value); }
    public bool IsBladeHeaterOffSelected { get => _isBladeHeaterOffSelected; private set => SetProperty(ref _isBladeHeaterOffSelected, value); }
    public bool IsHvacFreshSelected { get => _isHvacFreshSelected; private set => SetProperty(ref _isHvacFreshSelected, value); }
    public bool IsHvacRecircSelected { get => _isHvacRecircSelected; private set => SetProperty(ref _isHvacRecircSelected, value); }
    public bool IsHvacCoolingAutoSelected { get => _isHvacCoolingAutoSelected; private set => SetProperty(ref _isHvacCoolingAutoSelected, value); }
    public bool IsHvacCoolingEcoSelected { get => _isHvacCoolingEcoSelected; private set => SetProperty(ref _isHvacCoolingEcoSelected, value); }
    public bool IsReactiveUnitySelected { get => _isReactiveUnitySelected; private set => SetProperty(ref _isReactiveUnitySelected, value); }
    public bool IsReactiveAutoQSelected { get => _isReactiveAutoQSelected; private set => SetProperty(ref _isReactiveAutoQSelected, value); }
    public bool IsReactiveManualSelected { get => _isReactiveManualSelected; private set => SetProperty(ref _isReactiveManualSelected, value); }
    public bool IsReactiveStatcomSelected { get => _isReactiveStatcomSelected; private set => SetProperty(ref _isReactiveStatcomSelected, value); }
    public bool IsHighWindStdSelected { get => _isHighWindStdSelected; private set => SetProperty(ref _isHighWindStdSelected, value); }
    public bool IsHighWindHwrtSelected { get => _isHighWindHwrtSelected; private set => SetProperty(ref _isHighWindHwrtSelected, value); }
    public bool IsWakeSteerMinus10Selected { get => _isWakeSteerMinus10Selected; private set => SetProperty(ref _isWakeSteerMinus10Selected, value); }
    public bool IsWakeSteerZeroSelected { get => _isWakeSteerZeroSelected; private set => SetProperty(ref _isWakeSteerZeroSelected, value); }
    public bool IsWakeSteerPlus10Selected { get => _isWakeSteerPlus10Selected; private set => SetProperty(ref _isWakeSteerPlus10Selected, value); }

    internal void SetDispatchStatus(string status) => DispatchStatus = status;

    public string BuildTelemetryClipboardSummary() =>
        $"{_turbineId} ({CustomNameDisplay}) | {RailActivePowerText} / {RailRatedPowerText} | Wind {RailLocalWindText} ({RailWindDirText}) | Yaw {RailYawAzimuthText} Err {RailYawErrorText} {RailYawTwistText} | Pad {RailYawBrakePadText} | Motor {RailYawMotorTempText} ({RailYawSystemStateText})";

    private static (MapPreset? Map, IReadOnlyDictionary<string, TurbineModelPreset> Models) LoadMapBundleSafe(string mapId)
    {
        try
        {
            var bundle = MapCatalogAdapter.LoadMapBundle(mapId);
            return (bundle.Map, bundle.TurbineModels);
        }
        catch
        {
            return (null, new Dictionary<string, TurbineModelPreset>(StringComparer.OrdinalIgnoreCase));
        }
    }

}
