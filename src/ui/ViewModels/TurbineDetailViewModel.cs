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
    string TimeDisplay);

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
public sealed class TurbineDetailViewModel : ObservableBase
{
    private const double RoutineBaseCostUsd = 1_800.0;
    private const double RoutineEarlyCostUsd = 2_160.0;
    private const double EmergencySafetyCostUsd = 2_700.0;

    private static readonly Brush NominalBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush NominalBgBrush = Freeze(Color.FromRgb(12, 42, 44));
    private static readonly Brush WarningBrush = Freeze(Color.FromRgb(250, 204, 21));
    private static readonly Brush WarningBgBrush = Freeze(Color.FromRgb(54, 42, 12));
    private static readonly Brush CriticalBrush = Freeze(Color.FromRgb(244, 63, 94));
    private static readonly Brush CriticalBgBrush = Freeze(Color.FromRgb(74, 17, 29));
    private static readonly Brush InfoBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush InfoBgBrush = Freeze(Color.FromRgb(15, 41, 66));
    private static readonly Brush ActiveGreenBrush = Freeze(Color.FromRgb(34, 197, 94));
    private static readonly Brush NeutralBorderBrush = Freeze(Color.FromRgb(42, 57, 74));
    private static readonly Brush DefaultCardBgBrush = Freeze(Color.FromRgb(19, 27, 36));
    private static readonly Brush LotoSurfaceBgBrush = Freeze(Color.FromRgb(64, 72, 84));
    private static readonly Brush LotoBorderBrush = Freeze(Color.FromRgb(156, 163, 175));

    private readonly ISimulationSessionHost _session;
    private readonly IReadOnlyDictionary<string, TurbineModelPreset> _turbineModels;
    private int _commandSeq;
    private string _turbineId;
    private ScadaSnapshot _lastSnapshot;
    private int _selectedTabIndex;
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

    private string _hazardBannerText = string.Empty;
    private Visibility _hazardBannerVisibility = Visibility.Collapsed;
    private string _dispatchStatus = "Click Inspect or Service Crew beside any component to dispatch technicians.";

    public TurbineDetailViewModel(ISimulationSessionHost session, string turbineId)
    {
        _session = session;
        _turbineId = turbineId;
        _lastSnapshot = session.CurrentSnapshot;
        _turbineModels = LoadTurbineModelsSafe(session.MapId);

        PreviousTurbineCommand = new RelayCommand(_ => StepTurbine(-1), _ => CanNavigateFleet);
        NextTurbineCommand = new RelayCommand(_ => StepTurbine(+1), _ => CanNavigateFleet);
        BeginRenameCommand = new RelayCommand(_ => BeginRename());
        SaveRenameCommand = new RelayCommand(_ => SaveRename());
        CancelRenameCommand = new RelayCommand(_ => CancelRename());
        OpenUnitDispatchCommand = new RelayCommand(_ => OpenGeneralUnitDispatch());
        ToggleWatchSensorCommand = new RelayCommand(p => ToggleWatchSensor(p?.ToString()));
        JumpToAlarmsOverviewCommand = new RelayCommand(_ => SelectedTabIndex = 0);

        _session.WatchedSensorsChanged += OnWatchedSensorsChanged;
        _session.ActionButtons.StatesChanged += OnActionButtonStatesChanged;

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
        SetBladeHeaterModeCommand = new RelayCommand(p => SetBladeHeaterMode(p?.ToString()));
        SetHvacModeCommand = new RelayCommand(p => SetHvacMode(p?.ToString()));
        SetHvacCoolingModeCommand = new RelayCommand(p => SetHvacCoolingMode(p?.ToString()));
        SetHighWindModeCommand = new RelayCommand(p => SetHighWindMode(p?.ToString()));
        SetReactiveModeCommand = new RelayCommand(p => SetReactiveMode(p?.ToString()));
        SetEnvInheritCommand = new RelayCommand(p => SetEnvOverride(inheritFleet: string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)));
        SetNightLowNoiseCommand = new RelayCommand(p => SetEnvOverride(nightLowNoise: string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)));
        SetShadowOverrideCommand = new RelayCommand(p => SetEnvOverride(shadowOverride: p?.ToString()));
        SetBatOverrideCommand = new RelayCommand(p => SetEnvOverride(batOverride: p?.ToString()));
        SetYawOffsetCommand = new RelayCommand(p => SetYawOffset(p?.ToString()), _ => ControlsUnlocked);
        YawUntwistCommand = new RelayCommand(_ => ExecuteYawUntwist(), _ => ControlsUnlocked);

        ApplySnapshot(session.CurrentSnapshot);
    }

    public Func<string, double, bool>? ConfirmUnitEmergencyStop { get; set; }
    public Func<string, bool>? ConfirmRemoveLoto { get; set; }
    public Action<DispatchPrepopulateRequest>? OpenDispatchDialogRequested { get; set; }
    public Action<SensorFilterNavigationRequest>? OpenFilteredSensorsRequested { get; set; }
    public Action<string>? OpenSensorDetailRequested { get; set; }
    public Action<string>? OpenWorkOrderDetailRequested { get; set; }
    public Action<string>? ActiveTurbineChanged { get; set; }
    public IReadOnlyList<PitchAlgorithmSpec> AvailablePitchAlgorithms => PitchAlgorithmCatalog.All;

    public string TurbineId => _turbineId;
    public ObservableCollection<TurbineComponentDetailRow> Components { get; } = new();
    public ObservableCollection<TurbineSensorRowItem> TurbineSensors { get; } = new();
    public ObservableCollection<TurbineActiveAlarmRowItem> UnitActiveAlarms { get; } = new();
    public ObservableCollection<TurbineWorkOrderRowItem> UnitOpenWorkOrders { get; } = new();
    public ObservableCollection<TurbineMaintenanceLedgerRowItem> UnitMaintenanceLedger { get; } = new();
    public ObservableCollection<TurbineRetrofitItemViewModel> AvailableRetrofits { get; } = new();
    public RelayCommand SetEnvInheritCommand { get; }
    public RelayCommand SetNightLowNoiseCommand { get; }
    public RelayCommand SetShadowOverrideCommand { get; }
    public RelayCommand SetBatOverrideCommand { get; }
    public string EnvOverrideStatusText { get => _envOverrideStatusText; private set => SetProperty(ref _envOverrideStatusText, value); }
    public Brush EnvOverrideStatusBrush { get => _envOverrideStatusBrush; private set => SetProperty(ref _envOverrideStatusBrush, value); }
    public bool EnvOverrideCustomEnabled { get => _envOverrideCustomEnabled; private set => SetProperty(ref _envOverrideCustomEnabled, value); }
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
    public Visibility UnitAlarmsEmptyVisibility => UnitActiveAlarms.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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

    public void Cleanup()
    {
        _session.WatchedSensorsChanged -= OnWatchedSensorsChanged;
        _session.ActionButtons.StatesChanged -= OnActionButtonStatesChanged;
    }

    private void OnActionButtonStatesChanged()
    {
        var disp = Application.Current?.Dispatcher;
        if (disp is not null && !disp.CheckAccess())
        {
            disp.BeginInvoke(() => ApplySnapshot(_lastSnapshot));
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
                    ApplyStatusBanner(TurbineStatusFormatter.Evaluate(unit, localWind, _pendingPitchAlgorithm));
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
                ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays));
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
        RefreshTurbineSensors(_lastSnapshot);
    }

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

    public void ApplySnapshot(ScadaSnapshot snapshot)
    {
        _lastSnapshot = snapshot;
        _session.ActionButtons.ReconcileSnapshot(snapshot, suppressEvent: true);
        var turbines = snapshot.TurbineFleet.Turbines;
        int fleetIdx = -1;
        for (int i = 0; i < turbines.Count; i++)
        {
            if (string.Equals(turbines[i].TurbineId, _turbineId, StringComparison.OrdinalIgnoreCase))
            {
                fleetIdx = i;
                break;
            }
        }
        if (fleetIdx < 0) return;
        var unit = turbines[fleetIdx];

        CanNavigateFleet = turbines.Count > 1;
        FleetPositionDisplay = $"{fleetIdx + 1} / {turbines.Count}";

        var tel = unit.SafeTelemetry;
        int currentDay = Math.Max(1, snapshot.WeatherSite.DayNumber);
        double wakePct = snapshot.WeatherSite.TurbineWindSamples.TryGetValue(unit.TurbineId, out var sample)
            ? sample.WakeDeficitRatio * 100.0
            : 0.0;
        double localWindMps = sample?.EffectiveWindSpeedMps ?? snapshot.WeatherSite.FreeStreamWindSpeedMps;
        double localTiPct = (sample?.LocalTurbulenceRatio ?? 0.09) * 100.0;

        _turbineModels.TryGetValue(unit.ModelId, out var modelPreset);
        ActiveModelPreset = modelPreset;
        var modelCaps = modelPreset?.EffectiveCapabilities ?? TurbineModelCapabilities.DefaultFor(unit.Archetype);
        SyncListInPlace(InstalledCapabilityBadges, modelCaps.BuildCapabilityBadges());
        InstalledCapabilitiesSummary = modelCaps.BuildCompactSummary();
        HasBladeHeaterHardware = modelCaps.HasBladeHeaterSystem;
        SupportsIntakeDamper = modelCaps.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT;
        HasActiveHvacHardware = modelCaps.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER;
        BladeHeaterHardwareNote = modelCaps.HasBladeHeaterSystem
            ? $"Equipped: Electro-thermal blade anti-icing system ({modelCaps.BladeHeaterDrawKw:F0} kW draw)."
            : $"Not Equipped on {modelPreset?.DisplayName ?? unit.ModelId} (passive ice shedding only; repower to a heater-equipped OEM model for active de-icing).";
        NacelleCoolingHardwareNote = modelCaps.NacelleCoolingType switch
        {
            NacelleCoolingType.PASSIVE_VENT => $"Passive Louver Ventilation (no active chiller or smoke recirculation damper; derates above +{modelCaps.AmbientDerateStartC:F0}°C).",
            NacelleCoolingType.ACTIVE_HVAC_CHILLER => $"Active HVAC Chiller & Intake Damper (operating envelope {modelCaps.AmbientTempMinC:F0}°C..+{modelCaps.AmbientTempMaxC:F0}°C, derates > +{modelCaps.AmbientDerateStartC:F0}°C).",
            _ => $"Forced-Air Nacelle Fans & Intake Damper (operating envelope {modelCaps.AmbientTempMinC:F0}°C..+{modelCaps.AmbientTempMaxC:F0}°C, derates > +{modelCaps.AmbientDerateStartC:F0}°C)."
        };
        string modelDisplayName = modelPreset?.DisplayName ?? unit.ModelId;
        bool isDirectDrive = unit.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        string archLabel = unit.Archetype switch
        {
            DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS => "Direct-Drive Sync",
            DrivetrainArchetype.GEARED_FULL_CONVERTER => "Geared Full-Conv",
            _ => "Geared DFIG"
        };

        if (_hasPendingCustomName && string.Equals(unit.CustomName, _pendingCustomName, StringComparison.Ordinal))
        {
            _hasPendingCustomName = false;
            _pendingCustomName = null;
        }
        string? shownCustomName = _hasPendingCustomName ? _pendingCustomName : unit.CustomName;

        bool isSpinningDown = unit.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH
            or TurbineTransitionPhase.SPINNING_DOWN_BREAKER
            or TurbineTransitionPhase.SPINNING_DOWN_BRAKE;
        bool isStarting = unit.TransitionPhase is TurbineTransitionPhase.STARTING_BRAKE_RELEASE
            or TurbineTransitionPhase.STARTING_GRID_SYNC;
        bool isRebootingPlc = unit.TransitionPhase == TurbineTransitionPhase.PLC_REBOOTING;

        // Reconcile pending unit supervisory action STRICTLY via engine-authoritative state or ActionButtons tracker
        // (ZERO arbitrary tick timeouts — pulse persists until engine verifies completion, supersedes, or rejects!).
        if (_pendingUnitAction is not null)
        {
            bool confirmed = _pendingUnitAction.ActionType switch
            {
                CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK => isSpinningDown || unit.ParkedByOperator,
                CommandType.COMMAND_TURBINE_RESTART => isStarting || (!unit.ParkedByOperator && unit.BreakerClosed && unit.TransitionPhase == TurbineTransitionPhase.NONE),
                CommandType.REBOOT_TURBINE_CONTROLLER => isRebootingPlc,
                CommandType.ENGAGE_TURBINE_LOTO => unit.LotoLocked,
                CommandType.REMOVE_TURBINE_LOTO => !unit.LotoLocked,
                CommandType.SET_TURBINE_DERATE_CAP when _pendingUnitAction.TargetDeratePct.HasValue =>
                    Math.Abs(unit.DerateCapPct - _pendingUnitAction.TargetDeratePct.Value) < 0.5 || unit.TargetDerateCapPct.HasValue,
                CommandType.EMERGENCY_STOP_TURBINE => unit.EmergencyStopLockout,
                CommandType.ARM_TURBINE_EMERGENCY => unit.TransitionPhase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING || !unit.EmergencyStopLockout,
                _ => unit.TransitionPhase != TurbineTransitionPhase.NONE
            };

            string pendingMutex = ActionButtonCatalog.Resolve(
                _pendingUnitAction.ActionType,
                _turbineId,
                _pendingUnitAction.TargetDeratePct.HasValue
                    ? new Dictionary<string, string> { ["derateCapPct"] = _pendingUnitAction.TargetDeratePct.Value.ToString(System.Globalization.CultureInfo.InvariantCulture) }
                    : null).MutexGroupKey;
            bool rejectedOrClearedByEngine = snapshot.Tick > _pendingUnitAction.IssuedTick
                && !_session.ActionButtons.TryGetPendingByMutex(pendingMutex, out _);

            if (confirmed || rejectedOrClearedByEngine)
            {
                _pendingUnitAction = null;
            }
        }

        var eval = TurbineSupervisoryEligibility.Evaluate(
            unit,
            snapshot.WorkEmergency.ActiveConstructionProject,
            pendingDeratePct: _pendingUnitAction?.TargetDeratePct,
            pendingLotoLocked: _pendingUnitAction?.TargetLoto,
            pendingEmergencyStop: _pendingUnitAction?.IsEmergencyStop == true,
            stationAuxDeEnergized: snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED);
        _lastEval = eval;
        bool isLoto = eval.IsLotoLocked;

        string displaySuffix = string.IsNullOrWhiteSpace(shownCustomName) ? modelDisplayName : shownCustomName!;
        WindowTitle = $"WindPark SCADA - Turbine {unit.TurbineId} ({displaySuffix}) Detail Console";
        HeaderPrefix = $"TURBINE {unit.TurbineId.ToUpperInvariant()} // ";
        CustomNameDisplay = displaySuffix;
        HeaderTitle = $"{HeaderPrefix}{displaySuffix}";
        ModelIdentityBadge = $"{modelDisplayName} • {archLabel} • {unit.FeederId}";
        HeaderSubtitle = $"{modelDisplayName} • {archLabel} • Feeder {unit.FeederId} • Rotor {unit.RotorDiameterM:F0} m • Rated {unit.RatedPowerMw:F2} MW";

        string exposureShort = unit.WindExposureTier switch
        {
            WindExposureTier.LEADING_EDGE => "LEAD",
            WindExposureTier.MID_ARRAY => "MID",
            _ => "TRAIL"
        };
        KpiActivePowerDisplay = $"{unit.ActivePowerMw:F2} / {unit.RatedPowerMw:F2} MW";
        KpiReactivePowerDisplay = $"PF {tel.PowerFactor:F2} • {unit.ReactivePowerMvar:+0.00;-0.00;0.00} MVAr";
        KpiLocalWindDisplay = $"{localWindMps:F1} m/s ({exposureShort} -{wakePct:F0}%)";
        KpiRotorPitchDisplay = $"{tel.RotorRpm:F1} RPM • {tel.PitchAngleDeg:F1}°";
        KpiHealthDisplay = $"{unit.OverallHealthPct:F1}%";
        if (!unit.PlcHeartbeatOk)
        {
            KpiInterlockPlcDisplay = "PLC COMMS LOSS";
            KpiInterlockPlcBrush = CriticalBrush;
        }
        else if (isLoto)
        {
            KpiInterlockPlcDisplay = "LOTO LOCKED • OPEN";
            KpiInterlockPlcBrush = LotoBorderBrush;
        }
        else if (!unit.BreakerClosed)
        {
            KpiInterlockPlcDisplay = "BRK OPEN • PLC OK";
            KpiInterlockPlcBrush = WarningBrush;
        }
        else
        {
            KpiInterlockPlcDisplay = "BRK CLOSED • PLC OK";
            KpiInterlockPlcBrush = NominalBrush;
        }
        KpiServiceComplianceDisplay = $"Svc D{unit.LastServiceDay} • Comp D{unit.NextComplianceDueDay}";

        CurveLocalWindMps = localWindMps;
        CurveActivePowerMw = unit.ActivePowerMw;
        CurveRatedPowerMw = unit.RatedPowerMw;
        CurveDerateCapPct = unit.DerateCapPct;
        CurveThermalDerateActive = unit.ThermalDerateActive;
        CurveOperatingDotBrush = isLoto
            ? LotoBorderBrush
            : (unit.OperationalState == TurbineOperationalState.FAULT_TRIP ? CriticalBrush
                : (unit.OperationalState is TurbineOperationalState.DERATED or TurbineOperationalState.HIGH_WIND_WARN ? WarningBrush
                    : (unit.OperationalState is TurbineOperationalState.STANDBY or TurbineOperationalState.CURTAILMENT or TurbineOperationalState.PITCH_TO_FEATHER ? InfoBrush : NominalBrush)));

        double expectedCurveMw = modelPreset is not null
            ? modelPreset.InterpolatePowerMw(localWindMps)
            : (localWindMps < 3.0 || localWindMps >= 25.0 ? 0.0 : unit.RatedPowerMw * Math.Clamp((localWindMps - 3.0) / 8.5, 0.0, 1.0));
        double deltaMw = unit.ActivePowerMw - expectedCurveMw;
        CurveExpectedPowerDisplay = $"Actual: {unit.ActivePowerMw:F2} MW  •  OEM Curve @ {localWindMps:F1} m/s: {expectedCurveMw:F2} MW  ({deltaMw:+0.00;-0.00;0.00} MW)";
        double cutInDisplay = modelPreset?.CutInWindSpeedMps ?? 3.0;
        double ratedWDisplay = modelPreset?.RatedWindSpeedMps ?? 11.5;
        double cutOutDisplay = modelPreset?.CutOutWindSpeedMps ?? 25.0;
        double reCutDisplay = modelPreset?.ReCutInWindSpeedMps ?? 20.0;
        CurveEnvelopeSummary = $"Envelope: Cut-In {cutInDisplay:F1} m/s • Rated {ratedWDisplay:F1} m/s • Re-Cut-In {reCutDisplay:F1} m/s • Cut-Out {cutOutDisplay:F1} m/s  |  Cap {unit.DerateCapPct:F0}%";
        SupportsHwrt = modelCaps.HighWindRideThroughSupported;
        bool hwrtModeSelected = unit.HighWindOperationMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH && modelCaps.HighWindRideThroughSupported;
        CurveHwrtRampStartMps = hwrtModeSelected ? modelCaps.HwrtRampStartMps : null;
        CurveHwrtFinalCutOutMps = hwrtModeSelected ? modelCaps.HwrtFinalCutOutMps : null;
        if (_pendingHighWindMode.HasValue && (unit.HighWindOperationMode == _pendingHighWindMode.Value || !_session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:HIGH_WIND", out _)))
        {
            _pendingHighWindMode = null;
        }
        var shownHwMode = _pendingHighWindMode ?? unit.HighWindOperationMode;
        HighWindStdActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:HIGH_WIND:STANDARD_CUTOUT", _turbineId, unit.HighWindOperationMode == HighWindOperationMode.STANDARD_CUTOUT && !_pendingHighWindMode.HasValue);
        HighWindHwrtActionState = modelCaps.HighWindRideThroughSupported
            ? _session.ResolveStateful("ACTION_BTN:TURBINE:HIGH_WIND:HIGH_WIND_RIDE_THROUGH", _turbineId, unit.HighWindOperationMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH && !_pendingHighWindMode.HasValue)
            : ActionButtonLifecycleState.IDLE;
        OnPropertyChanged(nameof(HighWindStdActionState));
        OnPropertyChanged(nameof(HighWindHwrtActionState));
        OnPropertyChanged(nameof(HighWindStdVisualState));
        OnPropertyChanged(nameof(HighWindHwrtVisualState));

        HwrtDisabledToolTip = modelCaps.HighWindRideThroughSupported
            ? $"Enable progressive High-Wind Ride-Through ({modelCaps.HwrtRampStartMps:F0}–{modelCaps.HwrtFinalCutOutMps:F0} m/s taper; 1.35x storm fatigue)."
            : $"High-Wind Ride-Through hardware unsupported on {modelDisplayName} (standard cut-out at {cutOutDisplay:F0} m/s, re-cut-in at {reCutDisplay:F0} m/s).";
        string latchTxt = unit.HighWindCutOutLatched ? $"  •  HYSTERESIS LATCHED (awaits <= {reCutDisplay:F0} m/s)" : string.Empty;
        string activeHwrtTxt = unit.HwrtActive ? "  •  HWRT TAPERING ACTIVE" : string.Empty;
        HighWindStatusText = $"Mode: {(hwrtModeSelected ? $"Ride-Through ({modelCaps.HwrtRampStartMps:F0}–{modelCaps.HwrtFinalCutOutMps:F0} m/s)" : $"Standard Cut-Out ({cutOutDisplay:F0} m/s)")}  •  Re-Cut-In: {reCutDisplay:F0} m/s{activeHwrtTxt}{latchTxt}";
        HighWindStatusBrush = unit.HighWindCutOutLatched ? CriticalBrush : (unit.HwrtActive ? InfoBrush : NominalBrush);

        // BL-072: Reactive Power & WindFREE™ Stopped-Rotor STATCOM status & buttons
        SupportsOnlineReactive = modelCaps.ReactivePowerCapability != ReactivePowerCapability.NONE;
        SupportsStoppedRotorStatcom = modelCaps.ReactivePowerCapability == ReactivePowerCapability.STOPPED_ROTOR_STATCOM;
        if (_pendingReactiveMode.HasValue && (unit.ReactivePowerMode == _pendingReactiveMode.Value || !_session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:REACTIVE", out _)))
        {
            _pendingReactiveMode = null;
        }
        var shownQMode = _pendingReactiveMode ?? unit.ReactivePowerMode;
        ReactiveUnityActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:REACTIVE:UNITY_PF", _turbineId, unit.ReactivePowerMode == ReactivePowerMode.UNITY_PF && !_pendingReactiveMode.HasValue);
        ReactiveAutoQActionState = SupportsOnlineReactive ? _session.ResolveStateful("ACTION_BTN:TURBINE:REACTIVE:AUTO_VOLTAGE_Q", _turbineId, unit.ReactivePowerMode == ReactivePowerMode.AUTO_VOLTAGE_Q && !_pendingReactiveMode.HasValue) : ActionButtonLifecycleState.IDLE;
        ReactiveManualActionState = SupportsOnlineReactive ? _session.ResolveStateful("ACTION_BTN:TURBINE:REACTIVE:MANUAL_MVAR", _turbineId, unit.ReactivePowerMode == ReactivePowerMode.MANUAL_MVAR && !_pendingReactiveMode.HasValue) : ActionButtonLifecycleState.IDLE;
        ReactiveStatcomActionState = SupportsStoppedRotorStatcom ? _session.ResolveStateful("ACTION_BTN:TURBINE:REACTIVE:STOPPED_ROTOR_STATCOM", _turbineId, unit.ReactivePowerMode == ReactivePowerMode.STOPPED_ROTOR_STATCOM && !_pendingReactiveMode.HasValue) : ActionButtonLifecycleState.IDLE;
        OnPropertyChanged(nameof(ReactiveUnityActionState));
        OnPropertyChanged(nameof(ReactiveAutoQActionState));
        OnPropertyChanged(nameof(ReactiveManualActionState));
        OnPropertyChanged(nameof(ReactiveStatcomActionState));
        OnPropertyChanged(nameof(ReactiveUnityVisualState));
        OnPropertyChanged(nameof(ReactiveAutoQVisualState));
        OnPropertyChanged(nameof(ReactiveManualVisualState));
        OnPropertyChanged(nameof(ReactiveStatcomVisualState));

        ReactiveToolTip = SupportsOnlineReactive
            ? $"Converter reactive capability ±{modelCaps.MaxReactiveMvar:F1} MVAr while synchronized."
            : $"Not equipped on {modelDisplayName} (fixed unity power factor, 0 MVAr).";
        StatcomToolTip = SupportsStoppedRotorStatcom
            ? $"WindFREE™ Stopped-Rotor STATCOM: supply up to ±{modelCaps.MaxReactiveMvar:F1} MVAr even during calm wind lulls or storm cut-outs to earn ancillary revenue and stabilize 138 kV POI voltage."
            : $"Stopped-Rotor STATCOM unsupported on {modelDisplayName} (requires full-converter or WindFREE-capable OEM model).";
        bool statcomActiveNow = unit.ActivePowerMw <= 0.01 && Math.Abs(unit.ReactivePowerMvar) >= 0.05;
        string poiVStr = $"POI {snapshot.PlantBessGrid.PoiVoltagePu:F3} p.u. (Req {snapshot.PlantBessGrid.PoiReactiveTargetMvar:+0.0;-0.0;0.0} MVAr)";
        ReactiveStatusText = $"Mode: {shownQMode}  •  Live Q: {unit.ReactivePowerMvar:+0.00;-0.00;0.00} MVAr (Cap ±{modelCaps.MaxReactiveMvar:F1})  •  {poiVStr}{(statcomActiveNow ? "  •  WindFREE™ ACTIVE" : string.Empty)}";
        ReactiveStatusBrush = statcomActiveNow ? InfoBrush : (Math.Abs(snapshot.PlantBessGrid.PoiVoltagePu - 1.0) >= 0.05 ? WarningBrush : NominalBrush);
        OverviewModesSummary = $"Pitch: {PitchAlgorithmCatalog.Get(unit.PitchAlgorithm).DisplayName}  •  Yaw Offset: {unit.WakeSteeringOffsetDeg:+0;-0;0}°  •  Heaters: {unit.BladeHeaterMode}  •  HVAC: {unit.HvacRecirculationMode}";
        StateLabel = isLoto
            ? "LOTO (LOCKED OUT)"
            : (_pendingUnitAction is not null
                ? _pendingUnitAction.BadgeText
                : unit.OperationalState.ToString());
        StateBrush = isLoto
            ? LotoBorderBrush
            : (_pendingUnitAction is not null
                ? (_pendingUnitAction.IsEmergencyStop ? CriticalBrush : NominalBrush)
                : ScadaMainViewModel.GetStateBrush(unit.OperationalState));
        HeaderBackgroundBrush = isLoto ? LotoSurfaceBgBrush : DefaultCardBgBrush;
        HeaderBorderBrush = isLoto ? LotoBorderBrush : NeutralBorderBrush;

        bool isParkPending = _pendingUnitAction?.ActionType == CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK;
        bool isRestartPending = _pendingUnitAction?.ActionType == CommandType.COMMAND_TURBINE_RESTART;
        bool isRebootPending = _pendingUnitAction?.ActionType == CommandType.REBOOT_TURBINE_CONTROLLER;
        bool isLotoPendingOn = _pendingUnitAction?.TargetLoto == true;
        bool isLotoPendingOff = _pendingUnitAction?.TargetLoto == false;
        bool lotoPending = isLotoPendingOn || isLotoPendingOff;

        bool isParkedSelected = eval.IsParkedSelected && !isRestartPending && !isRebootPending && !lotoPending;
        bool isRunningSelected = eval.IsRunningSelected && !isParkPending && !isRebootPending && !lotoPending;
        bool isLotoOnSelected = eval.IsLotoOnSelected && !isLotoPendingOff;
        bool isLotoOffSelected = eval.IsLotoOffSelected && !isLotoPendingOn;

        bool boostHealthOk = unit.OverallHealthPct >= 75.0
            && !unit.ThermalDerateActive
            && tel.GearboxOilLevelPct > 30.0
            && tel.GearboxVibrationMmS < 2.8;
        CanDerate50 = eval.CanSelectDerateChoice && modelCaps.FlexibleRatingMinPct <= 50.0;
        CanDerate70 = eval.CanSelectDerateChoice && modelCaps.FlexibleRatingMinPct <= 70.0;
        CanDerate85 = eval.CanSelectDerateChoice && modelCaps.FlexibleRatingMinPct <= 85.0;
        CanFull100 = eval.CanSelectDerateChoice;
        CanBoost105 = eval.CanSelectDerateChoice && modelCaps.FlexibleRatingMaxBoostPct >= 105.0 && boostHealthOk;
        CanBoost110 = eval.CanSelectDerateChoice && modelCaps.FlexibleRatingMaxBoostPct >= 110.0 && boostHealthOk;

        Derate50ToolTip = !eval.CanSelectDerateChoice ? eval.Derate70DisabledReason
            : (modelCaps.FlexibleRatingMinPct > 50.0 ? $"Unsupported on {modelDisplayName} (min flexible rating: {modelCaps.FlexibleRatingMinPct:F0}%)." : $"Load-shed {unit.TurbineId} to 50% ({unit.RatedPowerMw * 0.50:F2} MW) for minimum wear.");
        Derate85ToolTip = !eval.CanSelectDerateChoice ? eval.Derate70DisabledReason
            : $"Load-optimise {unit.TurbineId} at 85% ({unit.RatedPowerMw * 0.85:F2} MW) to reduce thermal & bearing fatigue.";
        Boost105ToolTip = !eval.CanSelectDerateChoice ? eval.Full100DisabledReason
            : (modelCaps.FlexibleRatingMaxBoostPct < 105.0 ? $"Power Boost unsupported on {modelDisplayName} (max rating: {modelCaps.FlexibleRatingMaxBoostPct:F0}%)."
                : (!boostHealthOk ? "Power Boost locked: requires >= 75% unit health, nominal thermal/oil, and < 2.8 mm/s vibration."
                    : $"Engage Power Optimised Boost 105% ({unit.RatedPowerMw * 1.05:F2} MW). Trade-off: ~1.35x wear & +4.3°C thermal load."));
        Boost110ToolTip = !eval.CanSelectDerateChoice ? eval.Full100DisabledReason
            : (modelCaps.FlexibleRatingMaxBoostPct < 110.0 ? $"110% Max Boost unsupported on {modelDisplayName} (max rating: {modelCaps.FlexibleRatingMaxBoostPct:F0}%)."
                : (!boostHealthOk ? "Power Boost locked: requires >= 75% unit health, nominal thermal/oil, and < 2.8 mm/s vibration."
                    : $"Engage Max Power Boost 110% ({unit.RatedPowerMw * 1.10:F2} MW). Trade-off: ~1.75x wear & +8.5°C thermal load."));

        double projectedCapMw = unit.RatedPowerMw * (unit.DerateCapPct / 100.0);
        string boostNote = unit.DerateCapPct > 100.1
            ? $"  •  POWER BOOST ACTIVE (+{unit.DerateCapPct - 100.0:F0}% — elevated thermal & bearing wear)"
            : (unit.BoostAutoBackoffActive ? "  •  AUTO-BACKED OFF TO 100% (Protection Interlock)" : string.Empty);
        PowerRatingSummaryText = $"Active Rating: {unit.DerateCapPct:F0}% ({projectedCapMw:F2} MW)  •  Model Envelope: {modelCaps.FlexibleRatingMinPct:F0}%..{modelCaps.FlexibleRatingMaxBoostPct:F0}%{boostNote}";
        CanPark = (!isParkPending && eval.CanPark) || isParkedSelected;
        CanRestart = (!isRestartPending && eval.CanRestart) || isRunningSelected;
        CanEngageLoto = !lotoPending && (eval.CanEngageLoto || isLotoOnSelected);
        CanRemoveLoto = !lotoPending && (eval.CanRemoveLoto || isLotoOffSelected);
        CanRebootPlc = !isRebootPending && eval.CanRebootPlc;
        CanUnitEmergencyStop = eval.CanEmergencyStop;

        Derate70ToolTip = eval.CanDerate70
            ? $"Cap {unit.TurbineId} output at 70% rated power."
            : (eval.IsDerate70Selected ? $"Active setting: {unit.TurbineId} is capped at 70% rated output." : eval.Derate70DisabledReason);
        Full100ToolTip = eval.CanFull100
            ? $"Restore {unit.TurbineId} rated power limit to 100%."
            : (eval.IsFull100Selected ? $"Active setting: {unit.TurbineId} is set to 100% rated output." : eval.Full100DisabledReason);
        ParkToolTip = eval.CanPark
            ? $"Command aerodynamic pitch-to-feather spin-down and park on {unit.TurbineId}."
            : (isParkedSelected ? $"Active state: {unit.TurbineId} is spun down and parked." : eval.ParkDisabledReason);
        RestartToolTip = eval.CanRestart
            ? $"Clear park state and resume staged spin-up and grid resync on {unit.TurbineId}."
            : (isRunningSelected ? $"Active state: {unit.TurbineId} is online and running." : eval.RestartDisabledReason);
        EngageLotoToolTip = isLotoPendingOn
            ? "LOTO ON transition pending PLC confirmation."
            : (eval.CanEngageLoto
                ? $"Engage LOTO isolation on parked {unit.TurbineId}."
                : (isLotoOnSelected ? $"Active state: LOTO isolation is engaged on {unit.TurbineId}." : eval.EngageLotoDisabledReason));
        RemoveLotoToolTip = isLotoPendingOff
            ? "LOTO OFF transition pending PLC confirmation."
            : (eval.CanRemoveLoto
                ? $"Remove LOTO isolation on {unit.TurbineId} (confirmation required)."
                : (isLotoOffSelected ? $"Active state: LOTO isolation is off on {unit.TurbineId}." : eval.RemoveLotoDisabledReason));
        RebootPlcToolTip = eval.CanRebootPlc ? $"Reboot local turbine PLC controller on {unit.TurbineId}." : eval.RebootPlcDisabledReason;
        UnitEmergencyStopToolTip = eval.CanEmergencyStop
            ? $"Engage emergency mechanical holding brake and lock out {unit.TurbineId} (confirmation required)."
            : eval.EmergencyStopDisabledReason;

        if (_pendingUnitAction?.TargetLoto is bool targetLoto)
        {
            LotoButtonLabel = targetLoto ? "Engaging LOTO..." : "Removing LOTO...";
            CanToggleLoto = false;
            LotoToolTip = "LOTO transition pending PLC confirmation.";
        }
        else
        {
            LotoButtonLabel = isLoto ? "Remove LOTO" : "Engage LOTO";
            CanToggleLoto = eval.CanToggleLoto;
            LotoToolTip = eval.CanToggleLoto
                ? (isLoto ? $"Remove LOTO isolation on {unit.TurbineId} (confirmation required)." : $"Engage LOTO isolation on parked {unit.TurbineId}.")
                : eval.ToggleLotoDisabledReason;
        }

        bool isSysArmReady = unit.EmergencyStopLockout
            && unit.EmergencyInspectionCompleted
            && unit.EmergencyRepairCompleted
            && !unit.CatastrophicFailure
            && !unit.NacelleFireActive;
        bool isSysArmingNow = unit.TransitionPhase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING;
        CanUnitSysArm = isSysArmReady && !isSysArmingNow && !_session.ActionButtons.IsButtonBusy("ACTION_BTN:TURBINE:UNIT_SYS_ARM", _turbineId);
        ShowUnitSysArmButton = (isSysArmReady || isSysArmingNow) ? Visibility.Visible : Visibility.Collapsed;
        ShowUnitEmergencyButton = (isSysArmReady || isSysArmingNow) ? Visibility.Collapsed : Visibility.Visible;
        UnitEmergencyButtonLabel = unit.EmergencyStopLockout ? "LOCKED OUT" : "UNIT EMERGENCY";
        UnitEmergencyActionState = _session.ActionButtons.ResolveState(
            "ACTION_BTN:TURBINE:UNIT_EMERGENCY",
            _turbineId,
            isConfirmedOnSnapshot: false,
            isLockedRed: unit.EmergencyStopLockout);
        UnitSysArmActionState = isSysArmingNow
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : _session.ActionButtons.ResolveState("ACTION_BTN:TURBINE:UNIT_SYS_ARM", _turbineId, isConfirmedOnSnapshot: false, isLockedRed: false);
        OnPropertyChanged(nameof(CanUnitSysArm));
        OnPropertyChanged(nameof(ShowUnitSysArmButton));
        OnPropertyChanged(nameof(ShowUnitEmergencyButton));
        OnPropertyChanged(nameof(UnitEmergencyButtonLabel));
        OnPropertyChanged(nameof(UnitEmergencyActionState));
        OnPropertyChanged(nameof(UnitSysArmActionState));
        UnitSysArmCommand.RaiseCanExecuteChanged();

        DerateCommand.RaiseCanExecuteChanged();
        ParkCommand.RaiseCanExecuteChanged();
        ToggleLotoCommand.RaiseCanExecuteChanged();
        EngageLotoCommand.RaiseCanExecuteChanged();
        RemoveLotoCommand.RaiseCanExecuteChanged();
        RestartCommand.RaiseCanExecuteChanged();
        RebootPlcCommand.RaiseCanExecuteChanged();
        UnitEmergencyStopCommand.RaiseCanExecuteChanged();

        int lastMin = Math.Clamp(unit.LastServiceMinuteOfDay, 0, 1439);
        LastOverallServiceDisplay = $"Day {unit.LastServiceDay} {lastMin / 60:D2}:{lastMin % 60:D2} ({Math.Max(0, currentDay - unit.LastServiceDay)}d ago)";

        string lastCompLabel = unit.LastComplianceInspectionDay == 0
            ? "Pre-Commissioning (Day 0)"
            : $"Day {unit.LastComplianceInspectionDay}";
        LastComplianceHeaderDisplay = $"{lastCompLabel} • Due Day {unit.NextComplianceDueDay}";

        (WindExposureTitle, WindExposureNote, WindExposureBrush) = unit.WindExposureTier switch
        {
            WindExposureTier.LEADING_EDGE => (
                "LEADING EDGE",
                $"Unobstructed free-stream wind ({localWindMps:F1} m/s, wake -{wakePct:F1}%, TI {localTiPct:F0}%). Full upstream aerodynamic loading.",
                WarningBrush),
            WindExposureTier.MID_ARRAY => (
                "MID-ARRAY",
                $"Moderate upstream wake shelter ({localWindMps:F1} m/s, wake -{wakePct:F1}%, TI {localTiPct:F0}%). Balanced array wind inflow.",
                InfoBrush),
            _ => (
                "TRAILING WAKE",
                $"Shielded by upstream rotors ({localWindMps:F1} m/s, wake -{wakePct:F1}%, TI {localTiPct:F0}%). Reduced inflow velocity and higher wake turbulence.",
                NominalBrush)
        };

        // Clear local optimistic pending selection once the engine has either accepted it or finished slewing!
        if (_pendingPitchAlgorithm.HasValue && unit.PitchAlgorithm == _pendingPitchAlgorithm.Value && !unit.TargetPitchAlgorithm.HasValue)
        {
            _pendingPitchAlgorithm = null;
        }
        else if (unit.TargetPitchAlgorithm.HasValue)
        {
            _pendingPitchAlgorithm = unit.TargetPitchAlgorithm.Value;
        }

        // Live Operational Status & Active Command Execution Banner (shared with WP-DETAIL-STATUS-BAR)
        bool isPitchActuatingNow = unit.TargetPitchAlgorithm.HasValue
            || (_pendingPitchAlgorithm.HasValue && _pendingPitchAlgorithm.Value != unit.PitchAlgorithm);
        IsTransitionExecuting = !unit.EmergencyStopLockout
            && !unit.NacelleFireActive
            && (unit.TransitionPhase != TurbineTransitionPhase.NONE
                || (_pendingUnitAction is not null && !_pendingUnitAction.IsEmergencyStop)
                || (!isLoto && (isPitchActuatingNow
                    || unit.TargetDerateCapPct.HasValue
                    || unit.TargetWakeSteeringOffsetDeg.HasValue
                    || unit.YawUntwistTicksRemaining > 0)));

        if (_pendingUnitAction is not null)
        {
            ActiveCommandBadge = _pendingUnitAction.BadgeText;
            ActiveCommandStatusText = _pendingUnitAction.StatusText;
            ActiveCommandBrush = _pendingUnitAction.IsEmergencyStop ? CriticalBrush : NominalBrush;
            ActiveCommandBadgeBg = _pendingUnitAction.IsEmergencyStop ? CriticalBgBrush : NominalBgBrush;
        }
        else
        {
            ApplyStatusBanner(TurbineStatusFormatter.Evaluate(unit, localWindMps, _pendingPitchAlgorithm));
        }

        // Unit Supervisory Controls left status badge
        if (unit.EmergencyStopLockout)
        {
            UnitControlBadgeText = "E-STOP LOCK";
            UnitControlBadgeBrush = CriticalBrush;
            UnitControlBadgeBg = CriticalBgBrush;
        }
        else if (_pendingUnitAction is not null)
        {
            UnitControlBadgeText = _pendingUnitAction.IsEmergencyStop ? "E-STOP ORDERED" : "COMMANDED";
            UnitControlBadgeBrush = _pendingUnitAction.IsEmergencyStop ? CriticalBrush : NominalBrush;
            UnitControlBadgeBg = _pendingUnitAction.IsEmergencyStop ? CriticalBgBrush : NominalBgBrush;
        }
        else if (isLoto)
        {
            UnitControlBadgeText = "LOTO LOCKED";
            UnitControlBadgeBrush = LotoBorderBrush;
            UnitControlBadgeBg = LotoSurfaceBgBrush;
        }
        else if (unit.TransitionPhase != TurbineTransitionPhase.NONE)
        {
            UnitControlBadgeText = "IN TRANSITION";
            UnitControlBadgeBrush = NominalBrush;
            UnitControlBadgeBg = NominalBgBrush;
        }
        else
        {
            UnitControlBadgeText = "READY";
            UnitControlBadgeBrush = NominalBrush;
            UnitControlBadgeBg = NominalBgBrush;
        }
        // Exception-only outer card border for Unit Supervisory Commands
        UnitActionsCardBorderBrush = unit.EmergencyStopLockout
            ? CriticalBrush
            : (isLoto ? LotoBorderBrush : NeutralBorderBrush);
        OnPropertyChanged(nameof(UnitActionsCardBorderBrush));

        if (!eval.CanSelectDerateChoice)
        {
            Derate50ActionState = ActionButtonLifecycleState.IDLE;
            Derate70ActionState = ActionButtonLifecycleState.IDLE;
            Derate85ActionState = ActionButtonLifecycleState.IDLE;
            Derate100ActionState = ActionButtonLifecycleState.IDLE;
            Boost105ActionState = ActionButtonLifecycleState.IDLE;
            Boost110ActionState = ActionButtonLifecycleState.IDLE;
        }
        else
        {
            bool anyDeratePending = _session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:DERATE", out _)
                || unit.TargetDerateCapPct.HasValue;
            Derate50ActionState = ResolveDerateState(50.0, unit, anyDeratePending);
            Derate70ActionState = ResolveDerateState(70.0, unit, anyDeratePending);
            Derate85ActionState = ResolveDerateState(85.0, unit, anyDeratePending);
            Derate100ActionState = ResolveDerateState(100.0, unit, anyDeratePending);
            Boost105ActionState = ResolveDerateState(105.0, unit, anyDeratePending);
            Boost110ActionState = ResolveDerateState(110.0, unit, anyDeratePending);
        }

        ParkActionState = (isParkPending || (isSpinningDown && !isRestartPending))
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : _session.ResolveStateful("ACTION_BTN:TURBINE:SPIN_DOWN_PARK", _turbineId, isParkedSelected);
        LotoActionState = lotoPending
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : ActionButtonLifecycleState.IDLE;
        EngageLotoActionState = isLotoPendingOn
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : _session.ResolveStateful("ACTION_BTN:TURBINE:LOTO:ON", _turbineId, isLotoOnSelected);
        RemoveLotoActionState = isLotoPendingOff
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : _session.ResolveStateful("ACTION_BTN:TURBINE:LOTO:OFF", _turbineId, isLotoOffSelected);
        RestartActionState = (isRestartPending || (isStarting && !isParkPending))
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : _session.ResolveStateful("ACTION_BTN:TURBINE:SPIN_UP_RUN", _turbineId, isRunningSelected);
        RebootPlcActionState = _session.ResolveOneShot("ACTION_BTN:TURBINE:REBOOT_PLC", _turbineId, isRebootPending || isRebootingPlc);
        RoutineComplianceActionState = _session.ResolveOneShot("ACTION_BTN:WORK_ORDER:CREATE", _turbineId, false);
        EmergencySafetyActionState = _session.ResolveOneShot("ACTION_BTN:WORK_ORDER:CREATE", _turbineId, false);

        OnPropertyChanged(nameof(Derate50ActionState));
        OnPropertyChanged(nameof(Derate70ActionState));
        OnPropertyChanged(nameof(Derate85ActionState));
        OnPropertyChanged(nameof(Derate100ActionState));
        OnPropertyChanged(nameof(Boost105ActionState));
        OnPropertyChanged(nameof(Boost110ActionState));
        OnPropertyChanged(nameof(ParkActionState));
        OnPropertyChanged(nameof(LotoActionState));
        OnPropertyChanged(nameof(EngageLotoActionState));
        OnPropertyChanged(nameof(RemoveLotoActionState));
        OnPropertyChanged(nameof(RestartActionState));
        OnPropertyChanged(nameof(RebootPlcActionState));
        OnPropertyChanged(nameof(RoutineComplianceActionState));
        OnPropertyChanged(nameof(EmergencySafetyActionState));
        OnPropertyChanged(nameof(Derate50VisualState));
        OnPropertyChanged(nameof(Derate70VisualState));
        OnPropertyChanged(nameof(Derate85VisualState));
        OnPropertyChanged(nameof(Derate100VisualState));
        OnPropertyChanged(nameof(Boost105VisualState));
        OnPropertyChanged(nameof(Boost110VisualState));
        OnPropertyChanged(nameof(ParkVisualState));
        OnPropertyChanged(nameof(LotoVisualState));
        OnPropertyChanged(nameof(EngageLotoVisualState));
        OnPropertyChanged(nameof(RemoveLotoVisualState));
        OnPropertyChanged(nameof(RestartVisualState));
        OnPropertyChanged(nameof(RebootPlcVisualState));

        // Prominent Oil Reservoir Header Card
        OilReservoirTitle = isDirectDrive
            ? "MAIN BEARING LUBRICATION RESERVOIR (DIRECT-DRIVE)"
            : "GEARBOX OIL RESERVOIR & LUBRICATION LOOP";
        OilLevelPct = Math.Clamp(tel.GearboxOilLevelPct, 0.0, 100.0);
        OilLevelText = $"{OilLevelPct:F1}%";

        // Update Prop Feathering & Emergency-Stop / LOTO Lockout controls.
        ControlsUnlocked = !eval.IsHardLocked && !eval.IsLotoLocked && !eval.IsUnderConstruction;
        PitchFeatherAlgorithm displayedAlgo = unit.TargetPitchAlgorithm
            ?? _pendingPitchAlgorithm
            ?? unit.PitchAlgorithm;
        bool isActuating = unit.TargetPitchAlgorithm.HasValue
            || (_pendingPitchAlgorithm.HasValue && _pendingPitchAlgorithm.Value != unit.PitchAlgorithm);

        var algoSpec = PitchAlgorithmCatalog.Get(displayedAlgo);
        _suppressPitchDispatch = true;
        if (_selectedPitchAlgorithm != displayedAlgo)
        {
            _selectedPitchAlgorithm = displayedAlgo;
            OnPropertyChanged(nameof(SelectedPitchAlgorithmSpec));
        }
        _suppressPitchDispatch = false;

        IsFeatheringTransitioning = isActuating && !unit.EmergencyStopLockout && !isLoto;
        if (unit.EmergencyStopLockout)
        {
            FeatherBadgeText = "LOCKED OUT";
            FeatherBrush = CriticalBrush;
            FeatherBadgeBackground = CriticalBgBrush;
            FeatherActuationStatusText = "LOCKED OUT: Controls disabled until inspection and repair complete.";
            FeatherActuationBrush = CriticalBrush;
            string inspState = unit.EmergencyInspectionCompleted ? "DONE" : "REQUIRED";
            string repState = unit.EmergencyRepairCompleted ? "DONE" : "REQUIRED";
            FeatherSummaryText = $"EMERGENCY-STOP CONTROL LOCKOUT ACTIVE | Inspection: {inspState} • Brake/Drivetrain Repair: {repState}.";
        }
        else if (IsFeatheringTransitioning)
        {
            FeatherBadgeText = "SLEWING";
            FeatherBrush = NominalBrush;
            FeatherBadgeBackground = NominalBgBrush;
            string eta = unit.PitchAlgorithmTransitionTicks > 0 ? $" (~{unit.PitchAlgorithmTransitionTicks} min)" : string.Empty;
            FeatherActuationStatusText = $"IMPLEMENTING: {algoSpec.DisplayName}{eta}";
            FeatherActuationBrush = NominalBrush;
            FeatherSummaryText = $"{algoSpec.OperationalSummary}  (Wake Width {algoSpec.WakeWidthScale:F2}x, Depth {algoSpec.WakeDepthScale:F2}x)";
        }
        else
        {
            FeatherBadgeText = algoSpec.ShortBadge;
            (FeatherBrush, FeatherBadgeBackground) = unit.PitchAlgorithm switch
            {
                PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT => (WarningBrush, WarningBgBrush),
                PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR or PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED or PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE => (InfoBrush, InfoBgBrush),
                _ => (NominalBrush, NominalBgBrush)
            };
            FeatherActuationStatusText = $"ACTIVE: {algoSpec.DisplayName}";
            FeatherActuationBrush = NominalBrush;
            FeatherSummaryText = $"{algoSpec.OperationalSummary}  (Wake Width {algoSpec.WakeWidthScale:F2}x, Depth {algoSpec.WakeDepthScale:F2}x)";
        }
        // Exception-only outer card border for Feathering card
        FeatherCardBorderBrush = unit.EmergencyStopLockout
            ? CriticalBrush
            : (isLoto ? LotoBorderBrush : NeutralBorderBrush);
        OnPropertyChanged(nameof(FeatherCardBorderBrush));

        if (unit.NacelleFireActive)
        {
            OilStatusText = "NACELLE FIRE";
            OilBrush = CriticalBrush;
            OilBadgeBackground = CriticalBgBrush;
            HazardBannerText = "EMERGENCY: NACELLE / GEARBOX FIRE ACTIVE | Unit locked out.";
            HazardBannerVisibility = Visibility.Visible;
        }
        else if (unit.EmergencyStopLockout)
        {
            OilStatusText = OilLevelPct <= 15.0 ? "CRITICAL OIL" : (OilLevelPct <= 30.0 ? "LOW OIL" : "NOMINAL");
            OilBrush = OilLevelPct <= 15.0 ? CriticalBrush : (OilLevelPct <= 30.0 ? WarningBrush : NominalBrush);
            OilBadgeBackground = ResolveBadgeBackground(OilBrush);
            string inspState = unit.EmergencyInspectionCompleted ? "DONE" : "PENDING";
            string repState = unit.EmergencyRepairCompleted ? "DONE" : "PENDING";
            HazardBannerText = (unit.EmergencyInspectionCompleted && unit.EmergencyRepairCompleted)
                ? "EMERGENCY STOP LOCKOUT: Inspection and brake repair complete. SYS ARM required."
                : $"EMERGENCY STOP LOCKOUT ACTIVE | Safety Inspection: {inspState} • Mechanical Brake/Drivetrain Repair: {repState}.";
            HazardBannerVisibility = Visibility.Visible;
        }
        else if (unit.CatastrophicFailure)
        {
            OilStatusText = "SEIZURE";
            OilBrush = CriticalBrush;
            OilBadgeBackground = CriticalBgBrush;
            HazardBannerText = "EMERGENCY: CATASTROPHIC DRIVETRAIN SEIZURE | Lubrication oil exhausted, unit offline.";
            HazardBannerVisibility = Visibility.Visible;
        }
        else if (OilLevelPct <= 15.0)
        {
            OilStatusText = "CRITICAL OIL";
            OilBrush = CriticalBrush;
            OilBadgeBackground = CriticalBgBrush;
            HazardBannerText = $"CRITICAL OIL LEVEL ({OilLevelPct:F1}%) | Severe bearing friction and thermal rise active.";
            HazardBannerVisibility = Visibility.Visible;
        }
        else if (OilLevelPct <= 30.0)
        {
            OilStatusText = "LOW OIL";
            OilBrush = WarningBrush;
            OilBadgeBackground = WarningBgBrush;
            HazardBannerText = $"LOW OIL WARNING ({OilLevelPct:F1}%) | Approaching critical lubrication threshold (15%).";
            HazardBannerVisibility = Visibility.Visible;
        }
        else
        {
            OilStatusText = "NOMINAL";
            OilBrush = NominalBrush;
            OilBadgeBackground = NominalBgBrush;
            HazardBannerText = string.Empty;
            HazardBannerVisibility = Visibility.Collapsed;
        }

        OilSensorSummary =
            $"Sump Temp: {tel.GearboxOilTempC:F1} °C  •  Pressure: {tel.GearboxOilPressureBar:F2} bar  •  CMS Vibration: {tel.GearboxVibrationMmS:F2} mm/s  •  " +
            $"Last Oil Service: {FormatServiceDay(tel.GearboxLastServiceDay, currentDay)}";

        // BL-073: Side-by-side Predictive Drivetrain CMS Diagnostics Strip
        if (modelCaps.HasOilDebrisMonitor)
        {
            CmsOilDebrisDisplay = $"{tel.OilDebrisPpm:F1} ppm";
            CmsOilDebrisBrush = tel.OilDebrisPpm >= 120.0 ? CriticalBrush : (tel.OilDebrisPpm >= 65.0 ? WarningBrush : NominalBrush);
        }
        else
        {
            CmsOilDebrisDisplay = isDirectDrive ? "N/A (Direct-Drive)" : "Not Equipped";
            CmsOilDebrisBrush = Freeze(Color.FromRgb(139, 158, 176));
        }
        CmsFilterDpDisplay = $"{tel.LubeFilterDeltaPBar:F2} bar";
        CmsFilterDpBrush = tel.LubeFilterDeltaPBar >= 2.4 ? CriticalBrush : (tel.LubeFilterDeltaPBar >= 1.6 ? WarningBrush : NominalBrush);
        CmsVibrationDisplay = $"{tel.GearboxVibrationMmS:F2} mm/s";
        CmsVibrationBrush = tel.GearboxVibrationMmS >= 5.0 ? CriticalBrush : (tel.GearboxVibrationMmS >= 2.8 ? WarningBrush : NominalBrush);
        if (tel.GearboxVibrationMmS >= 5.0 || (modelCaps.HasOilDebrisMonitor && tel.OilDebrisPpm >= 120.0))
        {
            CmsPredictiveStatusText = "SPALLING CRITICAL — SERVICE DRIVETRAIN";
            CmsPredictiveStatusBrush = CriticalBrush;
        }
        else if (tel.GearboxVibrationMmS >= 2.8)
        {
            CmsPredictiveStatusText = "VIBRATION ELEVATED (VIB-201)";
            CmsPredictiveStatusBrush = WarningBrush;
        }
        else if (modelCaps.HasOilDebrisMonitor && tel.OilDebrisPpm >= 65.0)
        {
            CmsPredictiveStatusText = "EARLY DEBRIS (GEAR-205) — OIL FLUSH WINDOW";
            CmsPredictiveStatusBrush = WarningBrush;
        }
        else
        {
            CmsPredictiveStatusText = "NOMINAL";
            CmsPredictiveStatusBrush = NominalBrush;
        }

        if (_pendingHeaterMode.HasValue && (unit.BladeHeaterMode == _pendingHeaterMode.Value || !_session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:BLADE_HEATER", out _)))
        {
            _pendingHeaterMode = null;
        }
        BladeHeaterMode shownHeater = _pendingHeaterMode ?? unit.BladeHeaterMode;
        string heaterStateTxt = _pendingHeaterMode.HasValue
            ? $"SWITCHING → {_pendingHeaterMode.Value}..."
            : (unit.BladeHeaterFaulted
                ? $"FAULTED (HTR-401, 0 kW — Service Required)"
                : $"{unit.BladeHeaterMode} ({(tel.HeatersActive ? $"ON, {unit.BladeHeaterDrawMw * 1000.0:F0} kW" : "OFF, 0 kW")})");
        string heaterRunSuffix = HasBladeHeaterHardware
            ? $"  •  Runtime: {unit.BladeHeaterRuntimeHours:F1} hr  •  Last Check: {FormatServiceDay(unit.BladeHeaterLastCheckedDay, currentDay)}"
            : string.Empty;
        BladeHeaterStatusText = $"Blade Heaters: {heaterStateTxt}  •  Ice: {unit.BladeIceAccumulationPct:F1}%{heaterRunSuffix}";
        BladeHeaterStatusBrush = unit.BladeHeaterFaulted || unit.BladeIceAccumulationPct >= 45.0 ? CriticalBrush
            : (unit.BladeIceAccumulationPct >= 20.0 ? WarningBrush : (tel.HeatersActive ? InfoBrush : NominalBrush));
        HeaterAutoBorder = shownHeater == BladeHeaterMode.AUTO ? NominalBrush : NeutralBorderBrush;
        HeaterOnBorder = shownHeater == BladeHeaterMode.MANUAL_ON ? NominalBrush : NeutralBorderBrush;
        HeaterOffBorder = shownHeater == BladeHeaterMode.OFF ? NominalBrush : NeutralBorderBrush;
        HeaterAutoActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:BLADE_HEATER:AUTO", _turbineId, unit.BladeHeaterMode == BladeHeaterMode.AUTO && !_pendingHeaterMode.HasValue);
        HeaterOnActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:BLADE_HEATER:MANUAL_ON", _turbineId, unit.BladeHeaterMode == BladeHeaterMode.MANUAL_ON && !_pendingHeaterMode.HasValue);
        HeaterOffActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:BLADE_HEATER:OFF", _turbineId, unit.BladeHeaterMode == BladeHeaterMode.OFF && !_pendingHeaterMode.HasValue);
        OnPropertyChanged(nameof(HeaterAutoActionState));
        OnPropertyChanged(nameof(HeaterOnActionState));
        OnPropertyChanged(nameof(HeaterOffActionState));
        OnPropertyChanged(nameof(HeaterAutoVisualState));
        OnPropertyChanged(nameof(HeaterOnVisualState));
        OnPropertyChanged(nameof(HeaterOffVisualState));

        if (_pendingHvacMode.HasValue && (unit.HvacRecirculationMode == _pendingHvacMode.Value || !_session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:HVAC_INTAKE", out _)))
        {
            _pendingHvacMode = null;
        }
        if (_pendingHvacCoolingMode.HasValue && (unit.HvacCoolingMode == _pendingHvacCoolingMode.Value || !_session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:HVAC_CHILLER", out _)))
        {
            _pendingHvacCoolingMode = null;
        }
        HvacRecirculationMode shownHvac = _pendingHvacMode ?? unit.HvacRecirculationMode;
        string hvacLabel = _pendingHvacMode.HasValue ? $"SWITCHING → {_pendingHvacMode.Value}..." : unit.HvacRecirculationMode.ToString();
        string coolPart = HasActiveHvacHardware
            ? (unit.HvacCoolingFaulted
                ? "  •  Chiller: FAULTED (HVAC-401, +14°C)"
                : $"  •  Active Chiller: {(_pendingHvacCoolingMode.HasValue ? $"SWITCHING → {_pendingHvacCoolingMode.Value}..." : $"{unit.HvacCoolingMode} ({(unit.HvacDrawMw > 0.025 ? $"ON, {unit.HvacDrawMw * 1000.0:F0} kW" : "IDLE, 0 kW")})")} • Runtime: {unit.HvacRuntimeHours:F1} hr")
            : string.Empty;
        string jamPart = unit.HvacDamperJammed ? "  •  DAMPER JAMMED (HVAC-402)" : string.Empty;
        string ambDeratePart = unit.AmbientThermalDeratePct >= 0.5 ? $"  •  OEM Ambient Derate: -{unit.AmbientThermalDeratePct:F1}%" : (unit.ThermalDerateActive ? "  •  THERMAL DERATE" : string.Empty);
        HvacStatusText = $"Intake Damper: {hvacLabel}  •  Filter: {unit.IntakeFilterFoulingPct:F0}% ({tel.IntakeFilterDeltaPPa:F0} Pa){coolPart}{jamPart}{ambDeratePart}";
        HvacStatusBrush = unit.HvacCoolingFaulted || unit.HvacDamperJammed || unit.ThermalDerateActive ? CriticalBrush
            : (unit.IntakeFilterFoulingPct >= 45.0 ? WarningBrush : (shownHvac == HvacRecirculationMode.SMOKE_RECIRC ? InfoBrush : NominalBrush));
        HvacFreshBorder = shownHvac == HvacRecirculationMode.FRESH_AIR ? NominalBrush : NeutralBorderBrush;
        HvacRecircBorder = shownHvac == HvacRecirculationMode.SMOKE_RECIRC ? NominalBrush : NeutralBorderBrush;
        HvacFreshActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:HVAC_INTAKE:FRESH_AIR", _turbineId, unit.HvacRecirculationMode == HvacRecirculationMode.FRESH_AIR && !_pendingHvacMode.HasValue);
        HvacRecircActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:HVAC_INTAKE:SMOKE_RECIRC", _turbineId, unit.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC && !_pendingHvacMode.HasValue);
        HvacCoolAutoActionState = HasActiveHvacHardware ? _session.ResolveStateful("ACTION_BTN:TURBINE:HVAC_CHILLER:AUTO", _turbineId, unit.HvacCoolingMode == HvacCoolingMode.AUTO && !_pendingHvacCoolingMode.HasValue) : ActionButtonLifecycleState.IDLE;
        HvacCoolEcoOffActionState = HasActiveHvacHardware ? _session.ResolveStateful("ACTION_BTN:TURBINE:HVAC_CHILLER:ECO_OFF", _turbineId, unit.HvacCoolingMode == HvacCoolingMode.ECO_OFF && !_pendingHvacCoolingMode.HasValue) : ActionButtonLifecycleState.IDLE;
        OnPropertyChanged(nameof(HvacFreshActionState));
        OnPropertyChanged(nameof(HvacRecircActionState));
        OnPropertyChanged(nameof(HvacCoolAutoActionState));
        OnPropertyChanged(nameof(HvacCoolEcoOffActionState));
        OnPropertyChanged(nameof(HvacFreshVisualState));
        OnPropertyChanged(nameof(HvacRecircVisualState));
        OnPropertyChanged(nameof(HvacCoolAutoVisualState));
        OnPropertyChanged(nameof(HvacCoolEcoOffVisualState));

        if (_pendingYawOffsetDeg.HasValue && ((Math.Abs(unit.WakeSteeringOffsetDeg - _pendingYawOffsetDeg.Value) < 0.2 && !unit.TargetWakeSteeringOffsetDeg.HasValue) || !_session.ActionButtons.TryGetPendingByMutex($"{_turbineId.ToUpperInvariant()}:WAKE_STEER", out _)))
        {
            _pendingYawOffsetDeg = null;
        }
        double shownYaw = unit.TargetWakeSteeringOffsetDeg ?? _pendingYawOffsetDeg ?? unit.WakeSteeringOffsetDeg;
        bool yawSlewing = unit.TargetWakeSteeringOffsetDeg.HasValue || (_pendingYawOffsetDeg.HasValue && Math.Abs(_pendingYawOffsetDeg.Value - unit.WakeSteeringOffsetDeg) >= 0.2);
        YawM15ActionState = ResolveYawState(-15.0, unit, yawSlewing);
        YawM10ActionState = ResolveYawState(-10.0, unit, yawSlewing);
        YawZeroActionState = ResolveYawState(0.0, unit, yawSlewing);
        YawP10ActionState = ResolveYawState(10.0, unit, yawSlewing);
        YawP15ActionState = ResolveYawState(15.0, unit, yawSlewing);
        YawUntwistActionState = _session.ResolveOneShot("ACTION_BTN:TURBINE:YAW_UNTWIST", _turbineId, unit.YawUntwistTicksRemaining > 0);
        OnPropertyChanged(nameof(YawM15ActionState));
        OnPropertyChanged(nameof(YawM10ActionState));
        OnPropertyChanged(nameof(YawZeroActionState));
        OnPropertyChanged(nameof(YawP10ActionState));
        OnPropertyChanged(nameof(YawP15ActionState));
        OnPropertyChanged(nameof(YawUntwistActionState));
        OnPropertyChanged(nameof(YawM15VisualState));
        OnPropertyChanged(nameof(YawM10VisualState));
        OnPropertyChanged(nameof(YawZeroVisualState));
        OnPropertyChanged(nameof(YawP10VisualState));
        OnPropertyChanged(nameof(YawP15VisualState));
        OnPropertyChanged(nameof(YawUntwistVisualState));

        string yawSlewNote = yawSlewing
            ? $" (SLEWING → {shownYaw:+0;-0;0}°)"
            : string.Empty;
        string untwistNote = unit.YawUntwistTicksRemaining > 0
            ? $"  •  UNTWISTING ({unit.YawUntwistTicksRemaining}m left)"
            : (unit.YawTwistHangFault ? "  •  TWIST HANG FAULT" : string.Empty);
        YawStatusText = $"Yaw Wake Steering: {unit.WakeSteeringOffsetDeg:+0;-0;0}°{yawSlewNote}  •  Cable Twist: {tel.CableTwistTurns:+0.00;-0.00;0.00} turns{untwistNote}";
        YawStatusBrush = unit.YawTwistHangFault || unit.StormBroadsideDamageActive ? CriticalBrush
            : (unit.YawUntwistTicksRemaining > 0 || Math.Abs(tel.CableTwistTurns) >= 2.2 ? WarningBrush : (Math.Abs(shownYaw) >= 0.5 ? InfoBrush : NominalBrush));

        if (unit.StormBroadsideDamageActive)
        {
            YawBackupBatteryStatusText = "STORM BROADSIDE LOCKOUT (YAW-405) — Nacelle damaged during high-wind blackout; dispatch Yaw & Nacelle service.";
            YawBackupBatteryStatusBrush = CriticalBrush;
        }
        else if (modelCaps.HasYawBackupBattery)
        {
            string auxState = snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED ? "BLACKOUT ACTIVE" : "STANDBY / CHARGING";
            YawBackupBatteryStatusText = $"Storm Yaw Backup Battery: {unit.YawBackupBatterySocPct:F0}% SoC ({auxState})  •  Last Tested: {FormatServiceDay(unit.YawBackupBatteryLastTestedDay, currentDay)}";
            YawBackupBatteryStatusBrush = unit.YawBackupBatterySocPct <= 15.0 ? CriticalBrush
                : (unit.YawBackupBatterySocPct <= 35.0 ? WarningBrush : NominalBrush);
        }
        else
        {
            YawBackupBatteryStatusText = $"Storm Yaw Backup Battery: Not Equipped on {modelDisplayName} (blackout storm yaw relies on BESS / Diesel station aux bus).";
            YawBackupBatteryStatusBrush = Freeze(Color.FromRgb(139, 158, 176));
        }

        // 30-Day Routine Compliance & Safety Inspection Card
        bool isEarlyWindow = unit.ComplianceRequestRaisedDay is null && currentDay < unit.NextComplianceDueDay;
        CanOrderEarlyCompliance = isEarlyWindow;
        int daysUntilDue = unit.NextComplianceDueDay - currentDay;
        bool isParked = unit.ParkedByOperator || unit.OperationalState == TurbineOperationalState.PITCH_TO_FEATHER;
        bool clearWx = snapshot.WeatherSite.PrecipitationMmph < 1.0 && snapshot.WeatherSite.FreeStreamWindSpeedMps < 14.0;
        string kindText = unit.PendingComplianceKind switch
        {
            RoutineInspectionKind.SAFETY_INSPECTION => "Safety Inspection",
            RoutineInspectionKind.GROUNDS_INSPECTION => "Grounds Inspection",
            _ => "Compliance Inspection"
        };

        if (unit.ComplianceFineLeviedForCycle)
        {
            ComplianceStatusText = "FINE LEVIED";
            ComplianceBrush = CriticalBrush;
            ComplianceBadgeBackground = CriticalBgBrush;
            ComplianceDatesSummary = $"Last Compliance: {lastCompLabel}  •  OVERDUE (Raised Day {unit.ComplianceRequestRaisedDay})  •  $15,000 Fine Levied";
            ComplianceGateSummary = "Unit operated past 7-day compliance grace window. Requires parked unit in clear weather with no WARNING/CRITICAL alerts.";
        }
        else if (unit.ComplianceRequestRaisedDay is int raisedDay)
        {
            int deadlineDay = raisedDay + 7;
            int graceRemaining = Math.Max(0, deadlineDay - currentDay);
            ComplianceStatusText = isParked ? "PARKED / READY" : "PARK TO INSPECT";
            ComplianceBrush = isParked ? InfoBrush : WarningBrush;
            ComplianceBadgeBackground = isParked ? InfoBgBrush : WarningBgBrush;
            ComplianceDatesSummary = $"Last Compliance: {lastCompLabel}  •  Requested: {kindText} (Day {raisedDay})  •  Grace Deadline: Day {deadlineDay} ({graceRemaining}d left)";
            ComplianceGateSummary = isParked
                ? (clearWx
                    ? "Turbine parked in clear weather. Routine inspection queued pending clear WARNING/CRITICAL alert state."
                    : "Turbine parked. Waiting for inclement weather to clear before routine inspection begins.")
                : "Safe & park turbine in clear weather with no WARNING/CRITICAL alerts. No fine if parked before due & kept offline until inspected.";
        }
        else if (daysUntilDue <= 5)
        {
            ComplianceStatusText = "DUE SOON";
            ComplianceBrush = InfoBrush;
            ComplianceBadgeBackground = InfoBgBrush;
            ComplianceDatesSummary = $"Last Compliance: {lastCompLabel}  •  Next 30-Day Compliance Due: Day {unit.NextComplianceDueDay} (in {Math.Max(0, daysUntilDue)}d)";
            ComplianceGateSummary = "On-site crew handles routine inspection ($1,800) once due & parked in clear weather, or order early (+20% surcharge).";
        }
        else
        {
            ComplianceStatusText = "COMPLIANT";
            ComplianceBrush = NominalBrush;
            ComplianceBadgeBackground = NominalBgBrush;
            ComplianceDatesSummary = $"Last Compliance: {lastCompLabel}  •  Next 30-Day Compliance Due: Day {unit.NextComplianceDueDay} (in {daysUntilDue}d)";
            ComplianceGateSummary = "Certified under 30-day routine compliance window. Clear weather & zero WARNING/CRITICAL alerts required during inspection.";
        }
        // Exception-only outer card border for Compliance card: neutral slate unless overdue/fine or warning
        ComplianceCardBorderBrush = (ComplianceBrush == CriticalBrush || ComplianceBrush == WarningBrush)
            ? ComplianceBrush
            : NeutralBorderBrush;
        OnPropertyChanged(nameof(ComplianceCardBorderBrush));

        RoutineOrderButtonText = isEarlyWindow
            ? $"Order Early (${RoutineEarlyCostUsd:N0} +20%)"
            : $"Order Early (Normal Window Active)";

        // Build all 8 tracked PLC / RTU / I/O module rows and sync in place to prevent scroll flicker.
        var nextComponents = new List<TurbineComponentDetailRow>(8);

        // 1. Drivetrain & Lube I/O Module
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "drivetrain",
            subsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            statusLabel: OilStatusText,
            statusBrush: OilBrush,
            sensors: $"Oil Level: {tel.GearboxOilLevelPct:F1}%  |  Sump Temp: {tel.GearboxOilTempC:F1} °C  |  Pressure: {tel.GearboxOilPressureBar:F2} bar  |  Vibration: {tel.GearboxVibrationMmS:F2} mm/s",
            wearPct: tel.GearboxWearPct,
            wearContext: unit.WindExposureTier == WindExposureTier.LEADING_EDGE ? "Leading-Edge Load" : "Standard Load",
            lastServiceDay: tel.GearboxLastServiceDay,
            currentDay: currentDay,
            serviceLabel: unit.CatastrophicFailure || unit.NacelleFireActive ? "Emergency Overhaul" : (OilLevelPct <= 30.0 ? "Service Oil Now" : "Service Oil"),
            urgent: unit.CatastrophicFailure || unit.NacelleFireActive || OilLevelPct <= 15.0));

        // 2. Hub Pitch PLC (BL-027: raw LeadingEdgeErosionPct hidden until External Contractor Drone Inspection!)
        double displayedLeePct = unit.InspectedLeadingEdgeErosionPct ?? 0.0;
        var (rotorStatus, rotorBrush) = unit.BladeDelaminationDetected
            ? ("DELAMINATION", CriticalBrush)
            : (unit.InspectedLeadingEdgeErosionPct >= 35.0
                ? ("EROSION WARN", WarningBrush)
                : ("NOMINAL", NominalBrush));
        string leeDisplay = unit.InspectedLeadingEdgeErosionPct.HasValue
            ? $"Last Drone LEE: {unit.InspectedLeadingEdgeErosionPct.Value:F1}% (Day {unit.LastBladeDroneInspectionDay ?? 1}){(unit.LepCoatingActive ? " [LEP]" : "")}"
            : "Blade LEE: Uninspected (Order Drone Survey)";
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "rotor",
            subsystem: WorkOrderSubsystem.ROTOR_BLADES_PITCH,
            statusLabel: rotorStatus,
            statusBrush: rotorBrush,
            sensors: $"Rotor: {tel.RotorRpm:F2} RPM  |  Pitch: {tel.PitchAngleDeg:F1}° (Resv {tel.PitchReservePct:F0}%)  |  Acoustic: {tel.AcousticNoiseDba:F1} dBA  |  {leeDisplay}",
            wearPct: displayedLeePct,
            wearContext: unit.InspectedLeadingEdgeErosionPct.HasValue ? "Drone-Measured LEE" : "Uninspected (Drone Needed)",
            lastServiceDay: tel.RotorLastServiceDay,
            currentDay: currentDay,
            serviceLabel: "Service Pitch",
            urgent: unit.BladeDelaminationDetected));

        // 3. Generator & Stator I/O Module
        var (genStatus, genBrush) = tel.StatorWindingTempC >= 105.0
            ? ("OVER-TEMP", CriticalBrush)
            : (tel.GeneratorWearPct >= 40.0 ? ("HIGH WEAR", WarningBrush) : ("NOMINAL", NominalBrush));
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "generator",
            subsystem: WorkOrderSubsystem.GENERATOR_STATOR,
            statusLabel: genStatus,
            statusBrush: genBrush,
            sensors: $"Generator: {tel.GeneratorRpm:F0} RPM  |  Stator Temp: {tel.StatorWindingTempC:F1} °C  |  Bearing Temp: {tel.MainBearingTempC:F1} °C  |  Cooling Flow: {tel.CoolingFlowPct:F0}%",
            wearPct: tel.GeneratorWearPct,
            wearContext: "Thermal & Bearing",
            lastServiceDay: tel.GeneratorLastServiceDay,
            currentDay: currentDay,
            serviceLabel: "Service Generator",
            urgent: tel.StatorWindingTempC >= 105.0));

        // 4. High-Speed Brake Safety I/O
        var (brkStatus, brkBrush) = tel.BrakePadWearPct >= 65.0
            ? ("PADS WORN", WarningBrush)
            : (tel.HoldingBrakeEngaged ? ("ENGAGED", InfoBrush) : ("NOMINAL", NominalBrush));
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "braking",
            subsystem: WorkOrderSubsystem.BRAKING_SPEED,
            statusLabel: brkStatus,
            statusBrush: brkBrush,
            sensors: $"Holding Brake: {(tel.HoldingBrakeEngaged ? "ENGAGED" : "RELEASED")}  |  Disc Temp: {tel.BrakeDiscTempC:F1} °C  |  Pad Wear: {tel.BrakePadWearPct:F1}%",
            wearPct: tel.BrakePadWearPct,
            wearContext: "Friction Pads",
            lastServiceDay: tel.BrakeLastServiceDay,
            currentDay: currentDay,
            serviceLabel: "Service Brakes",
            urgent: tel.BrakePadWearPct >= 80.0));

        // 5. Yaw & Tower Safety PLC
        var (yawStatus, yawBrush) = unit.NacelleFireActive || tel.SmokeDetected
            ? ("FIRE / SMOKE", CriticalBrush)
            : (Math.Abs(tel.CableTwistTurns) >= 2.2 ? ("CABLE TWIST", WarningBrush) : ("NOMINAL", NominalBrush));
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "yaw",
            subsystem: WorkOrderSubsystem.YAW_TOWER_NACELLE,
            statusLabel: yawStatus,
            statusBrush: yawBrush,
            sensors: $"Yaw: {tel.YawAngleDeg:F0}° (Err {tel.YawErrorDeg:+0.0;-0.0;0.0}°)  |  Twist: {tel.CableTwistTurns:F2} turns  |  Tower Vib: {tel.TowerVibrationMmS:F2} mm/s  |  Smoke: {(tel.SmokeDetected ? "DETECTED" : "CLEAR")}",
            wearPct: tel.YawWearPct,
            wearContext: "Yaw Ring & Pinions",
            lastServiceDay: tel.YawLastServiceDay,
            currentDay: currentDay,
            serviceLabel: unit.NacelleFireActive ? "Fire / Nacelle Crew" : "Service Yaw",
            urgent: unit.NacelleFireActive || tel.SmokeDetected));

        // 6. Nacelle Enclosure & Env I/O (weather seal integrity is a hidden property uncovered only by inspection!)
        var pacs = unit.SafeSecurityPacs;
        bool pacsCritical = pacs.SecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER;
        bool pacsWarning = pacs.SecurityStatus is SecuritySensorStatus.DOOR_HELD_OPEN or SecuritySensorStatus.MOTION_ALERT;
        string pacsBadge = pacs.SecurityStatus switch
        {
            SecuritySensorStatus.ACCESS_GRANTED => "CREW ACCESS",
            SecuritySensorStatus.DOOR_HELD_OPEN => "DOOR HELD OPEN",
            SecuritySensorStatus.DOOR_FORCED => "DOOR FORCED",
            SecuritySensorStatus.TAMPER => "HATCH TAMPER",
            SecuritySensorStatus.MOTION_ALERT => "MOTION ALERT",
            SecuritySensorStatus.COMMS_LOSS => "COMMS LOSS",
            _ => "ARMED"
        };
        bool sealIssueDiscovered = unit.InspectedSealIntegrityPct.HasValue && unit.InspectedSealIntegrityPct.Value < 75.0;
        string structureReading = sealIssueDiscovered
            ? $"Inspection Report: Weather Seal Compromised ({unit.InspectedSealIntegrityPct!.Value:F0}%)"
            : (unit.InspectedSealIntegrityPct.HasValue
                ? "Enclosure Inspection: Passed (No ingress defects)"
                : "Enclosure Status: Nominal (Not recently inspected)");
        var (structureStatus, structureBrush) = pacsCritical
            ? ("SEC BREACH", CriticalBrush)
            : (pacsWarning
                ? ("DOOR / PIR", WarningBrush)
                : (unit.NacelleMoistureAlert
                    ? ("MOISTURE", WarningBrush)
                    : (tel.NacelleAmbientTempC >= 45.0 ? ("HIGH TEMP", WarningBrush) : (sealIssueDiscovered ? ("DEFECT FOUND", WarningBrush) : ("NOMINAL", NominalBrush)))));
        double displayedStructureWear = sealIssueDiscovered
            ? Math.Clamp(100.0 - unit.InspectedSealIntegrityPct!.Value, 0.0, 100.0)
            : 0.0;
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "seal",
            subsystem: WorkOrderSubsystem.NACELLE_HOUSING_SEAL,
            statusLabel: structureStatus,
            statusBrush: structureBrush,
            sensors: $"{structureReading}  |  Bay Temp: {tel.NacelleAmbientTempC:F1} °C  |  Moisture: {(unit.NacelleMoistureAlert ? "WET ALERT" : "DRY")}  |  PACS (Door/Hatch/PIR): {pacsBadge}",
            wearPct: displayedStructureWear,
            wearContext: sealIssueDiscovered ? "Inspected Enclosure Defect" : "Enclosure, Thermal & PACS",
            lastServiceDay: tel.SealLastServiceDay,
            currentDay: currentDay,
            serviceLabel: sealIssueDiscovered ? "Reseal Structure" : "Service Enclosure",
            urgent: pacsCritical || pacsWarning || unit.NacelleMoistureAlert || sealIssueDiscovered || tel.NacelleAmbientTempC >= 45.0));

        // 7. Main Turbine & Converter PLC
        var (convStatus, convBrush) = unit.GroundFaultAlarm || !unit.PlcHeartbeatOk
            ? ("ELEC FAULT", CriticalBrush)
            : ("NOMINAL", NominalBrush);
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "converter",
            subsystem: WorkOrderSubsystem.CONVERTER_ELECTRICAL,
            statusLabel: convStatus,
            statusBrush: convBrush,
            sensors: $"Converter: {tel.ConverterTempC:F1} °C  |  Transformer: {tel.TransformerTempC:F1} °C  |  Breaker: {(unit.BreakerClosed ? "CLOSED" : "OPEN")}  |  Ground Fault: {(unit.GroundFaultAlarm ? "TRIPPED" : "CLEAR")}  |  PLC: {(unit.PlcHeartbeatOk ? "OK" : "LOSS")}",
            wearPct: tel.ConverterWearPct,
            wearContext: "IGBT & Relays",
            lastServiceDay: tel.ConverterLastServiceDay,
            currentDay: currentDay,
            serviceLabel: unit.GroundFaultAlarm ? "Repair Electrical" : "Service Cabinet",
            urgent: unit.GroundFaultAlarm || !unit.PlcHeartbeatOk));

        // 8. CMS & Ancillary RTU
        var (cmsStatus, cmsBrush) = !tel.LpsIntact
            ? ("LPS FAULT", WarningBrush)
            : (unit.InspectionBoostTicksRemaining > 0 ? ("BOOST ON", InfoBrush) : ("NOMINAL", NominalBrush));
        nextComponents.Add(BuildRow(
            snapshot: snapshot,
            unit: unit,
            key: "cms",
            subsystem: WorkOrderSubsystem.CMS_ANCILLARY,
            statusLabel: cmsStatus,
            statusBrush: cmsBrush,
            sensors: $"LPS Continuity: {(tel.LpsIntact ? "INTACT" : "CHECK")}  |  Heaters: {(tel.HeatersActive ? "ON" : "OFF")}  |  Longevity Boost: {unit.InspectionBoostTicksRemaining} min",
            wearPct: Math.Clamp(100.0 - unit.OverallHealthPct, 0.0, 100.0),
            wearContext: "Overall Fleet Health",
            lastServiceDay: tel.CmsLastServiceDay,
            currentDay: currentDay,
            serviceLabel: "Calibrate CMS",
            urgent: !tel.LpsIntact));

        SyncComponentsInPlace(nextComponents);

        // Refresh dedicated per-turbine Sensors tab, Active Alarms, Open Work Orders, Maintenance Ledger & Tab Exception Dots
        RefreshTurbineSensors(snapshot);
        RefreshUnitAlarmsAndWorkOrders(snapshot, unit);
        RefreshMaintenanceLedger(unit, tel, currentDay);
        RefreshEnvironmentalOverridesAndRetrofits(snapshot, unit, tel, modelCaps);
        RefreshTabAlertIndicators(unit, tel, nextComponents);
    }

    private void RefreshTurbineSensors(ScadaSnapshot snapshot)
    {
        var all = ScadaSensorStatusBuilder.BuildAllSensors(snapshot);
        var next = new List<TurbineSensorRowItem>();
        foreach (var s in all)
        {
            if (!string.Equals(s.HostEntityId, _turbineId, StringComparison.OrdinalIgnoreCase)) continue;
            bool watched = _session.IsSensorWatched(s.SensorId);
            Brush statusBrush = s.HealthLevel switch
            {
                ScadaSensorHealthLevel.CRITICAL or ScadaSensorHealthLevel.COMMS_LOSS => CriticalBrush,
                ScadaSensorHealthLevel.WARNING => WarningBrush,
                _ => NominalBrush
            };
            string statusLabel = s.HealthLevel switch
            {
                ScadaSensorHealthLevel.COMMS_LOSS => "COMMS LOSS",
                ScadaSensorHealthLevel.CRITICAL => "CRITICAL",
                ScadaSensorHealthLevel.WARNING => "WARNING",
                _ => "ONLINE"
            };
            string capturedId = s.SensorId;
            next.Add(new TurbineSensorRowItem(
                SensorId: s.SensorId,
                Category: s.Category,
                ComponentKey: s.ComponentKey,
                ComponentDisplay: SensorCatalog.ResolveComponentDisplay(s.ComponentKey),
                SensorName: s.SensorName,
                ReadingDisplay: s.CurrentValueDisplay,
                StatusLabel: statusLabel,
                StatusBrush: statusBrush,
                IsWatched: watched,
                WatchedLabel: watched ? "★ Yes" : "☆ No",
                WatchedBrush: watched ? WarningBrush : Freeze(Color.FromRgb(139, 158, 176)),
                ToggleWatchCommand: new RelayCommand(_ => ToggleWatchSensor(capturedId))));
        }

        SyncListInPlace(TurbineSensors, next);
        TurbineSensorsCountDisplay = $"{TurbineSensors.Count} Sensors";
    }

    private void RefreshUnitAlarmsAndWorkOrders(ScadaSnapshot snapshot, TurbineUnitState unit)
    {
        var nextAlarms = new List<TurbineActiveAlarmRowItem>();
        foreach (var ev in snapshot.ActiveAlarms)
        {
            if (!string.Equals(ev.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase)) continue;
            Brush sevBrush = ev.Severity switch
            {
                AlarmSeverity.EMERGENCY or AlarmSeverity.CRITICAL => CriticalBrush,
                AlarmSeverity.WARNING => WarningBrush,
                AlarmSeverity.ADVISORY => NominalBrush,
                _ => InfoBrush
            };
            nextAlarms.Add(new TurbineActiveAlarmRowItem(
                EventId: ev.EventId,
                AlarmCode: ev.AlarmCode ?? "ALM",
                SeverityLabel: ev.Severity.ToString(),
                SeverityBrush: sevBrush,
                Summary: ev.Summary,
                TimeDisplay: $"T{ev.Tick}"));
        }
        SyncListInPlace(UnitActiveAlarms, nextAlarms);
        ActiveUnitAlarmCount = UnitActiveAlarms.Count;
        ActiveUnitAlarmBadgeText = ActiveUnitAlarmCount == 1 ? "1 ALARM" : $"{ActiveUnitAlarmCount} ALARMS";
        ActiveUnitAlarmBadgeBrush = UnitActiveAlarms.Any(static a => a.SeverityLabel is "CRITICAL" or "EMERGENCY")
            ? CriticalBrush
            : (ActiveUnitAlarmCount > 0 ? WarningBrush : NominalBrush);
        OnPropertyChanged(nameof(UnitAlarmsEmptyVisibility));

        var nextWos = new List<TurbineWorkOrderRowItem>();
        foreach (var wo in snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>())
        {
            if (wo.Status is WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED) continue;
            if (!string.Equals(wo.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase)) continue;
            var statusPres = WorkOrderStatusFormatter.Format(
                wo,
                snapshot.PlantBessGrid.PlantEmergencyActive,
                snapshot.PlantBessGrid.PlantEmergencyHoldMinutesRemaining);
            nextWos.Add(new TurbineWorkOrderRowItem(
                WorkOrderId: wo.WorkOrderId,
                Title: string.IsNullOrWhiteSpace(wo.DisplayTitle) ? wo.WorkType.ToString() : wo.DisplayTitle,
                StatusLabel: statusPres.GridLabel,
                StatusBrush: statusPres.ForegroundBrush,
                PriorityLabel: wo.SchedulingMode == WorkSchedulingMode.EMERGENCY_EXPEDITED ? "EMERGENCY" : "SCHEDULED",
                ResourceLabel: wo.ResourceType.ToString()));
        }
        SyncListInPlace(UnitOpenWorkOrders, nextWos);
        OnPropertyChanged(nameof(UnitWorkOrdersEmptyVisibility));
    }

    private void RefreshMaintenanceLedger(TurbineUnitState unit, TurbineComponentTelemetry tel, int currentDay)
    {
        string droneStatus = unit.LastBladeDroneInspectionDay.HasValue
            ? $"Day {unit.LastBladeDroneInspectionDay.Value} ({Math.Max(0, currentDay - unit.LastBladeDroneInspectionDay.Value)}d ago)"
            : "Not Yet Surveyed";
        Brush droneBrush = unit.BladeDelaminationDetected ? CriticalBrush
            : (!unit.LastBladeDroneInspectionDay.HasValue || (unit.InspectedLeadingEdgeErosionPct ?? 0.0) >= 35.0 ? WarningBrush : NominalBrush);

        var next = new List<TurbineMaintenanceLedgerRowItem>
        {
            new("30-Day Routine Compliance", unit.LastComplianceInspectionDay == 0 ? "Pre-Commissioning" : FormatServiceDay(unit.LastComplianceInspectionDay, currentDay), "30-Day Cycle", ComplianceStatusText, ComplianceBrush),
            new(unit.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? "Main Bearing Lubrication" : "Drivetrain & Gearbox Oil", FormatServiceDay(tel.GearboxLastServiceDay, currentDay), "Condition / 60-Day", OilStatusText, OilBrush),
            new("Blade Composite Drone Survey (LEE)", droneStatus, "Periodic / Post-Storm", unit.BladeDelaminationDetected ? "DELAMINATION" : (unit.LastBladeDroneInspectionDay.HasValue ? "INSPECTED" : "UNINSPECTED"), droneBrush),
            new("Pitch Hydraulics & Accumulators", FormatServiceDay(tel.RotorLastServiceDay, currentDay), "90-Day / As Needed", unit.PitchLockoutActive ? "LOCKOUT" : (tel.PitchReservePct <= 75.0 ? "LOW RESERVE" : "NOMINAL"), unit.PitchLockoutActive ? CriticalBrush : (tel.PitchReservePct <= 75.0 ? WarningBrush : NominalBrush)),
            new("Generator & Stator Cooling", FormatServiceDay(tel.GeneratorLastServiceDay, currentDay), "90-Day", tel.StatorWindingTempC >= 95.0 ? "HIGH TEMP" : "NOMINAL", tel.StatorWindingTempC >= 105.0 ? CriticalBrush : (tel.StatorWindingTempC >= 95.0 ? WarningBrush : NominalBrush)),
            new("Nacelle Intake Filter & Enclosure", FormatServiceDay(tel.SealLastServiceDay, currentDay), "90-Day / Smoke Event", unit.IntakeFilterFoulingPct >= 45.0 ? $"FOULED ({unit.IntakeFilterFoulingPct:F0}%)" : "NOMINAL", unit.IntakeFilterFoulingPct >= 45.0 ? WarningBrush : NominalBrush),
            new("Lightning Protection (LPS) & CMS", FormatServiceDay(unit.LastLpsCheckDay, currentDay), "30-Day / Post-Strike", tel.LpsIntact ? "INTACT" : "CHECK LPS", tel.LpsIntact ? NominalBrush : WarningBrush)
        };
        if (HasBladeHeaterHardware)
        {
            int daysSinceHtr = Math.Max(0, currentDay - unit.BladeHeaterLastCheckedDay);
            string htrLedgerStatus = unit.BladeHeaterFaulted
                ? "FAULTED (HTR-401)"
                : (daysSinceHtr > 90 ? $"TEST OVERDUE ({daysSinceHtr}d)" : $"{unit.BladeHeaterRuntimeHours:F1} hr RUN");
            Brush htrLedgerBrush = unit.BladeHeaterFaulted
                ? CriticalBrush
                : (daysSinceHtr > 90 ? WarningBrush : NominalBrush);
            next.Add(new("Blade Anti-Ice Heaters", FormatServiceDay(unit.BladeHeaterLastCheckedDay, currentDay), "90-Day Test / 720 hr", htrLedgerStatus, htrLedgerBrush));
        }
        if (HasActiveHvacHardware)
        {
            int daysSinceHvac = Math.Max(0, currentDay - unit.HvacLastCheckedDay);
            string hvacLedgerStatus = unit.HvacCoolingFaulted
                ? "CHILLER FAULT (HVAC-401)"
                : (unit.HvacDamperJammed
                    ? "DAMPER JAM (HVAC-402)"
                    : (daysSinceHvac > 90 ? $"TEST OVERDUE ({daysSinceHvac}d)" : $"{unit.HvacRuntimeHours:F1} hr RUN"));
            Brush hvacLedgerBrush = unit.HvacCoolingFaulted || unit.HvacDamperJammed
                ? CriticalBrush
                : (daysSinceHvac > 90 ? WarningBrush : NominalBrush);
            next.Add(new("Nacelle HVAC Chiller & Dampers", FormatServiceDay(unit.HvacLastCheckedDay, currentDay), "90-Day Test / 720 hr", hvacLedgerStatus, hvacLedgerBrush));
        }
        if (ActiveModelPreset?.EffectiveCapabilities.HasYawBackupBattery == true)
        {
            int daysSinceYb = Math.Max(0, currentDay - unit.YawBackupBatteryLastTestedDay);
            string ybStatus = unit.StormBroadsideDamageActive
                ? "BROADSIDE LOCKOUT (YAW-405)"
                : (unit.YawBackupBatterySocPct <= 35.0
                    ? $"LOW SOC ({unit.YawBackupBatterySocPct:F0}%)"
                    : (daysSinceYb > 90 ? $"TEST OVERDUE ({daysSinceYb}d)" : $"{unit.YawBackupBatterySocPct:F0}% SoC"));
            Brush ybBrush = unit.StormBroadsideDamageActive || unit.YawBackupBatterySocPct <= 15.0
                ? CriticalBrush
                : (unit.YawBackupBatterySocPct <= 35.0 || daysSinceYb > 90 ? WarningBrush : NominalBrush);
            next.Add(new("Storm Yaw Backup Battery", FormatServiceDay(unit.YawBackupBatteryLastTestedDay, currentDay), "90-Day Load Test", ybStatus, ybBrush));
        }
        SyncListInPlace(UnitMaintenanceLedger, next);
    }

    private void RefreshTabAlertIndicators(
        TurbineUnitState unit,
        TurbineComponentTelemetry tel,
        IReadOnlyList<TurbineComponentDetailRow> components)
    {
        bool powerCrit = unit.PitchLockoutActive || unit.YawTwistHangFault || unit.StormBroadsideDamageActive || unit.EmergencyStopLockout;
        bool powerWarn = Math.Abs(tel.CableTwistTurns) >= 2.2 || unit.DerateCapPct < 99.5;
        PowerTabAlertVisibility = (powerCrit || powerWarn) ? Visibility.Visible : Visibility.Collapsed;
        PowerTabAlertBrush = powerCrit ? CriticalBrush : WarningBrush;

        bool thermalCrit = unit.ThermalDerateActive || unit.BladeIceAccumulationPct >= 45.0 || unit.BladeHeaterFaulted || unit.HvacCoolingFaulted || unit.HvacDamperJammed;
        bool thermalWarn = unit.BladeIceAccumulationPct >= 20.0 || unit.IntakeFilterFoulingPct >= 45.0;
        ThermalTabAlertVisibility = (thermalCrit || thermalWarn) ? Visibility.Visible : Visibility.Collapsed;
        ThermalTabAlertBrush = thermalCrit ? CriticalBrush : WarningBrush;

        bool compCrit = components.Any(c => ReferenceEquals(c.StatusBrush, CriticalBrush) || ReferenceEquals(c.ControllerHealthBrush, CriticalBrush));
        bool compWarn = components.Any(c => ReferenceEquals(c.StatusBrush, WarningBrush) || ReferenceEquals(c.ControllerHealthBrush, WarningBrush));
        ComponentsTabAlertVisibility = (compCrit || compWarn) ? Visibility.Visible : Visibility.Collapsed;
        ComponentsTabAlertBrush = compCrit ? CriticalBrush : WarningBrush;

        bool sensCrit = TurbineSensors.Any(s => ReferenceEquals(s.StatusBrush, CriticalBrush));
        bool sensWarn = TurbineSensors.Any(s => ReferenceEquals(s.StatusBrush, WarningBrush));
        SensorsTabAlertVisibility = (sensCrit || sensWarn) ? Visibility.Visible : Visibility.Collapsed;
        SensorsTabAlertBrush = sensCrit ? CriticalBrush : WarningBrush;

        bool maintCrit = ReferenceEquals(ComplianceBrush, CriticalBrush);
        bool maintWarn = ReferenceEquals(ComplianceBrush, WarningBrush);
        MaintenanceTabAlertVisibility = (maintCrit || maintWarn) ? Visibility.Visible : Visibility.Collapsed;
        MaintenanceTabAlertBrush = maintCrit ? CriticalBrush : WarningBrush;
    }

    private static void SyncListInPlace<T>(ObservableCollection<T> target, IReadOnlyList<T> next)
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

    private void SyncComponentsInPlace(IReadOnlyList<TurbineComponentDetailRow> next)
    {
        for (int i = 0; i < next.Count; i++)
        {
            if (i < Components.Count && string.Equals(Components[i].ComponentKey, next[i].ComponentKey, StringComparison.OrdinalIgnoreCase))
            {
                // Update properties in place so WPF never tears down and recreates the Sensors / Inspect / Service buttons mid-click.
                Components[i].UpdateFrom(next[i]);
            }
            else if (i < Components.Count)
            {
                Components[i] = next[i];
            }
            else
            {
                Components.Add(next[i]);
            }
        }
        while (Components.Count > next.Count)
        {
            Components.RemoveAt(Components.Count - 1);
        }
    }

    private void ApplyStatusBanner(TurbineStatusBannerState banner)
    {
        ActiveCommandBadge = banner.BadgeText;
        ActiveCommandStatusText = banner.StatusText;
        ActiveCommandBrush = banner.AccentBrush;
        ActiveCommandBadgeBg = banner.BadgeBackgroundBrush;
    }

    private TurbineComponentDetailRow BuildRow(
        ScadaSnapshot snapshot,
        TurbineUnitState unit,
        string key,
        WorkOrderSubsystem subsystem,
        string statusLabel,
        Brush statusBrush,
        string sensors,
        double wearPct,
        string wearContext,
        int lastServiceDay,
        int currentDay,
        string serviceLabel,
        bool urgent)
    {
        var ctrlDef = ControllerModuleCatalog.ResolveForTurbineComponent(unit.TurbineId, key, unit.Archetype);
        var ctrlHealth = ScadaSensorStatusBuilder.ResolveControllerHealth(snapshot, ctrlDef);
        (Brush ctrlBrush, Brush ctrlBg) = ctrlHealth switch
        {
            SupervisionHealthState.WATCHDOG_FAULT or SupervisionHealthState.COMMS_LOSS => (CriticalBrush, CriticalBgBrush),
            SupervisionHealthState.DEGRADED => (WarningBrush, WarningBgBrush),
            _ => (NominalBrush, NominalBgBrush)
        };
        string ctrlBadgeText = $"{ctrlDef.ControllerModuleId} • {ctrlHealth}";

        string wearGrade = wearPct >= 65.0 ? "HIGH" : (wearPct >= 30.0 ? "MODERATE" : "LOW");
        string wearText = wearContext == "Inspect to Assess"
            ? "Expected Wear: Uninspected"
            : $"Expected Wear: {wearPct:F1}% ({wearGrade}: {wearContext})";

        Brush badgeBg = ResolveBadgeBackground(statusBrush);
        Brush border = statusBrush == CriticalBrush
            ? CriticalBrush
            : (statusBrush == WarningBrush ? WarningBrush : NeutralBorderBrush);

        return new TurbineComponentDetailRow(
            componentKey: key,
            componentName: ctrlDef.DisplayName,
            controllerModuleId: ctrlDef.ControllerModuleId,
            controllerBadgeText: ctrlBadgeText,
            controllerHealthBrush: ctrlBrush,
            controllerBadgeBackground: ctrlBg,
            targetSubsystem: subsystem,
            statusLabel: statusLabel,
            statusBrush: statusBrush,
            statusBadgeBackground: badgeBg,
            cardBorderBrush: border,
            sensorReadingsDisplay: sensors,
            expectedWearDisplay: wearText,
            lastServiceDisplay: $"Last Service: {FormatServiceDay(lastServiceDay, currentDay)}",
            serviceActionLabel: serviceLabel,
            serviceUrgent: urgent,
            onViewSensors: row =>
            {
                OpenFilteredSensorsRequested?.Invoke(new SensorFilterNavigationRequest(
                    HostEntityId: _turbineId,
                    ComponentKey: row.ComponentKey));
                DispatchStatus = $"Opened Sensors tab filtered to {_turbineId}: {row.ComponentName}.";
            },
            onInspect: row => DispatchComponentInspection(row.TargetSubsystem),
            onService: row => DispatchComponentService(row.TargetSubsystem, row.ServiceUrgent));
    }

    private static Brush ResolveBadgeBackground(Brush statusBrush)
    {
        if (ReferenceEquals(statusBrush, CriticalBrush)) return CriticalBgBrush;
        if (ReferenceEquals(statusBrush, WarningBrush)) return WarningBgBrush;
        if (ReferenceEquals(statusBrush, InfoBrush)) return InfoBgBrush;
        return NominalBgBrush;
    }

    private ActionButtonLifecycleState ResolveDerateState(double pct, TurbineUnitState unit, bool anyDeratePending)
    {
        string tag = $"ACTION_BTN:TURBINE:DERATE:{(int)Math.Round(pct)}";
        if (unit.TargetDerateCapPct.HasValue && Math.Abs(unit.TargetDerateCapPct.Value - pct) < 1.0)
        {
            return _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;
        }
        bool isConfirmed = !anyDeratePending && Math.Abs(unit.DerateCapPct - pct) < 1.0;
        return _session.ResolveStateful(tag, _turbineId, isConfirmed);
    }

    private ActionButtonLifecycleState ResolveYawState(double deg, TurbineUnitState unit, bool yawSlewing)
    {
        string token = ((int)Math.Round(deg)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        string tag = $"ACTION_BTN:TURBINE:WAKE_STEER:{token}";
        if (unit.TargetWakeSteeringOffsetDeg.HasValue && Math.Abs(unit.TargetWakeSteeringOffsetDeg.Value - deg) < 1.0)
        {
            return _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;
        }
        bool isConfirmed = !yawSlewing && Math.Abs(unit.WakeSteeringOffsetDeg - deg) < 1.0;
        return _session.ResolveStateful(tag, _turbineId, isConfirmed);
    }

    private void DispatchDirectUnitCommand(CommandType type, Dictionary<string, string> payload, string okMessage)
    {
        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-unit-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: type,
            Payload: payload));

        if (res.IsValid)
        {
            string pausedSuffix = _session.IsPaused ? " (Simulation paused; will execute on resume.)" : string.Empty;
            PendingUnitAction? pending = type switch
            {
                CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK => new(type, "SPIN-DOWN ORDERED", $"Command queued: Spin-down and park sent. Awaiting PLC blade feathering.{pausedSuffix}", snap.Tick),
                CommandType.COMMAND_TURBINE_RESTART => new(type, "SPIN-UP ORDERED", $"Command queued: Spin-Up / Run sent. Awaiting brake release.{pausedSuffix}", snap.Tick),
                CommandType.ENGAGE_TURBINE_LOTO => new(type, "LOCKING LOTO", $"Command queued: LOTO ON sent. Awaiting interlock confirmation.{pausedSuffix}", snap.Tick, TargetLoto: true),
                CommandType.REMOVE_TURBINE_LOTO => new(type, "REMOVING LOTO", $"Command queued: LOTO OFF sent. Awaiting interlock confirmation.{pausedSuffix}", snap.Tick, TargetLoto: false),
                CommandType.REBOOT_TURBINE_CONTROLLER => new(type, "REBOOTING PLC", $"Command queued: Remote PLC reboot sent. Awaiting controller cycle.{pausedSuffix}", snap.Tick),
                CommandType.EMERGENCY_STOP_TURBINE => new(type, "E-STOP ORDERED", $"Command queued: Unit Emergency Stop sent. Engaging emergency brake and lockout.{pausedSuffix}", snap.Tick, IsEmergencyStop: true),
                CommandType.ARM_TURBINE_EMERGENCY => new(type, "ARMING INTERLOCKS", $"SYS ARM initiated on {_turbineId}. Verifying safety interlocks.{pausedSuffix}", snap.Tick, IsEmergencyStop: true),
                CommandType.SET_TURBINE_DERATE_CAP when payload.TryGetValue("derateCapPct", out string? raw)
                    && double.TryParse(raw, System.Globalization.CultureInfo.InvariantCulture, out double pct)
                    => new(type, $"DERATE -> {pct:F0}%", $"Command queued: Derate cap {pct:F0}% sent. Awaiting PLC ramp.{pausedSuffix}", snap.Tick, TargetDeratePct: pct),
                _ => null
            };

            if (pending is not null)
            {
                _pendingUnitAction = pending;
                ApplySnapshot(snap);
            }
        }

        DispatchStatus = res.IsValid ? okMessage : (res.RejectionReason ?? "Command rejected.");
    }

    private void ExecuteEngageLoto()
    {
        if (_lastEval is null || !_lastEval.CanEngageLoto) return;
        DispatchDirectUnitCommand(
            CommandType.ENGAGE_TURBINE_LOTO,
            new Dictionary<string, string>(),
            $"Lock-Out / Tag-Out (LOTO ON) engaged on {_turbineId}.");
    }

    private void ExecuteRemoveLoto()
    {
        if (_lastEval is null || !_lastEval.CanRemoveLoto) return;
        if (ConfirmRemoveLoto is not null && !ConfirmRemoveLoto(_turbineId))
        {
            DispatchStatus = $"LOTO OFF on {_turbineId} cancelled.";
            return;
        }

        DispatchDirectUnitCommand(
            CommandType.REMOVE_TURBINE_LOTO,
            new Dictionary<string, string>(),
            $"Lock-Out / Tag-Out (LOTO OFF) removed from {_turbineId}.");
    }

    private void ExecuteToggleLoto()
    {
        if (!CanToggleLoto) return;
        var unit = _session.CurrentSnapshot.TurbineFleet.Turbines.FirstOrDefault(t => t.TurbineId == _turbineId);
        if (unit is null) return;

        if (!unit.LotoLocked)
        {
            ExecuteEngageLoto();
            return;
        }

        ExecuteRemoveLoto();
    }

    private void ExecuteUnitEmergencyStop()
    {
        if (!CanUnitEmergencyStop) return;
        double windMps = _session.CurrentSnapshot.WeatherSite.FreeStreamWindSpeedMps;
        if (ConfirmUnitEmergencyStop is not null && !ConfirmUnitEmergencyStop(_turbineId, windMps))
        {
            DispatchStatus = $"Unit Emergency Stop on {_turbineId} cancelled.";
            return;
        }

        DispatchDirectUnitCommand(
            CommandType.EMERGENCY_STOP_TURBINE,
            new Dictionary<string, string>(),
            $"Command queued: Unit Emergency Stop sent to {_turbineId}.");
    }

    private void ExecuteUnitSysArm()
    {
        if (!CanUnitSysArm) return;
        DispatchDirectUnitCommand(
            CommandType.ARM_TURBINE_EMERGENCY,
            new Dictionary<string, string>(),
            $"SYS ARM sequence initiated on {_turbineId}.");
    }

    private void DispatchRoutineCompliance(bool emergencySafety)
    {
        if (OpenDispatchDialogRequested is not null)
        {
            OpenDispatchDialogRequested(new DispatchPrepopulateRequest(
                ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                TemplateId: emergencySafety ? "pw-emergency-safety-inspection" : "pw-routine-compliance",
                LocationId: _turbineId,
                Priority: emergencySafety ? DispatchPriority.EMERGENCY : DispatchPriority.SCHEDULE,
                ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays));
            DispatchStatus = $"Opened Dispatch Console for {(emergencySafety ? "Emergency Safety" : "Routine Compliance")} inspection on {_turbineId}.";
            return;
        }

        var workType = emergencySafety ? WorkOrderType.EMERGENCY_SAFETY_INSPECTION : WorkOrderType.ROUTINE_COMPLIANCE;
        var mode = emergencySafety ? WorkSchedulingMode.EMERGENCY_EXPEDITED : WorkSchedulingMode.PLANNED_WINDOW;

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-comp-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _turbineId,
            CommandType: CommandType.CREATE_WORK_ORDER,
            Payload: new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = workType.ToString(),
                ["schedulingMode"] = mode.ToString()
            }));

        DispatchStatus = res.IsValid
            ? (emergencySafety
                ? $"Ordered Emergency Safety Inspection on {_turbineId} (${EmergencySafetyCostUsd:N0}, +50%). Safe & park turbine during clear weather to begin."
                : $"Ordered Routine Compliance Inspection on {_turbineId} ({RoutineOrderButtonText}). Safe & park turbine during clear weather to begin.")
            : (res.RejectionReason ?? "Compliance inspection order rejected.");
    }

    private void DispatchComponentInspection(WorkOrderSubsystem subsystem)
    {
        if (OpenDispatchDialogRequested is not null)
        {
            OpenDispatchDialogRequested(new DispatchPrepopulateRequest(
                ResourceType: DispatchResourceType.PLANT_WORKFORCE,
                TemplateId: "pw-nacelle-inspection",
                LocationId: _turbineId,
                Priority: DispatchPriority.SCHEDULE,
                ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays,
                OperatorNotes: $"Target focus: {subsystem}"));
            DispatchStatus = $"Opened Dispatch Console (Scheduled) to inspect {subsystem} on {_turbineId}.";
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-insp-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _turbineId,
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["targetSubsystem"] = subsystem.ToString(),
                ["workType"] = nameof(WorkOrderType.LONGEVITY_INSPECTION),
                ["schedulingMode"] = nameof(WorkSchedulingMode.PLANNED_WINDOW)
            }));

        DispatchStatus = res.IsValid
            ? $"Dispatched inspection crew to {_turbineId} ({subsystem}). Report & longevity boost will arrive on completion."
            : (res.RejectionReason ?? "Inspection dispatch rejected.");
    }

    private void DispatchComponentService(WorkOrderSubsystem subsystem, bool isUrgent)
    {
        var unit = _session.CurrentSnapshot.TurbineFleet.Turbines.FirstOrDefault(t => t.TurbineId == _turbineId);
        bool majorOverhaul = unit is not null && (unit.CatastrophicFailure || unit.NacelleFireActive) && subsystem == WorkOrderSubsystem.DRIVETRAIN_GEARBOX;

        if (OpenDispatchDialogRequested is not null)
        {
            string templateId = majorOverhaul
                ? "ec-major-drivetrain-overhaul"
                : subsystem switch
                {
                    WorkOrderSubsystem.DRIVETRAIN_GEARBOX => "pw-gearbox-oil-service",
                    WorkOrderSubsystem.ROTOR_BLADES_PITCH => "pw-rotor-blade-service",
                    WorkOrderSubsystem.GENERATOR_STATOR => "pw-generator-service",
                    WorkOrderSubsystem.BRAKING_SPEED => "pw-brake-service",
                    WorkOrderSubsystem.YAW_TOWER_NACELLE => "pw-yaw-nacelle-service",
                    WorkOrderSubsystem.NACELLE_HOUSING_SEAL => "pw-nacelle-seal-repair",
                    WorkOrderSubsystem.CONVERTER_ELECTRICAL => "pw-converter-electrical-repair",
                    WorkOrderSubsystem.CMS_ANCILLARY => "pw-cms-sensor-calibration",
                    _ => "pw-yaw-nacelle-service"
                };

            var resource = majorOverhaul ? DispatchResourceType.EXTERNAL_CONTRACTOR : DispatchResourceType.PLANT_WORKFORCE;
            var priority = (isUrgent || majorOverhaul) ? DispatchPriority.EMERGENCY : DispatchPriority.SCHEDULE;

            OpenDispatchDialogRequested(new DispatchPrepopulateRequest(
                ResourceType: resource,
                TemplateId: templateId,
                LocationId: _turbineId,
                Priority: priority,
                ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays));
            DispatchStatus = $"Opened Dispatch Console for {subsystem} on {_turbineId} ({priority}).";
            return;
        }

        WorkOrderType workType = majorOverhaul
            ? WorkOrderType.MAJOR_COMPONENT_SWAP
            : (isUrgent ? WorkOrderType.CORRECTIVE : WorkOrderType.PREVENTIVE);

        WorkSchedulingMode mode = isUrgent
            ? WorkSchedulingMode.EMERGENCY_EXPEDITED
            : WorkSchedulingMode.PLANNED_WINDOW;

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-svc-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _turbineId,
            CommandType: CommandType.CREATE_WORK_ORDER,
            Payload: new Dictionary<string, string>
            {
                ["targetSubsystem"] = subsystem.ToString(),
                ["workType"] = workType.ToString(),
                ["schedulingMode"] = mode.ToString()
            }));

        DispatchStatus = res.IsValid
            ? $"Dispatched {workType} crew ({mode}) for {subsystem} on {_turbineId}."
            : (res.RejectionReason ?? "Service crew dispatch rejected.");
    }

    private void SetBladeHeaterMode(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<BladeHeaterMode>(rawMode, true, out var parsed))
        {
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-heat-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_BLADE_HEATER_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingHeaterMode = parsed;
            DispatchStatus = $"[{_turbineId}] Blade Heater mode → {parsed} queued.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "Blade heater command rejected.";
        }
    }

    private void SetHighWindMode(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<HighWindOperationMode>(rawMode, true, out var parsed))
        {
            return;
        }
        if (parsed == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH && !SupportsHwrt)
        {
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-hwrt-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_HIGH_WIND_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingHighWindMode = parsed;
            DispatchStatus = $"[{_turbineId}] High-Wind Operation → {parsed} queued.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "High-wind mode command rejected.";
        }
    }

    private void SetReactiveMode(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<ReactivePowerMode>(rawMode, true, out var parsed))
        {
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-react-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_REACTIVE_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingReactiveMode = parsed;
            DispatchStatus = $"[{_turbineId}] Reactive power mode → {parsed} queued.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "Reactive mode command rejected.";
        }
    }

    private void RefreshEnvironmentalOverridesAndRetrofits(
        ScadaSnapshot snapshot,
        TurbineUnitState unit,
        TurbineComponentTelemetry tel,
        TurbineModelCapabilities modelCaps)
    {
        var ov = unit.SafeEnvironmentalOverrides;
        EnvOverrideCustomEnabled = !ov.InheritFleet;
        EnvInheritActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:INHERIT", _turbineId, ov.InheritFleet);
        EnvCustomActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:CUSTOM", _turbineId, !ov.InheritFleet);
        NightNoiseOnActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:NIGHT_ON", _turbineId, ov.NightLowNoiseEnabled);
        NightNoiseOffActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:NIGHT_OFF", _turbineId, !ov.NightLowNoiseEnabled);
        ShadowOnActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:SHADOW_ON", _turbineId, !ov.InheritFleet && ov.ShadowFlickerOverride == ComplianceOverrideSetting.FORCE_ON);
        ShadowOffActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:SHADOW_OFF", _turbineId, !ov.InheritFleet && ov.ShadowFlickerOverride == ComplianceOverrideSetting.FORCE_OFF);
        BatOnActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:BAT_ON", _turbineId, !ov.InheritFleet && ov.BatCurtailmentOverride == ComplianceOverrideSetting.FORCE_ON);
        BatOffActionState = _session.ResolveStateful("ACTION_BTN:TURBINE:ENV_OVERRIDE:BAT_OFF", _turbineId, !ov.InheritFleet && ov.BatCurtailmentOverride == ComplianceOverrideSetting.FORCE_OFF);
        OnPropertyChanged(nameof(EnvInheritActionState));
        OnPropertyChanged(nameof(EnvCustomActionState));
        OnPropertyChanged(nameof(NightNoiseOnActionState));
        OnPropertyChanged(nameof(NightNoiseOffActionState));
        OnPropertyChanged(nameof(ShadowOnActionState));
        OnPropertyChanged(nameof(ShadowOffActionState));
        OnPropertyChanged(nameof(BatOnActionState));
        OnPropertyChanged(nameof(BatOffActionState));
        OnPropertyChanged(nameof(EnvInheritVisualState));
        OnPropertyChanged(nameof(EnvCustomVisualState));
        OnPropertyChanged(nameof(NightNoiseOnVisualState));
        OnPropertyChanged(nameof(NightNoiseOffVisualState));
        OnPropertyChanged(nameof(ShadowOnVisualState));
        OnPropertyChanged(nameof(ShadowOffVisualState));
        OnPropertyChanged(nameof(BatOnVisualState));
        OnPropertyChanged(nameof(BatOffVisualState));

        bool isNight = snapshot.WeatherSite.MinuteOfDay < 360 || snapshot.WeatherSite.MinuteOfDay >= 1320;
        bool onshoreLoud = isNight && snapshot.WeatherSite.SiteAccessMode == SiteAccessMode.ONSHORE && unit.ActivePowerMw > 0.1 && tel.AcousticNoiseDba > 100.0;
        string policyTxt = ov.InheritFleet ? "Inherit Fleet Policy" : $"Unit Override (Shadow: {ov.ShadowFlickerOverride}, Bat: {ov.BatCurtailmentOverride})";
        EnvOverrideStatusText = $"Policy: {policyTxt}  •  Night Low-Noise: {(ov.NightLowNoiseEnabled ? "ON" : "OFF")}  •  Live Acoustic: {tel.AcousticNoiseDba:F1} dBA (Night Limit 100.0 dBA)";
        EnvOverrideStatusBrush = onshoreLoud ? WarningBrush : (ov.NightLowNoiseEnabled ? InfoBrush : NominalBrush);

        var openRetrofitWos = (snapshot.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>())
            .Where(w => string.Equals(w.TargetEntityId, unit.TurbineId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(w.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase)
                && w.Status is not WorkOrderStatus.COMPLETED and not WorkOrderStatus.CANCELLED and not WorkOrderStatus.ABORTED_FAILED)
            .Select(static w => w.MajorComponentName ?? string.Empty)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var nextRetrofits = new List<TurbineRetrofitItemViewModel>();
        foreach (string rId in modelCaps.EligibleRetrofits ?? Array.Empty<string>())
        {
            var spec = TurbineRetrofitCatalog.Find(rId);
            if (spec is null) continue;
            bool installed = unit.HasRetrofit(spec.RetrofitId);
            bool inProgress = !installed && openRetrofitWos.Contains(spec.RetrofitId);
            string capturedId = spec.RetrofitId;
            nextRetrofits.Add(new TurbineRetrofitItemViewModel(
                RetrofitId: spec.RetrofitId,
                DisplayName: spec.DisplayName,
                BenefitSummary: spec.BenefitSummary,
                CostDisplay: $"${spec.CapexUsd:N0}",
                StatusLabel: installed ? "INSTALLED" : (inProgress ? "WO ACTIVE" : "AVAILABLE"),
                StatusBrush: installed ? NominalBrush : (inProgress ? InfoBrush : WarningBrush),
                CanOrder: !installed && !inProgress,
                OrderButtonText: installed ? "Installed" : (inProgress ? "In Progress" : $"Order (${spec.CapexUsd / 1000.0:F0}k)"),
                OrderCommand: new RelayCommand(_ => OrderRetrofit(capturedId)),
                OrderActionState: _session.ResolveOneShot($"ACTION_BTN:TURBINE:RETROFIT:{spec.RetrofitId.ToUpperInvariant()}", _turbineId, false)));
        }
        SyncListInPlace(AvailableRetrofits, nextRetrofits);
    }

    private void SetEnvOverride(bool? inheritFleet = null, bool? nightLowNoise = null, string? shadowOverride = null, string? batOverride = null)
    {
        var payload = new Dictionary<string, string>();
        if (inheritFleet.HasValue) payload["inheritFleet"] = inheritFleet.Value ? "true" : "false";
        if (nightLowNoise.HasValue) payload["nightLowNoiseEnabled"] = nightLowNoise.Value ? "true" : "false";
        if (!string.IsNullOrWhiteSpace(shadowOverride)) payload["shadowFlickerOverride"] = shadowOverride;
        if (!string.IsNullOrWhiteSpace(batOverride)) payload["batCurtailmentOverride"] = batOverride;

        string envTag = inheritFleet.HasValue
            ? (inheritFleet.Value ? "ACTION_BTN:TURBINE:ENV_OVERRIDE:INHERIT" : "ACTION_BTN:TURBINE:ENV_OVERRIDE:CUSTOM")
            : (nightLowNoise.HasValue
                ? (nightLowNoise.Value ? "ACTION_BTN:TURBINE:ENV_OVERRIDE:NIGHT_ON" : "ACTION_BTN:TURBINE:ENV_OVERRIDE:NIGHT_OFF")
                : (!string.IsNullOrWhiteSpace(shadowOverride)
                    ? (string.Equals(shadowOverride, "FORCE_ON", StringComparison.OrdinalIgnoreCase) ? "ACTION_BTN:TURBINE:ENV_OVERRIDE:SHADOW_ON" : "ACTION_BTN:TURBINE:ENV_OVERRIDE:SHADOW_OFF")
                    : (string.Equals(batOverride, "FORCE_ON", StringComparison.OrdinalIgnoreCase) ? "ACTION_BTN:TURBINE:ENV_OVERRIDE:BAT_ON" : "ACTION_BTN:TURBINE:ENV_OVERRIDE:BAT_OFF")));
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-envov-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_ENV_OVERRIDES,
            Payload: payload,
            ActionBtnTag: envTag));

        DispatchStatus = res.IsValid
            ? $"[{_turbineId}] Environmental compliance override updated."
            : (res.RejectionReason ?? "Environmental override command rejected.");
        if (res.IsValid) ApplySnapshot(_session.CurrentSnapshot);
    }

    private void OrderRetrofit(string retrofitId)
    {
        var spec = TurbineRetrofitCatalog.Find(retrofitId);
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-rtrf-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: _turbineId,
            CommandType: CommandType.ORDER_TURBINE_RETROFIT,
            Payload: new Dictionary<string, string> { ["retrofitId"] = retrofitId }));

        DispatchStatus = res.IsValid
            ? $"[{_turbineId}] Ordered OEM Hardware Retrofit [{spec?.DisplayName ?? retrofitId}] (${spec?.CapexUsd:N0}; requires Turbine LOTO)."
            : (res.RejectionReason ?? "Retrofit order rejected.");
        if (res.IsValid) ApplySnapshot(_session.CurrentSnapshot);
    }

    private void SetHvacMode(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<HvacRecirculationMode>(rawMode, true, out var parsed))
        {
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-hvac-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_HVAC_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingHvacMode = parsed;
            DispatchStatus = $"[{_turbineId}] Nacelle HVAC mode → {parsed} queued.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "HVAC mode command rejected.";
        }
    }

    private void SetHvacCoolingMode(string? rawMode)
    {
        if (string.IsNullOrWhiteSpace(rawMode) || !Enum.TryParse<HvacCoolingMode>(rawMode, true, out var parsed))
        {
            return;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-hvac-cool-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_TURBINE_HVAC_COOLING_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = parsed.ToString() }));

        if (res.IsValid)
        {
            _pendingHvacCoolingMode = parsed;
            DispatchStatus = parsed == HvacCoolingMode.ECO_OFF
                ? $"[{_turbineId}] Active HVAC Chiller → ECO-OFF (0 kW draw; saves mild-weather chiller wear)."
                : $"[{_turbineId}] Active HVAC Chiller → AUTO (engages >= 22°C or during SMOKE RECIRC).";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "Active cooling mode command rejected.";
        }
    }

    private void SetYawOffset(string? rawDeg)
    {
        if (string.IsNullOrWhiteSpace(rawDeg)
            || !double.TryParse(rawDeg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double deg))
        {
            return;
        }

        double clamped = Math.Clamp(deg, -15.0, 15.0);
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-yaw-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.SET_WAKE_STEERING_OFFSET,
            Payload: new Dictionary<string, string>
            {
                ["offsetDeg"] = clamped.ToString("F1", System.Globalization.CultureInfo.InvariantCulture)
            }));

        if (res.IsValid)
        {
            _pendingYawOffsetDeg = clamped;
            DispatchStatus = $"[{_turbineId}] Yaw wake-steering offset → {clamped:+0;-0;0}° queued.";
            ApplySnapshot(_session.CurrentSnapshot);
        }
        else
        {
            DispatchStatus = res.RejectionReason ?? "Yaw offset command rejected.";
        }
    }

    private void ExecuteYawUntwist()
    {
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"tdet-untwist-{Interlocked.Increment(ref _commandSeq)}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: _turbineId,
            CommandType: CommandType.COMMAND_YAW_UNTWIST,
            Payload: new Dictionary<string, string>()));

        DispatchStatus = res.IsValid
            ? $"[{_turbineId}] Down-tower cable untwist cycle commanded (~15 min)."
            : (res.RejectionReason ?? "Yaw untwist command rejected.");
        if (res.IsValid)
        {
            ApplySnapshot(_session.CurrentSnapshot);
        }
    }

    private static string FormatServiceDay(int lastDay, int currentDay)
    {
        int daysAgo = Math.Max(0, currentDay - lastDay);
        return daysAgo == 0 ? $"Day {lastDay} (Today)" : $"Day {lastDay} ({daysAgo}d ago)";
    }

    private static SolidColorBrush Freeze(Color color)
    {
        var b = new SolidColorBrush(color);
        b.Freeze();
        return b;
    }
}
