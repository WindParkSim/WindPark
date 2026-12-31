using System.Windows;
using System.Windows.Media;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;

namespace WindPark.UI.ViewModels;

public sealed partial class BessGridControlViewModel
{
    // 5 Switchyard Console Hero KPI Tiles + Header BESS Pill
    public string HeroPoiValue { get; private set; } = "UNBUILT";
    public string HeroPoiSub { get; private set; } = "Tier 0 Site Prep";
    public Brush HeroPoiValueBrush { get; private set; } = BrightTextBrush;
    public Brush HeroPoiBorderBrush { get; private set; } = NeutralRowBorderBrush;

    public string HeroAuxValue { get; private set; } = "UNBUILT";
    public string HeroAuxSub { get; private set; } = "Build ATS-001";
    public Brush HeroAuxValueBrush { get; private set; } = NominalBrush;
    public Brush HeroAuxBorderBrush { get; private set; } = NeutralRowBorderBrush;

    public string HeroUpsValue { get; private set; } = "UNBUILT";
    public string HeroUpsSub { get; private set; } = "Build UPS-001";
    public Brush HeroUpsValueBrush { get; private set; } = BrightTextBrush;
    public Brush HeroUpsBorderBrush { get; private set; } = NeutralRowBorderBrush;

    public string HeroGenValue { get; private set; } = "UNBUILT";
    public string HeroGenSub { get; private set; } = "Build GEN-001";
    public string HeroGenSubPrefix { get; private set; } = "Build GEN-001";
    public string HeroGenBattVoltageText { get; private set; } = string.Empty;
    public Brush HeroGenBattVoltageBrush { get; private set; } = MutedBrush;
    public string HeroGenSubSuffix { get; private set; } = string.Empty;
    public Brush HeroGenValueBrush { get; private set; } = BrightTextBrush;
    public Brush HeroGenBorderBrush { get; private set; } = NeutralRowBorderBrush;

    public string HeroSwitchyardValue { get; private set; } = "0 / 0 BUILT";
    public string HeroSwitchyardSub { get; private set; } = "Tier 0 | No Feeders";
    public Brush HeroSwitchyardValueBrush { get; private set; } = BrightTextBrush;
    public Brush HeroSwitchyardBorderBrush { get; private set; } = NeutralRowBorderBrush;

    public string HeaderBessPillText { get; private set; } = "BESS: UNBUILT";
    public Brush HeaderBessPillForeground { get; private set; } = MutedBrush;
    public Brush HeaderBessPillBorder { get; private set; } = NeutralRowBorderBrush;

    // ATS-001 Transfer Mode ACTION_BTN Lifecycle States & Per-Source Live Availability
    public ActionButtonLifecycleState AtsModeAutoActionState { get; private set; } = ActionButtonLifecycleState.CONFIRMED_SELECTED;
    public ActionButtonLifecycleState AtsModeGridActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState AtsModeDieselActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState AtsModeBessActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState AtsModeUpsActionState { get; private set; } = ActionButtonLifecycleState.IDLE;
    public ActionButtonLifecycleState AtsModeOffActionState { get; private set; } = ActionButtonLifecycleState.IDLE;

    public bool CanSelectAtsAuto { get; private set; }
    public bool CanSelectAtsGrid { get; private set; }
    public bool CanSelectAtsDiesel { get; private set; }
    public bool CanSelectAtsBess { get; private set; }
    public bool CanSelectAtsUps { get; private set; }
    public bool CanSelectAtsOff { get; private set; }

    public string AtsGridToolTip { get; private set; } = "Lock ATS-001 to 138 kV grid station service.";
    public string AtsDieselToolTip { get; private set; } = "Lock ATS-001 to GEN-001 backup diesel feed.";
    public string AtsBessToolTip { get; private set; } = "Lock ATS-001 to BES-001 islanded PCS feed.";
    public string AtsUpsToolTip { get; private set; } = "Lock ATS-001 to UPS-001 125 V DC battery feed.";
    public string RampInToolTip { get; private set; } = "Stage plant export onto the 138 kV POI after an outage.";

    private void NotifySwitchyardPropertiesChanged()
    {
        OnPropertyChanged(nameof(HeroPoiValue));
        OnPropertyChanged(nameof(HeroPoiSub));
        OnPropertyChanged(nameof(HeroPoiValueBrush));
        OnPropertyChanged(nameof(HeroPoiBorderBrush));
        OnPropertyChanged(nameof(HeroAuxValue));
        OnPropertyChanged(nameof(HeroAuxSub));
        OnPropertyChanged(nameof(HeroAuxValueBrush));
        OnPropertyChanged(nameof(HeroAuxBorderBrush));
        OnPropertyChanged(nameof(HeroUpsValue));
        OnPropertyChanged(nameof(HeroUpsSub));
        OnPropertyChanged(nameof(HeroUpsValueBrush));
        OnPropertyChanged(nameof(HeroUpsBorderBrush));
        OnPropertyChanged(nameof(HeroGenValue));
        OnPropertyChanged(nameof(HeroGenSub));
        OnPropertyChanged(nameof(HeroGenSubPrefix));
        OnPropertyChanged(nameof(HeroGenBattVoltageText));
        OnPropertyChanged(nameof(HeroGenBattVoltageBrush));
        OnPropertyChanged(nameof(HeroGenSubSuffix));
        OnPropertyChanged(nameof(HeroGenValueBrush));
        OnPropertyChanged(nameof(HeroGenBorderBrush));
        OnPropertyChanged(nameof(HeroSwitchyardValue));
        OnPropertyChanged(nameof(HeroSwitchyardSub));
        OnPropertyChanged(nameof(HeroSwitchyardValueBrush));
        OnPropertyChanged(nameof(HeroSwitchyardBorderBrush));
        OnPropertyChanged(nameof(HeaderBessPillText));
        OnPropertyChanged(nameof(HeaderBessPillForeground));
        OnPropertyChanged(nameof(HeaderBessPillBorder));
        OnPropertyChanged(nameof(AtsModeAutoActionState));
        OnPropertyChanged(nameof(AtsModeGridActionState));
        OnPropertyChanged(nameof(AtsModeDieselActionState));
        OnPropertyChanged(nameof(AtsModeBessActionState));
        OnPropertyChanged(nameof(AtsModeUpsActionState));
        OnPropertyChanged(nameof(AtsModeOffActionState));
        OnPropertyChanged(nameof(CanSelectAtsAuto));
        OnPropertyChanged(nameof(CanSelectAtsGrid));
        OnPropertyChanged(nameof(CanSelectAtsDiesel));
        OnPropertyChanged(nameof(CanSelectAtsBess));
        OnPropertyChanged(nameof(CanSelectAtsUps));
        OnPropertyChanged(nameof(CanSelectAtsOff));
        OnPropertyChanged(nameof(AtsGridToolTip));
        OnPropertyChanged(nameof(AtsDieselToolTip));
        OnPropertyChanged(nameof(AtsBessToolTip));
        OnPropertyChanged(nameof(AtsUpsToolTip));
        OnPropertyChanged(nameof(RampInToolTip));
    }

    private void RefreshBlackStartAndAtsStates(
        ScadaSnapshot snapshot,
        PlantBessGridState plant,
        PlantBessSubstationTelemetry tel,
        ActionButtonLifecycleState pausedOrExec)
    {
        bool dieselSpoolingUp = plant.DieselSpoolUpTicksRemaining > 0;
        var activeActuators = snapshot.ActiveActuators ?? Array.Empty<ActiveActuatorRecord>();
        bool auxRejectedOnSnapshot = activeActuators.Any(static a =>
            string.Equals(a.MutexGroupKey, "PLANT:AUX_SOURCE", StringComparison.OrdinalIgnoreCase)
            && a.ProgressState == ActuatorProgressState.REJECTED);
        bool auxExecutingOnSnapshot = dieselSpoolingUp
            || activeActuators.Any(static a =>
                string.Equals(a.MutexGroupKey, "PLANT:AUX_SOURCE", StringComparison.OrdinalIgnoreCase)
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

        bool rampInRejected = activeActuators.Any(static a =>
            string.Equals(a.ActionBtnTag, "ACTION_BTN:PLANT:SEQUENTIAL_RAMP_IN", StringComparison.OrdinalIgnoreCase)
            && a.ProgressState == ActuatorProgressState.REJECTED);
        if (_pendingRampIn && (plant.SequentialRampInActive || rampInRejected || snapshot.Tick > _pendingRampInIssuedTick))
        {
            _pendingRampIn = false;
            _pendingRampInIssuedTick = -1;
        }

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

        // Reconcile ATS-001 transfer mode
        var atsRejected = activeActuators.FirstOrDefault(static a =>
            string.Equals(a.MutexGroupKey, "ATS-001:TRANSFER_MODE", StringComparison.OrdinalIgnoreCase)
            && a.ProgressState == ActuatorProgressState.REJECTED);
        if (_pendingAtsMode.HasValue)
        {
            bool confirmed = plant.AtsTransferMode == _pendingAtsMode.Value.TargetMode;
            bool settled = snapshot.Tick > _pendingAtsMode.Value.IssuedTick
                && !_session.ActionButtons.TryGetPendingByMutex("ATS-001:TRANSFER_MODE", out _);
            if (confirmed || atsRejected is not null || settled)
            {
                if (atsRejected is not null)
                {
                    StatusMessage = atsRejected.StatusMessage ?? "ATS-001 transfer mode change rejected.";
                    StatusBrush = CriticalBrush;
                }
                _pendingAtsMode = null;
            }
        }

        AtsTransferMode ResolveAtsStateTarget() => _pendingAtsMode?.TargetMode ?? plant.AtsTransferMode;
        ActionButtonLifecycleState AtsBtnState(AtsTransferMode mode)
        {
            if (_pendingAtsMode.HasValue && _pendingAtsMode.Value.TargetMode == mode && plant.AtsTransferMode != mode)
            {
                return pausedOrExec;
            }
            return _session.ResolveStateful($"ACTION_BTN:AUX:ATS_MODE:{mode}", "ATS-001", ResolveAtsStateTarget() == mode);
        }

        AtsModeAutoActionState = AtsBtnState(AtsTransferMode.AUTO);
        AtsModeGridActionState = AtsBtnState(AtsTransferMode.MANUAL_GRID);
        AtsModeDieselActionState = AtsBtnState(AtsTransferMode.MANUAL_DIESEL);
        AtsModeBessActionState = AtsBtnState(AtsTransferMode.MANUAL_BESS);
        AtsModeUpsActionState = AtsBtnState(AtsTransferMode.MANUAL_UPS);
        AtsModeOffActionState = AtsBtnState(AtsTransferMode.MANUAL_OFF);

        var assets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        static ElectricalAssetState? FindAsset(IReadOnlyList<ElectricalAssetState> list, string id) =>
            list.FirstOrDefault(a => string.Equals(a.AssetId, id, StringComparison.OrdinalIgnoreCase));
        static bool IsHealthyClosed(ElectricalAssetState? a) =>
            a is { BreakerClosed: true, LotoLocked: false, Faulted: false, EmergencyLockout: false, FireActive: false };

        var subAsset = FindAsset(assets, "SUB-001");
        var genAsset = FindAsset(assets, "GEN-001");
        var besAsset = FindAsset(assets, "BES-001");
        var besAuxAsset = FindAsset(assets, "BES-AUX");
        var upsAsset = FindAsset(assets, "UPS-001");

        bool gridFeedLive = plant.SubstationTier >= 1
            && !plant.UtilityBlackoutActive
            && IsHealthyClosed(subAsset);
        bool dieselFeedLive = plant.IsDieselBuilt
            && IsHealthyClosed(genAsset)
            && (plant.DieselOutputVoltageV >= 400.0 || plant.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR);
        double bessMinSoc = plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS ? 8.0 : 10.0;
        bool bessInBlackStart = plant.BessPcsMode == BessPcsMode.ISLANDED_BLACK_START
            || plant.AuxBusSource == AuxBusSource.BESS_ISLANDED_PCS;
        bool bessFeedLive = plant.BessCapacityMwh > 0.01
            && plant.BessSocPct > bessMinSoc
            && !plant.BessThermalLockoutActive
            && bessInBlackStart
            && IsHealthyClosed(besAsset)
            && (besAuxAsset is null || IsHealthyClosed(besAuxAsset));
        bool upsFeedLive = plant.IsUpsBuilt
            && IsHealthyClosed(upsAsset)
            && plant.UpsOperatingMode != AuxUnitOperatingMode.IDLE_OFF
            && plant.UpsChargePct > 0.1
            && plant.UpsEnergizeTicksRemaining == 0
            && plant.UpsOutputVoltageV >= 100.0;

        CanSelectAtsAuto = plant.IsAtsBuilt;
        CanSelectAtsGrid = plant.IsAtsBuilt && gridFeedLive;
        CanSelectAtsDiesel = plant.IsAtsBuilt && dieselFeedLive;
        CanSelectAtsBess = plant.IsAtsBuilt && bessFeedLive;
        CanSelectAtsUps = plant.IsAtsBuilt && upsFeedLive;
        CanSelectAtsOff = plant.IsAtsBuilt;

        AtsGridToolTip = !plant.IsAtsBuilt
            ? "ATS-001 is not built."
            : (gridFeedLive
                ? "Lock ATS-001 to 138 kV grid station service."
                : (plant.SubstationTier < 1 ? "SUB-001 is not built."
                    : (plant.UtilityBlackoutActive ? "138 kV utility grid is offline."
                        : (subAsset?.LotoLocked == true ? "SUB-001 is in Electrical LOTO."
                            : (subAsset is { BreakerClosed: false } ? "SUB-001 breaker is OPEN." : "SUB-001 feed is faulted or offline.")))));

        AtsDieselToolTip = !plant.IsAtsBuilt
            ? "ATS-001 is not built."
            : (dieselFeedLive
                ? "Lock ATS-001 to GEN-001 backup diesel feed."
                : (!plant.IsDieselBuilt ? "GEN-001 is not built."
                    : (genAsset?.LotoLocked == true ? "GEN-001 is in Electrical LOTO."
                        : (genAsset is { BreakerClosed: false } ? "GEN-001 breaker is OPEN."
                            : (plant.DieselSpoolUpTicksRemaining > 0 ? "GEN-001 cranking and synchronizing."
                                : (plant.DieselFuelReservePct <= 0.5 ? "GEN-001 fuel tank is empty (0.0%)."
                                    : (plant.DieselFailedToStartLocked ? "GEN-001 start lockout active."
                                        : "GEN-001 output voltage is 0 V AC (not running).")))))));

        AtsBessToolTip = !plant.IsAtsBuilt
            ? "ATS-001 is not built."
            : (bessFeedLive
                ? "Lock ATS-001 to BES-001 islanded PCS feed."
                : (plant.BessCapacityMwh <= 0.01 ? "BESS is not built."
                    : (plant.BessThermalLockoutActive ? "BESS thermal lockout active."
                        : (plant.BessSocPct < PlantAndBessSensorDescriptors.BessSysSocCriticalPct ? $"BESS SoC is below {PlantAndBessSensorDescriptors.BessSysSocCriticalPct:F0}% ({plant.BessSocPct:F1}%)."
                            : (besAsset?.LotoLocked == true ? "BES-001 is in Electrical LOTO."
                                : (besAsset is { BreakerClosed: false } ? "BES-001 breaker is OPEN."
                                    : (besAuxAsset?.LotoLocked == true ? "BES-AUX isolator is in Electrical LOTO."
                                        : (besAuxAsset is { BreakerClosed: false } ? "BES-AUX isolator is OPEN."
                                            : (!bessInBlackStart ? "BES-001 is not in Islanded Black-Start mode." : "BESS feed is faulted or offline.")))))))));

        AtsUpsToolTip = !plant.IsAtsBuilt
            ? "ATS-001 is not built."
            : (upsFeedLive
                ? "Lock ATS-001 to UPS-001 125 V DC battery feed."
                : (!plant.IsUpsBuilt ? "UPS-001 is not built."
                    : (upsAsset?.LotoLocked == true ? "UPS-001 is in Electrical LOTO."
                        : (upsAsset is { BreakerClosed: false } ? "UPS-001 breaker is OPEN."
                            : (plant.UpsOperatingMode == AuxUnitOperatingMode.IDLE_OFF ? "UPS-001 is in Idle / Off."
                                : (plant.UpsChargePct <= 0.1 ? "UPS-001 battery depleted (0%)."
                                    : (plant.UpsEnergizeTicksRemaining > 0 ? "UPS-001 inverter stabilizing."
                                        : "UPS-001 output voltage is 0 V DC.")))))));

        CanRunSequentialRampIn = plant.SubstationTier >= 1
            && !plant.UtilityBlackoutActive
            && !plant.PlantEmergencyActive
            && gridFeedLive
            && plant.AuxBusSource != AuxBusSource.DE_ENERGIZED;
        RampInToolTip = CanRunSequentialRampIn
            ? "Return station auxiliary bus to grid service and stage plant export onto the 138 kV POI."
            : (plant.SubstationTier < 1 ? "SUB-001 is not built."
                : (plant.PlantEmergencyActive ? "Plant Emergency Shutdown active."
                    : (plant.UtilityBlackoutActive ? "138 kV utility grid is offline."
                        : (plant.AuxBusSource == AuxBusSource.DE_ENERGIZED ? "Power to ATS-001 bus is at 0 V."
                            : "SUB-001 breaker is not closed and energized."))));

        bool rampInRunning = _pendingRampIn || plant.SequentialRampInActive;
        var trackedRampIn = _session.ResolveOneShot("ACTION_BTN:PLANT:SEQUENTIAL_RAMP_IN", "SUB-001", rampInRunning);
        RampInActionState = rampInRunning && trackedRampIn == ActionButtonLifecycleState.IDLE
            ? pausedOrExec
            : trackedRampIn;

        bool isStationBlackout = plant.AuxBusSource == AuxBusSource.DE_ENERGIZED;
        string gridStatus = plant.SubstationTier <= 0
            ? "TIER 0 (NO SUBSTATION)"
            : (plant.UtilityBlackoutActive ? "138kV UTILITY BLACKOUT" : "138kV UTILITY ONLINE");
        string auxText = dieselSpoolingUp
            ? "TRANSFERRING TO BACKUP DIESEL (SYNCHRONIZING)"
            : (_pendingAuxLabel is not null
                ? $"TRANSFERRING → {_pendingAuxLabel}"
                : (isStationBlackout ? "DE-ENERGIZED (CONTROL LOCKOUT)" : plant.AuxBusSource.ToString()));
        string dieselLockTag = plant.DieselFailedToStartLocked ? " [LOCKED]" : string.Empty;
        string rampStatusTag = plant.SequentialRampInActive
            ? "  •  Ramp-In: Staging Export"
            : (_pendingRampIn ? "  •  Ramp-In: Queued" : string.Empty);
        BlackStartSummary =
            $"{gridStatus}  •  Aux Bus: {auxText}{rampStatusTag}  •  Diesel Fuel: {plant.DieselFuelReservePct:F1}%{dieselLockTag} ({plant.DieselTotalRuntimeHours:F1} hr)  •  " +
            $"125V UPS: {plant.UpsChargePct:F0}% ({tel.StationDcBusVoltageV:F1} V)  •  Sync dHz: {tel.PoiSyncDeltaHz:F2}";
        BlackStartBrush = (plant.UtilityBlackoutActive || (isStationBlackout && (plant.IsAtsBuilt || plant.SubstationTier >= 1)))
            ? CriticalBrush
            : (plant.AuxBusSource is not (AuxBusSource.GRID_STATION_SERVICE or AuxBusSource.DE_ENERGIZED) ? WarningBrush : NominalBrush);

        if ((plant.IsAtsBuilt || plant.SubstationTier >= 1) && isStationBlackout)
        {
            DarkBlackoutRecoveryVisibility = Visibility.Visible;
            var facts = new List<string> { "PLANT BLACKOUT (AUX-403): Power to ATS-001 bus at 0 V. Remote SCADA switching locked." };
            if (plant.UtilityBlackoutActive)
            {
                facts.Add("138 kV utility grid offline.");
            }
            if (plant.IsDieselBuilt && genAsset is not null)
            {
                if (genAsset.LotoLocked)
                {
                    facts.Add("GEN-001 breaker OPEN (LOTO locked).");
                }
                else if (!genAsset.BreakerClosed)
                {
                    facts.Add($"GEN-001 breaker OPEN ({(plant.DieselOutputVoltageV >= 400.0 ? $"{plant.DieselOutputVoltageV:F0} V AC" : "0 V AC")}).");
                }
                if (plant.DieselFuelReservePct <= 0.5)
                {
                    facts.Add("GEN-001 fuel reserve depleted (0.0%).");
                }
                else if (plant.DieselFailedToStartLocked || plant.DieselStarterBatteryVoltageV < DispatchPricingPolicy.DieselStarterBatteryMinCrankV)
                {
                    facts.Add($"GEN-001 start lockout active (24 V starter battery: {plant.DieselStarterBatteryVoltageV:F1} V).");
                }
            }
            if (plant.IsUpsBuilt && upsAsset is not null)
            {
                if (upsAsset.LotoLocked)
                {
                    facts.Add("UPS-001 breaker OPEN (LOTO locked).");
                }
                else if (plant.UpsChargePct <= 0.1)
                {
                    facts.Add("UPS-001 battery depleted (0%).");
                }
                else if (!upsAsset.BreakerClosed)
                {
                    facts.Add($"UPS-001 breaker OPEN ({plant.UpsChargePct:F0}% SoC, {plant.UpsOutputVoltageV:F0} V DC).");
                }
            }
            DarkBlackoutRecoveryGuidance = string.Join(" ", facts);
        }
        else
        {
            DarkBlackoutRecoveryVisibility = Visibility.Collapsed;
            DarkBlackoutRecoveryGuidance = string.Empty;
        }
    }

    private void RefreshSwitchyardHeroAndRows(
        ScadaSnapshot snapshot,
        PlantBessGridState plant,
        PlantBessSubstationTelemetry tel,
        IReadOnlyDictionary<string, SupervisionHealthState> healthMap,
        bool hasSubstation,
        bool hasBess,
        ActionButtonLifecycleState pausedOrExec)
    {
        // Strict BL-133 greenfield parity: never synthesize phantom breakers when ElectricalAssets is empty!
        var rawAssets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var assets = rawAssets
            .OrderBy(static a => AssetSortOrder(a.AssetId))
            .ThenBy(static a => a.AssetId, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var sub = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
        var ats = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "ATS-001", StringComparison.OrdinalIgnoreCase));
        var ups = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase));
        var gen = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
        var bes = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));

        int closedCount = assets.Count(static a => a.BreakerClosed);
        int lotoCount = assets.Count(static a => a.LotoLocked);
        int feederCount = assets.Count(static a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase));

        // 5 Hero KPI Tiles matching switchyard-bess-redesign-mockup.html
        if (!hasSubstation || sub is null)
        {
            HeroPoiValue = "UNBUILT";
            HeroPoiSub = "Tier 0 Site Prep";
            HeroPoiValueBrush = BrightTextBrush;
            HeroPoiBorderBrush = NeutralRowBorderBrush;
        }
        else if (plant.UtilityBlackoutActive)
        {
            HeroPoiValue = "BLACKOUT 0.0 kV";
            HeroPoiSub = "Utility Loss | dHz ---";
            HeroPoiValueBrush = CriticalBrush;
            HeroPoiBorderBrush = CriticalBrush;
        }
        else
        {
            HeroPoiValue = "ONLINE 138.0 kV";
            HeroPoiSub = $"Exp {plant.PoiExportMw:F1}/{plant.EffectivePoiCapMw:F1} MW | dHz {tel.PoiSyncDeltaHz:F2}";
            HeroPoiValueBrush = BrightTextBrush;
            HeroPoiBorderBrush = NeutralRowBorderBrush;
        }

        if (!plant.IsAtsBuilt || ats is null)
        {
            HeroAuxValue = "UNBUILT";
            HeroAuxSub = "Build ATS-001";
            HeroAuxValueBrush = MutedBrush;
            HeroAuxBorderBrush = NeutralRowBorderBrush;
        }
        else
        {
            bool auxDead = plant.AuxBusSource == AuxBusSource.DE_ENERGIZED;
            bool auxNormal = plant.AuxBusSource == AuxBusSource.GRID_STATION_SERVICE;
            HeroAuxValue = plant.AuxBusSource switch
            {
                AuxBusSource.GRID_STATION_SERVICE => "GRID 480 V",
                AuxBusSource.BACKUP_DIESEL_GENERATOR => "DIESEL 480 V",
                AuxBusSource.BESS_ISLANDED_PCS => "BESS 480 V",
                AuxBusSource.UPS_BATTERY => "UPS 125 V DC",
                _ => "DARK 0 V"
            };
            string atsModeShort = plant.AtsTransferMode.ToString().Replace("MANUAL_", "MAN:");
            string atsStateShort = ats.LotoLocked ? "LOTO" : (ats.BreakerClosed ? "CLS" : "OPN");
            HeroAuxSub = $"Mode {atsModeShort} | {atsStateShort}";
            HeroAuxValueBrush = auxDead ? CriticalBrush : (auxNormal ? NominalBrush : WarningBrush);
            HeroAuxBorderBrush = auxDead ? CriticalBrush : (auxNormal ? NeutralRowBorderBrush : WarningBrush);
        }

        if (!plant.IsUpsBuilt || ups is null)
        {
            HeroUpsValue = "UNBUILT";
            HeroUpsSub = "Build UPS-001";
            HeroUpsValueBrush = MutedBrush;
            HeroUpsBorderBrush = NeutralRowBorderBrush;
        }
        else
        {
            bool upsCrit = !ups.LotoLocked && plant.UpsChargePct <= PlantAndBessSensorDescriptors.UpsSocCriticalPct;
            bool upsWarn = !ups.LotoLocked && !upsCrit && plant.UpsChargePct <= PlantAndBessSensorDescriptors.UpsSocWarningPct;
            HeroUpsValue = ups.LotoLocked
                ? $"LOTO ({plant.UpsChargePct:F0}%)"
                : $"{plant.UpsChargePct:F0}% | {plant.UpsOutputVoltageV:F0} V";
            bool charging = plant.AuxBusSource is not (AuxBusSource.DE_ENERGIZED or AuxBusSource.UPS_BATTERY)
                && ups.BreakerClosed && !ups.LotoLocked && plant.UpsOperatingMode == AuxUnitOperatingMode.AUTO_STANDBY && plant.UpsChargePct < 99.5;
            HeroUpsSub = $"{FormatUnitModeShort(plant.UpsOperatingMode)}{(charging ? " | Chg" : string.Empty)}";
            HeroUpsValueBrush = ups.LotoLocked ? LotoBrush : (upsCrit ? CriticalBrush : (upsWarn ? WarningBrush : BrightTextBrush));
            HeroUpsBorderBrush = ups.LotoLocked ? LotoBrush : (upsCrit ? CriticalBrush : (upsWarn ? WarningBrush : NeutralRowBorderBrush));
        }

        if (!plant.IsDieselBuilt || gen is null)
        {
            HeroGenValue = "UNBUILT";
            HeroGenSub = "Build GEN-001";
            HeroGenSubPrefix = "Build GEN-001";
            HeroGenBattVoltageText = string.Empty;
            HeroGenBattVoltageBrush = MutedBrush;
            HeroGenSubSuffix = string.Empty;
            HeroGenValueBrush = MutedBrush;
            HeroGenBorderBrush = NeutralRowBorderBrush;
        }
        else
        {
            bool genRunning = tel.DieselRunState == 1 || plant.DieselOutputVoltageV >= 400.0;
            bool genCrit = !gen.LotoLocked && (plant.DieselFuelReservePct <= PlantAndBessSensorDescriptors.DieselFuelCriticalPct
                || plant.DieselStarterBatteryVoltageV < DispatchPricingPolicy.DieselStarterBatteryMinCrankV
                || plant.DieselFailedToStartLocked);
            bool genWarn = !gen.LotoLocked && !genCrit && (plant.DieselFuelReservePct <= PlantAndBessSensorDescriptors.DieselFuelWarningPct
                || plant.DieselStarterBatteryVoltageV <= PlantAndBessSensorDescriptors.DieselStarterBatteryWarningV);
            HeroGenValue = gen.LotoLocked
                ? "LOTO"
                : (genRunning ? "RUN 480 V" : (plant.DieselSpoolUpTicksRemaining > 0 ? "SYNCH" : $"STBY {plant.DieselFuelReservePct:F0}%"));
            HeroGenSub = $"Batt {plant.DieselStarterBatteryVoltageV:F1} V | {plant.DieselTotalRuntimeHours:F1} hr";
            HeroGenSubPrefix = "Batt ";
            HeroGenBattVoltageText = $"{plant.DieselStarterBatteryVoltageV:F1} V";
            HeroGenBattVoltageBrush = plant.DieselStarterBatteryVoltageV > PlantAndBessSensorDescriptors.DieselStarterBatteryWarningV
                ? NominalBrush
                : (plant.DieselStarterBatteryVoltageV > DispatchPricingPolicy.DieselStarterBatteryMinCrankV ? WarningBrush : CriticalBrush);
            HeroGenSubSuffix = $" | {plant.DieselTotalRuntimeHours:F1} hr";
            HeroGenValueBrush = gen.LotoLocked ? LotoBrush : (genCrit ? CriticalBrush : (genWarn ? WarningBrush : BrightTextBrush));
            HeroGenBorderBrush = gen.LotoLocked ? LotoBrush : (genCrit ? CriticalBrush : (genWarn ? WarningBrush : NeutralRowBorderBrush));
        }

        if (assets.Count == 0)
        {
            HeroSwitchyardValue = "0 / 0 BUILT";
            HeroSwitchyardSub = "Tier 0 | No Feeders";
            HeroSwitchyardValueBrush = BrightTextBrush;
            HeroSwitchyardBorderBrush = NeutralRowBorderBrush;
        }
        else
        {
            HeroSwitchyardValue = $"{closedCount}/{assets.Count} CLOSED";
            HeroSwitchyardSub = $"{lotoCount} LOTO | {feederCount} FDR | Oil {tel.MainXfmrTopOilTempC:F1} C";
            HeroSwitchyardValueBrush = BrightTextBrush;
            HeroSwitchyardBorderBrush = lotoCount > 0 ? LotoBrush : NeutralRowBorderBrush;
        }

        if (!hasBess || bes is null)
        {
            HeaderBessPillText = "BESS: UNBUILT";
            HeaderBessPillForeground = MutedBrush;
            HeaderBessPillBorder = NeutralRowBorderBrush;
        }
        else if (plant.PlantEmergencyActive)
        {
            HeaderBessPillText = "BESS: PLANT EMERG";
            HeaderBessPillForeground = CriticalBrush;
            HeaderBessPillBorder = CriticalBrush;
        }
        else if (bes.FireActive)
        {
            HeaderBessPillText = "BESS: FIRE ACTIVE";
            HeaderBessPillForeground = CriticalBrush;
            HeaderBessPillBorder = CriticalBrush;
        }
        else
        {
            string modeShort = plant.BessPcsMode == BessPcsMode.AUTO_PLANT_BALANCE ? "AUTO" : plant.BessPcsMode.ToString();
            HeaderBessPillText = $"BESS: {plant.BessSocPct:F1}% SoC • {(bes.LotoLocked ? "LOTO" : modeShort)}";
            HeaderBessPillForeground = bes.LotoLocked ? LotoBrush : NominalBrush;
            HeaderBessPillBorder = bes.LotoLocked ? LotoBrush : NominalBrush;
        }

        if (assets.Count == 0)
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
                SwitchyardEmptyTitle = "TIER 0 GREENFIELD PRE-COMMISSIONING";
                SwitchyardEmptyMessage = "No electrical breakers exist yet. Order SUB-001, ATS-001, UPS-001, or GEN-001 in Construction... Feeders FDR-001 and FDR-002 appear automatically when Turbine #1 and Turbine #2 are built.";
            }
        }
        else
        {
            SwitchyardEmptyVisibility = Visibility.Collapsed;
            SwitchyardEmptyTitle = string.Empty;
            SwitchyardEmptyMessage = string.Empty;
        }

        var activeActuators = snapshot.ActiveActuators ?? Array.Empty<ActiveActuatorRecord>();
        bool bes001Loto = bes?.LotoLocked == true;
        var nextFeeders = new List<DynamicFeederBreakerItem>(assets.Count);
        foreach (var a in assets)
        {
            string scope = a.AssetId.ToUpperInvariant();
            string breakerMutex = $"{scope}:BREAKER";
            string lotoMutex = $"{scope}:ELEC_LOTO";
            string unitModeMutex = $"{scope}:UNIT_MODE";
            var breakerRejectReceipt = activeActuators.FirstOrDefault(r =>
                string.Equals(r.MutexGroupKey, breakerMutex, StringComparison.OrdinalIgnoreCase)
                && r.ProgressState == ActuatorProgressState.REJECTED);
            var lotoRejectReceipt = activeActuators.FirstOrDefault(r =>
                string.Equals(r.MutexGroupKey, lotoMutex, StringComparison.OrdinalIgnoreCase)
                && r.ProgressState == ActuatorProgressState.REJECTED);
            var modeRejectReceipt = activeActuators.FirstOrDefault(r =>
                string.Equals(r.MutexGroupKey, unitModeMutex, StringComparison.OrdinalIgnoreCase)
                && r.ProgressState == ActuatorProgressState.REJECTED);

            var (ctrlId, hostEntityId, compKey) = ResolveAssetControllerMetadata(a.AssetId);
            var ctrlState = healthMap.TryGetValue(ctrlId, out var hs) ? hs : SupervisionHealthState.ONLINE;
            bool ctrlCommsLoss = ctrlState is SupervisionHealthState.COMMS_LOSS or SupervisionHealthState.WATCHDOG_FAULT;

            // Sensor-verified control power lamp state (IEC 60073 flat 4-color parity; forced off on COMMS_LOSS)
            var cp = BreakerControlPowerEvaluator.Evaluate(a.AssetId, plant, healthMap);
            var (cpLabel, cpFill, cpBorder) = ctrlCommsLoss
                ? ("---", LampOffFillBrush, LampOffBorderBrush)
                : cp.State switch
                {
                    BreakerControlPowerState.ENERGIZED => ("PWR", LampOnFillBrush, LampOnBorderBrush),
                    BreakerControlPowerState.SENSOR_FAULT => ("FLT", LampFaultFillBrush, LampFaultBorderBrush),
                    _ => ("0V", LampOffFillBrush, LampOffBorderBrush)
                };
            string cpTooltip = ctrlCommsLoss
                ? $"Control Power: COMMS LOSS ({ctrlId} telemetry unavailable)"
                : $"Control Power: {cp.State} ({cp.BackingSensorId}: {cp.ReadingDisplay})\n{cp.Reason}";

            bool isGenRunning = string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase)
                && (plant.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
                    || plant.DieselSpoolUpTicksRemaining > 0
                    || plant.DieselTestRunTicksRemaining > 0
                    || tel.DieselRunState == 1);

            bool isBlackStartEmergencyReconnect = (string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase))
                && plant.PlantEmergencyPhase is PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION
                    or PlantEmergencyPhase.STEP_8_READY_FOR_RESET
                    or PlantEmergencyPhase.STEP_9_SYS_ARMING;
            bool besAuxBlockedByBesLoto = string.Equals(a.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase) && bes001Loto;

            if (_pendingBreakerTargets.TryGetValue(a.AssetId, out var pb))
            {
                bool blockedByEmergency = plant.PlantEmergencyActive && !isBlackStartEmergencyReconnect;
                bool blockedByCp = cp.State != BreakerControlPowerState.ENERGIZED;
                bool blocked = pb.TargetClosed && (blockedByEmergency || blockedByCp || besAuxBlockedByBesLoto || a.LotoLocked || a.Faulted || a.EmergencyLockout || a.FireActive);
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
                        StatusMessage = breakerRejectReceipt?.StatusMessage
                            ?? (blockedByEmergency
                                ? $"{a.AssetId}: Breaker close failed. Plant Emergency isolation is active."
                                : (besAuxBlockedByBesLoto
                                    ? "BES-AUX: Close blocked while BES-001 is in Electrical LOTO (prevents ATS back-feed)."
                                    : (blockedByCp ? $"{a.AssetId}: {cp.Reason}" : $"{a.AssetId}: Breaker command rejected.")));
                        StatusBrush = CriticalBrush;
                    }
                }
            }

            if (_pendingLotoTargets.TryGetValue(a.AssetId, out var pl))
            {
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
                        StatusMessage = lotoRejectReceipt?.StatusMessage ?? $"{a.AssetId}: Electrical LOTO command rejected.";
                        StatusBrush = CriticalBrush;
                    }
                }
            }

            // 3-mode selector support (strictly UPS-001 and GEN-001)
            bool supportsUnitMode = string.Equals(a.AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase)
                || string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase);
            ActionButtonLifecycleState modeIdleState = ActionButtonLifecycleState.IDLE;
            ActionButtonLifecycleState modeAutoState = ActionButtonLifecycleState.IDLE;
            ActionButtonLifecycleState modeStartState = ActionButtonLifecycleState.IDLE;
            bool canCommandMode = false;
            if (supportsUnitMode)
            {
                var actualMode = string.Equals(a.AssetId, "UPS-001", StringComparison.OrdinalIgnoreCase)
                    ? plant.UpsOperatingMode
                    : plant.DieselOperatingMode;
                if (_pendingUnitModes.TryGetValue(a.AssetId, out var pm))
                {
                    bool settled = snapshot.Tick > pm.IssuedTick
                        && !_session.ActionButtons.TryGetPendingByMutex(unitModeMutex, out _);
                    if (actualMode == pm.TargetMode || modeRejectReceipt is not null || settled)
                    {
                        if (modeRejectReceipt is not null)
                        {
                            StatusMessage = modeRejectReceipt.StatusMessage ?? $"{a.AssetId}: Mode change rejected.";
                            StatusBrush = CriticalBrush;
                        }
                        _pendingUnitModes.Remove(a.AssetId);
                    }
                }

                AuxUnitOperatingMode effMode = _pendingUnitModes.TryGetValue(a.AssetId, out var pm2) ? pm2.TargetMode : actualMode;
                bool modePending = _pendingUnitModes.ContainsKey(a.AssetId) && effMode != actualMode;
                canCommandMode = !a.Faulted && !a.EmergencyLockout && !a.FireActive;

                ActionButtonLifecycleState ResolveModeBtn(AuxUnitOperatingMode m)
                {
                    if (modePending && effMode == m) return pausedOrExec;
                    return _session.ResolveStateful($"ACTION_BTN:AUX:UNIT_MODE:{m}", a.AssetId, effMode == m);
                }

                modeIdleState = ResolveModeBtn(AuxUnitOperatingMode.IDLE_OFF);
                modeAutoState = ResolveModeBtn(AuxUnitOperatingMode.AUTO_STANDBY);
                modeStartState = ResolveModeBtn(AuxUnitOperatingMode.START_RUN);
            }

            bool? pendingBreakerTarget = _pendingBreakerTargets.TryGetValue(a.AssetId, out var pbt) ? pbt.TargetClosed : null;
            bool? pendingLotoTarget = _pendingLotoTargets.TryGetValue(a.AssetId, out var plt)
                ? plt.TargetLocked
                : (a.LotoTransitionTicksRemaining > 0 ? a.PendingLotoTarget : null);
            bool isLoto = a.LotoLocked;
            bool isIsolated = !a.BreakerClosed;

            var (badge, brush, rowBg) = a.FireActive
                ? ("FIRE", CriticalBrush, FaultRowBgBrush)
                : (a.Faulted || a.EmergencyLockout
                    ? ("FAULTED", CriticalBrush, FaultRowBgBrush)
                    : (pendingLotoTarget.HasValue
                        ? (pendingLotoTarget.Value ? ("ENGAGING LOTO...", InfoBrush, LotoRowBgBrush) : ("REMOVING LOTO...", InfoBrush, DefaultRowBgBrush))
                        : (pendingBreakerTarget.HasValue
                            ? (pendingBreakerTarget.Value ? ("CLOSING...", InfoBrush, DefaultRowBgBrush) : ("OPENING...", InfoBrush, DefaultRowBgBrush))
                            : (isLoto
                                ? ("LOTO\nISOLATED", LotoBrush, LotoRowBgBrush)
                                : (isIsolated
                                    ? ("OPEN\nSTANDBY", WarningBrush, DefaultRowBgBrush)
                                    : ("CLOSED\nONLINE", NominalBrush, cp.State == BreakerControlPowerState.SENSOR_FAULT ? WarnRowBgBrush : DefaultRowBgBrush))))));

            string breakerCloseTag = "ACTION_BTN:SWITCHYARD:BREAKER:CLOSE";
            string breakerOpenTag = "ACTION_BTN:SWITCHYARD:BREAKER:OPEN";
            string breakerTag = (pendingBreakerTarget ?? !a.BreakerClosed) ? breakerCloseTag : breakerOpenTag;
            ActionButtonLifecycleState breakerActionState;
            string actionLabel;
            if (pendingBreakerTarget.HasValue)
            {
                actionLabel = pendingBreakerTarget.Value ? "Closing..." : "Opening...";
                breakerActionState = ResolveSwitchyardActionState(breakerTag, a.AssetId, hasLocalPendingTarget: true);
            }
            else
            {
                // Keep CONFIRMED_COMPLETE visible for its full 1400ms hold AND freeze the executed label
                // instead of prematurely flipping from "Open Breaker" to "Close Breaker" on the completion tick.
                string completedBreakerTag = a.BreakerClosed ? breakerCloseTag : breakerOpenTag;
                var completedBreakerState = _session.ResolveStateful(completedBreakerTag, a.AssetId, isConfirmedOnSnapshot: false);
                if (completedBreakerState == ActionButtonLifecycleState.CONFIRMED_COMPLETE)
                {
                    breakerActionState = ActionButtonLifecycleState.CONFIRMED_COMPLETE;
                    actionLabel = a.BreakerClosed ? "Close Breaker" : "Open Breaker";
                }
                else
                {
                    breakerActionState = ResolveSwitchyardActionState(breakerTag, a.AssetId, hasLocalPendingTarget: false);
                    actionLabel = a.BreakerClosed ? "Open Breaker" : "Close Breaker";
                }
            }

            // Spring-trip OPEN is always allowed at any voltage; CLOSE requires ENERGIZED control power and BES-AUX cross-interlock.
            bool canToggleBreaker = !pendingBreakerTarget.HasValue
                && !pendingLotoTarget.HasValue
                && (a.BreakerClosed || (!isLoto && !a.Faulted && !a.EmergencyLockout && !a.FireActive && !besAuxBlockedByBesLoto && cp.State == BreakerControlPowerState.ENERGIZED));

            string lotoOnTag = "ACTION_BTN:SWITCHYARD:LOTO:ON";
            string lotoOffTag = "ACTION_BTN:SWITCHYARD:LOTO:OFF";
            string lotoTag = (pendingLotoTarget ?? !isLoto) ? lotoOnTag : lotoOffTag;
            ActionButtonLifecycleState lotoActionState;
            string lotoBtnLabel;
            if (pendingLotoTarget.HasValue)
            {
                lotoBtnLabel = pendingLotoTarget.Value ? "Engaging LOTO..." : "Removing LOTO...";
                lotoActionState = ResolveSwitchyardActionState(lotoTag, a.AssetId, hasLocalPendingTarget: true);
            }
            else
            {
                string completedLotoTag = isLoto ? lotoOnTag : lotoOffTag;
                var completedLotoState = _session.ResolveStateful(completedLotoTag, a.AssetId, isConfirmedOnSnapshot: false);
                if (completedLotoState == ActionButtonLifecycleState.CONFIRMED_COMPLETE)
                {
                    lotoActionState = ActionButtonLifecycleState.CONFIRMED_COMPLETE;
                    lotoBtnLabel = isLoto ? "LOTO ON" : "LOTO OFF";
                }
                else
                {
                    lotoBtnLabel = isLoto ? "LOTO OFF" : "LOTO ON";
                    lotoActionState = isLoto
                        ? ActionButtonLifecycleState.LOTO_SELECTED
                        : ResolveSwitchyardActionState(lotoTag, a.AssetId, hasLocalPendingTarget: false);
                }
            }

            bool canToggleLoto = !pendingLotoTarget.HasValue
                && !pendingBreakerTarget.HasValue
                && (isLoto || (isIsolated && !isGenRunning));

            bool isLotoOnSelected = !pendingLotoTarget.HasValue && isLoto;
            bool isLotoOffSelected = !pendingLotoTarget.HasValue && !isLoto;

            // Keep the currently selected state button enabled (clicking it is a no-op in SetElectricalLoto)
            // so ScadaTheme.xaml's IsEnabled=False trigger never overrides LOTO_SELECTED or CONFIRMED_SELECTED!
            bool canEngageLoto = !pendingLotoTarget.HasValue
                && !pendingBreakerTarget.HasValue
                && ((isIsolated && !isGenRunning) || isLotoOnSelected);
            bool canRemoveLoto = !pendingLotoTarget.HasValue
                && !pendingBreakerTarget.HasValue
                && (isLoto || isLotoOffSelected);

            ActionButtonLifecycleState engageLotoActionState = pendingLotoTarget == true
                ? ResolveSwitchyardActionState(lotoOnTag, a.AssetId, hasLocalPendingTarget: true)
                : _session.ResolveStateful(lotoOnTag, a.AssetId, isConfirmedOnSnapshot: isLotoOnSelected, isLotoStyle: true);
            ActionButtonLifecycleState removeLotoActionState = pendingLotoTarget == false
                ? ResolveSwitchyardActionState(lotoOffTag, a.AssetId, hasLocalPendingTarget: true)
                : _session.ResolveStateful(lotoOffTag, a.AssetId, isConfirmedOnSnapshot: isLotoOffSelected);

            Brush rowBorderBrush = (a.FireActive || a.Faulted || a.EmergencyLockout)
                ? CriticalBrush
                : (isLoto
                    ? LotoBrush
                    : (cp.State == BreakerControlPowerState.SENSOR_FAULT || isIsolated ? WarningBrush : NeutralRowBorderBrush));

            string ctrlStatusText = $"[{ctrlId} • {ctrlState}]";
            Brush ctrlStatusBrush = ctrlState == SupervisionHealthState.ONLINE
                ? NominalBrush
                : (ctrlState == SupervisionHealthState.DEGRADED ? WarningBrush : CriticalBrush);

            bool highlighted = _highlightedAssetId is not null
                && string.Equals(a.AssetId, _highlightedAssetId, StringComparison.OrdinalIgnoreCase);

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
                RowBorderBrush: highlighted ? HighlightBorderBrush : rowBorderBrush,
                BreakerActionState: breakerActionState,
                LotoActionState: lotoActionState,
                ControlPowerState: cp.State,
                ControlPowerLabel: cpLabel,
                ControlPowerLampFill: cpFill,
                ControlPowerLampBorder: cpBorder,
                ControlPowerToolTip: cpTooltip,
                ControllerModuleId: ctrlId,
                ControllerStatusText: ctrlStatusText,
                ControllerStatusBrush: ctrlStatusBrush,
                SensorHostEntityId: hostEntityId,
                SensorComponentKey: compKey,
                SupportsUnitMode: supportsUnitMode,
                UnitModeVisibility: supportsUnitMode ? Visibility.Visible : Visibility.Collapsed,
                ModeIdleActionState: modeIdleState,
                ModeAutoActionState: modeAutoState,
                ModeStartActionState: modeStartState,
                CanCommandUnitMode: canCommandMode,
                IsHighlighted: highlighted,
                IsLotoLocked: isLoto,
                EngageLotoActionState: engageLotoActionState,
                RemoveLotoActionState: removeLotoActionState,
                CanEngageLoto: canEngageLoto,
                CanRemoveLoto: canRemoveLoto));
        }
        SyncInPlace(Feeders, nextFeeders);
    }

    private void SetAuxUnitMode(string? parameter)
    {
        if (string.IsNullOrWhiteSpace(parameter)) return;
        string[] parts = parameter.Split('|', 2, StringSplitOptions.TrimEntries);
        if (parts.Length != 2) return;
        string assetId = parts[0].ToUpperInvariant();
        if (!Enum.TryParse<AuxUnitOperatingMode>(parts[1], ignoreCase: true, out var targetMode)) return;

        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-aux-mode-{assetId}-{Guid.NewGuid():N}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: assetId,
            CommandType: CommandType.SET_AUX_UNIT_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = targetMode.ToString() }));

        if (res.IsValid)
        {
            _pendingUnitModes[assetId] = (targetMode, snap.Tick);
            StatusMessage = $"[{assetId}] Operating mode queued: {FormatUnitModeShort(targetMode)}.";
            StatusBrush = NominalBrush;
            RefreshFromSnapshot(snap);
        }
        else
        {
            StatusMessage = res.RejectionReason ?? $"[{assetId}] Operating mode change rejected.";
            StatusBrush = CriticalBrush;
        }
    }

    private void SetAtsTransferMode(string? modeName)
    {
        if (string.IsNullOrWhiteSpace(modeName)) return;
        if (!Enum.TryParse<AtsTransferMode>(modeName.Trim(), ignoreCase: true, out var targetMode)) return;

        var snap = _session.CurrentSnapshot;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-ats-mode-{Guid.NewGuid():N}",
            IssuedAtTick: snap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "ATS-001",
            CommandType: CommandType.SET_ATS_TRANSFER_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = targetMode.ToString() }));

        if (res.IsValid)
        {
            _pendingAtsMode = (targetMode, snap.Tick);
            StatusMessage = $"[ATS-001] Transfer mode queued: {FormatAtsModeDisplay(targetMode)}.";
            StatusBrush = targetMode == AtsTransferMode.MANUAL_OFF ? WarningBrush : NominalBrush;
            RefreshFromSnapshot(snap);
        }
        else
        {
            StatusMessage = res.RejectionReason ?? "[ATS-001] Transfer mode rejected.";
            StatusBrush = CriticalBrush;
        }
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
        var assets = snap.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var asset = assets.FirstOrDefault(a => string.Equals(a.AssetId, assetId, StringComparison.OrdinalIgnoreCase));
        if (asset is null)
        {
            StatusMessage = $"[{assetId}] Asset is not built yet. Commission it in Construction... first.";
            StatusBrush = WarningBrush;
            return;
        }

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

    private void SetElectricalLoto(string? assetId, bool targetLocked)
    {
        if (string.IsNullOrWhiteSpace(assetId)) return;
        var snap = _session.CurrentSnapshot;
        var asset = (snap.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>())
            .FirstOrDefault(a => string.Equals(a.AssetId, assetId, StringComparison.OrdinalIgnoreCase));
        if (asset is null)
        {
            StatusMessage = $"[{assetId}] Asset is not built yet. Commission it in Construction... first.";
            StatusBrush = WarningBrush;
            return;
        }
        if (asset.LotoLocked == targetLocked) return;
        ToggleElectricalLoto(assetId);
    }

    private void ToggleElectricalLoto(string? assetId)
    {
        if (string.IsNullOrWhiteSpace(assetId) || _pendingLotoTargets.ContainsKey(assetId) || _pendingBreakerTargets.ContainsKey(assetId))
        {
            return;
        }

        var preSnap = _session.CurrentSnapshot;
        var assets = preSnap.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var asset = assets.FirstOrDefault(a => string.Equals(a.AssetId, assetId, StringComparison.OrdinalIgnoreCase));
        if (asset is null)
        {
            StatusMessage = $"[{assetId}] Asset is not built yet. Commission it in Construction... first.";
            StatusBrush = WarningBrush;
            return;
        }

        bool currentlyLocked = asset.LotoLocked;
        if (!currentlyLocked && asset.BreakerClosed)
        {
            StatusMessage = $"[{assetId}] Open breaker before engaging Electrical LOTO.";
            StatusBrush = WarningBrush;
            return;
        }

        if (currentlyLocked && ConfirmRemoveElectricalLoto is not null && !ConfirmRemoveElectricalLoto(assetId))
        {
            StatusMessage = $"[{assetId}] Electrical LOTO removal cancelled.";
            StatusBrush = WarningBrush;
            return;
        }

        // Capture live snapshot AFTER modal confirmation returns so tick/EXECUTING state is never stale (Playtest #21).
        var liveSnap = _session.CurrentSnapshot;
        var cmdType = currentlyLocked ? CommandType.REMOVE_ELECTRICAL_LOTO : CommandType.ENGAGE_ELECTRICAL_LOTO;
        var res = _session.SubmitAction(new CommandEnvelope(
            CommandId: $"cmd-loto-{assetId}-{Guid.NewGuid():N}",
            IssuedAtTick: liveSnap.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: assetId,
            CommandType: cmdType,
            Payload: new Dictionary<string, string>()));

        if (res.IsValid)
        {
            _pendingLotoTargets[assetId] = (TargetLocked: !currentlyLocked, IssuedTick: liveSnap.Tick);
            RefreshFromSnapshot(liveSnap);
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
        if (tracked is ActionButtonLifecycleState.QUEUED_PAUSED
            or ActionButtonLifecycleState.EXECUTING
            or ActionButtonLifecycleState.REJECTED
            or ActionButtonLifecycleState.CONFIRMED_COMPLETE)
        {
            return tracked;
        }

        return hasLocalPendingTarget
            ? (_session.IsPaused ? ActionButtonLifecycleState.QUEUED_PAUSED : ActionButtonLifecycleState.EXECUTING)
            : ActionButtonLifecycleState.IDLE;
    }

    private static int AssetSortOrder(string assetId) => assetId.ToUpperInvariant() switch
    {
        "SUB-001" => 0,
        "ATS-001" => 1,
        "UPS-001" => 2,
        "GEN-001" => 3,
        "BES-001" => 4,
        "BES-AUX" => 5,
        _ => 10
    };

    private static (string ControllerId, string HostEntityId, string ComponentKey) ResolveAssetControllerMetadata(string assetId)
    {
        string id = assetId.ToUpperInvariant();
        return id switch
        {
            "SUB-001" => (PlantControllerIds.SubIedPoi, "SUB-001", "substation-poi"),
            "ATS-001" => (PlantControllerIds.AtsPlc, "ATS-001", "station-ats"),
            "UPS-001" => (PlantControllerIds.UpsPlc, "UPS-001", "station-ups"),
            "GEN-001" => (PlantControllerIds.GenRtuAux, "GEN-001", "diesel-gen"),
            "BES-001" => (PlantControllerIds.BesPlcBms, "BES-001", "bess-bank"),
            "BES-AUX" => (PlantControllerIds.BesPlcPcs, "BES-001", "bess-pcs"),
            "FDR-001" => (PlantControllerIds.Fdr1Ied, "FDR-001", "mv-feeder"),
            "FDR-002" => (PlantControllerIds.Fdr2Ied, "FDR-002", "mv-feeder"),
            _ when id.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase) => (PlantControllerIds.FeederIed(id), id, "mv-feeder"),
            _ => ($"{id}-PLC", id, "station-aux")
        };
    }

    private static string FormatUnitModeShort(AuxUnitOperatingMode mode) => mode switch
    {
        AuxUnitOperatingMode.IDLE_OFF => "Idle / Off",
        AuxUnitOperatingMode.AUTO_STANDBY => "Auto / Stby",
        AuxUnitOperatingMode.START_RUN => "Start / Run",
        _ => mode.ToString()
    };

    private static string FormatAtsModeDisplay(AtsTransferMode mode) => mode switch
    {
        AtsTransferMode.AUTO => "Auto",
        AtsTransferMode.MANUAL_GRID => "Manual: Grid",
        AtsTransferMode.MANUAL_DIESEL => "Manual: Diesel",
        AtsTransferMode.MANUAL_BESS => "Manual: BESS",
        AtsTransferMode.MANUAL_UPS => "Manual: UPS",
        AtsTransferMode.MANUAL_OFF => "Manual: Off",
        _ => mode.ToString()
    };
}
