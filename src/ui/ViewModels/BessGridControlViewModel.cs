using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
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
    bool IsHighlighted = false,
    bool IsLotoLocked = false,
    ActionButtonLifecycleState EngageLotoActionState = ActionButtonLifecycleState.IDLE,
    ActionButtonLifecycleState RemoveLotoActionState = ActionButtonLifecycleState.IDLE,
    bool CanEngageLoto = false,
    bool CanRemoveLoto = false)
{
    public Visibility LotoOverlayVisibility => IsLotoLocked ? Visibility.Visible : Visibility.Collapsed;
    public Visibility NormalBadgeVisibility => IsLotoLocked ? Visibility.Collapsed : Visibility.Visible;
}

public sealed record BessRackDetailItem(
    string RackId,
    string StatusBadge,
    Brush StatusBrush,
    Brush RowBorderBrush,
    Brush RowBackgroundBrush,
    string ControllerBadgeText,
    string HostEntityId,
    string ComponentKey,
    string RateLine,
    string EnergyLine,
    string BusAndRteLine,
    string TempLine,
    string HealthCycleLine,
    string DeltaMvLine);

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
public sealed partial class BessGridControlViewModel : ObservableBase, IDisposable
{
    private static Brush NominalBrush => ScadaThemeManager.CurrentPalette.AccentNominal;
    private static Brush WarningBrush => ScadaThemeManager.CurrentPalette.AccentWarn;
    private static Brush CriticalBrush => ScadaThemeManager.CurrentPalette.AccentCrit;
    private static Brush InfoBrush => ScadaThemeManager.CurrentPalette.AccentInfo;
    private static Brush LotoBrush => ScadaThemeManager.CurrentPalette.AccentLoto;
    private static Brush MutedBrush => ScadaThemeManager.CurrentPalette.TextMuted;
    private static Brush BrightTextBrush => ScadaThemeManager.CurrentPalette.TextPrimary;
    private static Brush LotoRowBgBrush => ScadaThemeManager.CurrentPalette.AccentLotoBg;
    private static Brush FaultRowBgBrush => ScadaThemeManager.CurrentPalette.AccentCritBg;
    private static Brush WarnRowBgBrush => ScadaThemeManager.CurrentPalette.AccentWarnBg;
    private static Brush DefaultRowBgBrush => ScadaThemeManager.CurrentPalette.BgWell;
    private static Brush NeutralRowBorderBrush => ScadaThemeManager.CurrentPalette.BorderMinor;
    private static readonly Brush LampOffFillBrush = FreezeIec(0x13, 0x3A, 0x24);
    private static readonly Brush LampOffBorderBrush = FreezeIec(0x21, 0x5B, 0x3A);
    private static readonly Brush LampOnFillBrush = FreezeIec(0x22, 0xC5, 0x5E);
    private static readonly Brush LampOnBorderBrush = FreezeIec(0x4A, 0xDE, 0x80);
    private static readonly Brush LampFaultFillBrush = FreezeIec(0xFA, 0xCC, 0x15);
    private static readonly Brush LampFaultBorderBrush = FreezeIec(0xFE, 0xF0, 0x8A);
    private static Brush HighlightBorderBrush => ScadaThemeManager.CurrentPalette.AccentInfo;

    private static SolidColorBrush FreezeIec(byte r, byte g, byte b)
    {
        var br = new SolidColorBrush(Color.FromRgb(r, g, b));
        br.Freeze();
        return br;
    }

    private readonly ISimulationSessionHost _session;
    private readonly Dispatcher? _ownerDispatcher;
    private bool _isCleanedUp;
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
        EngageElectricalLotoCommand = new RelayCommand(p => SetElectricalLoto(p?.ToString(), targetLocked: true));
        RemoveElectricalLotoCommand = new RelayCommand(p => SetElectricalLoto(p?.ToString(), targetLocked: false));
        InitializeThermalAndModeControls(plant);
        _ownerDispatcher = UiDispatcher.CaptureOwner();
        _session.ActionButtons.StatesChanged += OnActionButtonsStatesChanged;

        RefreshFromSnapshot(session.CurrentSnapshot);
    }

    public void Dispose() => Cleanup();

    public void Cleanup()
    {
        _isCleanedUp = true;
        _session.ActionButtons.StatesChanged -= OnActionButtonsStatesChanged;
    }

    private void OnActionButtonsStatesChanged() =>
        UiDispatcher.Marshal(_ownerDispatcher, () =>
        {
            if (!_isCleanedUp)
            {
                RefreshFromSnapshot(_session.CurrentSnapshot);
            }
        });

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
    public ICommand EngageElectricalLotoCommand { get; }
    public ICommand RemoveElectricalLotoCommand { get; }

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
        var sensorMap = BuildSensorHealthMap(plant.SensorHealth);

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
        RefreshExpandedBessStates(snapshot, plant, tel, hasBess, pausedOrExec, healthMap, sensorMap);
        RefreshSwitchyardHeroAndRows(snapshot, plant, tel, healthMap, hasSubstation, hasBess, pausedOrExec);
        RefreshRacksAndControllers(plant, tel, healthMap, sensorMap, hasSubstation, hasBess);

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

        NotifyExpandedBessPropertiesChanged();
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
            : (plant.BessHvacFaulted || plant.BessRackTempC >= PlantAndBessSensorDescriptors.BessRackTempWarningC ? WarningBrush : NominalBrush);

        // BESS sub-window 4 hero tiles
        BessHeroCapacityValue = hasBess ? $"{plant.BessRatedPowerMw:F1} MW / {plant.BessCapacityMwh:F1} MWh" : "0.0 MW / 0.0 MWh";
        BessHeroCapacitySub = hasBess ? $"{durationHours:F1}h Duration • {tel.SafeRacks.Count} Racks" : "Build in Construction...";
        BessHeroSocValue = hasBess ? $"{plant.BessSocPct:F1}% / {plant.BessSohPct:F1}%" : "---";
        BessHeroSocSub = $"Floor {plant.SafeEmsRules.ReserveSocFloorPct:F0}% • 89% RTE";
        BessHeroSocBorderBrush = NeutralRowBorderBrush; // ui-style-guide §4.2: neutral hero tile borders (alerts live in SCADA Alarms / status bar)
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
            : (plant.BessHvacFaulted || plant.BessRackTempC >= PlantAndBessSensorDescriptors.BessRackTempWarningC ? WarningBrush : NeutralRowBorderBrush);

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

    private static Dictionary<string, SensorHealthRecord> BuildSensorHealthMap(IReadOnlyList<SensorHealthRecord>? sensors)
    {
        var map = new Dictionary<string, SensorHealthRecord>(sensors?.Count ?? 0, StringComparer.OrdinalIgnoreCase);
        if (sensors is not null)
        {
            for (int i = 0; i < sensors.Count; i++)
            {
                var rec = sensors[i];
                if (!string.IsNullOrWhiteSpace(rec.SensorId))
                {
                    map[rec.SensorId] = rec;
                }
            }
        }
        return map;
    }

    private static bool IsControllerDown(string controllerId, IReadOnlyDictionary<string, SupervisionHealthState> healthMap) =>
        healthMap.TryGetValue(controllerId, out var state)
        && state is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT;

    private static bool IsPlantSensorUnavailable(
        string sensorId,
        string controllerId,
        IReadOnlyDictionary<string, SensorHealthRecord> sensorMap,
        IReadOnlyDictionary<string, SupervisionHealthState> healthMap)
    {
        if (IsControllerDown(controllerId, healthMap))
        {
            return true;
        }
        if (sensorMap.TryGetValue(sensorId, out var rec))
        {
            return rec.HardwareFaultActive
                || rec.SoftGlitchActive
                || rec.RebootTicksRemaining > 0
                || rec.HealthPct <= 0.0;
        }
        return false;
    }

    private void RefreshRacksAndControllers(
        PlantBessGridState plant,
        PlantBessSubstationTelemetry tel,
        IReadOnlyDictionary<string, SupervisionHealthState> healthMap,
        IReadOnlyDictionary<string, SensorHealthRecord> sensorMap,
        bool hasSubstation,
        bool hasBess)
    {
        var racks = tel.SafeRacks;
        var assets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var bes = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
        bool isBesLoto = bes is { LotoLocked: true };
        double rtePct = (plant.BessRoundTripEfficiencyRatio > 0.0 ? plant.BessRoundTripEfficiencyRatio : 0.90) * 100.0;
        double activePowerSum = Math.Max(0.01, racks.Where(static r => !r.IsEolIsolated).Sum(static r => r.NominalPowerMw));
        string loopVerb = isBesLoto ? "OFF" : plant.BessThermalLoopState.ToString();
        int activeOnlineRackCount = 0;

        var nextRacks = new List<BessRackDetailItem>(racks.Count);
        var nextThermalRacks = new List<BessRackThermalItem>(racks.Count);
        foreach (var r in racks)
        {
            string ctrlId = PlantControllerIds.BessRackCellIo(r.RackId);
            var ctrlState = healthMap.TryGetValue(ctrlId, out var rec) ? rec : SupervisionHealthState.ONLINE;
            bool rackCommsLost = ctrlState is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT;
            string ctrlBadge = rackCommsLost ? $"[{ctrlId} • COMMS LOSS]" : $"[{ctrlId} • {ctrlState}]";
            if (!r.IsEolIsolated && !rackCommsLost)
            {
                activeOnlineRackCount++;
            }

            if (rackCommsLost)
            {
                nextRacks.Add(new BessRackDetailItem(
                    RackId: r.RackId,
                    StatusBadge: "COMMS LOSS",
                    StatusBrush: CriticalBrush,
                    RowBorderBrush: CriticalBrush,
                    RowBackgroundBrush: FaultRowBgBrush,
                    ControllerBadgeText: ctrlBadge,
                    HostEntityId: r.RackId,
                    ComponentKey: "bess-racks",
                    RateLine: "--- MW • --- A",
                    EnergyLine: $"--- / {r.NominalCapacityKwh:N0} kWh (--- SoC)",
                    BusAndRteLine: "Bus: --- V DC • Live RTE: ---",
                    TempLine: "Temp: --- °C",
                    HealthCycleLine: "Cell Health --- • Cycles ---",
                    DeltaMvLine: "Cell ΔV: --- mV"));

                nextThermalRacks.Add(new BessRackThermalItem(
                    RackId: r.RackId,
                    StatusBadge: "COMMS LOSS",
                    StatusBrush: CriticalBrush,
                    RowBorderBrush: CriticalBrush,
                    RowBackgroundBrush: FaultRowBgBrush,
                    ControllerBadgeText: ctrlBadge,
                    HostEntityId: r.RackId,
                    ComponentKey: "bess-racks",
                    RackTempText: "---",
                    RackTempBrush: CriticalBrush,
                    PeakMinText: "--- / ---",
                    RiseDeltaText: "---",
                    LoopStatusText: "---",
                    InverterTempText: "---",
                    ChargerTempText: "---"));
                continue;
            }

            double share = r.IsEolIsolated ? 0.0 : r.NominalPowerMw / activePowerSum;
            double rackNetMw = isBesLoto ? 0.0 : plant.BessNetPowerMw * share;

            bool chgAmpDown = IsPlantSensorUnavailable(BessRackSensorIds.For(r.RackId).ChgA, ctrlId, sensorMap, healthMap);
            bool disAmpDown = IsPlantSensorUnavailable(BessRackSensorIds.For(r.RackId).DisA, ctrlId, sensorMap, healthMap);
            bool storedDown = IsPlantSensorUnavailable(BessRackSensorIds.For(r.RackId).Stored, ctrlId, sensorMap, healthMap);
            bool capDown = IsPlantSensorUnavailable(BessRackSensorIds.For(r.RackId).Cap, ctrlId, sensorMap, healthMap);
            bool voltDown = IsPlantSensorUnavailable(BessRackSensorIds.For(r.RackId).Volt, ctrlId, sensorMap, healthMap);
            bool tempDown = IsPlantSensorUnavailable(BessRackSensorIds.For(r.RackId).Temp, ctrlId, sensorMap, healthMap);
            bool hlthDown = IsPlantSensorUnavailable(BessRackSensorIds.For(r.RackId).CellHlth, ctrlId, sensorMap, healthMap);
            bool cyclesDown = IsPlantSensorUnavailable(BessRackSensorIds.For(r.RackId).Cycles, ctrlId, sensorMap, healthMap);
            bool dvDown = IsPlantSensorUnavailable(BessRackSensorIds.For(r.RackId).CellDv, ctrlId, sensorMap, healthMap);
            bool flowDown = IsPlantSensorUnavailable(BessRackSensorIds.For(r.RackId).CoolFlw, ctrlId, sensorMap, healthMap);
            bool invDown = IsPlantSensorUnavailable(BessRackSensorIds.For(r.RackId).InvTmp, ctrlId, sensorMap, healthMap);
            bool chgTempDown = IsPlantSensorUnavailable(BessRackSensorIds.For(r.RackId).ChgrTmp, ctrlId, sensorMap, healthMap);

            var (rBadge, rBrush, rBorder, rBg) = r.IsEolIsolated
                ? ("EOL ISOLATED", CriticalBrush, CriticalBrush, FaultRowBgBrush)
                : isBesLoto
                    ? ("LOTO ISOL", LotoBrush, LotoBrush, LotoRowBgBrush)
                    : plant.BessThermalAutoPaused
                        ? ("PAUSED", WarningBrush, WarningBrush, WarnRowBgBrush)
                        : plant.BessColdChargeLockoutActive
                            ? ("COLD LOCK", InfoBrush, InfoBrush, DefaultRowBgBrush)
                            : !hlthDown && r.CellHealthPct <= BessRackTelemetry.CellHealthWarningThresholdPct
                                ? ("LOW HEALTH", WarningBrush, WarningBrush, WarnRowBgBrush)
                                : plant.BessThermalLoopState == BessThermalLoopState.HEATING
                                    ? ("HEATING", InfoBrush, InfoBrush, DefaultRowBgBrush)
                                    : rackNetMw < -0.02
                                        ? (plant.BessActiveChargeSource == BessChargeSource.DIESEL_MANUAL ? "MANUAL CHG" : "CHARGING",
                                           plant.BessActiveChargeSource == BessChargeSource.GRID_IMPORT ? InfoBrush : (plant.BessActiveChargeSource == BessChargeSource.DIESEL_MANUAL ? WarningBrush : NominalBrush),
                                           NeutralRowBorderBrush, DefaultRowBgBrush)
                                        : rackNetMw > 0.02
                                            ? ("DISCHARGING", NominalBrush, NeutralRowBorderBrush, DefaultRowBgBrush)
                                            : ("ONLINE", NominalBrush, NeutralRowBorderBrush, DefaultRowBgBrush);

            string chgAmpTxt = chgAmpDown ? "--- A" : $"+{r.ChargeCurrentA:F0} A";
            string disAmpTxt = disAmpDown ? "--- A" : (rackNetMw > 0.02 ? $"-{r.DischargeCurrentA:F0} A" : "0 A");
            string rateLine = rackNetMw < -0.02
                ? $"+{Math.Abs(rackNetMw):F2} MW • {chgAmpTxt} Chg ({(disAmpDown ? "--- A" : "0 A")} Dis)"
                : rackNetMw > 0.02
                    ? $"-{rackNetMw:F2} MW • {(chgAmpDown ? "--- A" : "0 A")} Chg ({disAmpTxt} Dis)"
                    : $"0.00 MW • {(chgAmpDown ? "--- A" : "0 A")} Chg ({(disAmpDown ? "--- A" : "0 A")} Dis)";

            nextRacks.Add(new BessRackDetailItem(
                RackId: r.RackId,
                StatusBadge: rBadge,
                StatusBrush: rBrush,
                RowBorderBrush: rBorder,
                RowBackgroundBrush: rBg,
                ControllerBadgeText: ctrlBadge,
                HostEntityId: r.RackId,
                ComponentKey: "bess-racks",
                RateLine: rateLine,
                EnergyLine: storedDown || capDown
                    ? $"{(storedDown ? "---" : $"{r.StoredEnergyKwh:N0}")} / {(capDown ? "---" : $"{r.EffectiveCapacityKwh:N0}")} kWh ({(storedDown || capDown ? "---" : $"{r.RackSocPct:F1}%")} SoC • Nom {r.NominalCapacityKwh:N0})"
                    : $"{r.StoredEnergyKwh:N0} / {r.EffectiveCapacityKwh:N0} kWh ({r.RackSocPct:F1}% SoC • Nom {r.NominalCapacityKwh:N0})",
                BusAndRteLine: $"Bus: {(voltDown ? "--- V DC" : $"{r.RackVoltageV:F0} V DC")} • Live RTE: {rtePct:F1}%",
                TempLine: tempDown ? "Temp: --- °C" : $"Temp: {r.RackTempC:F1} °C",
                HealthCycleLine: hlthDown || cyclesDown
                    ? $"Cell Health {(hlthDown ? "---" : $"{r.CellHealthPct:F1}%")} • Cycles {(cyclesDown ? "---" : $"{r.EquivalentChargeCycles:F0} / {BessRackTelemetry.FullLifeThermalCycles:N0}")}"
                    : $"Cell Health {r.CellHealthPct:F1}% • Cycles {r.EquivalentChargeCycles:F0} / {BessRackTelemetry.FullLifeThermalCycles:N0}",
                DeltaMvLine: dvDown ? "Cell ΔV: --- mV" : $"Cell ΔV: {r.DeltaCellMv:F1} mV"));

            var (tBadge, tBrush, tBorder, tBg) = r.IsEolIsolated
                ? ("EOL ISOL", CriticalBrush, CriticalBrush, FaultRowBgBrush)
                : isBesLoto
                    ? ("LOTO ISOL", LotoBrush, LotoBrush, LotoRowBgBrush)
                    : plant.BessThermalAutoPaused || (!tempDown && r.MaxTempC >= plant.SafeEmsRules.ThermalAutoPauseTempC)
                        ? ("HOT / PAUSE", WarningBrush, WarningBrush, WarnRowBgBrush)
                        : plant.BessColdChargeLockoutActive
                            ? ("COLD LOCK", InfoBrush, InfoBrush, DefaultRowBgBrush)
                            : plant.BessThermalLoopState == BessThermalLoopState.HEATING
                                ? ("HEATING", InfoBrush, InfoBrush, DefaultRowBgBrush)
                                : ("NOMINAL", NominalBrush, NeutralRowBorderBrush, DefaultRowBgBrush);
            double riseC = r.RackTempC - r.RestingBaselineTempC;
            nextThermalRacks.Add(new BessRackThermalItem(
                RackId: r.RackId,
                StatusBadge: tBadge,
                StatusBrush: tBrush,
                RowBorderBrush: tBorder,
                RowBackgroundBrush: tBg,
                ControllerBadgeText: ctrlBadge,
                HostEntityId: r.RackId,
                ComponentKey: "bess-racks",
                RackTempText: tempDown ? "---" : $"{r.RackTempC:F1} °C",
                RackTempBrush: tempDown ? CriticalBrush : tBrush,
                PeakMinText: tempDown ? "--- / ---" : $"{r.MaxTempC:F1} °C / {r.MinTempC:F1} °C",
                RiseDeltaText: tempDown ? "---" : $"{(riseC >= 0 ? "+" : "")}{riseC:F1} °C vs. baseline",
                LoopStatusText: flowDown ? "---" : $"{(isBesLoto ? 0.0 : r.CoolantFlowPct):F0}% • {loopVerb}",
                InverterTempText: invDown ? "---" : $"{r.DcAcInverterTempC:F1} °C",
                ChargerTempText: chgTempDown ? "---" : $"{r.AcDcChargerTempC:F1} °C"));
        }
        SyncInPlace(Racks, nextRacks);
        SyncInPlace(ThermalRacks, nextThermalRacks);
        CommissionedRacksHeaderLabel = $"Commissioned LFP Racks ({activeOnlineRackCount} Active)";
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
            bool modCommsLost = state is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT;
            string detail = mod.ComponentKey switch
            {
                "bess-bank" => modCommsLost
                    ? "COMMS LOSS • Bank telemetry unavailable"
                    : $"SoC {(IsPlantSensorUnavailable(PlantSensorIds.BesSysSoc, mod.ControllerModuleId, sensorMap, healthMap) ? "---" : $"{plant.BessSocPct:F1}%")} | SoH {plant.BessSohPct:F1}% | Bank {(IsPlantSensorUnavailable(PlantSensorIds.BesSysVolt, mod.ControllerModuleId, sensorMap, healthMap) ? "--- V" : $"{tel.BessBankDcVoltageV:F0} V")} / {(IsPlantSensorUnavailable(PlantSensorIds.BesSysChgA, mod.ControllerModuleId, sensorMap, healthMap) || IsPlantSensorUnavailable(PlantSensorIds.BesSysDisA, mod.ControllerModuleId, sensorMap, healthMap) ? "--- A" : $"{tel.BessBankDcCurrentA:F0} A")}",
                "bess-racks" => modCommsLost
                    ? "COMMS LOSS • Rack telemetry unavailable"
                    : $"Peak Rack Temp {(IsPlantSensorUnavailable(PlantSensorIds.BesSysTemp, mod.ControllerModuleId, sensorMap, healthMap) ? "--- °C" : $"{plant.BessRackTempC:F1} °C")} (Avg {plant.SystemAvgTempC:F1} °C) | HVAC {(plant.BessHvacFaulted ? "FAULTED" : "OK")}",
                "bess-pcs" => modCommsLost
                    ? "COMMS LOSS • PCS telemetry unavailable"
                    : $"Mode {plant.BessPcsMode} | IGBT {tel.BessPcsIgbtTempC:F1} °C | Rated {plant.BessRatedPowerMw:F1} MW",
                "bess-safety" => modCommsLost
                    ? "COMMS LOSS • Safety telemetry unavailable"
                    : $"Off-Gas {(IsPlantSensorUnavailable(PlantSensorIds.BesOffgasH2, mod.ControllerModuleId, sensorMap, healthMap) ? "--- ppm" : $"{tel.BessOffGasPpm:F1} ppm")} | IMD {(IsPlantSensorUnavailable(PlantSensorIds.BesDcImd, PlantControllerIds.BesPlcPcs, sensorMap, healthMap) ? "--- MΩ" : $"{tel.BessInsulationMohm:F0} MΩ")} | Thermal Cam {(IsPlantSensorUnavailable(PlantSensorIds.BesThrmCam, mod.ControllerModuleId, sensorMap, healthMap) ? "--- °C" : $"{tel.BessThermalCamMaxTempC:F1} °C")}",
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

        // Populate pinned Master BMS PLC row + 2-column Yard Controllers Strip (Controllers tab)
        var bmsCtrl = nextBessControllers.FirstOrDefault(static c => string.Equals(c.ControllerModuleId, PlantControllerIds.BesPlcBms, StringComparison.OrdinalIgnoreCase));
        if (bmsCtrl is not null)
        {
            bool bmsDown = IsControllerDown(bmsCtrl.ControllerModuleId, healthMap);
            var onlineRacks = racks.Where(r => !IsControllerDown(PlantControllerIds.BessRackCellIo(r.RackId), healthMap)).ToList();
            bool bmsBankVDown = IsPlantSensorUnavailable(PlantSensorIds.BesSysVolt, bmsCtrl.ControllerModuleId, sensorMap, healthMap);
            bool bmsBankADown = IsPlantSensorUnavailable(PlantSensorIds.BesSysChgA, bmsCtrl.ControllerModuleId, sensorMap, healthMap)
                || IsPlantSensorUnavailable(PlantSensorIds.BesSysDisA, bmsCtrl.ControllerModuleId, sensorMap, healthMap);
            double peakTempC = onlineRacks.Count > 0 ? onlineRacks.Max(static r => r.MaxTempC) : double.NaN;
            bool bmsWarn = bmsDown || plant.BessThermalAutoPaused || plant.BessColdChargeLockoutActive || plant.BessHvacFaulted;
            var src = plant.BessActiveChargeSource;
            bool windLit = src is BessChargeSource.PLANT_WIND or BessChargeSource.WIND_AND_GRID;
            bool gridLit = src is BessChargeSource.GRID_IMPORT or BessChargeSource.WIND_AND_GRID;
            bool dieselLit = src == BessChargeSource.DIESEL_MANUAL;
            bool standbyLit = src == BessChargeSource.NONE;
            string bankVoltTxt = bmsBankVDown ? "--- V" : $"{tel.BessBankDcVoltageV:N0} V";
            string bankAmpTxt = bmsBankADown ? "--- A" : $"{tel.BessBankDcCurrentA:+#,0;-#,0;0} A";
            string peakTxt = double.IsFinite(peakTempC) ? $"{peakTempC:F1} °C" : "--- °C";
            string bmsMetrics = bmsDown
                ? "COMMS LOSS • Master BMS telemetry unavailable"
                : $"Bank DC: {bankVoltTxt} / {bankAmpTxt}  •  SoC {plant.BessSocPct:F1}% / SoH {plant.BessSohPct:F1}%  •  Live RTE: {rtePct:F1}%  •  Peak {peakTxt} (Avg {plant.SystemAvgTempC:F1} °C)  •  Band: {plant.SafeEmsRules.ReserveSocFloorPct:F0}%-{plant.SafeEmsRules.MaxAutoSocPct:F0}%";
            MasterBmsItem = new BessMasterBmsViewItem(
                ControllerModuleId: bmsCtrl.ControllerModuleId,
                DisplayName: bmsCtrl.DisplayName,
                HostEntityId: bmsCtrl.HostEntityId,
                ComponentKey: bmsCtrl.ComponentKey,
                BadgeText: bmsDown ? $"[{bmsCtrl.ControllerModuleId} • COMMS LOSS]" : (isBesLoto ? $"[{bmsCtrl.ControllerModuleId} • ONLINE]" : (bmsWarn ? $"[{bmsCtrl.ControllerModuleId} • DEGRADED]" : bmsCtrl.BadgeText)),
                BadgeBrush: bmsDown ? CriticalBrush : (isBesLoto ? LotoBrush : (bmsWarn ? WarningBrush : bmsCtrl.BadgeBrush)),
                RowBorderBrush: bmsDown ? CriticalBrush : (isBesLoto ? LotoBrush : (bmsWarn ? WarningBrush : NeutralRowBorderBrush)),
                RowBackgroundBrush: bmsDown ? FaultRowBgBrush : (isBesLoto ? LotoRowBgBrush : (bmsWarn ? WarnRowBgBrush : DefaultRowBgBrush)),
                AtsWindLit: windLit,
                AtsGridLit: gridLit,
                AtsDieselLit: dieselLit,
                AtsStandbyLit: standbyLit,
                MetricsSummary: bmsMetrics);
        }
        else
        {
            MasterBmsItem = null;
        }
        BessPcsControllerItem = nextBessControllers.FirstOrDefault(static c => string.Equals(c.ControllerModuleId, PlantControllerIds.BesPlcPcs, StringComparison.OrdinalIgnoreCase));
        BessSafetyControllerItem = nextBessControllers.FirstOrDefault(static c => string.Equals(c.ControllerModuleId, PlantControllerIds.BesRtuSafe, StringComparison.OrdinalIgnoreCase));
    }

    private void SetAutoArbitrageEnabled(bool enabled)
    {
        AutoArbitrageEnabled = enabled;
        ApplyEmsRules();
    }

    private void ApplyEmsRules(bool isThermalUpdate = false)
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
                ["reserveSocFloorPct"] = ReserveSocFloorPct.ToString(CultureInfo.InvariantCulture),
                ["maxAutoSocPct"] = MaxAutoSocPct.ToString(CultureInfo.InvariantCulture),
                ["chargeSourcePriority"] = ChargeSourcePriority.ToString(),
                ["thermalManagementEnabled"] = ThermalManagementEnabled ? "true" : "false",
                ["maxChargePowerPct"] = MaxChargePowerPct.ToString(CultureInfo.InvariantCulture),
                ["maxDischargePowerPct"] = MaxDischargePowerPct.ToString(CultureInfo.InvariantCulture),
                ["thermalAutoPauseTempC"] = ThermalAutoPauseTempC.ToString(CultureInfo.InvariantCulture),
                ["thermalLoopMode"] = ThermalLoopMode.ToString()
            },
            ActionBtnTag: "ACTION_BTN:BESS:APPLY_EMS_RULES"));

        if (res.IsValid)
        {
            _pendingAutoArbitrage = AutoArbitrageEnabled;
            RefreshFromSnapshot(_session.CurrentSnapshot);
        }

        StatusMessage = res.IsValid
            ? (isThermalUpdate
                ? $"Thermal rules updated: {(ThermalManagementEnabled ? "ON" : "OFF")} • Chg {MaxChargePowerPct:F0}% / Dis {MaxDischargePowerPct:F0}% • Pause {ThermalAutoPauseTempC:F0} °C • Loop {FormatLoopMode(ThermalLoopMode)}."
                : $"Rules updated: Arbitrage {(AutoArbitrageEnabled ? "ENABLED" : "DISABLED")} • {ChargeSourcePriority} • SoC {ReserveSocFloorPct:F0}%-{MaxAutoSocPct:F0}% • ${ChargeBelowUsdPerMwh:F0}/${DischargeAboveUsdPerMwh:F0}.")
            : (res.RejectionReason ?? "Rules rejected.");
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

    private static void SyncInPlace<T>(ObservableCollection<T> target, IReadOnlyList<T> next) =>
        ObservableCollectionSync.SyncInPlace(target, next);

    private static SolidColorBrush Freeze(Color c) => ScadaThemePalette.Freeze(c);
}
