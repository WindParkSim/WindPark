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
    ActionButtonLifecycleState LotoActionState = ActionButtonLifecycleState.IDLE,
    BreakerControlPowerState ControlPowerState = BreakerControlPowerState.UNPOWERED,
    string ControlPowerLabel = "0V",
    Brush? ControlPowerLampFill = null,
    Brush? ControlPowerLampBorder = null,
    string ControlPowerToolTip = "",
    string ControllerModuleId = "",
    string ControllerStatusText = "",
    Brush? ControllerStatusBrush = null,
    string SensorHostEntityId = "",
    string SensorComponentKey = "",
    bool SupportsUnitMode = false,
    Visibility UnitModeVisibility = Visibility.Collapsed,
    ActionButtonLifecycleState ModeIdleActionState = ActionButtonLifecycleState.IDLE,
    ActionButtonLifecycleState ModeAutoActionState = ActionButtonLifecycleState.IDLE,
    ActionButtonLifecycleState ModeStartActionState = ActionButtonLifecycleState.IDLE,
    bool CanCommandUnitMode = false,
    bool IsHighlighted = false);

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
/// Headless-testable ViewModel for BessGridControlWindow (Switchyard &amp; Aux Power Console)
/// and BessControlsWindow (dedicated BESS Energy Storage &amp; Arbitrage Console).
/// </summary>
public sealed partial class BessGridControlViewModel : ObservableBase
{
    private static readonly Brush NominalBrush = Freeze(Color.FromRgb(45, 212, 191));
    private static readonly Brush WarningBrush = Freeze(Color.FromRgb(245, 158, 11));
    private static readonly Brush CriticalBrush = Freeze(Color.FromRgb(244, 63, 94));
    private static readonly Brush InfoBrush = Freeze(Color.FromRgb(56, 189, 248));
    private static readonly Brush LotoBrush = Freeze(Color.FromRgb(156, 163, 175));
    private static readonly Brush MutedBrush = Freeze(Color.FromRgb(139, 158, 176));
    private static readonly Brush BrightTextBrush = Freeze(Color.FromRgb(248, 250, 252));
    private static readonly Brush LotoRowBgBrush = Freeze(Color.FromRgb(23, 27, 33));
    private static readonly Brush FaultRowBgBrush = Freeze(Color.FromRgb(33, 19, 23));
    private static readonly Brush WarnRowBgBrush = Freeze(Color.FromRgb(30, 26, 18));
    private static readonly Brush DefaultRowBgBrush = Freeze(Color.FromRgb(15, 23, 34));
    private static readonly Brush NeutralRowBorderBrush = Freeze(Color.FromRgb(38, 52, 69));
    private static readonly Brush LampOffFillBrush = Freeze(Color.FromRgb(35, 48, 64));
    private static readonly Brush LampOffBorderBrush = Freeze(Color.FromRgb(75, 99, 126));
    private static readonly Brush LampOnBorderBrush = Freeze(Color.FromRgb(153, 246, 228));
    private static readonly Brush LampFaultBorderBrush = Freeze(Color.FromRgb(253, 230, 138));
    private static readonly Brush HighlightBorderBrush = Freeze(Color.FromRgb(56, 189, 248));

    private readonly ISimulationSessionHost _session;
    private readonly Dictionary<string, (bool TargetClosed, long IssuedTick)> _pendingBreakerTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (bool TargetLocked, long IssuedTick)> _pendingLotoTargets = new(StringComparer.OrdinalIgnoreCase);
    private readonly Dictionary<string, (AuxUnitOperatingMode TargetMode, long IssuedTick)> _pendingUnitModes = new(StringComparer.OrdinalIgnoreCase);
    private (AtsTransferMode TargetMode, long IssuedTick)? _pendingAtsMode;

    private bool _autoArbitrageEnabled;
    private bool? _pendingAutoArbitrage;
    private double _chargeBelowUsdPerMwh;
    private double _dischargeAboveUsdPerMwh;
    private double _reserveSocFloorPct;
    private string _bessSizingSummary = string.Empty;
    private string _bessTierCapSummary = string.Empty;
    private string _statusMessage = "Switchyard, auxiliary power transfer, sensor-verified breaker control power & 2-step Electrical LOTO ready.";
    private Brush _statusBrush = NominalBrush;
    private string? _pendingAuxLabel;
    private long _pendingAuxIssuedTick = -1;
    private bool _pendingAutoBalance;
    private bool _pendingRampIn;
    private long _pendingRampInIssuedTick = -1;
    private bool _canEnableAutoPlantBalance = true;
    private bool _canOperateSubstationAux = true;
    private bool _canOperateAts = true;
    private bool _canRunSequentialRampIn = true;
    private string? _highlightedAssetId;
    private Visibility _switchyardEmptyVisibility = Visibility.Collapsed;
    private string _switchyardEmptyTitle = string.Empty;
    private string _switchyardEmptyMessage = string.Empty;
    private Visibility _bessRacksEmptyVisibility = Visibility.Collapsed;
    private Visibility _bessControllersEmptyVisibility = Visibility.Collapsed;
    private Visibility _bessIsolationBannerVisibility = Visibility.Collapsed;
    private string _bessIsolationBannerText = string.Empty;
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

        ApplyEmsRulesCommand = new RelayCommand(_ => ApplyEmsRules());
        SetAutoArbitrageEnabledCommand = new RelayCommand(p => SetAutoArbitrageEnabled(string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase)));
        SetAutoPlantBalanceCommand = new RelayCommand(_ => SetAutoPlantBalanceMode());
        SetAuxBusSourceCommand = new RelayCommand(p => SetAuxBusSource(p?.ToString()));
        SetAtsTransferModeCommand = new RelayCommand(p => SetAtsTransferMode(p?.ToString()));
        SetAuxUnitModeCommand = new RelayCommand(p => SetAuxUnitMode(p?.ToString()));
        StartSequentialRampInCommand = new RelayCommand(_ => StartSequentialRampIn());
        ToggleFeederBreakerCommand = new RelayCommand(p => ToggleFeederBreaker(p?.ToString()));
        ToggleElectricalLotoCommand = new RelayCommand(p => ToggleElectricalLoto(p?.ToString()));

        RefreshFromSnapshot(session.CurrentSnapshot);
    }

    public Func<string, bool>? ConfirmRemoveElectricalLoto { get; set; }

    public ObservableCollection<DynamicFeederBreakerItem> Feeders { get; } = new();
    public ObservableCollection<BessRackDetailItem> Racks { get; } = new();
    public ObservableCollection<PlantControllerDetailItem> Controllers { get; } = new();
    public ObservableCollection<PlantControllerDetailItem> BessControllers { get; } = new();

    public ICommand ApplyEmsRulesCommand { get; }
    public ICommand SetAutoArbitrageEnabledCommand { get; }
    public ICommand SetAutoPlantBalanceCommand { get; }
    public ICommand SetAuxBusSourceCommand { get; }
    public ICommand SetAtsTransferModeCommand { get; }
    public ICommand SetAuxUnitModeCommand { get; }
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

    // BESS sub-window hero KPI tiles & isolation banner
    public string BessHeroCapacityValue { get; private set; } = "0.0 MW / 0.0 MWh";
    public string BessHeroCapacitySub { get; private set; } = "Build in Construction...";
    public string BessHeroSocValue { get; private set; } = "---";
    public string BessHeroSocSub { get; private set; } = "Floor 20% • 89% RTE";
    public Brush BessHeroSocBorderBrush { get; private set; } = NeutralRowBorderBrush;
    public string BessHeroModeValue { get; private set; } = "OFFLINE";
    public string BessHeroModeSub { get; private set; } = "Spot LMP $0.00/MWh";
    public string BessHeroThermalValue { get; private set; } = "---";
    public string BessHeroThermalSub { get; private set; } = "Off-Gas 0.0 ppm • HVAC OK";
    public Brush BessHeroThermalValueBrush { get; private set; } = BrightTextBrush;
    public Brush BessHeroThermalBorderBrush { get; private set; } = NeutralRowBorderBrush;
    public string BessHeaderStatusPillText { get; private set; } = "UNBUILT";
    public Brush BessHeaderStatusPillForeground { get; private set; } = MutedBrush;
    public Brush BessHeaderStatusPillBorder { get; private set; } = NeutralRowBorderBrush;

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

    public bool CanOperateAts
    {
        get => _canOperateAts;
        private set => SetProperty(ref _canOperateAts, value);
    }

    public bool CanRunSequentialRampIn
    {
        get => _canRunSequentialRampIn;
        private set => SetProperty(ref _canRunSequentialRampIn, value);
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

    public Visibility BessControllersEmptyVisibility
    {
        get => _bessControllersEmptyVisibility;
        private set => SetProperty(ref _bessControllersEmptyVisibility, value);
    }

    public Visibility BessIsolationBannerVisibility
    {
        get => _bessIsolationBannerVisibility;
        private set => SetProperty(ref _bessIsolationBannerVisibility, value);
    }

    public string BessIsolationBannerText
    {
        get => _bessIsolationBannerText;
        private set => SetProperty(ref _bessIsolationBannerText, value);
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
    public ActionButtonLifecycleState AuxGridActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState AuxDieselActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState AuxBessActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState RampInActionState { get; private set; } = ActionButtonLifecycleState.IDLE;

    public ScadaButtonVisualState AutoArbitrageEnableVisualState => ActionButtonDispatch.ToLegacy(AutoArbitrageEnableActionState);
    public ScadaButtonVisualState AutoArbitrageDisableVisualState => ActionButtonDispatch.ToLegacy(AutoArbitrageDisableActionState);
    public ScadaButtonVisualState AutoPlantBalanceVisualState => ActionButtonDispatch.ToLegacy(AutoPlantBalanceActionState);
    public ScadaButtonVisualState AuxGridVisualState => ActionButtonDispatch.ToLegacy(AuxGridActionState);
    public ScadaButtonVisualState AuxDieselVisualState => ActionButtonDispatch.ToLegacy(AuxDieselActionState);
    public ScadaButtonVisualState AuxBessVisualState => ActionButtonDispatch.ToLegacy(AuxBessActionState);
    public ScadaButtonVisualState RampInVisualState => ActionButtonDispatch.ToLegacy(RampInActionState);

    public void HighlightAsset(string? assetId)
    {
        _highlightedAssetId = string.IsNullOrWhiteSpace(assetId) ? null : assetId.Trim();
        for (int i = 0; i < Feeders.Count; i++)
        {
            var cur = Feeders[i];
            bool match = _highlightedAssetId is not null
                && string.Equals(cur.AssetId, _highlightedAssetId, StringComparison.OrdinalIgnoreCase);
            if (cur.IsHighlighted != match)
            {
                Feeders[i] = cur with { IsHighlighted = match };
            }
        }
    }

    public void RefreshFromSnapshot(ScadaSnapshot snapshot)
    {
        _session.ActionButtons.ReconcileSnapshot(snapshot, suppressEvent: true);
        var plant = snapshot.PlantBessGrid;
        var tel = plant.SafeSubstationTelemetry;
        var healthMap = snapshot.SystemHealth.ToDictionary(static h => h.ModuleId, h => h.HealthState, StringComparer.OrdinalIgnoreCase);

        if (_pendingAutoArbitrage.HasValue && plant.SafeEmsRules.AutoArbitrageEnabled == _pendingAutoArbitrage.Value)
        {
            _pendingAutoArbitrage = null;
        }
        if (_pendingAutoBalance && (plant.BessPcsMode == BessPcsMode.AUTO_PLANT_BALANCE || plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS))
        {
            _pendingAutoBalance = false;
        }

        bool hasSubstation = plant.SubstationTier >= 1;
        bool hasBess = plant.BessCapacityMwh > 0.01 && plant.BessRatedPowerMw > 0.01;
        CanOperateSubstationAux = hasSubstation || plant.IsAtsBuilt;
        CanOperateAts = plant.IsAtsBuilt;
        CanRunSequentialRampIn = hasSubstation;
        CanEnableAutoPlantBalance = hasSubstation
            && hasBess
            && !plant.PlantEmergencyActive
            && plant.AuxBusSource is not (AuxBusSource.BESS_ISLANDED_PCS or AuxBusSource.DE_ENERGIZED);

        var pausedOrExec = _session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING;
        bool actualAutoArb = plant.SafeEmsRules.AutoArbitrageEnabled;
        bool effAutoArb = _pendingAutoArbitrage ?? actualAutoArb;
        bool autoArbExec = _pendingAutoArbitrage.HasValue && _pendingAutoArbitrage.Value != actualAutoArb;
        AutoArbitrageEnableActionState = effAutoArb ? (autoArbExec ? pausedOrExec : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        AutoArbitrageDisableActionState = !effAutoArb ? (autoArbExec ? pausedOrExec : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;
        ApplyEmsRulesActionState = _session.ResolveOneShot("ACTION_BTN:BESS:APPLY_EMS_RULES", "BES-001", false);
        AutoPlantBalanceActionState = _pendingAutoBalance
            ? pausedOrExec
            : _session.ResolveStateful("ACTION_BTN:BESS:PCS_MODE:AUTO_PLANT_BALANCE", "BES-001", plant.BessPcsMode == BessPcsMode.AUTO_PLANT_BALANCE);

        RefreshBlackStartAndAtsStates(snapshot, plant, tel, pausedOrExec);
        RefreshBessSummariesAndHeroTiles(snapshot, plant, tel, hasBess);
        RefreshSwitchyardHeroAndRows(snapshot, plant, tel, healthMap, hasSubstation, hasBess, pausedOrExec);
        RefreshRacksAndControllers(plant, tel, healthMap, hasSubstation, hasBess);

        OnPropertyChanged(nameof(BessHeadlineSummary));
        OnPropertyChanged(nameof(BessThermalSafetySummary));
        OnPropertyChanged(nameof(BessThermalBrush));
        OnPropertyChanged(nameof(BlackStartSummary));
        OnPropertyChanged(nameof(BlackStartBrush));
        OnPropertyChanged(nameof(RampInButtonLabel));
        OnPropertyChanged(nameof(BessHeroCapacityValue));
        OnPropertyChanged(nameof(BessHeroCapacitySub));
        OnPropertyChanged(nameof(BessHeroSocValue));
        OnPropertyChanged(nameof(BessHeroSocSub));
        OnPropertyChanged(nameof(BessHeroSocBorderBrush));
        OnPropertyChanged(nameof(BessHeroModeValue));
        OnPropertyChanged(nameof(BessHeroModeSub));
        OnPropertyChanged(nameof(BessHeroThermalValue));
        OnPropertyChanged(nameof(BessHeroThermalSub));
        OnPropertyChanged(nameof(BessHeroThermalValueBrush));
        OnPropertyChanged(nameof(BessHeroThermalBorderBrush));
        OnPropertyChanged(nameof(BessHeaderStatusPillText));
        OnPropertyChanged(nameof(BessHeaderStatusPillForeground));
        OnPropertyChanged(nameof(BessHeaderStatusPillBorder));
        OnPropertyChanged(nameof(AutoArbitrageEnableActionState));
        OnPropertyChanged(nameof(AutoArbitrageDisableActionState));
        OnPropertyChanged(nameof(ApplyEmsRulesActionState));
        OnPropertyChanged(nameof(AutoPlantBalanceActionState));
        OnPropertyChanged(nameof(AuxGridActionState));
        OnPropertyChanged(nameof(AuxDieselActionState));
        OnPropertyChanged(nameof(AuxBessActionState));
        OnPropertyChanged(nameof(RampInActionState));
        OnPropertyChanged(nameof(AutoArbitrageEnableVisualState));
        OnPropertyChanged(nameof(AutoArbitrageDisableVisualState));
        OnPropertyChanged(nameof(AutoPlantBalanceVisualState));
        OnPropertyChanged(nameof(AuxGridVisualState));
        OnPropertyChanged(nameof(AuxDieselVisualState));
        OnPropertyChanged(nameof(AuxBessVisualState));
        OnPropertyChanged(nameof(RampInVisualState));
        NotifySwitchyardPropertiesChanged();
    }

    private void RefreshBessSummariesAndHeroTiles(
        ScadaSnapshot snapshot,
        PlantBessGridState plant,
        PlantBessSubstationTelemetry tel,
        bool hasBess)
    {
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

        // BESS sub-window 4 hero tiles
        BessHeroCapacityValue = hasBess ? $"{plant.BessRatedPowerMw:F1} MW / {plant.BessCapacityMwh:F1} MWh" : "0.0 MW / 0.0 MWh";
        BessHeroCapacitySub = hasBess ? $"{durationHours:F1}h Duration • {tel.SafeRacks.Count} Racks" : "Build in Construction...";
        BessHeroSocValue = hasBess ? $"{plant.BessSocPct:F1}% / {plant.BessSohPct:F1}%" : "---";
        BessHeroSocSub = $"Floor {plant.SafeEmsRules.ReserveSocFloorPct:F0}% • 89% RTE";
        BessHeroSocBorderBrush = hasBess && plant.BessSocPct <= 10.0 ? WarningBrush : NeutralRowBorderBrush;
        BessHeroModeValue = hasBess
            ? (plant.BessPcsMode == BessPcsMode.AUTO_PLANT_BALANCE ? "AUTO_BALANCE" : plant.BessPcsMode.ToString())
            : "OFFLINE";
        BessHeroModeSub = plant.PoiImportMw > 0.05
            ? $"Import {plant.PoiImportMw:F1} MW @ ${plant.SpotPriceUsdPerMwh:F2}"
            : $"Spot LMP ${plant.SpotPriceUsdPerMwh:F2}/MWh";
        BessHeroThermalValue = hasBess ? $"{plant.BessRackTempC:F1} °C • {(plant.BessOffGasDetected ? "OFF-GAS" : (plant.BessThermalLockoutActive ? "LOCKOUT" : (plant.BessHvacFaulted ? "HVAC FLT" : "NOMINAL")))}" : "---";
        BessHeroThermalSub = $"Off-Gas {tel.BessOffGasPpm:F1} ppm • HVAC {(plant.BessHvacFaulted ? "FAULT" : "OK")}";
        BessHeroThermalValueBrush = hasBess ? BessThermalBrush : BrightTextBrush;
        BessHeroThermalBorderBrush = (plant.BessOffGasDetected || plant.BessThermalLockoutActive)
            ? CriticalBrush
            : (plant.BessHvacFaulted || plant.BessRackTempC >= 42.0 ? WarningBrush : NeutralRowBorderBrush);

        var assets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var bes = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
        var besAux = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase));
        if (!hasBess || bes is null)
        {
            BessHeaderStatusPillText = "UNBUILT";
            BessHeaderStatusPillForeground = MutedBrush;
            BessHeaderStatusPillBorder = NeutralRowBorderBrush;
            BessIsolationBannerVisibility = Visibility.Collapsed;
            BessIsolationBannerText = string.Empty;
        }
        else if (bes.LotoLocked)
        {
            BessHeaderStatusPillText = "BES-001 LOTO";
            BessHeaderStatusPillForeground = LotoBrush;
            BessHeaderStatusPillBorder = LotoBrush;
            BessIsolationBannerVisibility = Visibility.Visible;
            string auxTxt = besAux is null ? string.Empty : $" (BES-AUX: {(besAux.LotoLocked ? "LOTO" : (besAux.BreakerClosed ? "CLOSED" : "OPEN"))})";
            BessIsolationBannerText = $"BESS ISOLATED: BES-001 is IN ELECTRICAL LOTO{auxTxt}. Charging, discharging, and black-start feed are blocked.";
        }
        else if (!bes.BreakerClosed || (besAux is { BreakerClosed: false } or { LotoLocked: true }))
        {
            BessHeaderStatusPillText = bes.BreakerClosed ? "BES-AUX ISOL" : "BES-001 OPEN";
            BessHeaderStatusPillForeground = WarningBrush;
            BessHeaderStatusPillBorder = WarningBrush;
            BessIsolationBannerVisibility = Visibility.Visible;
            string auxTxt = besAux is null ? string.Empty : $" (BES-AUX: {(besAux.LotoLocked ? "LOTO" : (besAux.BreakerClosed ? "CLOSED" : "OPEN"))})";
            BessIsolationBannerText = $"BESS ISOLATED: BES-001 is {(bes.BreakerClosed ? "CLOSED" : "OPEN")}{auxTxt}. Verify both breakers closed in Switchyard Console for full service.";
        }
        else
        {
            BessHeaderStatusPillText = "BES-001 CLOSED";
            BessHeaderStatusPillForeground = NominalBrush;
            BessHeaderStatusPillBorder = NominalBrush;
            BessIsolationBannerVisibility = Visibility.Collapsed;
            BessIsolationBannerText = string.Empty;
        }
    }

    private void RefreshRacksAndControllers(
        PlantBessGridState plant,
        PlantBessSubstationTelemetry tel,
        IReadOnlyDictionary<string, SupervisionHealthState> healthMap,
        bool hasSubstation,
        bool hasBess)
    {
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

        var activeFeederIds = (plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
            .Where(static a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase))
            .Select(static a => a.AssetId)
            .ToArray();
        var activeControllers = ControllerModuleCatalog.BuildPlantModules(
            racks,
            isSubstationBuilt: hasSubstation,
            isBessBuilt: hasBess,
            isUpsBuilt: plant.IsUpsBuilt,
            isAtsBuilt: plant.IsAtsBuilt,
            isDieselBuilt: plant.IsDieselBuilt,
            activeFeederIds: activeFeederIds);

        var nextControllers = new List<PlantControllerDetailItem>(activeControllers.Count);
        var nextBessControllers = new List<PlantControllerDetailItem>();
        foreach (var mod in activeControllers)
        {
            var state = healthMap.TryGetValue(mod.SupervisionModuleId, out var rec)
                ? rec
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
                "substation-xfmr" => $"Top-Oil {tel.MainXfmrTopOilTempC:F1} °C | DGA H2 {tel.MainXfmrDgaH2Ppm:F1} ppm | Buchholz {(tel.MainXfmrBuchholzNormal ? "OK" : "TRIP")}",
                "substation-poi" => plant.PoiImportMw > 0.05
                    ? $"Import {plant.PoiImportMw:F2} MW (BESS) | SF6 {tel.PoiBreakerSf6PressureBar:F2} bar | Sync dHz {tel.PoiSyncDeltaHz:F2}"
                    : $"Export {plant.PoiExportMw:F2} MW | SF6 {tel.PoiBreakerSf6PressureBar:F2} bar | Sync dHz {tel.PoiSyncDeltaHz:F2}",
                "station-aux" => $"Aux {plant.AuxBusSource} | 125V DC {tel.StationDcBusVoltageV:F1} V | PTP {tel.PtpSyncOffsetNs:F0} ns",
                "station-ups" => $"Mode {plant.UpsOperatingMode} | Output {plant.UpsOutputVoltageV:F1} V DC | SoC {plant.UpsChargePct:F0}%",
                "station-ats" => $"Transfer {plant.AtsTransferMode} | Bus {plant.AtsBusVoltageV:F0} V | Source {plant.AuxBusSource}",
                "diesel-gen" => $"Diesel {plant.DieselFuelReservePct:F1}% ({(tel.DieselRunState == 1 ? $"{tel.DieselActivePowerKw:F0} kW, {tel.DieselRpm:F0} RPM" : "OFF")}, {tel.DieselTempC:F0}°C, Batt {plant.DieselStarterBatteryVoltageV:F1} V, {plant.DieselTotalRuntimeHours:F1}h)",
                _ => $"Host Asset {mod.HostEntityId} | Live Supervised {mod.Kind}"
            };

            var item = new PlantControllerDetailItem(
                ControllerModuleId: mod.ControllerModuleId,
                DisplayName: mod.DisplayName,
                HostEntityId: mod.HostEntityId,
                ComponentKey: mod.ComponentKey,
                BadgeText: $"[{mod.ControllerModuleId} • {state}]",
                BadgeBrush: stateBrush,
                DetailLine: detail);
            nextControllers.Add(item);
            if (mod.HostEntityId.StartsWith("BES-", StringComparison.OrdinalIgnoreCase))
            {
                nextBessControllers.Add(item);
            }
        }
        SyncInPlace(Controllers, nextControllers);
        SyncInPlace(BessControllers, nextBessControllers);
        BessControllersEmptyVisibility = nextBessControllers.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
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
