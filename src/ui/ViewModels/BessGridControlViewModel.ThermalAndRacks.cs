using System.Collections.ObjectModel;
using System.Globalization;
using System.Windows;
using System.Windows.Input;
using System.Windows.Media;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed record BessRackThermalItem(
    string RackId,
    string StatusBadge,
    Brush StatusBrush,
    Brush RowBorderBrush,
    Brush RowBackgroundBrush,
    string ControllerBadgeText,
    string HostEntityId,
    string ComponentKey,
    string RackTempText,
    Brush RackTempBrush,
    string PeakMinText,
    string RiseDeltaText,
    string LoopStatusText,
    string InverterTempText,
    string ChargerTempText);

public sealed record BessMasterBmsViewItem(
    string ControllerModuleId,
    string DisplayName,
    string HostEntityId,
    string ComponentKey,
    string BadgeText,
    Brush BadgeBrush,
    Brush RowBorderBrush,
    Brush RowBackgroundBrush,
    bool AtsWindLit,
    bool AtsGridLit,
    bool AtsDieselLit,
    bool AtsStandbyLit,
    string MetricsSummary);

public sealed partial class BessGridControlViewModel
{
    private BessPcsMode? _pendingBessMode;
    private BessAutoChargePriority _chargeSourcePriority = BessAutoChargePriority.PLANT_WIND_FIRST;
    private double _maxAutoSocPct = 90.0;
    private bool _thermalManagementEnabled = true;
    private double _maxChargePowerPct = 100.0;
    private double _maxDischargePowerPct = 100.0;
    private double _thermalAutoPauseTempC = 40.0;
    private BessThermalLoopMode _thermalLoopMode = BessThermalLoopMode.AUTO_RUN;

    public ObservableCollection<BessRackThermalItem> ThermalRacks { get; } = new();

    public ICommand SetBessModeCommand { get; private set; } = null!;
    public ICommand SetChargeSourcePriorityCommand { get; private set; } = null!;
    public ICommand SetThermalManagementEnabledCommand { get; private set; } = null!;
    public ICommand SetMaxChargePowerPctCommand { get; private set; } = null!;
    public ICommand SetMaxDischargePowerPctCommand { get; private set; } = null!;
    public ICommand SetThermalLoopModeCommand { get; private set; } = null!;
    public ICommand ApplyThermalRulesCommand { get; private set; } = null!;

    public double MaxAutoSocPct
    {
        get => _maxAutoSocPct;
        set => SetProperty(ref _maxAutoSocPct, value);
    }

    public BessAutoChargePriority ChargeSourcePriority
    {
        get => _chargeSourcePriority;
        set => SetProperty(ref _chargeSourcePriority, value);
    }

    public bool ThermalManagementEnabled
    {
        get => _thermalManagementEnabled;
        set => SetProperty(ref _thermalManagementEnabled, value);
    }

    public double MaxChargePowerPct
    {
        get => _maxChargePowerPct;
        set => SetProperty(ref _maxChargePowerPct, value);
    }

    public double MaxDischargePowerPct
    {
        get => _maxDischargePowerPct;
        set => SetProperty(ref _maxDischargePowerPct, value);
    }

    public double ThermalAutoPauseTempC
    {
        get => _thermalAutoPauseTempC;
        set
        {
            if (SetProperty(ref _thermalAutoPauseTempC, value))
            {
                OnPropertyChanged(nameof(ThermalResumeBoundsText));
            }
        }
    }

    public BessThermalLoopMode ThermalLoopMode
    {
        get => _thermalLoopMode;
        set => SetProperty(ref _thermalLoopMode, value);
    }

    public bool CanModifyBessSettings { get; private set; } = true;
    public bool CanCommandBess { get; private set; } = true;
    public bool CanCommandBessEmergencyCapableModes { get; private set; } = true;
    public bool CanCommandBessNormalModes { get; private set; } = true;

    public ActionButtonLifecycleState BessModeAutoActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState BessModeIdleActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState BessModeChargeActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState BessModeDischargeActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState BessModeBlackStartActionState { get; private set; } = ActionButtonLifecycleState.IDLE;

    public ActionButtonLifecycleState PrioWindFirstActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState PrioGridOverrideActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState PrioWindOnlyActionState { get; private set; } = ActionButtonLifecycleState.IDLE;

    public ActionButtonLifecycleState ThermalMgmtEnableActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState ThermalMgmtDisableActionState { get; private set; } = ActionButtonLifecycleState.IDLE;

    public ActionButtonLifecycleState ChgCap25ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ChgCap50ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ChgCap75ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState ChgCap100ActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;

    public ActionButtonLifecycleState DisCap25ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState DisCap50ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState DisCap75ActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState DisCap100ActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;

    public ActionButtonLifecycleState LoopModeMaxActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState LoopModeAutoActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState LoopModeOffActionState { get; private set; } = ActionButtonLifecycleState.IDLE;

    public string ModeSpotReadout { get; private set; } = "Spot LMP: $0.00/MWh • POI Cap Headroom: 0.0 MW";
    public string EmsFooterReadout { get; private set; } = "Live RTE: 90.0% (10.0% loss) • Thermal Mgmt: ON";
    public string ThermalResumeBoundsText => $"{Math.Max(26.0, ThermalAutoPauseTempC - 2.0):F1} °C • <5.0 °C • 55.0 °C";
    public string ThermalLoopAuxReadout { get; private set; } = "STANDBY • 0 kW • 1.0x Wear";
    public string ThermalFooterReadout { get; private set; } = "Thermal Wear Threshold: +3.5 °C above baseline";

    // Banner severity styling (LOTO Grey / Sky Blue cold-lock / Amber warning)
    public Brush BessIsolationBannerBorderBrush { get; private set; } = WarningBrush;
    public Brush BessIsolationBannerBackgroundBrush { get; private set; } = DefaultRowBgBrush;
    public Brush BessIsolationBannerForegroundBrush { get; private set; } = WarningBrush;

    // 4 Dedicated Thermal Hero Metrics (Tab 2: Thermal)
    public string ThermalHeroTempValue { get; private set; } = "---";
    public string ThermalHeroTempSub { get; private set; } = "Ambient 0.0 °C";
    public Brush ThermalHeroTempBorderBrush { get; private set; } = NeutralRowBorderBrush;
    public Brush ThermalHeroTempBgBrush { get; private set; } = DefaultRowBgBrush;
    public string ThermalHeroLoopValue { get; private set; } = "OFF • IDLE / OFF";
    public string ThermalHeroLoopSub { get; private set; } = "0% Flow • 0 kW";
    public Brush ThermalHeroLoopBorderBrush { get; private set; } = NeutralRowBorderBrush;
    public Brush ThermalHeroLoopBgBrush { get; private set; } = DefaultRowBgBrush;
    public string ThermalHeroRteValue { get; private set; } = "90.0% (10.0% Loss)";
    public string ThermalHeroRteSub { get; private set; } = "Sweet Spot 18-25 °C (90% base)";
    public Brush ThermalHeroRteBorderBrush { get; private set; } = NeutralRowBorderBrush;
    public Brush ThermalHeroRteBgBrush { get; private set; } = DefaultRowBgBrush;
    public string ThermalHeroSafetyValue { get; private set; } = "---";
    public string ThermalHeroSafetySub { get; private set; } = "CO 0.0 ppm • IMD 0 MΩ";
    public Brush ThermalHeroSafetyBorderBrush { get; private set; } = NeutralRowBorderBrush;
    public Brush ThermalHeroSafetyBgBrush { get; private set; } = DefaultRowBgBrush;

    // Charge Control Hero tile backgrounds for exception-only tinting
    public Brush BessHeroEnergyBorderBrush { get; private set; } = NeutralRowBorderBrush;
    public Brush BessHeroEnergyBgBrush { get; private set; } = DefaultRowBgBrush;
    public Brush BessHeroRateBorderBrush { get; private set; } = NeutralRowBorderBrush;
    public Brush BessHeroRateBgBrush { get; private set; } = DefaultRowBgBrush;
    public Brush BessHeroThermalBgBrush { get; private set; } = DefaultRowBgBrush;
    public Brush BessHeroSafetyBorderBrush { get; private set; } = NeutralRowBorderBrush;
    public Brush BessHeroSafetyBgBrush { get; private set; } = DefaultRowBgBrush;
    public string BessHeroSafetyValue { get; private set; } = "---";
    public string BessHeroSafetySub { get; private set; } = "CO 0.0 ppm • IMD 0 MΩ";
    public Brush BessHeroSafetyValueBrush { get; private set; } = BrightTextBrush;

    // Unified Controllers Tab items
    public BessMasterBmsViewItem? MasterBmsItem { get; private set; }
    public PlantControllerDetailItem? BessPcsControllerItem { get; private set; }
    public PlantControllerDetailItem? BessSafetyControllerItem { get; private set; }
    public string CommissionedRacksHeaderLabel { get; private set; } = "Commissioned LFP Racks (0 Active)";

    private void InitializeThermalAndModeControls(PlantBessGridState plant)
    {
        var rules = plant.SafeEmsRules;
        _maxAutoSocPct = rules.MaxAutoSocPct;
        _chargeSourcePriority = rules.ChargeSourcePriority;
        _thermalManagementEnabled = rules.ThermalManagementEnabled;
        _maxChargePowerPct = rules.MaxChargePowerPct;
        _maxDischargePowerPct = rules.MaxDischargePowerPct;
        _thermalAutoPauseTempC = rules.ThermalAutoPauseTempC;
        _thermalLoopMode = rules.ThermalLoopMode;

        SetBessModeCommand = new RelayCommand(p => IssueBessMode(p?.ToString()));
        SetChargeSourcePriorityCommand = new RelayCommand(p =>
        {
            if (Enum.TryParse<BessAutoChargePriority>(p?.ToString(), true, out var prio))
            {
                ChargeSourcePriority = prio;
                ApplyEmsRules();
            }
        });
        SetThermalManagementEnabledCommand = new RelayCommand(p =>
        {
            ThermalManagementEnabled = string.Equals(p?.ToString(), "true", StringComparison.OrdinalIgnoreCase);
            ApplyThermalRules();
        });
        SetMaxChargePowerPctCommand = new RelayCommand(p =>
        {
            if (double.TryParse(p?.ToString(), CultureInfo.InvariantCulture, out double pct))
            {
                MaxChargePowerPct = Math.Clamp(pct, 25.0, 100.0);
                ApplyThermalRules();
            }
        });
        SetMaxDischargePowerPctCommand = new RelayCommand(p =>
        {
            if (double.TryParse(p?.ToString(), CultureInfo.InvariantCulture, out double pct))
            {
                MaxDischargePowerPct = Math.Clamp(pct, 25.0, 100.0);
                ApplyThermalRules();
            }
        });
        SetThermalLoopModeCommand = new RelayCommand(p =>
        {
            if (Enum.TryParse<BessThermalLoopMode>(p?.ToString(), true, out var mode))
            {
                ThermalLoopMode = mode;
                ApplyThermalRules();
            }
        });
        ApplyThermalRulesCommand = new RelayCommand(_ => ApplyThermalRules());
    }

    private void IssueBessMode(string? rawMode)
    {
        if (!Enum.TryParse<BessPcsMode>(rawMode, true, out var mode)) return;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-bess-mode-{Guid.NewGuid():N}",
            IssuedAtTick: _session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "BES-001",
            CommandType: CommandType.SET_BESS_PCS_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = mode.ToString() },
            ActionBtnTag: $"ACTION_BTN:BESS:PCS_MODE:{mode.ToString().ToUpperInvariant()}"));

        if (res.IsValid)
        {
            _pendingBessMode = mode;
            RefreshFromSnapshot(_session.CurrentSnapshot);
        }

        StatusMessage = res.IsValid
            ? $"PCS mode set to {FormatFriendlyBessMode(mode)}."
            : (res.RejectionReason ?? "PCS mode command rejected.");
        StatusBrush = res.IsValid ? NominalBrush : WarningBrush;
    }

    private void ApplyThermalRules()
    {
        ApplyEmsRules(isThermalUpdate: true);
    }

    private void RefreshExpandedBessStates(
        ScadaSnapshot snapshot,
        PlantBessGridState plant,
        PlantBessSubstationTelemetry tel,
        bool hasBess,
        ActionButtonLifecycleState pausedOrExec,
        IReadOnlyDictionary<string, SupervisionHealthState> healthMap,
        IReadOnlyDictionary<string, SensorHealthRecord> sensorMap)
    {
        var rules = plant.SafeEmsRules;
        var assets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var bes = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
        var besAux = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase));
        bool isBesLoto = bes is { LotoLocked: true };
        bool bessAvailable = hasBess && bes is not null && bes.BreakerClosed && !bes.LotoLocked && !bes.Faulted && !bes.FireActive && !bes.EmergencyLockout;
        bool postIsoEmergency = plant.PlantEmergencyPhase is PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION
            or PlantEmergencyPhase.STEP_8_READY_FOR_RESET
            or PlantEmergencyPhase.STEP_9_SYS_ARMING;
        bool plantEmergencyAllowsBess = !plant.PlantEmergencyActive || postIsoEmergency;
        bool canBlackStart = hasBess && plant.BessSocPct > PlantAndBessSensorDescriptors.BessSysSocCriticalPct && !plant.BessThermalLockoutActive && !isBesLoto && bes is { BreakerClosed: true };

        CanModifyBessSettings = hasBess && !isBesLoto;
        CanCommandBess = (bessAvailable && plantEmergencyAllowsBess) || canBlackStart;
        CanCommandBessEmergencyCapableModes = bessAvailable
            && plantEmergencyAllowsBess
            && plant.AuxBusSource != AuxBusSource.BESS_ISLANDED_PCS;
        CanCommandBessNormalModes = CanCommandBessEmergencyCapableModes && !plant.PlantEmergencyActive;

        if (_pendingBessMode.HasValue && plant.BessPcsMode == _pendingBessMode.Value)
        {
            _pendingBessMode = null;
        }
        var effMode = _pendingBessMode ?? plant.BessPcsMode;
        bool modeExec = _pendingBessMode.HasValue && _pendingBessMode.Value != plant.BessPcsMode;
        ActionButtonLifecycleState ModeState(bool active) => active ? (modeExec ? pausedOrExec : ActionButtonLifecycleState.CONFIRMED_SELECTED) : ActionButtonLifecycleState.IDLE;

        BessModeAutoActionState = ModeState(effMode == BessPcsMode.AUTO_PLANT_BALANCE);
        BessModeIdleActionState = ModeState(effMode == BessPcsMode.IDLE);
        BessModeChargeActionState = ModeState(effMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT);
        BessModeDischargeActionState = ModeState(effMode is BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE);
        BessModeBlackStartActionState = ModeState(effMode == BessPcsMode.ISLANDED_BLACK_START);

        var effPrio = rules.ChargeSourcePriority;
        PrioWindFirstActionState = effPrio == BessAutoChargePriority.PLANT_WIND_FIRST ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
        PrioGridOverrideActionState = effPrio == BessAutoChargePriority.GRID_OVERRIDE ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
        PrioWindOnlyActionState = effPrio == BessAutoChargePriority.WIND_ONLY ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;

        bool effTm = rules.ThermalManagementEnabled && !isBesLoto;
        ThermalMgmtEnableActionState = effTm ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
        ThermalMgmtDisableActionState = !effTm ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;

        ChgCap25ActionState = Math.Abs(rules.MaxChargePowerPct - 25.0) < 1.0 ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
        ChgCap50ActionState = Math.Abs(rules.MaxChargePowerPct - 50.0) < 1.0 ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
        ChgCap75ActionState = Math.Abs(rules.MaxChargePowerPct - 75.0) < 1.0 ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
        ChgCap100ActionState = Math.Abs(rules.MaxChargePowerPct - 100.0) < 1.0 ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;

        DisCap25ActionState = Math.Abs(rules.MaxDischargePowerPct - 25.0) < 1.0 ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
        DisCap50ActionState = Math.Abs(rules.MaxDischargePowerPct - 50.0) < 1.0 ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
        DisCap75ActionState = Math.Abs(rules.MaxDischargePowerPct - 75.0) < 1.0 ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
        DisCap100ActionState = Math.Abs(rules.MaxDischargePowerPct - 100.0) < 1.0 ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;

        // Under LOTO, force displayed BESS THERMAL LOOP MODE to Idle / Off and lock out all controls.
        var effLoopMode = isBesLoto ? BessThermalLoopMode.IDLE_OFF : rules.ThermalLoopMode;
        LoopModeMaxActionState = effLoopMode == BessThermalLoopMode.MAXIMUM ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
        LoopModeAutoActionState = effLoopMode == BessThermalLoopMode.AUTO_RUN ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;
        LoopModeOffActionState = effLoopMode == BessThermalLoopMode.IDLE_OFF ? ActionButtonLifecycleState.CONFIRMED_SELECTED : ActionButtonLifecycleState.IDLE;

        var onlineRacks = tel.SafeRacks
            .Where(r => !IsControllerDown(PlantControllerIds.BessRackCellIo(r.RackId), healthMap))
            .ToList();
        bool hasOnlineRackData = onlineRacks.Count > 0;
        double avgTempC = hasOnlineRackData ? onlineRacks.Average(static r => r.RackTempC) : double.NaN;
        double peakTempC = hasOnlineRackData ? onlineRacks.Max(static r => r.MaxTempC) : double.NaN;
        double avgCoolantPct = hasOnlineRackData ? onlineRacks.Average(static r => r.CoolantFlowPct) : double.NaN;
        double rtePct = (plant.BessRoundTripEfficiencyRatio > 0.0 ? plant.BessRoundTripEfficiencyRatio : 0.90) * 100.0;
        double lossPct = Math.Max(0.0, 100.0 - rtePct);
        double ambTempC = snapshot.WeatherSite.AmbientTempC;
        double headroomMw = Math.Max(0.0, plant.MaxExportMw - plant.PoiExportMw);
        string loopLabel = FormatLoopMode(effLoopMode);
        string loopStateLabel = isBesLoto ? "OFF" : plant.BessThermalLoopState.ToString();
        double loopKw = isBesLoto ? 0.0 : plant.BessThermalLoopLoadKw;

        ModeSpotReadout = $"Spot LMP: ${plant.SpotPriceUsdPerMwh:F2}/MWh • POI Cap Headroom: {headroomMw:F1} MW";

        string chgSourceShort = FormatChargeSource(plant.BessActiveChargeSource);
        double netMw = plant.BessNetPowerMw;
        string rateHeadline = !hasBess
            ? "OFFLINE"
            : isBesLoto
                ? "ISOLATED 0.0 MW"
                : plant.BessThermalAutoPaused
                    ? "PAUSED 0.0 MW"
                    : plant.BessColdChargeLockoutActive && effMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT
                        ? "CHG LOCKED 0.0 MW"
                        : netMw < -0.05
                            ? $"CHARGING +{Math.Abs(netMw):F1} MW"
                            : netMw > 0.05
                                ? $"DISCHARGING -{netMw:F1} MW"
                                : "STANDBY 0.0 MW";

        // Charge Control Tab Hero Metrics (ordered per approved mock-up)
        double storedMwh = hasOnlineRackData ? onlineRacks.Sum(static r => r.StoredEnergyKwh) / 1000.0 : double.NaN;
        BessHeroCapacityValue = !hasBess
            ? "0.0 / 0.0 MWh"
            : (hasOnlineRackData && double.IsFinite(storedMwh)
                ? $"{storedMwh:F1} / {plant.BessCapacityMwh:F1} MWh ({plant.BessSocPct:F1}%)"
                : $"--- / {plant.BessCapacityMwh:F1} MWh (---)");
        BessHeroCapacitySub = hasBess ? $"{plant.BessRatedPowerMw:F1} MW Rated • SoH {plant.BessSohPct:F1}% • {onlineRacks.Count}/{tel.SafeRacks.Count} Racks Online" : "Build in Construction...";
        BessHeroEnergyBorderBrush = isBesLoto ? LotoBrush : NeutralRowBorderBrush; // ui-style-guide §4.2: neutral hero tile borders
        BessHeroEnergyBgBrush = isBesLoto ? LotoRowBgBrush : DefaultRowBgBrush;

        BessHeroSocValue = rateHeadline;
        BessHeroSocSub = !hasBess
            ? "Not Installed"
            : isBesLoto
                ? $"BES-001 LOTO • RTE {rtePct:F1}%"
                : plant.BessThermalAutoPaused
                    ? $"THERMAL PAUSE • RTE {rtePct:F1}%"
                    : plant.BessColdChargeLockoutActive
                        ? $"COLD LOCK (<5 °C) • RTE {rtePct:F1}%"
                        : $"{chgSourceShort} • {(effMode == BessPcsMode.AUTO_PLANT_BALANCE ? (rules.AutoArbitrageEnabled ? "Auto (Arb ON)" : "Auto") : FormatFriendlyBessMode(effMode))} • RTE {rtePct:F1}%";
        BessHeroSocBorderBrush = isBesLoto ? LotoBrush : (plant.BessThermalAutoPaused ? WarningBrush : (plant.BessColdChargeLockoutActive ? InfoBrush : NeutralRowBorderBrush));
        BessHeroRateBorderBrush = BessHeroSocBorderBrush;
        BessHeroRateBgBrush = isBesLoto ? LotoRowBgBrush : (plant.BessThermalAutoPaused ? WarnRowBgBrush : DefaultRowBgBrush);

        BessHeroThermalValue = !hasBess
            ? "---"
            : (hasOnlineRackData ? $"Peak {peakTempC:F1} °C / Avg {avgTempC:F1} °C" : "Peak --- / Avg ---");
        BessHeroThermalSub = isBesLoto
            ? "IDLE / OFF (LOTO) • 0% Flow"
            : $"{loopStateLabel} ({loopLabel}) • {(double.IsFinite(avgCoolantPct) ? $"{avgCoolantPct:F0}% Flow" : "--- Flow")}";
        BessHeroThermalBorderBrush = isBesLoto
            ? LotoBrush
            : (plant.BessThermalLockoutActive ? CriticalBrush : (plant.BessHvacFaulted || plant.BessThermalAutoPaused || (double.IsFinite(peakTempC) && peakTempC >= PlantAndBessSensorDescriptors.BessRackTempWarningC) ? WarningBrush : (plant.BessThermalLoopState == BessThermalLoopState.HEATING || plant.BessColdChargeLockoutActive ? InfoBrush : NeutralRowBorderBrush)));
        BessHeroThermalBgBrush = isBesLoto ? LotoRowBgBrush : (plant.BessThermalLockoutActive ? FaultRowBgBrush : (plant.BessHvacFaulted || plant.BessThermalAutoPaused ? WarnRowBgBrush : DefaultRowBgBrush));
        BessHeroThermalValueBrush = hasBess ? (isBesLoto ? LotoBrush : (plant.BessThermalLockoutActive ? CriticalBrush : (plant.BessThermalAutoPaused || plant.BessHvacFaulted ? WarningBrush : BrightTextBrush))) : BrightTextBrush;

        bool h2Down = IsPlantSensorUnavailable(PlantSensorIds.BesOffgasH2, PlantControllerIds.BesRtuSafe, sensorMap, healthMap);
        bool coDown = IsPlantSensorUnavailable(PlantSensorIds.BesOffgasCo, PlantControllerIds.BesRtuSafe, sensorMap, healthMap);
        bool imdDown = IsPlantSensorUnavailable(PlantSensorIds.BesDcImd, PlantControllerIds.BesPlcPcs, sensorMap, healthMap);
        bool camDown = IsPlantSensorUnavailable(PlantSensorIds.BesThrmCam, PlantControllerIds.BesRtuSafe, sensorMap, healthMap);
        bool anySafetySensorDown = h2Down || coDown || imdDown || camDown;
        bool safetyBad = plant.BessOffGasDetected || plant.BessThermalLockoutActive || anySafetySensorDown;
        string h2HeroTxt = h2Down ? "---" : $"{tel.BessOffGasPpm:F1} ppm";
        string coHeroTxt = coDown ? "---" : $"{tel.BessOffGasCoPpm:F1} ppm";
        string imdHeroTxt = imdDown ? "---" : $"{tel.BessInsulationMohm:F0} MΩ";
        string camHeroTxt = camDown ? "---" : $"{tel.BessThermalCamMaxTempC:F1} °C";
        string safetyStatus = IsControllerDown(PlantControllerIds.BesRtuSafe, healthMap)
            ? "COMMS LOSS"
            : (plant.BessOffGasDetected ? "OFF-GAS" : (plant.BessThermalLockoutActive ? "LOCKOUT" : (anySafetySensorDown ? "SENSOR FAULT" : "NOMINAL")));
        BessHeroSafetyValue = !hasBess ? "---" : $"{safetyStatus} • {h2HeroTxt}";
        BessHeroSafetySub = $"CO {coHeroTxt} • IMD {imdHeroTxt} • Cam {camHeroTxt}";
        BessHeroSafetyValueBrush = safetyBad ? CriticalBrush : BrightTextBrush;
        BessHeroSafetyBorderBrush = safetyBad ? CriticalBrush : NeutralRowBorderBrush;
        BessHeroSafetyBgBrush = safetyBad ? FaultRowBgBrush : DefaultRowBgBrush;

        // Thermal Tab Hero Metrics
        ThermalHeroTempValue = !hasBess
            ? "---"
            : (hasOnlineRackData ? $"Peak {peakTempC:F1} °C / Avg {avgTempC:F1} °C" : "Peak --- / Avg ---");
        ThermalHeroTempSub = hasOnlineRackData
            ? $"Ambient {ambTempC:F1} °C • Rise {(avgTempC - ambTempC >= 0 ? "+" : "")}{avgTempC - ambTempC:F1} °C"
            : $"Ambient {ambTempC:F1} °C • Rise ---";
        ThermalHeroTempBorderBrush = BessHeroThermalBorderBrush;
        ThermalHeroTempBgBrush = BessHeroThermalBgBrush;

        ThermalHeroLoopValue = isBesLoto ? "OFF • LOTO LOCKED" : $"{loopStateLabel} • {loopLabel}";
        ThermalHeroLoopSub = $"{(double.IsFinite(avgCoolantPct) ? $"{avgCoolantPct:F0}% Flow" : "--- Flow")} • {loopKw:F0} kW";
        ThermalHeroLoopBorderBrush = isBesLoto ? LotoBrush : (effLoopMode == BessThermalLoopMode.IDLE_OFF || plant.BessHvacFaulted ? WarningBrush : (plant.BessThermalLoopState == BessThermalLoopState.HEATING || effLoopMode == BessThermalLoopMode.MAXIMUM ? InfoBrush : NeutralRowBorderBrush));
        ThermalHeroLoopBgBrush = isBesLoto ? LotoRowBgBrush : (effLoopMode == BessThermalLoopMode.IDLE_OFF || plant.BessHvacFaulted ? WarnRowBgBrush : DefaultRowBgBrush);

        ThermalHeroRteValue = $"{rtePct:F1}% ({lossPct:F1}% Loss)";
        ThermalHeroRteSub = !double.IsFinite(avgTempC)
            ? "Rack telemetry unavailable"
            : (avgTempC >= 18.0 && avgTempC <= 25.0
                ? (plant.HasPlantUpgrade("BESS_PCS_EFFICIENCY") ? "Sweet Spot 18-25 °C (+2% Upg)" : "Sweet Spot 18-25 °C (90% base)")
                : (avgTempC < 18.0 ? "Cold-cell resistance penalty" : "High-temp slope (> 25 °C)"));
        ThermalHeroRteBorderBrush = rtePct < 87.0 ? WarningBrush : NeutralRowBorderBrush;
        ThermalHeroRteBgBrush = rtePct < 87.0 ? WarnRowBgBrush : DefaultRowBgBrush;

        ThermalHeroSafetyValue = !hasBess ? "---" : $"{safetyStatus} • {(h2Down ? "---" : $"{tel.BessOffGasPpm:F1} ppm H2")}";
        ThermalHeroSafetySub = BessHeroSafetySub;
        ThermalHeroSafetyBorderBrush = BessHeroSafetyBorderBrush;
        ThermalHeroSafetyBgBrush = BessHeroSafetyBgBrush;

        string tmTxt = effTm
            ? $"ON (Chg {rules.MaxChargePowerPct:F0}% / Dis {rules.MaxDischargePowerPct:F0}% / Pause {rules.ThermalAutoPauseTempC:F0} °C)"
            : "OFF (Cold/Hard Locks Active)";
        EmsFooterReadout = $"Live RTE: {rtePct:F1}% ({lossPct:F1}% loss) • Thermal Mgmt: {tmTxt}";
        string wearTxt = isBesLoto ? "0.0x (LOTO)" : (effLoopMode == BessThermalLoopMode.MAXIMUM ? "1.6x Wear" : (effLoopMode == BessThermalLoopMode.IDLE_OFF ? "0.0x Off" : "1.0x Wear"));
        ThermalLoopAuxReadout = $"{loopStateLabel} • {loopKw:F0} kW • {wearTxt}";
        ThermalFooterReadout = $"Thermal Wear Threshold: +3.5 °C above baseline • Active Cap: Chg {plant.BessRatedPowerMw * (effTm ? rules.MaxChargePowerPct / 100.0 : 1.0):F2} MW / Dis {plant.BessRatedPowerMw * (effTm ? rules.MaxDischargePowerPct / 100.0 : 1.0):F2} MW";

        // Header pill + fact-only Technical-voice banner (no coaching!)
        if (!hasBess || bes is null)
        {
            BessHeaderStatusPillText = "UNBUILT";
            BessHeaderStatusPillForeground = MutedBrush;
            BessHeaderStatusPillBorder = NeutralRowBorderBrush;
            BessIsolationBannerVisibility = Visibility.Collapsed;
            BessIsolationBannerText = string.Empty;
        }
        else if (plant.PlantEmergencyActive)
        {
            BessHeaderStatusPillText = "PLANT EMERGENCY";
            BessHeaderStatusPillForeground = CriticalBrush;
            BessHeaderStatusPillBorder = CriticalBrush;
            BessIsolationBannerVisibility = Visibility.Visible;
            BessIsolationBannerBorderBrush = CriticalBrush;
            BessIsolationBannerBackgroundBrush = FaultRowBgBrush;
            BessIsolationBannerForegroundBrush = CriticalBrush;
            BessIsolationBannerText = bes.FireActive
                ? "PLANT EMERGENCY SHUTDOWN ACTIVE (BES-001 FIRE ACTIVE). Call 911 and dispatch fire response teams."
                : "PLANT EMERGENCY SHUTDOWN ACTIVE. BESS normal modes locked out until plant reset.";
        }
        else if (bes.FireActive)
        {
            BessHeaderStatusPillText = "FIRE ACTIVE";
            BessHeaderStatusPillForeground = CriticalBrush;
            BessHeaderStatusPillBorder = CriticalBrush;
            BessIsolationBannerVisibility = Visibility.Visible;
            BessIsolationBannerBorderBrush = CriticalBrush;
            BessIsolationBannerBackgroundBrush = FaultRowBgBrush;
            BessIsolationBannerForegroundBrush = CriticalBrush;
            BessIsolationBannerText = "BES-001: FIRE ACTIVE. Call 911 and dispatch fire response teams.";
        }
        else if (isBesLoto)
        {
            BessHeaderStatusPillText = "BES-001 LOTO";
            BessHeaderStatusPillForeground = LotoBrush;
            BessHeaderStatusPillBorder = LotoBrush;
            BessIsolationBannerVisibility = Visibility.Visible;
            BessIsolationBannerBorderBrush = LotoBrush;
            BessIsolationBannerBackgroundBrush = LotoRowBgBrush;
            BessIsolationBannerForegroundBrush = BrightTextBrush;
            BessIsolationBannerText = "BES-001 ISOLATED: Electrical LOTO engaged. Controls locked out.";
        }
        else if (plant.UtilityBlackoutActive && plant.BessActiveChargeSource == BessChargeSource.DIESEL_MANUAL)
        {
            BessHeaderStatusPillText = "BES-AUX MANUAL";
            BessHeaderStatusPillForeground = WarningBrush;
            BessHeaderStatusPillBorder = WarningBrush;
            BessIsolationBannerVisibility = Visibility.Visible;
            BessIsolationBannerBorderBrush = WarningBrush;
            BessIsolationBannerBackgroundBrush = WarnRowBgBrush;
            BessIsolationBannerForegroundBrush = WarningBrush;
            BessIsolationBannerText = "PLANT BLACKOUT: Manual charge set. Charging via auxiliary bus.";
        }
        else if (plant.BessOffGasDetected || plant.BessThermalLockoutActive)
        {
            BessHeaderStatusPillText = plant.BessOffGasDetected ? "OFF-GAS ALERT" : "THERMAL LOCKOUT";
            BessHeaderStatusPillForeground = CriticalBrush;
            BessHeaderStatusPillBorder = CriticalBrush;
            BessIsolationBannerVisibility = Visibility.Visible;
            BessIsolationBannerBorderBrush = CriticalBrush;
            BessIsolationBannerBackgroundBrush = FaultRowBgBrush;
            BessIsolationBannerForegroundBrush = CriticalBrush;
            BessIsolationBannerText = plant.BessOffGasDetected
                ? "BES-001 OFF-GAS DETECTED: Hydrogen/CO hazard alert active."
                : "BES-001 THERMAL LOCKOUT: Battery yard isolated at BMS limit.";
        }
        else if (plant.BessThermalAutoPaused)
        {
            BessHeaderStatusPillText = "THERMAL PAUSE";
            BessHeaderStatusPillForeground = WarningBrush;
            BessHeaderStatusPillBorder = WarningBrush;
            BessIsolationBannerVisibility = Visibility.Visible;
            BessIsolationBannerBorderBrush = WarningBrush;
            BessIsolationBannerBackgroundBrush = WarnRowBgBrush;
            BessIsolationBannerForegroundBrush = WarningBrush;
            BessIsolationBannerText = "THERMAL AUTO-PAUSE: Cycling paused at thermal ceiling.";
        }
        else if (plant.BessColdChargeLockoutActive)
        {
            BessHeaderStatusPillText = "COLD-CHG LOCK";
            BessHeaderStatusPillForeground = InfoBrush;
            BessHeaderStatusPillBorder = InfoBrush;
            BessIsolationBannerVisibility = Visibility.Visible;
            BessIsolationBannerBorderBrush = InfoBrush;
            BessIsolationBannerBackgroundBrush = DefaultRowBgBrush;
            BessIsolationBannerForegroundBrush = InfoBrush;
            BessIsolationBannerText = "COLD-CHARGE LOCKOUT: Rack temperature below 5.0 °C. Charging inhibited.";
        }
        else if (!bes.BreakerClosed || (besAux is { BreakerClosed: false } or { LotoLocked: true }))
        {
            BessHeaderStatusPillText = bes.BreakerClosed ? "BES-AUX ISOL" : "BES-001 OPEN";
            BessHeaderStatusPillForeground = WarningBrush;
            BessHeaderStatusPillBorder = WarningBrush;
            BessIsolationBannerVisibility = Visibility.Visible;
            BessIsolationBannerBorderBrush = WarningBrush;
            BessIsolationBannerBackgroundBrush = WarnRowBgBrush;
            BessIsolationBannerForegroundBrush = WarningBrush;
            BessIsolationBannerText = $"BES-001 ISOLATED: Breaker {(bes.BreakerClosed ? "CLOSED" : "OPEN")} (BES-AUX: {(besAux is null ? "N/A" : (besAux.LotoLocked ? "LOTO" : (besAux.BreakerClosed ? "CLOSED" : "OPEN")))}).";
        }
        else
        {
            BessHeaderStatusPillText = plant.BessThermalLoopState == BessThermalLoopState.HEATING
                ? "HEATING ACTIVE"
                : (effLoopMode == BessThermalLoopMode.MAXIMUM ? "MAX COOLING" : "BES-001 CLOSED");
            BessHeaderStatusPillForeground = plant.BessThermalLoopState == BessThermalLoopState.HEATING || effLoopMode == BessThermalLoopMode.MAXIMUM
                ? InfoBrush
                : NominalBrush;
            BessHeaderStatusPillBorder = BessHeaderStatusPillForeground;
            BessIsolationBannerVisibility = Visibility.Collapsed;
            BessIsolationBannerText = string.Empty;
        }
    }

    private void NotifyExpandedBessPropertiesChanged()
    {
        OnPropertyChanged(nameof(CanModifyBessSettings));
        OnPropertyChanged(nameof(CanCommandBess));
        OnPropertyChanged(nameof(CanCommandBessEmergencyCapableModes));
        OnPropertyChanged(nameof(CanCommandBessNormalModes));
        OnPropertyChanged(nameof(BessModeAutoActionState));
        OnPropertyChanged(nameof(BessModeIdleActionState));
        OnPropertyChanged(nameof(BessModeChargeActionState));
        OnPropertyChanged(nameof(BessModeDischargeActionState));
        OnPropertyChanged(nameof(BessModeBlackStartActionState));
        OnPropertyChanged(nameof(PrioWindFirstActionState));
        OnPropertyChanged(nameof(PrioGridOverrideActionState));
        OnPropertyChanged(nameof(PrioWindOnlyActionState));
        OnPropertyChanged(nameof(ThermalMgmtEnableActionState));
        OnPropertyChanged(nameof(ThermalMgmtDisableActionState));
        OnPropertyChanged(nameof(ChgCap25ActionState));
        OnPropertyChanged(nameof(ChgCap50ActionState));
        OnPropertyChanged(nameof(ChgCap75ActionState));
        OnPropertyChanged(nameof(ChgCap100ActionState));
        OnPropertyChanged(nameof(DisCap25ActionState));
        OnPropertyChanged(nameof(DisCap50ActionState));
        OnPropertyChanged(nameof(DisCap75ActionState));
        OnPropertyChanged(nameof(DisCap100ActionState));
        OnPropertyChanged(nameof(LoopModeMaxActionState));
        OnPropertyChanged(nameof(LoopModeAutoActionState));
        OnPropertyChanged(nameof(LoopModeOffActionState));
        OnPropertyChanged(nameof(ModeSpotReadout));
        OnPropertyChanged(nameof(EmsFooterReadout));
        OnPropertyChanged(nameof(ThermalResumeBoundsText));
        OnPropertyChanged(nameof(ThermalLoopAuxReadout));
        OnPropertyChanged(nameof(ThermalFooterReadout));
        OnPropertyChanged(nameof(BessIsolationBannerBorderBrush));
        OnPropertyChanged(nameof(BessIsolationBannerBackgroundBrush));
        OnPropertyChanged(nameof(BessIsolationBannerForegroundBrush));
        OnPropertyChanged(nameof(ThermalHeroTempValue));
        OnPropertyChanged(nameof(ThermalHeroTempSub));
        OnPropertyChanged(nameof(ThermalHeroTempBorderBrush));
        OnPropertyChanged(nameof(ThermalHeroTempBgBrush));
        OnPropertyChanged(nameof(ThermalHeroLoopValue));
        OnPropertyChanged(nameof(ThermalHeroLoopSub));
        OnPropertyChanged(nameof(ThermalHeroLoopBorderBrush));
        OnPropertyChanged(nameof(ThermalHeroLoopBgBrush));
        OnPropertyChanged(nameof(ThermalHeroRteValue));
        OnPropertyChanged(nameof(ThermalHeroRteSub));
        OnPropertyChanged(nameof(ThermalHeroRteBorderBrush));
        OnPropertyChanged(nameof(ThermalHeroRteBgBrush));
        OnPropertyChanged(nameof(ThermalHeroSafetyValue));
        OnPropertyChanged(nameof(ThermalHeroSafetySub));
        OnPropertyChanged(nameof(ThermalHeroSafetyBorderBrush));
        OnPropertyChanged(nameof(ThermalHeroSafetyBgBrush));
        OnPropertyChanged(nameof(BessHeroEnergyBorderBrush));
        OnPropertyChanged(nameof(BessHeroEnergyBgBrush));
        OnPropertyChanged(nameof(BessHeroRateBorderBrush));
        OnPropertyChanged(nameof(BessHeroRateBgBrush));
        OnPropertyChanged(nameof(BessHeroThermalBgBrush));
        OnPropertyChanged(nameof(BessHeroSafetyBorderBrush));
        OnPropertyChanged(nameof(BessHeroSafetyBgBrush));
        OnPropertyChanged(nameof(BessHeroSafetyValue));
        OnPropertyChanged(nameof(BessHeroSafetySub));
        OnPropertyChanged(nameof(BessHeroSafetyValueBrush));
        OnPropertyChanged(nameof(MasterBmsItem));
        OnPropertyChanged(nameof(BessPcsControllerItem));
        OnPropertyChanged(nameof(BessSafetyControllerItem));
        OnPropertyChanged(nameof(CommissionedRacksHeaderLabel));
    }

    private static string FormatFriendlyBessMode(BessPcsMode mode) => mode switch
    {
        BessPcsMode.AUTO_PLANT_BALANCE => "Auto",
        BessPcsMode.IDLE => "Standby Idle",
        BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT => "Manual Charge",
        BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE => "Manual Discharge",
        BessPcsMode.ISLANDED_BLACK_START => "Islanded Black-Start",
        _ => mode.ToString()
    };

    private static string FormatChargeSource(BessChargeSource src) => src switch
    {
        BessChargeSource.PLANT_WIND => "PLANT WIND",
        BessChargeSource.GRID_IMPORT => "GRID IMPORT",
        BessChargeSource.WIND_AND_GRID => "WIND + GRID",
        BessChargeSource.DIESEL_MANUAL => "DIESEL (MANUAL)",
        _ => "STANDBY"
    };

    private static string FormatLoopMode(BessThermalLoopMode mode) => mode switch
    {
        BessThermalLoopMode.MAXIMUM => "MAXIMUM",
        BessThermalLoopMode.IDLE_OFF => "IDLE / OFF",
        _ => "AUTO / RUN"
    };
}
