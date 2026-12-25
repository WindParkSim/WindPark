using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record DynamicFeederBreakerItem(
    string AssetId,
    string DisplayName,
    string VoltageClass,
    string ScopeDisplay,
    string StatusBadge,
    string ActionLabel,
    bool CanToggleBreaker,
    string LotoButtonLabel,
    bool CanToggleLoto,
    Brush StatusBrush,
    Brush RowBackgroundBrush,
    Brush RowBorderBrush,
    ScadaButtonVisualState BreakerButtonVisualState,
    ScadaButtonVisualState LotoButtonVisualState,
    ActionButtonLifecycleState BreakerActionState = ActionButtonLifecycleState.IDLE,
    ActionButtonLifecycleState LotoActionState = ActionButtonLifecycleState.IDLE);

public sealed record BessRackDetailItem(
    string RackId,
    string StatusBadge,
    Brush StatusBrush,
    Brush RowBorderBrush,
    string CapacityLine,
    string ElectricalThermalLine,
    string HealthCycleLine);

public sealed record PlantControllerDetailItem(
    string ControllerModuleId,
    string DisplayName,
    string HostEntityId,
    string ComponentKey,
    string BadgeText,
    Brush BadgeBrush,
    string DetailLine);

/// <summary>
/// Headless-testable ViewModel for BessGridControlWindow (BL-005).
/// Provides EMS Auto-Arbitrage rules, BESS thermal/SoH/off-gas meters, Black-Start Aux Bus & Sequential Ramp-In,
/// dynamic MV collector feeder breakers (FDR-001..FDR-008), and 4-tier OT/SCADA tracked controller rows.
/// </summary>
public sealed class BessGridControlViewModel : ObservableBase
{
    private static readonly Brush NominalBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush WarningBrush = Freeze(Color.FromRgb(251, 191, 36));
    private static readonly Brush CriticalBrush = Freeze(Color.FromRgb(248, 113, 113));
    private static readonly Brush InfoBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush LotoBrush = Freeze(Color.FromRgb(148, 163, 184));
    private static readonly Brush LotoRowBgBrush = Freeze(Color.FromRgb(46, 54, 66));
    private static readonly Brush DefaultRowBgBrush = Freeze(Color.FromRgb(14, 21, 30));
    private static readonly Brush NeutralRowBorderBrush = Freeze(Color.FromRgb(38, 52, 69));

    private readonly ISimulationSessionHost _session;
    private readonly Dictionary<string, (bool TargetClosed, long IssuedTick)> _pendingBreakerTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (bool TargetLocked, long IssuedTick)> _pendingLotoTargets = new(StringComparer.OrdinalIgnoreCase);
    private bool _autoArbitrageEnabled;
    private bool? _pendingAutoArbitrage;
    private double _chargeBelowUsdPerMwh;
    private double _dischargeAboveUsdPerMwh;
    private double _reserveSocFloorPct;
    private bool _economicCurtailmentEnabled;
    private bool? _pendingEconomicCurtailment;
    private double _economicCurtailmentFloorUsdPerMwh;
    private string _manualPoiCapText = string.Empty;
    private string _curtailmentSummary = "POI Export Cap: 145.0 MW (NONE)";
    private Brush _curtailmentSummaryBrush = NominalBrush;
    private string? _pendingCurtailmentNote;
    private string _bessSizingSummary = string.Empty;
    private string _bessTierCapSummary = string.Empty;
    private string _statusMessage = "Configure EMS Auto-Arbitrage thresholds, Curtailment/POI Cap, Black-Start Aux Bus, or dynamic MV Feeder switchgear.";
    private Brush _statusBrush = NominalBrush;
    private string? _pendingAuxLabel;
    private long _pendingAuxIssuedTick = -1;
    private bool _pendingAutoBalance;
    private bool _pendingRampIn;
    private long _pendingRampInIssuedTick = -1;
    private bool _canEnableAutoPlantBalance = true;
    private bool _canOperateSubstationAux = true;
    private Visibility _switchyardEmptyVisibility = Visibility.Collapsed;
    private string _switchyardEmptyTitle = string.Empty;
    private string _switchyardEmptyMessage = string.Empty;
    private Visibility _bessRacksEmptyVisibility = Visibility.Collapsed;
    private Visibility _darkBlackoutRecoveryVisibility = Visibility.Collapsed;
    private string _darkBlackoutRecoveryGuidance = string.Empty;

    public BessGridControlViewModel(ISimulationSessionHost session)
    {
        _session = session;
        var plant = session.CurrentSnapshot.PlantBessGrid;
        var rules = plant.SafeEmsRules;
        _autoArbitrageEnabled = rules.AutoArbitrageEnabled;
        _chargeBelowUsdPerMwh = rules.ChargeBelowUsdPerMwh;
        _dischargeAboveUsdPerMwh = rules.DischargeAboveUsdPerMwh;
        _reserveSocFloorPct = rules.ReserveSocFloorPct;
        _economicCurtailmentEnabled = plant.EconomicCurtailmentEnabled;
        _economicCurtailmentFloorUsdPerMwh = plant.EconomicCurtailmentFloorUsdPerMwh;
        _manualPoiCapText = plant.ManualPoiCapMw.HasValue
            ? plant.ManualPoiCapMw.Value.ToString("F1", CultureInfo.InvariantCulture)
            : string.Empty;

        ApplyEmsRulesCommand = new RelayCommand(_ => ApplyEmsRules());
        SetAutoArbitrageEnabledCommand = new RelayCommand(p => SetAutoArbitrageEnabled(string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)));
        ApplyEconomicCurtailmentCommand = new RelayCommand(_ => ApplyEconomicCurtailmentRule());
        SetEconomicCurtailmentEnabledCommand = new RelayCommand(p => SetEconomicCurtailmentEnabled(string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)));
        ApplyManualPoiCapCommand = new RelayCommand(_ => ApplyManualPoiCap(clear: false));
        ClearManualPoiCapCommand = new RelayCommand(_ => ApplyManualPoiCap(clear: true));
        SetAutoPlantBalanceCommand = new RelayCommand(_ => SetAutoPlantBalanceMode());
        SetAuxBusSourceCommand = new RelayCommand(p => SetAuxBusSource(p?.ToString()));
        StartSequentialRampInCommand = new RelayCommand(_ => StartSequentialRampIn());
        ToggleFeederBreakerCommand = new RelayCommand(p => ToggleFeederBreaker(p?.ToString()));
        ToggleElectricalLotoCommand = new RelayCommand(p => ToggleElectricalLoto(p?.ToString()));

        RefreshFromSnapshot(session.CurrentSnapshot);
    }

    public Func<string, bool>? ConfirmRemoveElectricalLoto { get; set; }

    public ObservableCollection<DynamicFeederBreakerItem> Feeders { get; } = new();
    public ObservableCollection<BessRackDetailItem> Racks { get; } = new();
    public ObservableCollection<PlantControllerDetailItem> Controllers { get; } = new();

    public ICommand ApplyEmsRulesCommand { get; }
    public ICommand SetAutoArbitrageEnabledCommand { get; }
    public ICommand ApplyEconomicCurtailmentCommand { get; }
    public ICommand SetEconomicCurtailmentEnabledCommand { get; }
    public ICommand ApplyManualPoiCapCommand { get; }
    public ICommand ClearManualPoiCapCommand { get; }
    public ICommand SetAutoPlantBalanceCommand { get; }
    public ICommand SetAuxBusSourceCommand { get; }
    public ICommand StartSequentialRampInCommand { get; }
    public ICommand ToggleFeederBreakerCommand { get; }
    public ICommand ToggleElectricalLotoCommand { get; }

    public bool AutoArbitrageEnabled
    {
        get => _autoArbitrageEnabled;
        set => SetProperty(ref _autoArbitrageEnabled, value);
    }

    public double ChargeBelowUsdPerMwh
    {
        get => _chargeBelowUsdPerMwh;
        set => SetProperty(ref _chargeBelowUsdPerMwh, value);
    }

    public double DischargeAboveUsdPerMwh
    {
        get => _dischargeAboveUsdPerMwh;
        set => SetProperty(ref _dischargeAboveUsdPerMwh, value);
    }

    public double ReserveSocFloorPct
    {
        get => _reserveSocFloorPct;
        set => SetProperty(ref _reserveSocFloorPct, value);
    }

    public bool EconomicCurtailmentEnabled
    {
        get => _economicCurtailmentEnabled;
        set => SetProperty(ref _economicCurtailmentEnabled, value);
    }

    public double EconomicCurtailmentFloorUsdPerMwh
    {
        get => _economicCurtailmentFloorUsdPerMwh;
        set => SetProperty(ref _economicCurtailmentFloorUsdPerMwh, value);
    }

    public string ManualPoiCapText
    {
        get => _manualPoiCapText;
        set => SetProperty(ref _manualPoiCapText, value);
    }

    public string CurtailmentSummary
    {
        get => _curtailmentSummary;
        private set => SetProperty(ref _curtailmentSummary, value);
    }

    public Brush CurtailmentSummaryBrush
    {
        get => _curtailmentSummaryBrush;
        private set => SetProperty(ref _curtailmentSummaryBrush, value);
    }

    public string BessSizingSummary
    {
        get => _bessSizingSummary;
        private set => SetProperty(ref _bessSizingSummary, value);
    }

    public string BessTierCapSummary
    {
        get => _bessTierCapSummary;
        private set => SetProperty(ref _bessTierCapSummary, value);
    }

    public string StatusMessage
    {
        get => _statusMessage;
        set => SetProperty(ref _statusMessage, value);
    }

    public Brush StatusBrush
    {
        get => _statusBrush;
        set => SetProperty(ref _statusBrush, value);
    }

    public string BessHeadlineSummary { get; private set; } = string.Empty;
    public string BessThermalSafetySummary { get; private set; } = string.Empty;
    public Brush BessThermalBrush { get; private set; } = NominalBrush;
    public string BlackStartSummary { get; private set; } = string.Empty;
    public Brush BlackStartBrush { get; private set; } = NominalBrush;
    public string RampInButtonLabel => "Sequential Ramp-In";

    public bool CanEnableAutoPlantBalance
    {
        get => _canEnableAutoPlantBalance;
        private set => SetProperty(ref _canEnableAutoPlantBalance, value);
    }

    public bool CanOperateSubstationAux
    {
        get => _canOperateSubstationAux;
        private set => SetProperty(ref _canOperateSubstationAux, value);
    }

    public Visibility SwitchyardEmptyVisibility
    {
        get => _switchyardEmptyVisibility;
        private set => SetProperty(ref _switchyardEmptyVisibility, value);
    }

    public string SwitchyardEmptyTitle
    {
        get => _switchyardEmptyTitle;
        private set => SetProperty(ref _switchyardEmptyTitle, value);
    }

    public string SwitchyardEmptyMessage
    {
        get => _switchyardEmptyMessage;
        private set => SetProperty(ref _switchyardEmptyMessage, value);
    }

    public Visibility BessRacksEmptyVisibility
    {
        get => _bessRacksEmptyVisibility;
        private set => SetProperty(ref _bessRacksEmptyVisibility, value);
    }

    public Visibility DarkBlackoutRecoveryVisibility
    {
        get => _darkBlackoutRecoveryVisibility;
        private set => SetProperty(ref _darkBlackoutRecoveryVisibility, value);
    }

    public string DarkBlackoutRecoveryGuidance
    {
        get => _darkBlackoutRecoveryGuidance;
        private set => SetProperty(ref _darkBlackoutRecoveryGuidance, value);
    }

    public ActionButtonLifecycleState AutoArbitrageEnableActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState AutoArbitrageDisableActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState ApplyEmsRulesActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState AutoPlantBalanceActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState EconCurtailEnableActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState EconCurtailDisableActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState ApplyEconFloorActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState SetPoiCapActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ClearPoiCapActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState AuxGridActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState AuxDieselActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState AuxBessActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState RampInActionState { get; private set; } = ActionButtonLifecycleState.IDLE;

    public ScadaButtonVisualState AutoArbitrageEnableVisualState => ActionButtonDispatch.ToLegacy(AutoArbitrageEnableActionState);
    public ScadaButtonVisualState AutoArbitrageDisableVisualState => ActionButtonDispatch.ToLegacy(AutoArbitrageDisableActionState);
    public ScadaButtonVisualState AutoPlantBalanceVisualState => ActionButtonDispatch.ToLegacy(AutoPlantBalanceActionState);
    public ScadaButtonVisualState EconCurtailEnableVisualState => ActionButtonDispatch.ToLegacy(EconCurtailEnableActionState);
    public ScadaButtonVisualState EconCurtailDisableVisualState => ActionButtonDispatch.ToLegacy(EconCurtailDisableActionState);
    public ScadaButtonVisualState AuxGridVisualState => ActionButtonDispatch.ToLegacy(AuxGridActionState);
    public ScadaButtonVisualState AuxDieselVisualState => ActionButtonDispatch.ToLegacy(AuxDieselActionState);
    public ScadaButtonVisualState AuxBessVisualState => ActionButtonDispatch.ToLegacy(AuxBessActionState);
    public ScadaButtonVisualState RampInVisualState => ActionButtonDispatch.ToLegacy(RampInActionState);

    public void RefreshFromSnapshot(ScadaSnapshot snapshot)
    {
        _session.ActionButtons.ReconcileSnapshot(snapshot, suppressEvent: true);
        var plant = snapshot.PlantBessGrid;
        var tel = plant.SafeSubstationTelemetry;

        if (_pendingAutoArbitrage.HasValue && plant.SafeEmsRules.AutoArbitrageEnabled == _pendingAutoArbitrage.Value)
        {
            _pendingAutoArbitrage = null;
        }
        if (_pendingEconomicCurtailment.HasValue && plant.EconomicCurtailmentEnabled == _pendingEconomicCurtailment.Value)
        {
            _pendingEconomicCurtailment = null;
        }
        if (_pendingAutoBalance && (plant.BessPcsMode == BessPcsMode.AUTO_PLANT_BALANCE || plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS))
        {
            _pendingAutoBalance = false;
        }
        bool hasSubstation = plant.SubstationTier >= 1;
        bool hasBess = plant.BessCapacityMwh > 0.01 && plant.BessRatedPowerMw > 0.01;
        CanOperateSubstationAux = hasSubstation;
        CanEnableAutoPlantBalance = hasSubstation
            && hasBess
            && !plant.PlantEmergencyActive
            && plant.AuxBusSource is not (AuxBusSource.BESS_ISLANDED_PCS or AuxBusSource.DE_ENERGIZED);
        bool dieselSpoolingUp = plant.DieselSpoolUpTicksRemaining > 0;
        bool auxRejectedOnSnapshot = (snapshot.ActiveActuators ?? Array.Empty<ActiveActuatorRecord>())
            .Any(static a => string.Equals(a.MutexGroupKey, "PLANT:AUX_SOURCE", StringComparison.OrdinalIgnoreCase)
                && a.ProgressState == ActuatorProgressState.REJECTED);
        bool auxExecutingOnSnapshot = dieselSpoolingUp
            || (snapshot.ActiveActuators ?? Array.Empty<ActiveActuatorRecord>())
                .Any(static a => string.Equals(a.MutexGroupKey, "PLANT:AUX_SOURCE", StringComparison.OrdinalIgnoreCase)
                    && a.ProgressState == ActuatorProgressState.EXECUTING);

        if (_pendingAuxLabel is not null)
        {
            bool confirmedMatch = string.Equals(plant.AuxBusSource.ToString(), _pendingAuxLabel, StringComparison.OrdinalIgnoreCase);
            bool settledWithoutMatch = !auxExecutingOnSnapshot && snapshot.Tick > _pendingAuxIssuedTick;
            if (confirmedMatch || auxRejectedOnSnapshot || settledWithoutMatch)
            {
                _pendingAuxLabel = null;
                _pendingAuxIssuedTick = -1;
            }
        }
        bool rampInRejected = (snapshot.ActiveActuators ?? Array.Empty<ActiveActuatorRecord>())
            .Any(static a => string.Equals(a.ActionBtnTag, "ACTION_BTN:PLANT:SEQUENTIAL_RAMP_IN", StringComparison.OrdinalIgnoreCase)
                && a.ProgressState == ActuatorProgressState.REJECTED);
        if (_pendingRampIn && (plant.SequentialRampInActive || rampInRejected || snapshot.Tick > _pendingRampInIssuedTick))
        {
            _pendingRampIn = false;
            _pendingRampInIssuedTick = -1;
        }
        _pendingCurtailmentNote = null;

        bool actualAutoArb = plant.SafeEmsRules.AutoArbitrageEnabled;
        bool effAutoArb = _pendingAutoArbitrage ?? actualAutoArb;
        bool autoArbExec = _pendingAutoArbitrage.HasValue && _pendingAutoArbitrage.Value != actualAutoArb;
        var pausedOrExec = _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;
        AutoArbitrageEnableActionState = effAutoArb ? (autoArbExec ? pausedOrExec : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        AutoArbitrageDisableActionState = !effAutoArb ? (autoArbExec ? pausedOrExec : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        ApplyEmsRulesActionState = _session.ResolveOneShot("ACTION_BTN:BESS:APPLY_EMS_RULES", "BES-001", false);

        AutoPlantBalanceActionState = _pendingAutoBalance
            ? pausedOrExec
            : _session.ResolveStateful("ACTION_BTN:BESS:PCS_MODE:AUTO_PLANT_BALANCE", "BES-001", plant.BessPcsMode == BessPcsMode.AUTO_PLANT_BALANCE);

        bool actualEconCurt = plant.EconomicCurtailmentEnabled;
        bool effEconCurt = _pendingEconomicCurtailment ?? actualEconCurt;
        bool econCurtExec = _pendingEconomicCurtailment.HasValue && _pendingEconomicCurtailment.Value != actualEconCurt;
        EconCurtailEnableActionState = effEconCurt ? (econCurtExec ? pausedOrExec : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        EconCurtailDisableActionState = !effEconCurt ? (econCurtExec ? pausedOrExec : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        ApplyEconFloorActionState = _session.ResolveOneShot("ACTION_BTN:GRID:ECON_CURTAIL:APPLY", "SUB-001", false);
        SetPoiCapActionState = _session.ResolveOneShot("ACTION_BTN:GRID:POI_CAP:SET", "SUB-001", false);
        ClearPoiCapActionState = _session.ResolveOneShot("ACTION_BTN:GRID:POI_CAP:CLEAR", "SUB-001", false);

        string? activePendingAux = _pendingAuxLabel ?? (dieselSpoolingUp ? nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) : null);
        bool auxExec = activePendingAux is not null && !string.Equals(plant.AuxBusSource.ToString(), activePendingAux, StringComparison.OrdinalIgnoreCase);
        string activeAuxName = activePendingAux ?? plant.AuxBusSource.ToString();

        var trackedGrid = _session.ResolveStateful("ACTION_BTN:AUX:SOURCE:GRID_STATION_SERVICE", "SUB-001", plant.AuxBusSource == AuxBusSource.GRID_STATION_SERVICE);
        var trackedDiesel = _session.ResolveStateful("ACTION_BTN:AUX:SOURCE:BACKUP_DIESEL_GENERATOR", "SUB-001", plant.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR);
        var trackedBess = _session.ResolveStateful("ACTION_BTN:AUX:SOURCE:BESS_ISLANDED_PCS", "SUB-001", plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS);

        AuxGridActionState = auxExec
            ? (string.Equals(activeAuxName, nameof(AuxBusSource.GRID_STATION_SERVICE), StringComparison.OrdinalIgnoreCase) ? pausedOrExec : ActionButtonLifecycleState.IDLE)
            : trackedGrid;
        AuxDieselActionState = auxExec
            ? (string.Equals(activeAuxName, nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR), StringComparison.OrdinalIgnoreCase) ? pausedOrExec : ActionButtonLifecycleState.IDLE)
            : trackedDiesel;
        AuxBessActionState = auxExec
            ? (string.Equals(activeAuxName, nameof(AuxBusSource.BESS_ISLANDED_PCS), StringComparison.OrdinalIgnoreCase) ? pausedOrExec : ActionButtonLifecycleState.IDLE)
            : trackedBess;

        bool rampInRunning = _pendingRampIn || plant.SequentialRampInActive;
        var trackedRampIn = _session.ResolveOneShot("ACTION_BTN:PLANT:SEQUENTIAL_RAMP_IN", "SUB-001", rampInRunning);
        RampInActionState = rampInRunning && trackedRampIn == ActionButtonLifecycleState.IDLE
            ? pausedOrExec
            : trackedRampIn;

        string manualCapLabel = plant.ManualPoiCapMw.HasValue ? $"{plant.ManualPoiCapMw.Value:F1} MW" : "NONE";
        CurtailmentSummary =
            $"Active Cause: {plant.ActiveCurtailmentCause}  •  POI Cap: {plant.MaxExportMw:F1} MW (Manual: {manualCapLabel})  •  " +
            $"Econ Floor: {(plant.EconomicCurtailmentEnabled ? $"${plant.EconomicCurtailmentFloorUsdPerMwh:F0}/MWh" : "OFF")}  •  " +
            $"BESS Cap: {plant.BessCapturedCurtailmentMwh:F1} MWh  •  Spilled: {plant.SpilledExcessMwh:F1} MWh";
        CurtailmentSummaryBrush = plant.ActiveCurtailmentCause != CurtailmentCause.NONE ? WarningBrush : NominalBrush;

        string modeDisplay = !hasBess
            ? "NOT INSTALLED"
            : (plant.BessPcsMode == BessPcsMode.AUTO_PLANT_BALANCE
                ? $"AUTO_PLANT_BALANCE ({plant.AutoBalanceSubState})"
                : plant.BessPcsMode.ToString());
        string gridImportNote = plant.PoiImportMw > 0.05
            ? (plant.SpotPriceUsdPerMwh < 0.0
                ? $"  •  Grid Import: {plant.PoiImportMw:F1} MW @ ${plant.SpotPriceUsdPerMwh:F2}/MWh (Earning +${plant.PoiImportMw * Math.Abs(plant.SpotPriceUsdPerMwh):N0}/hr)"
                : $"  •  Grid Import: {plant.PoiImportMw:F1} MW @ ${plant.SpotPriceUsdPerMwh:F2}/MWh")
            : string.Empty;
        BessHeadlineSummary = !hasBess
            ? $"BESS Yard (Not Built: open Construction... to install LFP storage)  •  Spot LMP: ${plant.SpotPriceUsdPerMwh:F2}/MWh"
            : $"BESS Yard ({plant.BessRatedPowerMw:F1} MW / {plant.BessCapacityMwh:F1} MWh)  •  Mode: {modeDisplay}{gridImportNote}  •  " +
              $"SoC: {plant.BessSocPct:F1}%  •  SoH: {plant.BessSohPct:F2}%  •  Spot LMP: ${plant.SpotPriceUsdPerMwh:F2}/MWh";

        double durationHours = hasBess ? plant.BessCapacityMwh / Math.Max(0.5, plant.BessRatedPowerMw) : 0.0;
        double fleetRatedMw = snapshot.TurbineFleet.Turbines.Sum(static t => t.RatedPowerMw);
        double bessToWindPct = fleetRatedMw > 0.1 ? (plant.BessRatedPowerMw / fleetRatedMw) * 100.0 : 0.0;
        var (tierMaxP, tierMaxE, tierMaxC) = BessSizingCatalog.GetTierCeilings(plant.SubstationTier);
        BessSizingSummary = !hasBess
            ? "No BESS storage installed. Use Construction... to build Substation Tier 1 and commission BESS blocks."
            : $"{plant.BessRatedPowerMw:F1} MW / {plant.BessCapacityMwh:F1} MWh ({durationHours:F1}h duration, {bessToWindPct:F0}% of {fleetRatedMw:F0} MW wind fleet)  •  " +
              $"{plant.BessContainerCount} × {plant.BessUnitEnergyMwh:F0} MWh LFP Containers  •  Footprint: {plant.BessFootprintAcres:F2} acres  •  Profile: {plant.BessUseCaseProfile}";
        BessTierCapSummary = plant.SubstationTier <= 0
            ? "Substation Tier 0 (Unbuilt): Build Tier 1 Substation in Construction..."
            : $"Substation Tier {plant.SubstationTier} Yard Ceiling: up to {tierMaxP:F0} MW / {tierMaxE:F0} MWh ({tierMaxC} containers)  •  Cash Available: ${plant.CashBalanceUsd:N0}";

        string thermalFlag = plant.BessOffGasDetected
            ? "OFF-GAS EMERGENCY"
            : (plant.BessThermalLockoutActive ? "BMS THERMAL LOCKOUT" : (plant.BessHvacFaulted ? "HVAC CHILLER FAULT" : "HVAC NOMINAL"));
        BessThermalSafetySummary =
            $"Peak Rack Temp: {plant.BessRackTempC:F1} °C  •  Status: {thermalFlag}  •  Off-Gas: {tel.BessOffGasPpm:F1} ppm  •  " +
            $"Main XFMR Oil: {tel.MainXfmrTopOilTempC:F1} °C  •  Substation Tier {plant.SubstationTier}";
        BessThermalBrush = (plant.BessOffGasDetected || plant.BessThermalLockoutActive)
            ? CriticalBrush
            : (plant.BessHvacFaulted || plant.BessRackTempC >= 42.0 ? WarningBrush : NominalBrush);

        bool isStationBlackout = plant.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        string gridStatus = plant.UtilityBlackoutActive ? "138kV UTILITY BLACKOUT" : "138kV UTILITY ONLINE";
        string auxText = dieselSpoolingUp
            ? "TRANSFERRING → BACKUP_DIESEL_GENERATOR (SPOOLING UP)"
            : (_pendingAuxLabel is not null
                ? $"TRANSFERRING → {_pendingAuxLabel}"
                : (isStationBlackout ? "DE-ENERGIZED (CONTROL LOCKOUT)" : plant.AuxBusSource.ToString()));
        string dieselLockTag = plant.DieselFailedToStartLocked ? " [LOCKED]" : string.Empty;
        string rampStatusTag = plant.SequentialRampInActive
            ? "  •  Ramp-In: Staging Export"
            : (_pendingRampIn ? "  •  Ramp-In: Queued" : string.Empty);
        BlackStartSummary =
            $"{gridStatus}  •  Aux Bus: {auxText}{rampStatusTag}  •  Diesel Fuel: {plant.DieselFuelReservePct:F1}%{dieselLockTag} ({plant.DieselTotalRuntimeHours:F1} hr)  •  " +
            $"125V UPS: {plant.UpsChargePct:F0}% ({tel.StationDcBusVoltageV:F1} V)  •  Sync ΔHz: {tel.PoiSyncDeltaHz:F2}";
        BlackStartBrush = (plant.UtilityBlackoutActive || isStationBlackout) ? CriticalBrush : (plant.AuxBusSource != AuxBusSource.GRID_STATION_SERVICE ? WarningBrush : NominalBrush);

        if (hasSubstation && isStationBlackout)
        {
            var genForGuidance = (plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
                .FirstOrDefault(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
            DarkBlackoutRecoveryVisibility = Visibility.Visible;
            if (genForGuidance?.LotoLocked == true)
            {
                DarkBlackoutRecoveryGuidance = "DARK BLACKOUT RECOVERY (AUX-403): Remove Electrical LOTO on GEN-001 below, close the GEN-001 breaker, then select Aux: Backup Diesel Gen to re-energize the station auxiliary bus.";
            }
            else if (genForGuidance is { BreakerClosed: false })
            {
                DarkBlackoutRecoveryGuidance = "DARK BLACKOUT RECOVERY (AUX-403): Close the GEN-001 breaker below, then select Aux: Backup Diesel Gen (or close BES-001 if SoC > 10% and select Aux: BESS Islanded PCS) to restore SCADA switching.";
            }
            else if (plant.DieselFuelReservePct <= 0.5)
            {
                DarkBlackoutRecoveryGuidance = "DARK BLACKOUT RECOVERY (AUX-403): GEN-001 fuel tank is empty. Dispatch External Contractor Bulk Diesel Fuel Delivery (0 plant crews required) to refuel and restore station aux power.";
            }
            else if (plant.DieselFailedToStartLocked || plant.DieselStarterBatteryVoltageV < DispatchPricingPolicy.DieselStarterBatteryMinCrankV)
            {
                DarkBlackoutRecoveryGuidance = "DARK BLACKOUT RECOVERY (AUX-403): GEN-001 start lockout or low 24 V starting battery active. Dispatch OEM Diesel Generator Field Service & Jump-Start (External Contractor, 0 plant crews required) or Plant Crew Diesel Service.";
            }
            else
            {
                DarkBlackoutRecoveryGuidance = "DARK BLACKOUT RECOVERY (AUX-403): Select Aux: Backup Diesel Gen (GEN-001 ready) or Aux: BESS Islanded PCS (if SoC > 10%) to re-energize the station auxiliary bus.";
            }
        }
        else
        {
            DarkBlackoutRecoveryVisibility = Visibility.Collapsed;
            DarkBlackoutRecoveryGuidance = string.Empty;
        }

        OnPropertyChanged(nameof(BessHeadlineSummary));
        OnPropertyChanged(nameof(BessThermalSafetySummary));
        OnPropertyChanged(nameof(BessThermalBrush));
        OnPropertyChanged(nameof(BlackStartSummary));
        OnPropertyChanged(nameof(BlackStartBrush));
        OnPropertyChanged(nameof(RampInButtonLabel));
        OnPropertyChanged(nameof(AutoArbitrageEnableActionState));
        OnPropertyChanged(nameof(AutoArbitrageDisableActionState));
        OnPropertyChanged(nameof(ApplyEmsRulesActionState));
        OnPropertyChanged(nameof(AutoPlantBalanceActionState));
        OnPropertyChanged(nameof(EconCurtailEnableActionState));
        OnPropertyChanged(nameof(EconCurtailDisableActionState));
        OnPropertyChanged(nameof(ApplyEconFloorActionState));
        OnPropertyChanged(nameof(SetPoiCapActionState));
        OnPropertyChanged(nameof(ClearPoiCapActionState));
        OnPropertyChanged(nameof(AuxGridActionState));
        OnPropertyChanged(nameof(AuxDieselActionState));
        OnPropertyChanged(nameof(AuxBessActionState));
        OnPropertyChanged(nameof(RampInActionState));
        OnPropertyChanged(nameof(AutoArbitrageEnableVisualState));
        OnPropertyChanged(nameof(AutoArbitrageDisableVisualState));
        OnPropertyChanged(nameof(AutoPlantBalanceVisualState));
        OnPropertyChanged(nameof(EconCurtailEnableVisualState));
        OnPropertyChanged(nameof(EconCurtailDisableVisualState));
        OnPropertyChanged(nameof(AuxGridVisualState));
        OnPropertyChanged(nameof(AuxDieselVisualState));
        OnPropertyChanged(nameof(AuxBessVisualState));
        OnPropertyChanged(nameof(RampInVisualState));

        // Unified Switchyard, Electrical Isolation & 2-Step LOTO list (SUB-001, BES-001, GEN-001, FDR-001..FDR-008).
        // Greenfield Tier 0 sites have no commissioned substation yet; never synthesize phantom breakers that fail with "Unknown switchyard asset".
        var rawAssets = !hasSubstation
            ? Array.Empty<ElectricalAssetState>()
            : (plant.ElectricalAssets is { Count: > 0 }
                ? plant.ElectricalAssets
                : DispatchPricingPolicy.CreateDefaultElectricalAssets());
        var assets = rawAssets
            .OrderBy(static a => a.AssetId == "SUB-001" ? 0 : (a.AssetId == "BES-001" ? 1 : (a.AssetId == "GEN-001" ? 2 : 3)))
            .ThenBy(static a => a.AssetId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        if (!hasSubstation)
        {
            var activeSub = snapshot.WorkEmergency.ActiveSubstationUpgrade;
            SwitchyardEmptyVisibility = Visibility.Visible;
            if (activeSub is not null)
            {
                string etaStr = activeSub.TicksRemaining >= 60
                    ? $"~{activeSub.TicksRemaining / 60.0:F1} hr"
                    : $"~{activeSub.TicksRemaining} min";
                SwitchyardEmptyTitle = $"TIER {activeSub.TargetTier} SUBSTATION UNDER CONSTRUCTION ({activeSub.UpgradeId})";
                SwitchyardEmptyMessage = $"External HV Contractor is building SUB-001 ({etaStr} remaining). No switchyard LOTO is required for greenfield commissioning; breakers and auxiliary bus controls unlock automatically once Tier 1 is energized.";
            }
            else
            {
                SwitchyardEmptyTitle = "NO SUBSTATION COMMISSIONED YET (TIER 0 GREENFIELD)";
                SwitchyardEmptyMessage = "Open Construction... and order Substation Sequential Tier Expansion (Tier 1) to commission SUB-001, unlock switchyard breakers, hire plant crews, and build BESS racks or turbines.";
            }
        }
        else
        {
            SwitchyardEmptyVisibility = Visibility.Collapsed;
            SwitchyardEmptyTitle = string.Empty;
            SwitchyardEmptyMessage = string.Empty;
        }

        var activeActuators = snapshot.ActiveActuators ?? Array.Empty<ActiveActuatorRecord>();
        var nextFeeders = new List<DynamicFeederBreakerItem>(assets.Count);
        foreach (var a in assets)
        {
            string scope = a.AssetId.ToUpperInvariant();
            string breakerMutex = $"{scope}:BREAKER";
            string lotoMutex = $"{scope}:ELEC_LOTO";
            var breakerRejectReceipt = activeActuators.FirstOrDefault(r =>
                string.Equals(r.MutexGroupKey, breakerMutex, StringComparison.OrdinalIgnoreCase)
                && r.ProgressState == ActuatorProgressState.REJECTED);
            var lotoRejectReceipt = activeActuators.FirstOrDefault(r =>
                string.Equals(r.MutexGroupKey, lotoMutex, StringComparison.OrdinalIgnoreCase)
                && r.ProgressState == ActuatorProgressState.REJECTED);

            // Reconcile pending breaker & LOTO visual states strictly on engine confirmation, explicit REJECTED receipt, or interlock/emergency/blackout block.
            bool isBlackStartEmergencyReconnect = (string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase))
                && snapshot.PlantBessGrid.PlantEmergencyPhase is PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION
                    or PlantEmergencyPhase.STEP_8_READY_FOR_RESET
                    or PlantEmergencyPhase.STEP_9_SYS_ARMING;
            bool canLocalBessBlackStartClose = isStationBlackout
                && !a.BreakerClosed
                && string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase)
                && hasBess
                && plant.BessSocPct > 10.0
                && !plant.BessThermalLockoutActive;
            bool canLocalGenBlackStartClose = isStationBlackout
                && !a.BreakerClosed
                && string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase);
            bool canLocalSubGridEnergize = isStationBlackout
                && !plant.UtilityBlackoutActive
                && !plant.PlantEmergencyActive
                && string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase);
            bool isGenRunning = string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase)
                && (plant.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
                    || plant.DieselSpoolUpTicksRemaining > 0
                    || plant.DieselTestRunTicksRemaining > 0);
            bool breakerRejected = breakerRejectReceipt is not null;
            if (_pendingBreakerTargets.TryGetValue(a.AssetId, out var pb))
            {
                bool blockedByEmergency = snapshot.PlantBessGrid.PlantEmergencyActive && !isBlackStartEmergencyReconnect;
                bool blockedByBlackout = snapshot.PlantBessGrid.AuxBusSource == AuxBusSource.DE_ENERGIZED
                    && !(pb.TargetClosed && (canLocalBessBlackStartClose || canLocalGenBlackStartClose || canLocalSubGridEnergize));
                bool blocked = blockedByBlackout
                    || (pb.TargetClosed && (blockedByEmergency || a.LotoLocked || a.Faulted || a.EmergencyLockout || a.FireActive));
                bool settledOnLaterTick = snapshot.Tick > pb.IssuedTick
                    && !_session.ActionButtons.TryGetPendingByMutex(breakerMutex, out _);
                if (a.BreakerClosed == pb.TargetClosed)
                {
                    _pendingBreakerTargets.Remove(a.AssetId);
                }
                else if (breakerRejectReceipt is not null || (snapshot.Tick > pb.IssuedTick && blocked) || settledOnLaterTick)
                {
                    _pendingBreakerTargets.Remove(a.AssetId);
                    if (breakerRejectReceipt is not null || blocked)
                    {
                        breakerRejected = true;
                        StatusMessage = breakerRejectReceipt?.StatusMessage
                            ?? (blockedByEmergency
                                ? $"{a.AssetId}: Breaker close failed. Plant Emergency isolation is active."
                                : $"{a.AssetId}: Breaker command rejected.");
                        StatusBrush = CriticalBrush;
                    }
                }
            }
            bool lotoRejected = lotoRejectReceipt is not null;
            if (_pendingLotoTargets.TryGetValue(a.AssetId, out var pl))
            {
                // Virtual SCADA LOTO set/remove is permitted at 0 V control power (BL-127 / BL-133).
                bool blocked = pl.TargetLocked && (a.BreakerClosed || isGenRunning);
                bool settledOnLaterTick = snapshot.Tick > pl.IssuedTick
                    && !_session.ActionButtons.TryGetPendingByMutex(lotoMutex, out _);
                if (a.LotoLocked == pl.TargetLocked)
                {
                    _pendingLotoTargets.Remove(a.AssetId);
                }
                else if (lotoRejectReceipt is not null || (snapshot.Tick > pl.IssuedTick && blocked) || settledOnLaterTick)
                {
                    _pendingLotoTargets.Remove(a.AssetId);
                    if (lotoRejectReceipt is not null || blocked)
                    {
                        lotoRejected = true;
                        StatusMessage = lotoRejectReceipt?.StatusMessage ?? $"{a.AssetId}: Electrical LOTO command rejected.";
                        StatusBrush = CriticalBrush;
                    }
                }
            }

            bool? pendingBreakerTarget = _pendingBreakerTargets.TryGetValue(a.AssetId, out var pbt) ? pbt.TargetClosed : null;
            bool? pendingLotoTarget = _pendingLotoTargets.TryGetValue(a.AssetId, out var plt) ? plt.TargetLocked : null;
            bool isLoto = a.LotoLocked;
            bool isIsolated = !a.BreakerClosed;

            var (badge, brush, rowBg) = a.FireActive
                ? ("FIRE", CriticalBrush, DefaultRowBgBrush)
                : (a.Faulted || a.EmergencyLockout
                    ? ("FAULTED", CriticalBrush, DefaultRowBgBrush)
                    : (pendingLotoTarget.HasValue
                        ? (pendingLotoTarget.Value ? ("ENGAGING LOTO...", InfoBrush, LotoRowBgBrush) : ("REMOVING LOTO...", InfoBrush, DefaultRowBgBrush))
                        : (pendingBreakerTarget.HasValue
                            ? (pendingBreakerTarget.Value ? ("CLOSING...", InfoBrush, DefaultRowBgBrush) : ("OPENING...", InfoBrush, DefaultRowBgBrush))
                            : (isLoto
                                ? ("LOTO (LOCKED)", LotoBrush, LotoRowBgBrush)
                                : (isIsolated
                                    ? ("ISOLATED", WarningBrush, DefaultRowBgBrush)
                                    : ("ENERGIZED", NominalBrush, DefaultRowBgBrush))))));

            string actionLabel = pendingBreakerTarget.HasValue
                ? (pendingBreakerTarget.Value ? "Closing..." : "Opening...")
                : (a.BreakerClosed ? "Isolate / Open" : "Restore / Close");
            bool canToggleBreaker = (!isStationBlackout || canLocalBessBlackStartClose || canLocalGenBlackStartClose || (canLocalSubGridEnergize && !a.BreakerClosed))
                && !pendingBreakerTarget.HasValue
                && !pendingLotoTarget.HasValue
                && (a.BreakerClosed || (!isLoto && !a.Faulted && !a.EmergencyLockout && !a.FireActive));

            string lotoBtnLabel = pendingLotoTarget.HasValue
                ? (pendingLotoTarget.Value ? "Engaging LOTO..." : "Removing LOTO...")
                : (isLoto ? "Remove LOTO" : "Engage LOTO");
            bool canToggleLoto = !pendingLotoTarget.HasValue
                && !pendingBreakerTarget.HasValue
                && (isLoto || (isIsolated && !isGenRunning));

            // Exception-only outer row border: neutral dark slate when nominal (ENERGIZED); colored only for LOTO / Isolated Warning / Fault / Fire
            Brush rowBorderBrush = (a.FireActive || a.Faulted || a.EmergencyLockout)
                ? CriticalBrush
                : (isLoto
                    ? LotoBrush
                    : (isIsolated ? WarningBrush : NeutralRowBorderBrush));

            string breakerTag = (pendingBreakerTarget ?? !a.BreakerClosed)
                ? "ACTION_BTN:SWITCHYARD:BREAKER:CLOSE"
                : "ACTION_BTN:SWITCHYARD:BREAKER:OPEN";
            ActionButtonLifecycleState breakerActionState = breakerRejected
                ? ActionButtonLifecycleState.REJECTED
                : ResolveSwitchyardActionState(breakerTag, a.AssetId, pendingBreakerTarget.HasValue);

            string lotoTag = (pendingLotoTarget ?? !isLoto)
                ? "ACTION_BTN:SWITCHYARD:LOTO:ON"
                : "ACTION_BTN:SWITCHYARD:LOTO:OFF";
            ActionButtonLifecycleState lotoActionState = lotoRejected
                ? ActionButtonLifecycleState.REJECTED
                : ResolveSwitchyardActionState(lotoTag, a.AssetId, pendingLotoTarget.HasValue);

            nextFeeders.Add(new DynamicFeederBreakerItem(
                AssetId: a.AssetId,
                DisplayName: a.DisplayName,
                VoltageClass: a.VoltageClass,
                ScopeDisplay: a.LinkedFeederOrScope,
                StatusBadge: badge,
                ActionLabel: actionLabel,
                CanToggleBreaker: canToggleBreaker,
                LotoButtonLabel: lotoBtnLabel,
                CanToggleLoto: canToggleLoto,
                StatusBrush: brush,
                RowBackgroundBrush: rowBg,
                RowBorderBrush: rowBorderBrush,
                BreakerButtonVisualState: ActionButtonDispatch.ToLegacy(breakerActionState),
                LotoButtonVisualState: ActionButtonDispatch.ToLegacy(lotoActionState),
                BreakerActionState: breakerActionState,
                LotoActionState: lotoActionState));
        }
        SyncInPlace(Feeders, nextFeeders);

        // Commissioned BESS Racks (BES-101..BES-1XX) with individual capacity, temp, converter temps, health & cycles
        var racks = tel.SafeRacks;
        var nextRacks = new List<BessRackDetailItem>(racks.Count);
        foreach (var r in racks)
        {
            var (rBadge, rBrush, rBorder) = r.IsEolIsolated
                ? ("EOL ISOLATED", CriticalBrush, CriticalBrush)
                : (r.CellHealthPct <= BessRackTelemetry.CellHealthWarningThresholdPct
                    ? ("LOW HEALTH", WarningBrush, WarningBrush)
                    : ("ONLINE", NominalBrush, NeutralRowBorderBrush));
            nextRacks.Add(new BessRackDetailItem(
                RackId: r.RackId,
                StatusBadge: rBadge,
                StatusBrush: rBrush,
                RowBorderBrush: rBorder,
                CapacityLine: $"{r.NominalPowerMw:F2} MW  •  Stored: {r.StoredEnergyKwh:N0} / {r.EffectiveCapacityKwh:N0} kWh usable ({r.RackSocPct:F1}% SoC; Nominal {r.NominalCapacityKwh:N0} kWh)",
                ElectricalThermalLine: $"Volt: {r.RackVoltageV:F1} V  •  Chg: {r.ChargeCurrentA:F0} A  •  Dis: {r.DischargeCurrentA:F0} A  •  Rack: {r.RackTempC:F1} °C  •  DC/AC Inv: {r.DcAcInverterTempC:F1} °C  •  AC/DC Chgr: {r.AcDcChargerTempC:F1} °C",
                HealthCycleLine: $"Cell Health: {r.CellHealthPct:F1}%  •  Cycles: {r.EquivalentChargeCycles:F0} / {BessRackTelemetry.FullLifeThermalCycles:F0}  •  Cell ΔV: {r.DeltaCellMv:F1} mV  •  Coolant: {r.CoolantFlowPct:F0}%"));
        }
        SyncInPlace(Racks, nextRacks);
        BessRacksEmptyVisibility = nextRacks.Count == 0 ? Visibility.Visible : Visibility.Collapsed;

        // Rigid 4-Tier OT/SCADA "COMPONENTS DETAIL, PLCs, RTUs" list (includes dynamic BES-10N-IO-CELL for every commissioned rack)
        var healthMap = snapshot.SystemHealth.ToDictionary(static h => h.ModuleId, StringComparer.OrdinalIgnoreCase);
        var activeControllers = ControllerModuleCatalog.BuildPlantModules(tel.SafeRacks);
        var nextControllers = new List<PlantControllerDetailItem>(activeControllers.Count);
        foreach (var mod in activeControllers)
        {
            var state = healthMap.TryGetValue(mod.SupervisionModuleId, out var rec)
                ? rec.HealthState
                : SupervisionHealthState.ONLINE;
            Brush stateBrush = state == SupervisionHealthState.ONLINE
                ? NominalBrush
                : (state == SupervisionHealthState.DEGRADED ? WarningBrush : CriticalBrush);
            string detail = mod.ComponentKey switch
            {
                "bess-bank" => $"SoC {plant.BessSocPct:F1}% | SoH {plant.BessSohPct:F1}% | Bank {tel.BessBankDcVoltageV:F0} V / {tel.BessBankDcCurrentA:F0} A",
                "bess-racks" => $"Peak Rack Temp {plant.BessRackTempC:F1} °C (Avg {plant.SystemAvgTempC:F1} °C) | HVAC {(plant.BessHvacFaulted ? "FAULTED" : "OK")}",
                "bess-pcs" => $"Mode {plant.BessPcsMode} | IGBT {tel.BessPcsIgbtTempC:F1} °C | Rated {plant.BessRatedPowerMw:F1} MW",
                "bess-safety" => $"Off-Gas {tel.BessOffGasPpm:F1} ppm | IMD {tel.BessInsulationMohm:F0} MΩ | Thermal Cam {tel.BessThermalCamMaxTempC:F1} °C",
                "substation-xfmr" => $"Top-Oil {tel.MainXfmrTopOilTempC:F1} °C | DGA H₂ {tel.MainXfmrDgaH2Ppm:F1} ppm | Buchholz {(tel.MainXfmrBuchholzNormal ? "OK" : "TRIP")}",
                "substation-poi" => plant.PoiImportMw > 0.05
                    ? $"Import {plant.PoiImportMw:F2} MW (BESS) | SF₆ {tel.PoiBreakerSf6PressureBar:F2} bar | Sync ΔHz {tel.PoiSyncDeltaHz:F2}"
                    : $"Export {plant.PoiExportMw:F2} MW | SF₆ {tel.PoiBreakerSf6PressureBar:F2} bar | Sync ΔHz {tel.PoiSyncDeltaHz:F2}",
                "station-aux" => $"Aux {plant.AuxBusSource} | 125V DC {tel.StationDcBusVoltageV:F1} V | PTP {tel.PtpSyncOffsetNs:F0} ns",
                "diesel-gen" => $"Diesel {plant.DieselFuelReservePct:F1}% ({(tel.DieselRunState == 1 ? $"{tel.DieselActivePowerKw:F0} kW, {tel.DieselRpm:F0} RPM" : "OFF")}, {tel.DieselTempC:F0}°C, Batt {plant.DieselStarterBatteryVoltageV:F1} V, {plant.DieselTotalRuntimeHours:F1}h)",
                _ => $"Host Asset {mod.HostEntityId} | Live Supervised {mod.Kind}"
            };

            nextControllers.Add(new PlantControllerDetailItem(
                ControllerModuleId: mod.ControllerModuleId,
                DisplayName: mod.DisplayName,
                HostEntityId: mod.HostEntityId,
                ComponentKey: mod.ComponentKey,
                BadgeText: $"[{mod.ControllerModuleId} • {state}]",
                BadgeBrush: stateBrush,
                DetailLine: detail));
        }
        SyncInPlace(Controllers, nextControllers);
    }

    private void SetAutoArbitrageEnabled(bool enabled)
    {
        AutoArbitrageEnabled = enabled;
        ApplyEmsRules();
    }

    private void ApplyEmsRules()
    {
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-bess-ems-{Guid.NewGuid():N}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "BES-001",
            CommandType: CommandType.SET_BESS_EMS_RULES,
            Payload: new Dictionary<string, string>
            {
                ["autoArbitrageEnabled"] = AutoArbitrageEnabled ? "true" : "false",
                ["chargeBelowUsdPerMwh"] = ChargeBelowUsdPerMwh.ToString(CultureInfo.InvariantCulture),
                ["dischargeAboveUsdPerMwh"] = DischargeAboveUsdPerMwh.ToString(CultureInfo.InvariantCulture),
                ["reserveSocFloorPct"] = ReserveSocFloorPct.ToString(CultureInfo.InvariantCulture)
            },
            ActionBtnTag: "ACTION_BTN:BESS:APPLY_EMS_RULES"));

        if (res.IsValid)
        {
            _pendingAutoArbitrage = AutoArbitrageEnabled;
            RefreshFromSnapshot(_session.CurrentSnapshot);
        }

        StatusMessage = res.IsValid
            ? $"EMS Auto-Arbitrage rules queued ({(AutoArbitrageEnabled ? "ENABLED" : "DISABLED")}: Charge <= ${ChargeBelowUsdPerMwh:F0}, Discharge >= ${DischargeAboveUsdPerMwh:F0}, Floor {ReserveSocFloorPct:F0}%)."
            : (res.RejectionReason ?? "EMS rules rejected.");
        StatusBrush = res.IsValid ? NominalBrush : WarningBrush;
    }

    private void SetEconomicCurtailmentEnabled(bool enabled)
    {
        EconomicCurtailmentEnabled = enabled;
        ApplyEconomicCurtailmentRule();
    }

    private void ApplyEconomicCurtailmentRule()
    {
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-econ-curt-{Guid.NewGuid():N}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_ECONOMIC_CURTAILMENT_RULE,
            Payload: new Dictionary<string, string>
            {
                ["enabled"] = EconomicCurtailmentEnabled ? "true" : "false",
                ["floorUsdPerMwh"] = EconomicCurtailmentFloorUsdPerMwh.ToString(CultureInfo.InvariantCulture)
            }));

        if (res.IsValid)
        {
            _pendingEconomicCurtailment = EconomicCurtailmentEnabled;
            RefreshFromSnapshot(_session.CurrentSnapshot);
            _pendingCurtailmentNote = EconomicCurtailmentEnabled
                ? $"PENDING → Economic Curtailment ENABLED (Floor ${EconomicCurtailmentFloorUsdPerMwh:F0}/MWh)"
                : "PENDING → Economic Curtailment DISABLED";
            CurtailmentSummary = $"{_pendingCurtailmentNote}  •  Reconciling on next tick...";
            CurtailmentSummaryBrush = WarningBrush;
            StatusMessage = $"Economic Curtailment rule queued ({(EconomicCurtailmentEnabled ? $"ON <= ${EconomicCurtailmentFloorUsdPerMwh:F0}/MWh" : "OFF")}).";
            StatusBrush = NominalBrush;
        }
        else
        {
            StatusMessage = res.RejectionReason ?? "Economic Curtailment rule rejected.";
            StatusBrush = CriticalBrush;
        }
    }

    private void ApplyManualPoiCap(bool clear)
    {
        string payloadValue = "CLEAR";
        if (!clear)
        {
            if (!double.TryParse(ManualPoiCapText, NumberStyles.Float, CultureInfo.InvariantCulture, out double parsedCap) || parsedCap < 0.0)
            {
                StatusMessage = "Enter a valid non-negative Manual POI Cap in MW (or click Clear Cap).";
                StatusBrush = WarningBrush;
                return;
            }
            payloadValue = Math.Round(parsedCap, 2).ToString(CultureInfo.InvariantCulture);
        }
        else
        {
            ManualPoiCapText = string.Empty;
        }

        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-manual-poi-{Guid.NewGuid():N}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_MANUAL_POI_CAP,
            Payload: new Dictionary<string, string> { ["capMw"] = payloadValue },
            ActionBtnTag: clear ? "ACTION_BTN:GRID:POI_CAP:CLEAR" : "ACTION_BTN:GRID:POI_CAP:SET"));

        if (res.IsValid)
        {
            _pendingCurtailmentNote = clear
                ? "PENDING → Clearing Manual POI Export Cap"
                : $"PENDING → Manual POI Export Cap {payloadValue} MW";
            CurtailmentSummary = $"{_pendingCurtailmentNote}  •  Reconciling on next tick...";
            CurtailmentSummaryBrush = WarningBrush;
            StatusMessage = clear
                ? "Manual POI Export Cap cleared (reconciles on next tick)."
                : $"Manual POI Export Cap set to {payloadValue} MW (reconciles on next tick).";
            StatusBrush = NominalBrush;
        }
        else
        {
            StatusMessage = res.RejectionReason ?? "Manual POI Cap rejected.";
            StatusBrush = CriticalBrush;
        }
    }

    private void SetAutoPlantBalanceMode()
    {
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-bess-auto-{Guid.NewGuid():N}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "BES-001",
            CommandType: CommandType.SET_BESS_PCS_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = BessPcsMode.AUTO_PLANT_BALANCE.ToString() }));

        if (res.IsValid)
        {
            _pendingAutoBalance = true;
            RefreshFromSnapshot(_session.CurrentSnapshot);
        }

        StatusMessage = res.IsValid
            ? "BESS PCS switched to AUTO_PLANT_BALANCE (auto charges on excess <95% SoC, discharges on demand deficit when path is healthy)."
            : (res.RejectionReason ?? "Mode switch rejected.");
        StatusBrush = res.IsValid ? NominalBrush : WarningBrush;
    }

    private void SetAuxBusSource(string? sourceName)
    {
        if (string.IsNullOrWhiteSpace(sourceName)) return;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-aux-src-{Guid.NewGuid():N}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_AUX_BLACK_START_SOURCE,
            Payload: new Dictionary<string, string> { ["source"] = sourceName }));

        if (res.IsValid)
        {
            _pendingAuxLabel = sourceName;
            _pendingAuxIssuedTick = _session.CurrentSnapshot.Tick;
            StatusMessage = sourceName.ToUpperInvariant() switch
            {
                nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) => "Command queued: Backup diesel generator start and bus synchronization ordered.",
                nameof(AuxBusSource.BESS_ISLANDED_PCS) => "Command queued: Auxiliary bus transfer to BESS Islanded PCS ordered (backup diesel shutdown if running).",
                nameof(AuxBusSource.GRID_STATION_SERVICE) => "Command queued: Auxiliary bus transfer to Grid Station Service ordered (backup diesel shutdown if running).",
                _ => $"Command queued: Auxiliary bus transfer to {sourceName} ordered."
            };
            StatusBrush = WarningBrush;
            RefreshFromSnapshot(_session.CurrentSnapshot);
        }
        else
        {
            StatusMessage = res.RejectionReason ?? "Aux Bus transfer rejected.";
            StatusBrush = CriticalBrush;
        }
    }

    private void StartSequentialRampIn()
    {
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-ramp-in-{Guid.NewGuid():N}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.START_SEQUENTIAL_RAMP_IN,
            Payload: new Dictionary<string, string>()));

        if (res.IsValid)
        {
            _pendingRampIn = true;
            _pendingRampInIssuedTick = _session.CurrentSnapshot.Tick;
            StatusMessage = "Command queued: Sequential Ramp-In sent to plant switchyard.";
            StatusBrush = NominalBrush;
            RefreshFromSnapshot(_session.CurrentSnapshot);
        }
        else
        {
            StatusMessage = res.RejectionReason ?? "Sequential Ramp-In rejected.";
            StatusBrush = WarningBrush;
        }
    }

    private void ToggleFeederBreaker(string? assetId)
    {
        if (string.IsNullOrWhiteSpace(assetId) || _pendingBreakerTargets.ContainsKey(assetId) || _pendingLotoTargets.ContainsKey(assetId))
        {
            return;
        }

        var snap = _session.CurrentSnapshot;
        if (snap.PlantBessGrid.SubstationTier <= 0)
        {
            StatusMessage = "No substation commissioned yet (Tier 0). Build Tier 1 Substation in Construction... first.";
            StatusBrush = WarningBrush;
            return;
        }
        var assets = snap.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var asset = assets.FirstOrDefault(a => string.Equals(a.AssetId, assetId, StringComparison.OrdinalIgnoreCase));
        if (asset is null) return;

        var cmdType = asset.BreakerClosed ? CommandType.ISOLATE_ELECTRICAL_ASSET : CommandType.RESTORE_ELECTRICAL_ASSET;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-fdr-{assetId}-{Guid.NewGuid():N}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: assetId,
            CommandType: cmdType,
            Payload: new Dictionary<string, string>()));

        if (res.IsValid)
        {
            _pendingBreakerTargets[assetId] = (TargetClosed: !asset.BreakerClosed, IssuedTick: snap.Tick);
            RefreshFromSnapshot(snap);
        }

        StatusMessage = res.IsValid
            ? $"[{assetId}] {(asset.BreakerClosed ? "Ordered breaker OPEN / isolation (switchgear actuating)." : "Ordered breaker CLOSE / restore (switchgear actuating).")}"
            : (res.RejectionReason ?? "Breaker command rejected.");
        StatusBrush = res.IsValid ? WarningBrush : CriticalBrush;
    }

    private void ToggleElectricalLoto(string? assetId)
    {
        if (string.IsNullOrWhiteSpace(assetId) || _pendingLotoTargets.ContainsKey(assetId) || _pendingBreakerTargets.ContainsKey(assetId))
        {
            return;
        }

        var snap = _session.CurrentSnapshot;
        if (snap.PlantBessGrid.SubstationTier <= 0)
        {
            StatusMessage = "No substation commissioned yet (Tier 0). Build Tier 1 Substation in Construction... first.";
            StatusBrush = WarningBrush;
            return;
        }
        var assets = snap.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var asset = assets.FirstOrDefault(a => string.Equals(a.AssetId, assetId, StringComparison.OrdinalIgnoreCase));
        if (asset is null) return;

        bool currentlyLocked = asset.LotoLocked;
        if (!currentlyLocked && asset.BreakerClosed)
        {
            StatusMessage = $"[{assetId}] Open/isolate the breaker before engaging Electrical LOTO.";
            StatusBrush = WarningBrush;
            return;
        }

        if (currentlyLocked && ConfirmRemoveElectricalLoto is not null && !ConfirmRemoveElectricalLoto(assetId))
        {
            StatusMessage = $"[{assetId}] Electrical LOTO removal cancelled.";
            StatusBrush = WarningBrush;
            return;
        }

        var cmdType = currentlyLocked ? CommandType.REMOVE_ELECTRICAL_LOTO : CommandType.ENGAGE_ELECTRICAL_LOTO;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-loto-{assetId}-{Guid.NewGuid():N}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: assetId,
            CommandType: cmdType,
            Payload: new Dictionary<string, string>()));

        if (res.IsValid)
        {
            _pendingLotoTargets[assetId] = (TargetLocked: !currentlyLocked, IssuedTick: snap.Tick);
            RefreshFromSnapshot(snap);
        }

        StatusMessage = res.IsValid
            ? (currentlyLocked
                ? $"[{assetId}] Ordered Electrical LOTO removal on {asset.DisplayName} (awaiting confirmation)."
                : $"[{assetId}] Ordered Electrical LOTO engagement on {asset.DisplayName} (awaiting confirmation).")
            : (res.RejectionReason ?? "Electrical LOTO command rejected.");
        StatusBrush = res.IsValid ? NominalBrush : CriticalBrush;
    }

    private ActionButtonLifecycleState ResolveSwitchyardActionState(
        string actionBtnTag,
        string assetId,
        bool hasLocalPendingTarget)
    {
        var tracked = _session.ResolveStateful(actionBtnTag, assetId, isConfirmedOnSnapshot: false);
        if (tracked is ActionButtonLifecycleState.QUEUED_PAUSED or ActionButtonLifecycleState.EXECUTING)
        {
            return tracked;
        }

        return hasLocalPendingTarget
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : ActionButtonLifecycleState.IDLE;
    }

    private static void SyncInPlace<T>(ObservableCollection<T> target, IReadOnlyList<T> next)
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

    private static SolidColorBrush Freeze(Color c)
    {
        var b = new SolidColorBrush(c);
        b.Freeze();
        return b;
    }
}
