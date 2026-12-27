using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.PlantBessGrid;

/// <summary>
/// Engine 3: Plant, Balance of Plant, BESS &amp; Grid Engine.
/// Aggregates turbine feeder output, manages Electrical Asset Isolation &amp; LOTO (BESS, MV feeders, Substation),
/// applies PPC posture commands, tracks lost-MWh attribution, and settles POI revenue against OpEx,
/// work-order costs, aborted-work penalties, LOTO breach fines, and municipal false-dispatch fines.
/// </summary>
public sealed partial class PlantBessGridEngine : ISimulationEngine
{
    private readonly MapEconomyProfile _economy;
    private readonly MapMarketProfile _market;
    private readonly int _mapMaxPads;

    public string ModuleId => "engine-plant-bess-grid";
    public EngineId EngineId => EngineId.PLANT_BESS_GRID;
    public CriticalityTier CriticalityTier => CriticalityTier.TIER_1_ENGINE_SUPERVISED;
    public int SimulatedLatencyTicks { get; }
    public TimeSpan WatchdogTimeout { get; }

    public PlantBessGridEngine(
        int simulatedLatencyTicks = 0,
        TimeSpan? watchdogTimeout = null,
        MapEconomyProfile? economyProfile = null,
        MapMarketProfile? marketProfile = null,
        int mapMaxPads = 48)
    {
        SimulatedLatencyTicks = simulatedLatencyTicks;
        WatchdogTimeout = watchdogTimeout ?? TimeSpan.FromSeconds(2);
        _economy = economyProfile ?? MapEconomyProfile.Default;
        _market = marketProfile ?? MapMarketProfile.Default;
        _mapMaxPads = Math.Max(1, mapMaxPads);
    }

    public Task<EngineTickOutput> ExecuteTickAsync(EngineTickInput input, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();

        var prev = input.ReadOnlyWorld.PlantBessGrid;
        var posture = prev.PlantPosture;
        var targetPosture = prev.TargetPlantPosture;
        int postureTicksRemaining = prev.PostureTransitionTicksRemaining;
        bool plantEmergencyActive = prev.PlantEmergencyActive;
        long? plantEmergencyInitiatedTick = prev.PlantEmergencyInitiatedTick;
        int plantEmergencyHoldMinutesRemaining = 0;
        var plantEmergencyPhase = prev.PlantEmergencyPhase;
        bool plantSafetyInspectionPassed = prev.PlantSafetyInspectionPassed;
        int plantEmergencyArmingTicksRemaining = prev.PlantEmergencyArmingTicksRemaining;
        bool plantEmergencyJustInitiatedThisTick = false;
        bool plantSysArmJustInitiatedThisTick = false;
        if (plantEmergencyActive && plantEmergencyPhase == PlantEmergencyPhase.NONE)
        {
            plantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION;
        }
        var assets = prev.SubstationTier <= 0
            ? (prev.ElectricalAssets ?? Array.Empty<ElectricalAssetState>()).ToList()
            : (prev.ElectricalAssets is { Count: > 0 }
                ? prev.ElectricalAssets
                : DispatchPricingPolicy.CreateDefaultElectricalAssets()).ToList();
        var bessMode = prev.BessPcsMode;
        var emitted = new List<EventEnvelope>();

        // 1. Apply incoming electrical LOTO breach, safety inspection, & completion events from WorkFleetEmergencyEngine.
        bool bessFireExtinguishedThisTick = false;
        bool nextFireDamageActive = prev.BessFireDamageActive;
        bool faultBessEnclosureSensors = false;
        bool healAllBessSensors = false;
        var clearSoftGlitchAssetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (var ev in input.IncomingEvents)
        {
            if (ev.EventType == "INTERNAL_PLANT_SAFETY_INSPECTION_PASSED"
                && plantEmergencyActive
                && plantEmergencyPhase == PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION)
            {
                plantSafetyInspectionPassed = true;
                plantEmergencyPhase = PlantEmergencyPhase.STEP_8_READY_FOR_RESET;
                continue;
            }
            if (ev.EventType == "INTERNAL_POST_INCIDENT_INSPECTION_CLEAR")
            {
                string normClearTarget = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(ev.TargetEntityId);
                clearSoftGlitchAssetIds.Add(normClearTarget);
                int cIdx = assets.FindIndex(a => string.Equals(a.AssetId, normClearTarget, StringComparison.OrdinalIgnoreCase));
                if (cIdx >= 0 && !assets[cIdx].FireActive && !assets[cIdx].Faulted)
                {
                    assets[cIdx] = assets[cIdx] with { EmergencyLockout = false };
                }
                continue;
            }
            if (ev.EventType == "LOTO_BREACH_EMERGENCY"
                && ev.Metadata is not null
                && ev.Metadata.TryGetValue("lotoScope", out var scope)
                && string.Equals(scope, nameof(LotoScope.ELECTRICAL_ASSET), StringComparison.OrdinalIgnoreCase))
            {
                string normBreachTarget = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(ev.TargetEntityId);
                int idx = assets.FindIndex(a => string.Equals(a.AssetId, normBreachTarget, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    bool causeFire = ev.Metadata.TryGetValue("causeFire", out var cf) && string.Equals(cf, "true", StringComparison.OrdinalIgnoreCase);
                    assets[idx] = assets[idx] with
                    {
                        BreakerClosed = false,
                        LotoLocked = false,
                        Faulted = true,
                        FireActive = causeFire || assets[idx].FireActive,
                        EmergencyLockout = true
                    };
                    if (causeFire && string.Equals(normBreachTarget, "BES-001", StringComparison.OrdinalIgnoreCase))
                    {
                        nextFireDamageActive = true;
                        faultBessEnclosureSensors = true;
                    }
                }
            }
            else if (ev.EventType == "WORK_ORDER_COMPLETED"
                && ev.Metadata is not null)
            {
                ev.Metadata.TryGetValue("templateId", out var compTpl);
                ev.Metadata.TryGetValue("workType", out var compWorkType);
                if (!IsNonRepairPlantTemplate(compTpl, compWorkType)
                    && ev.Metadata.TryGetValue("lotoScope", out var compScope)
                    && string.Equals(compScope, nameof(LotoScope.ELECTRICAL_ASSET), StringComparison.OrdinalIgnoreCase))
                {
                    string normCompTarget = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(ev.TargetEntityId);
                    int idx = assets.FindIndex(a => string.Equals(a.AssetId, normCompTarget, StringComparison.OrdinalIgnoreCase));
                    if (idx >= 0)
                    {
                        bool isBessTarget = string.Equals(normCompTarget, "BES-001", StringComparison.OrdinalIgnoreCase);
                        bool isMajorOverhaul = string.Equals(compTpl, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase);
                        if (isBessTarget && nextFireDamageActive && !isMajorOverhaul)
                        {
                            // Routine OEM service cannot clear post-fire severe damage lockout.
                            assets[idx] = assets[idx] with { FireActive = false };
                        }
                        else
                        {
                            assets[idx] = assets[idx] with
                            {
                                Faulted = false,
                                FireActive = false,
                                EmergencyLockout = false
                            };
                            if (isBessTarget && isMajorOverhaul)
                            {
                                nextFireDamageActive = false;
                                healAllBessSensors = true;
                            }
                        }
                    }
                }
            }
            else if (ev.EventType == "EMERGENCY_RESCUE_COMPLETED"
                && ev.Metadata is not null
                && ev.Metadata.TryGetValue("emergencyAgency", out var ag)
                && string.Equals(ag, nameof(EmergencyAgencyType.FIRE), StringComparison.OrdinalIgnoreCase))
            {
                string normRescueTarget = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(ev.TargetEntityId);
                int idx = assets.FindIndex(a => string.Equals(a.AssetId, normRescueTarget, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    bool isBessTarget = string.Equals(normRescueTarget, "BES-001", StringComparison.OrdinalIgnoreCase);
                    if (assets[idx].FireActive)
                    {
                        assets[idx] = assets[idx] with
                        {
                            FireActive = false,
                            Faulted = isBessTarget ? true : assets[idx].Faulted,
                            EmergencyLockout = isBessTarget ? true : assets[idx].EmergencyLockout,
                            BreakerClosed = isBessTarget ? false : assets[idx].BreakerClosed
                        };
                        if (isBessTarget)
                        {
                            bessFireExtinguishedThisTick = true;
                            nextFireDamageActive = true;
                            faultBessEnclosureSensors = true;
                        }
                    }
                    else if (isBessTarget && prev.BessOffGasDetected)
                    {
                        assets[idx] = assets[idx] with
                        {
                            Faulted = true,
                            EmergencyLockout = true,
                            BreakerClosed = false
                        };
                        bessFireExtinguishedThisTick = true;
                    }
                }
            }
        }

        // Ensure every active turbine feeder (FDR-001..FDR-008) is represented dynamically in ElectricalAssets (BL-005/BL-041).
        // Greenfield Tier 0->1 Substation no longer pre-creates GEN-001, FDR-001, or FDR-002 (BL-133).
        foreach (string fid in input.ReadOnlyWorld.TurbineFleet.Turbines
            .Select(static t => t.FeederId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (!assets.Any(a => string.Equals(a.AssetId, fid, StringComparison.OrdinalIgnoreCase)))
            {
                bool contractorHandoverLoto = input.Tick > 0;
                assets.Add(new ElectricalAssetState(
                    AssetId: fid,
                    DisplayName: $"MV Collector Feeder {fid} (34.5 kV)",
                    VoltageClass: "34.5 kV AC",
                    LinkedFeederOrScope: fid,
                    BreakerClosed: !contractorHandoverLoto,
                    LotoLocked: contractorHandoverLoto));
            }
        }

        var bessAssetPre = assets.FirstOrDefault(a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
        var auxBusSource = prev.AuxBusSource;
        double nextBessSocPct = prev.BessSocPct;
        double nextBessSohPct = prev.BessSohPct;
        double nextBessRatedPowerMw = Math.Max(0.0, prev.BessRatedPowerMw);
        double nextBessCapacityMwh = Math.Max(0.0, prev.BessCapacityMwh);
        int nextBessContainers = nextBessCapacityMwh <= 0.01
            ? 0
            : (prev.BessContainerCount > 0
                ? prev.BessContainerCount
                : BessSizingCatalog.ComputeContainerCount(nextBessCapacityMwh));
        double nextBessUnitEnergyMwh = prev.BessUnitEnergyMwh > 0.0
            ? prev.BessUnitEnergyMwh
            : BessSizingCatalog.DefaultUnitEnergyMwh;
        double bessExpansionCapexUsd = 0.0;

        // Initialize dynamic per-rack telemetry list (preserving empty [] on greenfield Tier 0 maps,
        // and synthesizing starter racks if a legacy save/test had BessSubstationTelemetry == null).
        List<BessRackTelemetry> workingRacks;
        if (prev.BessSubstationTelemetry is not null)
        {
            workingRacks = prev.BessSubstationTelemetry.SafeRacks.ToList();
        }
        else if (nextBessCapacityMwh > 0.01)
        {
            int rackCount = Math.Max(1, nextBessContainers > 0 ? nextBessContainers : 4);
            double rackPow = Math.Round(Math.Max(0.25, nextBessRatedPowerMw / rackCount), 3);
            double rackCapKwh = Math.Round((nextBessCapacityMwh * 1000.0) / rackCount, 1);
            workingRacks = new List<BessRackTelemetry>(rackCount);
            for (int ri = 1; ri <= rackCount; ri++)
            {
                double effKwh = BessRackTelemetry.ComputeEffectiveCapacityKwh(rackCapKwh, nextBessSohPct);
                double initCycles = Math.Round(Math.Max(0.0, (100.0 - nextBessSohPct) / 100.0 * BessRackTelemetry.FullLifeThermalCycles), 1);
                workingRacks.Add(new BessRackTelemetry(
                    RackId: $"BES-{100 + ri}",
                    MinCellMv: 3280.0,
                    MaxCellMv: 3292.0,
                    DeltaCellMv: 12.0,
                    MinTempC: 23.0,
                    MaxTempC: 25.0,
                    RackVoltageV: Math.Round(1215.0 + (nextBessSocPct * 2.15), 1),
                    RackTempC: 23.5,
                    RestingBaselineTempC: 22.0,
                    NominalPowerMw: rackPow,
                    NominalCapacityKwh: rackCapKwh,
                    EffectiveCapacityKwh: effKwh,
                    StoredEnergyKwh: Math.Round(effKwh * (nextBessSocPct / 100.0), 1),
                    RackSocPct: nextBessSocPct,
                    ChargeCurrentA: 0.0,
                    DischargeCurrentA: 0.0,
                    DcAcInverterTempC: 26.0,
                    AcDcChargerTempC: 26.0,
                    CellHealthPct: Math.Clamp(nextBessSohPct, 0.0, 100.0),
                    EquivalentChargeCycles: initCycles,
                    CoolantFlowPct: 92.0,
                    InitialCapexUsd: 1_300_000.0));
            }
        }
        else
        {
            workingRacks = new List<BessRackTelemetry>();
        }

        // If tick 0 test fixture overrode aggregate BessSocPct or BessSohPct directly on PlantBessGridState, propagate cleanly.
        if (prev.Tick == 0 && workingRacks.Count > 0)
        {
            double rackAvgSoc = workingRacks.Average(static r => r.RackSocPct);
            if (Math.Abs(prev.BessSocPct - rackAvgSoc) > 0.5)
            {
                for (int ri = 0; ri < workingRacks.Count; ri++)
                {
                    var rk = workingRacks[ri];
                    workingRacks[ri] = rk with
                    {
                        RackSocPct = Math.Clamp(prev.BessSocPct, 0.0, 100.0),
                        StoredEnergyKwh = Math.Round(rk.EffectiveCapacityKwh * (Math.Clamp(prev.BessSocPct, 0.0, 100.0) / 100.0), 1)
                    };
                }
            }
            double rackAvgSoh = workingRacks.Average(static r => r.CellHealthPct);
            if (Math.Abs(prev.BessSohPct - rackAvgSoh) > 0.5 && workingRacks.All(static r => r.CellHealthPct >= 98.0))
            {
                for (int ri = 0; ri < workingRacks.Count; ri++)
                {
                    var rk = workingRacks[ri];
                    double clampedHealth = Math.Clamp(prev.BessSohPct, 0.0, 100.0);
                    double effCap = BessRackTelemetry.ComputeEffectiveCapacityKwh(rk.NominalCapacityKwh, clampedHealth);
                    double eqCyc = Math.Round((100.0 - clampedHealth) / 100.0 * BessRackTelemetry.FullLifeThermalCycles, 1);
                    workingRacks[ri] = rk with
                    {
                        CellHealthPct = clampedHealth,
                        EquivalentChargeCycles = eqCyc,
                        EffectiveCapacityKwh = effCap,
                        StoredEnergyKwh = Math.Round(effCap * (rk.RackSocPct / 100.0), 1)
                    };
                }
            }
        }
        var emsRules = prev.SafeEmsRules;
        double nextRackTempC = prev.BessRackTempC;
        bool nextHvacFaulted = prev.BessHvacFaulted;
        bool nextThermalLockout = prev.BessThermalLockoutActive;
        bool nextThermalAutoPaused = prev.BessThermalAutoPaused;
        bool nextColdChargeLockout = prev.BessColdChargeLockoutActive;
        bool nextOffGasDetected = prev.BessOffGasDetected;
        if (bessFireExtinguishedThisTick)
        {
            ApplyBessFireSuppressionQuench(input.ReadOnlyWorld.WeatherSite.AmbientTempC, workingRacks, ref nextOffGasDetected, ref nextThermalLockout, ref nextRackTempC);
        }
        bool nextUtilityBlackout = prev.UtilityBlackoutActive;
        int nextUtilityBlackoutTicks = Math.Max(0, prev.UtilityBlackoutTicksRemaining);
        int nextAgcCurtailmentTicks = Math.Max(0, prev.AgcCurtailmentEventTicksRemaining);
        double nextDieselFuelPct = prev.DieselFuelReservePct;
        double dieselTankCapGal = prev.DieselTankCapacityGal > 0.0 ? prev.DieselTankCapacityGal : DispatchPricingPolicy.DieselTankCapacityGal;
        double nextDieselTotalHours = prev.DieselTotalRuntimeHours;
        double nextDieselServiceHours = prev.DieselHoursSinceLastService;
        var prevPlantInt = input.ReadOnlyWorld.SafeDomainInternal.SafePlantBessGrid;
        double nextDieselHealthPct = prevPlantInt.DieselHealthPct;
        double nextDieselLifespanPct = Math.Clamp(prevPlantInt.DieselLifespanPct, 0.0, 100.0);
        double nextDieselStarterBattV = prev.DieselStarterBatteryVoltageV > 0.0
            ? Math.Clamp(prev.DieselStarterBatteryVoltageV, 16.0, DispatchPricingPolicy.DieselStarterBatteryFullChargeV)
            : DispatchPricingPolicy.DieselStarterBatteryNominalV;
        bool nextDieselAtsAutoStarted = prev.DieselAtsAutoStarted;
        int nextDieselAtsRetransferTicks = Math.Max(0, prev.DieselAtsRetransferTicksRemaining);
        int nextDieselAtsStartDelayTicks = Math.Max(0, prev.DieselAtsStartDelayTicksRemaining);
        bool justEnteredUpsThisTick = false;
        int nextDieselLastTestDay = prev.DieselLastTestDay;
        int nextDieselLastTestMin = prev.DieselLastTestMinuteOfDay;
        bool nextDieselLocked = prev.DieselFailedToStartLocked;
        int nextDieselTestTicks = Math.Max(0, prev.DieselTestRunTicksRemaining - Math.Max(1, input.SimulatedMinutesPerTick));
        int nextDieselSpoolUpTicks = prev.DieselSpoolUpTicksRemaining;
        bool dieselSpoolUpJustStartedThisTick = false;
        var dieselRng = input.Rng.DeriveSubstream("backup-diesel");
        int dieselCurrentDay = Math.Max(1, input.ReadOnlyWorld.WeatherSite.DayNumber);
        int dieselCurrentMin = Math.Clamp(input.ReadOnlyWorld.WeatherSite.MinuteOfDay, 0, 1439);
        double nextUpsChargePct = prev.UpsChargePct;
        bool nextIsUpsBuilt = prev.IsUpsBuilt;
        bool nextIsAtsBuilt = prev.IsAtsBuilt;
        bool nextIsDieselBuilt = prev.IsDieselBuilt;
        var nextUpsMode = prev.UpsOperatingMode;
        var nextDieselMode = prev.DieselOperatingMode;
        var nextAtsMode = prev.AtsTransferMode;
        int nextUpsEnergizeTicks = Math.Max(0, prev.UpsEnergizeTicksRemaining);
        double nextUpsOutputV = prev.UpsOutputVoltageV;
        double nextDieselOutputV = prev.DieselOutputVoltageV;
        double nextAtsBusV = prev.AtsBusVoltageV;
        bool nextRampInActive = prev.SequentialRampInActive;
        int nextRampInTicks = prev.SequentialRampInRemainingTicks;
        int nextSubstationTier = prev.SubstationTier;
        bool nextEconCurtailEnabled = prev.EconomicCurtailmentEnabled;
        double nextEconCurtailFloor = prev.EconomicCurtailmentFloorUsdPerMwh;
        double? nextManualPoiCap = prev.ManualPoiCapMw;
        double? nextAgcCap = prev.AgcCurtailmentCapMw;
        double nextTransmissionCap = prev.TransmissionCongestionCapMw > 0.0
            ? prev.TransmissionCongestionCapMw
            : _market.TransmissionLineCapMw;
        int nextRampViolations = prev.RampRateViolationCount;
        double nextBaseloadBoostMw = prev.BaseloadCapacityBoostMw;
        double nextBaseloadPriceMult = prev.BaseloadPriceMultiplier > 0.0 ? prev.BaseloadPriceMultiplier : 1.0;
        int nextBaseloadTicks = Math.Max(0, prev.BaseloadEventTicksRemaining - Math.Max(1, input.SimulatedMinutesPerTick));
        string? nextBaseloadLabel = prev.ActiveBaseloadEventLabel;
        if (nextBaseloadTicks == 0)
        {
            if (prev.BaseloadEventTicksRemaining > 0)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"grid-baseload-end-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "ISO_BASELOAD_CAPACITY_CALL_ENDED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-113",
                    Summary: $"SYSOP: Regional ISO capacity call ({prev.ActiveBaseloadEventLabel ?? "Baseload Outage"}) concluded. Grid demand and spot LMP returning to seasonal curve.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-IED-POI",
                        ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)"
                    }));
            }
            nextBaseloadBoostMw = 0.0;
            nextBaseloadPriceMult = 1.0;
            nextBaseloadLabel = null;
        }
        double rampViolationPenaltyUsd = 0.0;
        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == "SUBSTATION_UPGRADED"))
        {
            if (ev.Metadata is not null
                && ev.Metadata.TryGetValue("newTier", out var rawTier)
                && int.TryParse(rawTier, CultureInfo.InvariantCulture, out int parsedTier))
            {
                int prevTier = nextSubstationTier;
                int clampedNext = Math.Clamp(parsedTier, 1, ExpansionPricingPolicy.MaxSubstationTier);
                if (clampedNext == prevTier + 1)
                {
                    nextSubstationTier = clampedNext;
                }
                else if (clampedNext > prevTier && prevTier >= 1)
                {
                    nextSubstationTier = Math.Min(prevTier + 1, ExpansionPricingPolicy.MaxSubstationTier);
                }

                // Greenfield Tier 0 -> Tier 1 Substation handover: contractor installs ONLY SUB-001 OPEN and IN LOTO.
                // Feeders (FDR-001/002+) appear dynamically when their first turbine is built, and UPS/ATS/GEN are built independently (BL-133).
                if (prevTier <= 0 && nextSubstationTier >= 1)
                {
                    if (!assets.Any(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase)))
                    {
                        assets.Add(new ElectricalAssetState("SUB-001", "Central Switchyard & Main Substation", "34.5 kV → 138 kV", "POI Main HV Breaker", BreakerClosed: false, LotoLocked: true));
                    }
                    // Newly installed greenfield substation remains de-energized until operator energizes Aux Bus and closes SUB-001.
                    if (!IsAtsOnline(nextIsAtsBuilt, assets, nextAtsMode))
                    {
                        auxBusSource = AuxBusSource.DE_ENERGIZED;
                    }
                }
            }
        }
        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == "BESS_RACK_COMMISSIONED"))
        {
            if (ev.Metadata is not null && ev.Metadata.TryGetValue("rackId", out var rackId) && !string.IsNullOrWhiteSpace(rackId))
            {
                if (!workingRacks.Any(r => string.Equals(r.RackId, rackId, StringComparison.OrdinalIgnoreCase)))
                {
                    double nomPow = ev.Metadata.TryGetValue("nominalPowerMw", out var rawP) && double.TryParse(rawP, CultureInfo.InvariantCulture, out var pp) ? pp : 1.0;
                    double nomCapKwh = ev.Metadata.TryGetValue("nominalCapacityKwh", out var rawC) && double.TryParse(rawC, CultureInfo.InvariantCulture, out var pc) ? pc : 4000.0;
                    double initCapex = ev.Metadata.TryGetValue("capexUsd", out var rawCapex) && double.TryParse(rawCapex, CultureInfo.InvariantCulture, out var pcap) ? pcap : 1_300_000.0;
                    double initSoc = BessRackTelemetry.ConstructionMaxSocPct; // Commissioned at 45% storage SoC.
                    workingRacks.Add(new BessRackTelemetry(
                        RackId: rackId,
                        MinCellMv: 3260.0,
                        MaxCellMv: 3268.0,
                        DeltaCellMv: 8.0,
                        MinTempC: 21.5,
                        MaxTempC: 23.0,
                        RackVoltageV: Math.Round(1215.0 + (initSoc * 2.15), 1),
                        RackTempC: 22.0,
                        RestingBaselineTempC: 22.0,
                        NominalPowerMw: nomPow,
                        NominalCapacityKwh: nomCapKwh,
                        EffectiveCapacityKwh: nomCapKwh,
                        StoredEnergyKwh: Math.Round(nomCapKwh * (initSoc / 100.0), 1),
                        RackSocPct: initSoc,
                        ChargeCurrentA: 0.0,
                        DischargeCurrentA: 0.0,
                        DcAcInverterTempC: 24.0,
                        AcDcChargerTempC: 24.0,
                        CellHealthPct: 100.0,
                        EquivalentChargeCycles: 0.0,
                        CoolantFlowPct: 92.0,
                        InitialCapexUsd: initCapex));
                }

                if (!assets.Any(a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase)))
                {
                    // Contractor installs initial BESS yard open and in LOTO; operator removes LOTO and closes breaker to bring online.
                    assets.Insert(0, new ElectricalAssetState("BES-001", "BESS Main Power Breaker", "34.5 kV AC", "LFP Yard Grid Tie", BreakerClosed: false, LotoLocked: true));
                }
                if (!assets.Any(a => string.Equals(a.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase)))
                {
                    assets.Insert(1, new ElectricalAssetState("BES-AUX", "BESS-to-ATS Aux Isolator", "480 V AC", "Prevents ATS Back-Feed During LOTO", BreakerClosed: false, LotoLocked: true));
                }
            }
        }

        ApplyBessRackCellRefreshedEvents(
            input.Tick, input.IncomingEvents, assets, workingRacks, emitted,
            ref nextFireDamageActive, ref healAllBessSensors);

        double debugCashDeltaUsd = 0.0;
        double? debugCashOverrideUsd = null;
        double? debugBessSocOverridePct = null;

        ApplyBessWorkOrderFaultClearing(
            input.Tick, input.IncomingEvents, workingRacks, emitted,
            ref nextHvacFaulted, ref nextThermalLockout, ref nextOffGasDetected, ref nextFireDamageActive, ref nextRackTempC,
            out bool majorOverhaulCompleted);
        if (majorOverhaulCompleted)
        {
            healAllBessSensors = true;
            ClearBessAssetLockoutFlags(assets);
        }
        if (clearSoftGlitchAssetIds.Contains("BES-001") && !nextFireDamageActive && !nextHvacFaulted && !nextOffGasDetected)
        {
            var bChk = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
            if (bChk is null || (!bChk.FireActive && !bChk.Faulted))
            {
                nextThermalLockout = false;
            }
        }

        // BL-032: Track main 138kV substation transformer radiator fouling & DGA cleanup strictly on cooling/HV maintenance targeting SUB-001.
        bool substationCoolingServiced = input.IncomingEvents.Any(static ev =>
            ev.EventType == "WORK_ORDER_COMPLETED"
            && ev.Metadata is not null
            && ev.Metadata.TryGetValue("templateId", out var tid)
            && (string.Equals(tid, "pw-substation-cooling", StringComparison.OrdinalIgnoreCase)
                || (string.Equals(tid, "ec-hv-electrical-contractor", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(ev.TargetEntityId, "SUB-001", StringComparison.OrdinalIgnoreCase))));
        bool xfmrDgaCreepTriggered = false;

        bool TryStartDieselGenerator(string contextLabel) =>
            TryStartDieselGeneratorCore(
                contextLabel,
                input.Tick,
                assets,
                emitted,
                nextDieselFuelPct,
                nextDieselLifespanPct,
                nextDieselServiceHours,
                dieselCurrentDay,
                nextDieselLastTestDay,
                dieselRng.NextUnitDouble,
                ref nextDieselLocked,
                ref nextDieselStarterBattV);

        void TriggerStationBlackoutLockout(string causeSummary)
        {
            if (auxBusSource != AuxBusSource.DE_ENERGIZED)
            {
                auxBusSource = AuxBusSource.DE_ENERGIZED;
                nextDieselAtsAutoStarted = false;
                nextDieselAtsRetransferTicks = 0;
                nextDieselAtsStartDelayTicks = 0;
                nextDieselSpoolUpTicks = 0;
                nextAtsBusV = 0.0;
                bool anyAuxAssetBuilt = nextSubstationTier >= 1 || nextIsAtsBuilt || nextIsUpsBuilt || nextIsDieselBuilt;
                if (anyAuxAssetBuilt)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"aux-blackout-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: nextIsAtsBuilt ? "ATS-001" : "SUB-001",
                        EventType: "STATION_AUX_BLACKOUT",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "AUX-403",
                        Summary: "Station auxiliary bus de-energized (0 V). Remote SCADA switching disabled.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = nextIsAtsBuilt ? "ATS-001-PLC" : "SUB-001-RTU-AUX",
                            ["sensorId"] = nextIsAtsBuilt ? "ATS-001-BUS-V" : "SUB-001-AUX-BUSV",
                            ["readingDisplay"] = "0 V (de-energized)",
                            ["sensorSource"] = nextIsAtsBuilt ? "ATS Output Bus Voltage (ATS-001-PLC)" : "Station Auxiliary 480 V Bus Voltage (SUB-001-RTU-AUX)"
                        }));
                }
            }
        }

        // BL-133: Handle greenfield BUILD_UPS_001, BUILD_ATS_001, BUILD_GEN_001 commissioning events.
        ApplyGreenfieldAuxBuildCommissioning(
            input.IncomingEvents,
            assets,
            ref nextIsUpsBuilt,
            ref nextIsAtsBuilt,
            ref nextIsDieselBuilt,
            ref nextUpsMode,
            ref nextDieselMode,
            ref nextAtsMode,
            ref nextUpsChargePct,
            ref nextUpsOutputV,
            ref nextDieselFuelPct,
            ref nextDieselStarterBattV,
            ref nextDieselOutputV,
            ref nextAtsBusV);

        // Advance UPS-001 1-tick inverter voltage stabilization after START_RUN (BL-133).
        if (nextUpsEnergizeTicks > 0)
        {
            nextUpsEnergizeTicks = Math.Max(0, nextUpsEnergizeTicks - Math.Max(1, input.SimulatedMinutesPerTick));
            if (nextUpsEnergizeTicks == 0 && nextIsUpsBuilt && nextUpsMode != AuxUnitOperatingMode.IDLE_OFF && nextUpsChargePct > 0.1)
            {
                nextUpsOutputV = 125.0;
                emitted.Add(new EventEnvelope(
                    EventId: $"ups-energized-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "UPS-001",
                    EventType: "UPS_OUTPUT_ENERGIZED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "UPS-102",
                    Summary: "UPS-001: 125 V DC output stabilized and energized (UPS-001-OUT-V: 125.0 V DC).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "UPS-001-PLC",
                        ["sensorId"] = "UPS-001-OUT-V",
                        ["sensorSource"] = "Station Emergency UPS PLC (UPS-001-PLC)"
                    }));
            }
        }

        // Process Station UPS service/overhaul work order completions (BL-120).
        ApplyUpsWorkOrderCompletions(
            input.IncomingEvents,
            assets,
            emitted,
            input.Tick,
            nextIsUpsBuilt,
            ref nextUpsChargePct,
            ref nextUpsOutputV,
            nextUpsMode);

        // Process Backup Diesel Generator work order completions (Inspect, Service, Test, Major Overhaul, Bulk Fuel Delivery)
        ProcessDieselWorkOrderCompletions(
            input,
            assets,
            emitted,
            dieselTankCapGal,
            dieselCurrentDay,
            dieselCurrentMin,
            nextIsUpsBuilt,
            nextIsAtsBuilt,
            nextAtsMode,
            nextDieselMode,
            TryStartDieselGenerator,
            ref auxBusSource,
            ref nextUpsChargePct,
            ref nextDieselOutputV,
            ref nextDieselFuelPct,
            ref nextDieselTotalHours,
            ref nextDieselServiceHours,
            ref nextDieselHealthPct,
            ref nextDieselLifespanPct,
            ref nextDieselStarterBattV,
            ref nextDieselLastTestDay,
            ref nextDieselLastTestMin,
            ref nextDieselLocked,
            ref nextDieselTestTicks,
            ref nextDieselAtsAutoStarted,
            ref nextDieselAtsRetransferTicks);

        AdvanceTimedGridAndAgcEvents(
            input.Tick, input.SimulatedMinutesPerTick, emitted,
            ref nextUtilityBlackout, ref nextUtilityBlackoutTicks,
            ref nextAgcCap, ref nextAgcCurtailmentTicks);

        // Apply ChaosEngine INTERNAL_EVENT_EFFECT & INTERNAL_WRENCH_EFFECT targeting BESS / Substation / MV Feeders.
        bool injectPlantSensorGlitch = false;
        var gridEventRng = input.Rng.DeriveSubstream("grid-event-duration");
        foreach (var ev in input.IncomingEvents.Where(e =>
            e.Tick == input.Tick
            && e.Metadata is not null
            && e.EventType is "INTERNAL_EVENT_EFFECT" or "INTERNAL_WRENCH_EFFECT"))
        {
            if (ev.EventType == "INTERNAL_EVENT_EFFECT" && ev.Metadata!.TryGetValue("eventId", out var eid))
            {
                if (string.Equals(eid, "bess-thermal-runaway-cascade", StringComparison.OrdinalIgnoreCase))
                {
                    if (nextBessCapacityMwh > 0.01)
                    {
                        nextHvacFaulted = true;
                        nextRackTempC = Math.Max(nextRackTempC, 42.0);
                        emitted.Add(new EventEnvelope(
                            EventId: $"bess-ev-hvac-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "BES-001",
                            EventType: "BESS_HVAC_DEGRADATION",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "BESS-201",
                            Summary: "BES-001: Container HVAC chiller loop fault detected. Rack cell temperatures rising.",
                            Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Master BMS PLC (BES-001-PLC-BMS)" }));
                    }
                }
                else if (string.Equals(eid, "subsea-export-cable-anchor-drag", StringComparison.OrdinalIgnoreCase))
                {
                    int fdrIdx = assets.FindIndex(a => string.Equals(a.AssetId, "FDR-001", StringComparison.OrdinalIgnoreCase));
                    if (fdrIdx >= 0)
                    {
                        assets[fdrIdx] = assets[fdrIdx] with { Faulted = true, BreakerClosed = false };
                        emitted.Add(new EventEnvelope(
                            EventId: $"subsea-fdr-trip-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "FDR-001",
                            EventType: "SUBSEA_CABLE_ANCHOR_FAULT",
                            Severity: AlarmSeverity.CRITICAL,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "MAR-401",
                            Summary: "Subsea 66 kV collector cable ground fault detected. Feeder breaker automatically opened to isolate feeder; remote reclose disabled.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = "FDR-001-IED",
                                ["sensorSource"] = "Subsea Feeder Relay"
                            }));
                    }
                }
                else if (string.Equals(eid, "nuclear-baseload-scram-capacity-call", StringComparison.OrdinalIgnoreCase))
                {
                    nextBaseloadBoostMw = 18.0;
                    nextBaseloadPriceMult = 1.45;
                    nextBaseloadTicks = 1440;
                    nextBaseloadLabel = "Nuclear Baseload Outage Capacity Request";
                    emitted.Add(new EventEnvelope(
                        EventId: $"grid-209-nuc-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "ISO_BASELOAD_CAPACITY_REQUEST",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GRID-209",
                        Summary: "SYSOP: ISO capacity call active. Regional nuclear unit outage (+18.0 MW demand, 1.45x spot LMP for 24h).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["eventId"] = eid,
                            ["controllerModuleId"] = "SUB-001-IED-POI",
                            ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)"
                        }));
                }
                else if (string.Equals(eid, "hydro-spillway-maintenance-capacity-call", StringComparison.OrdinalIgnoreCase))
                {
                    nextBaseloadBoostMw = 12.0;
                    nextBaseloadPriceMult = 1.35;
                    nextBaseloadTicks = 1080;
                    nextBaseloadLabel = "Hydro Spillway Maintenance Capacity Request";
                    emitted.Add(new EventEnvelope(
                        EventId: $"grid-209-hyd-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "ISO_BASELOAD_CAPACITY_REQUEST",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GRID-209",
                        Summary: "SYSOP: ISO capacity call active. Regional hydroelectric spillway maintenance (+12.0 MW demand, 1.35x spot LMP for 18h).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["eventId"] = eid,
                            ["controllerModuleId"] = "SUB-001-IED-POI",
                            ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)"
                        }));
                }
                else if (string.Equals(eid, "thermal-peaker-forced-outage-surge", StringComparison.OrdinalIgnoreCase))
                {
                    nextBaseloadBoostMw = 15.0;
                    nextBaseloadPriceMult = 1.55;
                    nextBaseloadTicks = 720;
                    nextBaseloadLabel = "Thermal Peaker Forced Outage Surge";
                    emitted.Add(new EventEnvelope(
                        EventId: $"grid-209-thm-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "ISO_BASELOAD_CAPACITY_REQUEST",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GRID-209",
                        Summary: "SYSOP: ISO capacity call active. Coal/gas peaker forced trip (+15.0 MW demand, 1.55x spot LMP for 12h).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["eventId"] = eid,
                            ["controllerModuleId"] = "SUB-001-IED-POI",
                            ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)"
                        }));
                }
                else if (string.Equals(eid, "negative-pricing-curtailment-wave", StringComparison.OrdinalIgnoreCase))
                {
                    double fleetRated = input.ReadOnlyWorld.TurbineFleet.Turbines.Sum(static t => t.RatedPowerMw);
                    nextAgcCap = Math.Round(Math.Max(2.0, fleetRated * 0.40), 2);
                    nextAgcCurtailmentTicks = (int)gridEventRng.NextRange(240, 481);
                }
                else if (string.Equals(eid, "substation-xfmr-cooling-dga-creep", StringComparison.OrdinalIgnoreCase))
                {
                    if (nextSubstationTier >= 1)
                    {
                        xfmrDgaCreepTriggered = true;
                    }
                }
                else if (string.Equals(eid, "substation-sf6-breaker-leak", StringComparison.OrdinalIgnoreCase))
                {
                    if (nextSubstationTier >= 1)
                    {
                        emitted.Add(new EventEnvelope(
                            EventId: $"sub-sf6-leak-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "SUB-001",
                            EventType: "SUBSTATION_SF6_GAS_LEAK",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "SUB-205",
                            Summary: "SUB-001: 138 kV main breaker SF6 dielectric gas pressure trending low (5.3 bar).",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = "SUB-001-IED-POI",
                                ["sensorId"] = "SUB-001-SF6-PRESS",
                                ["sensorSource"] = "138 kV Breaker SF6 Gas Pressure (SUB-001-IED-POI)"
                            }));
                    }
                }
                else if (string.Equals(eid, "regional-grid-blackout", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(eid, "utility-psps-blackout", StringComparison.OrdinalIgnoreCase))
                {
                    bool isPsps = string.Equals(eid, "utility-psps-blackout", StringComparison.OrdinalIgnoreCase);
                    nextUtilityBlackout = true;
                    nextUtilityBlackoutTicks = isPsps
                        ? (int)gridEventRng.NextRange(480, 1441)
                        : (int)gridEventRng.NextRange(180, 841);
                    int subBlkIdx = assets.FindIndex(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                    if (subBlkIdx >= 0)
                    {
                        assets[subBlkIdx] = assets[subBlkIdx] with { BreakerClosed = false };
                    }
                    emitted.Add(new EventEnvelope(
                        EventId: $"grid-blk-{eid}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: isPsps ? "UTILITY_PSPS_BLACKOUT" : "REGIONAL_GRID_BLACKOUT",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: isPsps ? "PSPS-401" : "GRID-401",
                        Summary: isPsps
                            ? "Utility Public Safety Power Shutoff (PSPS) active on 138 kV transmission line. Line de-energized; POI breaker automatically opened to isolate substation."
                            : "138 kV utility transmission voltage lost (0.0 kV). POI breaker automatically opened to isolate substation.",
                        Metadata: isPsps
                            ? new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = "SUB-001-IED-POI",
                                ["sensorSource"] = "Utility Dispatch PSPS"
                            }
                            : new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = "SUB-001-IED-POI",
                                ["sensorId"] = "SUB-001-POI-SYNC",
                                ["readingDisplay"] = "0.0 kV (Grid Loss)",
                                ["sensorSource"] = "POI ANSI 25 Synchroscope (SUB-001-IED-POI)"
                            }));
                }
            }
            else if (ev.EventType == "INTERNAL_WRENCH_EFFECT" && ev.Metadata!.TryGetValue("targetEntityId", out var wTarget))
            {
                bool isBessTarget = wTarget.Contains("bess", StringComparison.OrdinalIgnoreCase)
                    || wTarget.Contains("BES-", StringComparison.OrdinalIgnoreCase);
                bool isSubTarget = wTarget.Contains("sub", StringComparison.OrdinalIgnoreCase)
                    || wTarget.Contains("SUB-", StringComparison.OrdinalIgnoreCase);
                bool isFeederTarget = wTarget.Contains("feeder", StringComparison.OrdinalIgnoreCase)
                    || wTarget.Contains("FDR-", StringComparison.OrdinalIgnoreCase);
                bool isTargetCommissioned = (isBessTarget && nextBessCapacityMwh > 0.01)
                    || (isSubTarget && nextSubstationTier >= 1)
                    || (isFeederTarget && assets.Any(a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase)));
                if (isTargetCommissioned)
                {
                    ev.Metadata.TryGetValue("category", out var wCat);
                    if (string.Equals(wCat, "SENSORS_TELEMETRY", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(wCat, "OT_CONTROLLERS", StringComparison.OrdinalIgnoreCase))
                    {
                        injectPlantSensorGlitch = true;
                    }
                    else if ((string.Equals(wCat, "MECHANICAL_ELECTRICAL", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(wCat, "MECHANICAL_ELECTRICAL_GLITCHES", StringComparison.OrdinalIgnoreCase))
                        && isBessTarget
                        && nextBessCapacityMwh > 0.01)
                    {
                        nextHvacFaulted = true;
                    }
                }
            }
        }

        // 2. Process operator PPC posture, BESS PCS mode & electrical isolation/LOTO commands.
        foreach (var cmd in input.Commands)
        {
            bool isBessLocalBlackStartBreakerClose = cmd.CommandType == CommandType.RESTORE_ELECTRICAL_ASSET
                && string.Equals(cmd.TargetEntityId, "BES-001", StringComparison.OrdinalIgnoreCase)
                && nextBessSocPct > 10.0
                && !nextThermalLockout;
            bool isGenLocalBlackStartBreakerClose = cmd.CommandType is CommandType.RESTORE_ELECTRICAL_ASSET or CommandType.CLOSE_ELECTRICAL_BREAKER
                && string.Equals(cmd.TargetEntityId, "GEN-001", StringComparison.OrdinalIgnoreCase);
            bool isBreakerOrModeCommand = cmd.CommandType is CommandType.ISOLATE_ELECTRICAL_ASSET
                or CommandType.OPEN_ELECTRICAL_BREAKER
                or CommandType.RESTORE_ELECTRICAL_ASSET
                or CommandType.CLOSE_ELECTRICAL_BREAKER
                or CommandType.SET_AUX_UNIT_MODE
                or CommandType.SET_ATS_TRANSFER_MODE;
            bool isBessLocalBlackStartMode = cmd.CommandType == CommandType.SET_BESS_PCS_MODE
                && cmd.Payload.TryGetValue("mode", out string? blkMode)
                && string.Equals(blkMode, nameof(BessPcsMode.ISLANDED_BLACK_START), StringComparison.OrdinalIgnoreCase);
            // Virtual SCADA Electrical LOTO set/remove is allowed at 0 V control power (BL-127 / BL-133)
            // so operators can never permanently soft-lock GEN-001, UPS-001, ATS-001, BES-001, BES-AUX, or SUB-001.
            bool isVirtualLotoCommand = cmd.CommandType is CommandType.REMOVE_ELECTRICAL_LOTO or CommandType.ENGAGE_ELECTRICAL_LOTO;

            if (auxBusSource == AuxBusSource.DE_ENERGIZED
                && cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                && cmd.CommandType != CommandType.SET_AUX_BLACK_START_SOURCE
                && cmd.CommandType != CommandType.PLANT_EMERGENCY_STOP
                && cmd.CommandType != CommandType.RESET_PLANT_EMERGENCY
                && !isVirtualLotoCommand
                && !isBreakerOrModeCommand
                && !isBessLocalBlackStartBreakerClose
                && !isGenLocalBlackStartBreakerClose
                && !isBessLocalBlackStartMode)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"aux-blk-cmd-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: cmd.TargetEntityId ?? "SUB-001",
                    EventType: "STATION_BLACKOUT_CONTROL_LOCKED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-403",
                    Summary: "SUB-001: Remote switching command blocked. Station auxiliary bus de-energized (Station Blackout).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorSource"] = "Substation Aux RTU (SUB-001-RTU-AUX)"
                    }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.REJECTED,
                    "SUB-001: Station auxiliary bus de-energized."));
                continue;
            }

            if (cmd.CommandType == CommandType.PLANT_EMERGENCY_STOP)
            {
                if (!plantEmergencyActive)
                {
                    plantEmergencyActive = true;
                    plantEmergencyInitiatedTick = input.Tick;
                    plantEmergencyHoldMinutesRemaining = 0;
                    plantSafetyInspectionPassed = false;
                    plantEmergencyPhase = PlantEmergencyPhase.STEP_1_GENERAL_ALARM_EVACUATION;
                    plantEmergencyJustInitiatedThisTick = true;
                    posture = PlantPosture.EMERGENCY_PLANT_TRIP;
                    targetPosture = null;
                    postureTicksRemaining = 0;

                    // BL-081 Step 1: Immediate GENERAL ALARM EMERGENCY alert (triggers ANSI S3.41 klaxon) + crew evacuation broadcast.
                    emitted.Add(new EventEnvelope(
                        EventId: $"plant-emerg-init-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "PLANT_EMERGENCY_SHUTDOWN_INITIATED",
                        Severity: AlarmSeverity.EMERGENCY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-400",
                        Summary: "GENERAL ALARM: ALL CREWS EVACUATE TO SAFETY ZONES. IMMEDIATE PLANT ISOLATION AND SHUTDOWN.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["commandSource"] = "PLANT EMERGENCY",
                            ["sensorSource"] = "CMD: PLANT EMERGENCY",
                            ["controllerModuleId"] = "SUB-001-IED-POI"
                        }));

                    emitted.Add(new EventEnvelope(
                        EventId: $"int-plant-emerg-evac-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "PLANT",
                        EventType: "INTERNAL_PLANT_EMERGENCY_EVACUATE",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                        AlarmCode: null,
                        Summary: "Internal bus broadcast: Plant Emergency GENERAL ALARM evacuation initiated.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["initiatedTick"] = input.Tick.ToString(CultureInfo.InvariantCulture)
                        }));
                }
                continue;
            }

            if (cmd.CommandType == CommandType.RESET_PLANT_EMERGENCY)
            {
                if (!plantEmergencyActive)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "PLANT: No active emergency lockout."));
                    continue;
                }
                if (plantEmergencyPhase == PlantEmergencyPhase.STEP_9_SYS_ARMING)
                {
                    continue;
                }
                if (plantEmergencyPhase != PlantEmergencyPhase.STEP_8_READY_FOR_RESET || !plantSafetyInspectionPassed)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"plant-emerg-rst-blk-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "PLANT_EMERGENCY_RESET_BLOCKED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-201",
                        Summary: "PLANT: SYS ARM blocked. Plant-wide safety inspection required before arming.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Plant Emergency Shutdown Controller",
                            ["phase"] = plantEmergencyPhase.ToString()
                        }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "PLANT: Safety inspection required before SYS ARM."));
                    continue;
                }

                // Multi-tick pulsing-Red Plant SYS ARM arming sequence (6 ticks across switchyard, BESS, and fleet interlocks).
                plantEmergencyPhase = PlantEmergencyPhase.STEP_9_SYS_ARMING;
                plantEmergencyArmingTicksRemaining = 6;
                plantSysArmJustInitiatedThisTick = true;
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.EXECUTING,
                    "PLANT: SYS ARM interlock verification underway across switchyard, BESS, and turbines.",
                    estimatedTicksRemaining: 6));
                continue;
            }

            if (cmd.CommandType == CommandType.SET_BESS_PCS_MODE
                && cmd.Payload.TryGetValue("mode", out string? rawBessMode)
                && Enum.TryParse<BessPcsMode>(rawBessMode, true, out var parsedBess))
            {
                bool postIsolationEmergencyPhase = plantEmergencyPhase is PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION
                    or PlantEmergencyPhase.STEP_8_READY_FOR_RESET
                    or PlantEmergencyPhase.STEP_9_SYS_ARMING;
                bool allowedDuringPlantEmergency = parsedBess == BessPcsMode.IDLE
                    || (postIsolationEmergencyPhase
                        && parsedBess is BessPcsMode.ISLANDED_BLACK_START
                            or BessPcsMode.CHARGE_ARBITRAGE
                            or BessPcsMode.CHARGE_CURTAILMENT);
                if (plantEmergencyActive && !allowedDuringPlantEmergency)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"emerg-bess-blk-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-001",
                        EventType: "PLANT_EMERGENCY_COMMAND_BLOCKED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-203",
                        Summary: "BES-001: PCS energize command failed. Plant Emergency isolation is active.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "Plant Emergency Shutdown Controller" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "BES-001: Plant Emergency active."));
                    continue;
                }
                bool bessLockedOut = bessAssetPre is not null && (!bessAssetPre.BreakerClosed || bessAssetPre.LotoLocked || bessAssetPre.Faulted);
                if (bessLockedOut)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"bess-locked-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-001",
                        EventType: "BESS_COMMAND_BLOCKED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "BESS-202",
                        Summary: "BES-001: PCS mode change blocked. BESS breaker open, faulted, or in electrical LOTO.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Power Conversion System (PCS)" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "BES-001: BESS breaker open, faulted, or in LOTO."));
                }
                else if (nextThermalLockout && parsedBess != BessPcsMode.IDLE)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"bess-therm-blk-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-001",
                        EventType: "BESS_COMMAND_BLOCKED",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "BESS-301",
                        Summary: "BES-001: PCS mode change blocked. BMS thermal lockout active.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Master BMS PLC (BES-001-PLC-BMS)" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "BES-001: BMS thermal lockout active."));
                }
                else if (auxBusSource == AuxBusSource.BESS_ISLANDED_PCS
                    && nextAtsMode == AtsTransferMode.MANUAL_BESS
                    && parsedBess != BessPcsMode.ISLANDED_BLACK_START)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"bess-isl-blk-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-001",
                        EventType: "BESS_COMMAND_BLOCKED",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "BESS-202",
                        Summary: "BES-001: PCS mode change blocked. ATS-001 is locked to MANUAL_BESS.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Power Conversion System (PCS)" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "BES-001: ATS-001 is locked to MANUAL_BESS."));
                }
                else if (parsedBess == BessPcsMode.ISLANDED_BLACK_START && nextBessSocPct <= 10.0)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"bess-blk-lowsoc-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-001",
                        EventType: "AUX_BUS_SWITCH_BLOCKED",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "AUX-202",
                        Summary: "SUB-001: Aux Bus transfer to BESS Islanded PCS blocked. BESS SoC <= 10%."));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "BES-001: BESS SoC too low for black-start."));
                }
                else
                {
                    bessMode = parsedBess;
                    emitted.Add(new EventEnvelope(
                        EventId: $"bess-mode-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-001",
                        EventType: "BESS_PCS_MODE_CHANGED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "BESS-101",
                        Summary: $"BES-001: PCS operating mode switched to {bessMode} (SoC {nextBessSocPct:F1}%).",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Power Conversion System (PCS)" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, $"BES-001: PCS mode set to {bessMode}."));
                }
            }
            else if (cmd.CommandType == CommandType.SET_BESS_EMS_RULES)
            {
                if (bessAssetPre is { LotoLocked: true })
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED,
                        "BES-001 ISOLATED: Electrical LOTO engaged. Controls locked out."));
                    continue;
                }

                emsRules = ParseBessEmsRulesCommand(cmd, emsRules);
                emitted.Add(new EventEnvelope(
                    EventId: $"bess-ems-rules-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "BES-001",
                    EventType: "BESS_EMS_RULES_UPDATED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "BESS-102",
                    Summary: $"BES-001: Rules updated (Arbitrage {(emsRules.AutoArbitrageEnabled ? "ON" : "OFF")}, {emsRules.ChargeSourcePriority}, SoC {emsRules.ReserveSocFloorPct:F0}%-{emsRules.MaxAutoSocPct:F0}%, ${emsRules.ChargeBelowUsdPerMwh:F0}/${emsRules.DischargeAboveUsdPerMwh:F0}, Thermal {(emsRules.ThermalManagementEnabled ? "ON" : "OFF")} {emsRules.MaxChargePowerPct:F0}%/{emsRules.MaxDischargePowerPct:F0}% Pause {emsRules.ThermalAutoPauseTempC:F0}°C, Loop {emsRules.ThermalLoopMode}).",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Master BMS PLC (BES-001-PLC-BMS)" }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED,
                    "BES-001: Rules updated."));
            }
            else if (cmd.CommandType == CommandType.SET_AUX_UNIT_MODE)
            {
                HandleAuxUnitModeCommand(
                    cmd, input.Tick, assets, emitted,
                    nextIsUpsBuilt, nextIsDieselBuilt, nextUpsChargePct,
                    nextDieselFuelPct, nextDieselLifespanPct, nextDieselServiceHours,
                    dieselCurrentDay, nextDieselLastTestDay, dieselRng.NextUnitDouble,
                    ref nextUpsMode, ref nextDieselMode, ref nextUpsEnergizeTicks,
                    ref nextUpsOutputV, ref nextDieselOutputV, ref nextDieselSpoolUpTicks,
                    ref dieselSpoolUpJustStartedThisTick, ref nextDieselAtsAutoStarted,
                    ref nextDieselLocked, ref nextDieselStarterBattV,
                    ref auxBusSource, ref nextAtsBusV);
            }
            else if (cmd.CommandType == CommandType.SET_ATS_TRANSFER_MODE
                && cmd.Payload.TryGetValue("mode", out string? rawAtsMode)
                && Enum.TryParse<AtsTransferMode>(rawAtsMode, true, out var parsedAtsMode))
            {
                if (!nextIsAtsBuilt)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "ATS-001 is not built."));
                }
                else
                {
                    var subAtsPre = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                    bool subOpenAtsPre = subAtsPre is null || !subAtsPre.BreakerClosed || subAtsPre.Faulted || subAtsPre.FireActive || subAtsPre.LotoLocked || subAtsPre.EmergencyLockout;
                    bool gridFeedAvail = nextSubstationTier >= 1 && !nextUtilityBlackout && !subOpenAtsPre;
                    bool dieselFeedAvail = nextIsDieselBuilt && IsAssetAvailable(assets, "GEN-001")
                        && (nextDieselOutputV >= 400.0 || auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR);
                    bool bessFeedAvail = nextBessCapacityMwh > 0.01 && nextBessSocPct > 10.0 && !nextThermalLockout
                        && bessMode == BessPcsMode.ISLANDED_BLACK_START
                        && IsAssetAvailable(assets, "BES-001") && IsBessAuxTieClosed(assets);
                    bool upsFeedAvail = IsUpsAvailableForAux(nextIsUpsBuilt, assets, nextUpsMode, nextUpsChargePct) && nextUpsOutputV >= 100.0;
                    bool atsClosed = IsAtsOnline(nextIsAtsBuilt, assets, parsedAtsMode);

                    if (parsedAtsMode == AtsTransferMode.MANUAL_OFF)
                    {
                        nextAtsMode = AtsTransferMode.MANUAL_OFF;
                        auxBusSource = AuxBusSource.DE_ENERGIZED;
                        nextAtsBusV = 0.0;
                        nextDieselAtsAutoStarted = false;
                        nextDieselAtsRetransferTicks = 0;
                        nextDieselAtsStartDelayTicks = 0;
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "ATS-001 transfer mode set to MANUAL_OFF."));
                    }
                    else if (parsedAtsMode == AtsTransferMode.MANUAL_GRID)
                    {
                        if (!gridFeedAvail)
                        {
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "ATS-001: 138 kV grid station service is not available."));
                        }
                        else
                        {
                            nextAtsMode = AtsTransferMode.MANUAL_GRID;
                            if (atsClosed)
                            {
                                auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                                nextAtsBusV = 480.0;
                                nextDieselAtsAutoStarted = false;
                                nextDieselAtsRetransferTicks = 0;
                                nextDieselAtsStartDelayTicks = 0;
                            }
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "ATS-001 transfer mode set to MANUAL_GRID."));
                        }
                    }
                    else if (parsedAtsMode == AtsTransferMode.MANUAL_DIESEL)
                    {
                        if (!dieselFeedAvail)
                        {
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "ATS-001: GEN-001 diesel feed is not live."));
                        }
                        else
                        {
                            nextAtsMode = AtsTransferMode.MANUAL_DIESEL;
                            if (atsClosed)
                            {
                                auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                                nextAtsBusV = 480.0;
                                nextDieselAtsAutoStarted = false;
                                nextDieselAtsRetransferTicks = 0;
                                nextDieselAtsStartDelayTicks = 0;
                            }
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "ATS-001 transfer mode set to MANUAL_DIESEL."));
                        }
                    }
                    else if (parsedAtsMode == AtsTransferMode.MANUAL_BESS)
                    {
                        if (!bessFeedAvail)
                        {
                            string bessRejectMsg = bessMode != BessPcsMode.ISLANDED_BLACK_START
                                ? "ATS-001: BES-001 is not in Islanded Black-Start mode."
                                : "ATS-001: BES-001 islanded PCS feed is not available.";
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, bessRejectMsg));
                        }
                        else
                        {
                            nextAtsMode = AtsTransferMode.MANUAL_BESS;
                            if (atsClosed)
                            {
                                auxBusSource = AuxBusSource.BESS_ISLANDED_PCS;
                                nextAtsBusV = 480.0;
                                nextDieselAtsAutoStarted = false;
                                nextDieselAtsRetransferTicks = 0;
                                nextDieselAtsStartDelayTicks = 0;
                            }
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "ATS-001 transfer mode set to MANUAL_BESS."));
                        }
                    }
                    else if (parsedAtsMode == AtsTransferMode.MANUAL_UPS)
                    {
                        if (!upsFeedAvail)
                        {
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "ATS-001: UPS-001 125 V DC feed is not live."));
                        }
                        else
                        {
                            nextAtsMode = AtsTransferMode.MANUAL_UPS;
                            if (atsClosed)
                            {
                                auxBusSource = AuxBusSource.UPS_BATTERY;
                                nextAtsBusV = 125.0;
                                nextDieselAtsAutoStarted = false;
                                nextDieselAtsRetransferTicks = 0;
                                nextDieselAtsStartDelayTicks = 0;
                                justEnteredUpsThisTick = true;
                            }
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "ATS-001 transfer mode set to MANUAL_UPS."));
                        }
                    }
                    else
                    {
                        nextAtsMode = AtsTransferMode.AUTO;
                        if (atsClosed && auxBusSource == AuxBusSource.DE_ENERGIZED)
                        {
                            if (gridFeedAvail) { auxBusSource = AuxBusSource.GRID_STATION_SERVICE; nextAtsBusV = 480.0; }
                            else if (bessFeedAvail) { auxBusSource = AuxBusSource.BESS_ISLANDED_PCS; nextAtsBusV = 480.0; }
                            else if (dieselFeedAvail) { auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR; nextAtsBusV = 480.0; }
                            else if (upsFeedAvail)
                            {
                                auxBusSource = AuxBusSource.UPS_BATTERY;
                                nextAtsBusV = 125.0;
                                nextDieselAtsStartDelayTicks = DispatchPricingPolicy.DieselAtsStartDelayMinutes;
                                justEnteredUpsThisTick = true;
                            }
                        }
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, "ATS-001 transfer mode set to AUTO."));
                    }
                }
            }
            else if (cmd.CommandType == CommandType.SET_AUX_BLACK_START_SOURCE
                && cmd.Payload.TryGetValue("source", out string? rawAuxSource)
                && Enum.TryParse<AuxBusSource>(rawAuxSource, true, out var parsedAux))
            {
                bool bessAvailForBlackStart = (bessAssetPre is null || (bessAssetPre.BreakerClosed && !bessAssetPre.LotoLocked && !bessAssetPre.Faulted && !nextThermalLockout && nextBessSocPct > 10.0))
                    && IsBessAuxTieClosed(assets);
                var subPre = assets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                bool subOpenPre = subPre is not null && (!subPre.BreakerClosed || subPre.Faulted || subPre.FireActive || subPre.LotoLocked || subPre.EmergencyLockout);

                if (parsedAux == AuxBusSource.BESS_ISLANDED_PCS && !bessAvailForBlackStart)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"aux-bess-blk-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-001",
                        EventType: "AUX_BUS_SWITCH_BLOCKED",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "AUX-202",
                        Summary: "Aux bus transfer to BESS Islanded PCS rejected. BESS unavailable, fault interlock engaged, or SoC <= 10.0 %.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["commandSource"] = "SET_AUX_BUS",
                            ["sensorSource"] = "CMD: SET_AUX_BUS"
                        }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        "SUB-001: BESS Islanded PCS unavailable."));
                }
                else if (parsedAux == AuxBusSource.BACKUP_DIESEL_GENERATOR)
                {
                    nextDieselAtsAutoStarted = false;
                    nextDieselAtsRetransferTicks = 0;
                    nextDieselAtsStartDelayTicks = 0;
                    if (auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR)
                    {
                        nextDieselSpoolUpTicks = 0;
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.PLANT_BESS_GRID,
                            cmd,
                            ActuatorProgressState.COMPLETED,
                            "SUB-001: Backup diesel generator already online."));
                    }
                    else if (nextDieselSpoolUpTicks > 0)
                    {
                        // Already cranking/synchronizing — keep active spool-up running cleanly.
                    }
                    else if (nextDieselMode == AuxUnitOperatingMode.IDLE_OFF)
                    {
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.PLANT_BESS_GRID,
                            cmd,
                            ActuatorProgressState.REJECTED,
                            "GEN-001 is in IDLE_OFF. Set GEN-001 to AUTO_STANDBY or START_RUN before black-start."));
                    }
                    else if (TryStartDieselGenerator("manual transfer"))
                    {
                        nextDieselSpoolUpTicks = 3;
                        dieselSpoolUpJustStartedThisTick = true;
                        emitted.Add(new EventEnvelope(
                            EventId: $"aux-dsl-start-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "SUB-001",
                            EventType: "DIESEL_GEN_STARTING",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "AUX-103",
                            Summary: "SUB-001: Backup diesel generator start initiated. Engine cranking and synchronizing to station auxiliary bus.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = "SUB-001-RTU-AUX",
                                ["sensorId"] = "GEN-001-DSL-RUN",
                                ["sensorSource"] = "Backup Diesel Run State (SUB-001-RTU-AUX)"
                            }));
                    }
                    else
                    {
                        if (nextUtilityBlackout)
                        {
                            TriggerStationBlackoutLockout("backup diesel start failed with utility grid offline");
                        }
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.PLANT_BESS_GRID,
                            cmd,
                            ActuatorProgressState.REJECTED,
                            "SUB-001: Backup diesel generator failed to start."));
                    }
                }
                else if (parsedAux == AuxBusSource.GRID_STATION_SERVICE && (nextUtilityBlackout || subOpenPre))
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"aux-grid-blk-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "AUX_BUS_SWITCH_BLOCKED",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "AUX-203",
                        Summary: nextUtilityBlackout
                            ? "SUB-001: Aux Bus transfer to utility grid blocked. 138 kV transmission line de-energized."
                            : "SUB-001: Aux Bus transfer to utility grid blocked. Main substation breaker open or isolated."));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        "SUB-001: Grid station service unavailable."));
                }
                else
                {
                    bool dieselWasActive = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
                        || nextDieselSpoolUpTicks > 0
                        || nextDieselTestTicks > 0;
                    nextDieselSpoolUpTicks = 0;
                    nextDieselTestTicks = 0;
                    nextDieselAtsAutoStarted = false;
                    nextDieselAtsRetransferTicks = 0;
                    nextDieselAtsStartDelayTicks = 0;
                    auxBusSource = parsedAux;
                    if (parsedAux == AuxBusSource.BESS_ISLANDED_PCS)
                    {
                        bessMode = BessPcsMode.ISLANDED_BLACK_START;
                        nextAtsMode = AtsTransferMode.MANUAL_BESS;
                    }
                    else if (parsedAux == AuxBusSource.GRID_STATION_SERVICE)
                    {
                        nextAtsMode = AtsTransferMode.AUTO;
                        if (bessMode == BessPcsMode.ISLANDED_BLACK_START)
                        {
                            bessMode = BessPcsMode.IDLE;
                        }
                    }
                    else if (bessMode == BessPcsMode.ISLANDED_BLACK_START)
                    {
                        bessMode = BessPcsMode.IDLE;
                    }
                    emitted.Add(new EventEnvelope(
                        EventId: $"aux-bus-sw-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "AUX_BUS_SOURCE_CHANGED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "AUX-101",
                        Summary: dieselWasActive
                            ? $"SUB-001: Station auxiliary bus transferred to {auxBusSource}. Backup diesel generator shut down."
                            : $"SUB-001: Station auxiliary black-start bus transferred to {auxBusSource}.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = "SUB-001-RTU-AUX",
                            ["sensorSource"] = "Substation Aux RTU (SUB-001-RTU-AUX)"
                        }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.COMPLETED,
                        $"SUB-001: Station auxiliary bus transferred to {auxBusSource}."));
                }
            }
            else if (cmd.CommandType == CommandType.START_SEQUENTIAL_RAMP_IN)
            {
                if (plantEmergencyActive)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"emerg-ramp-blk-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "PLANT_EMERGENCY_COMMAND_BLOCKED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-203",
                        Summary: "SUB-001: Sequential ramp-in command failed. Plant Emergency isolation is active.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "Plant Emergency Shutdown Controller" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "SUB-001: Plant Emergency isolation active."));
                    continue;
                }
                var subCur = assets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                bool subClosed = subCur is null || (subCur.BreakerClosed && !subCur.LotoLocked && !subCur.Faulted);
                if (nextUtilityBlackout || !subClosed)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"ramp-blk-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "SEQUENTIAL_RAMP_IN_BLOCKED",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GRID-204",
                        Summary: "SUB-001: Sequential Ramp-In rejected. Utility 138 kV line de-energized or POI breaker open."));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "SUB-001: Utility 138 kV line or POI breaker open."));
                }
                else
                {
                    nextRampInActive = true;
                    nextRampInTicks = 10;
                    posture = PlantPosture.NORMAL_AUTO_DISPATCH;
                    targetPosture = null;
                    postureTicksRemaining = 0;
                    nextDieselSpoolUpTicks = 0;
                    nextDieselTestTicks = 0;
                    nextDieselAtsStartDelayTicks = 0;
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    nextAtsMode = AtsTransferMode.AUTO;
                    if (bessMode == BessPcsMode.ISLANDED_BLACK_START)
                    {
                        bessMode = BessPcsMode.IDLE;
                    }
                    emitted.Add(new EventEnvelope(
                        EventId: $"ramp-start-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "SEQUENTIAL_RAMP_IN_STARTED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GRID-103",
                        Summary: "SUB-001: Sequential Ramp-In initiated. Staging plant export to 138 kV POI over 10 min."));
                }
            }
            else if (cmd.CommandType == CommandType.SET_PLANT_POSTURE
                && cmd.Payload.TryGetValue("posture", out string? rawPosture)
                && Enum.TryParse<PlantPosture>(rawPosture, out var parsed))
            {
                if (parsed == PlantPosture.EMERGENCY_PLANT_TRIP)
                {
                    posture = parsed;
                    targetPosture = null;
                    postureTicksRemaining = 0;
                }
                else if (parsed != posture)
                {
                    targetPosture = parsed;
                    postureTicksRemaining = 2;
                }
            }
            else if (cmd.CommandType is CommandType.ISOLATE_ELECTRICAL_ASSET
                or CommandType.OPEN_ELECTRICAL_BREAKER
                or CommandType.RESTORE_ELECTRICAL_ASSET
                or CommandType.CLOSE_ELECTRICAL_BREAKER
                or CommandType.ENGAGE_ELECTRICAL_LOTO
                or CommandType.REMOVE_ELECTRICAL_LOTO
                && !string.IsNullOrWhiteSpace(cmd.TargetEntityId))
            {
                HandleSwitchyardBreakerOrLotoCommand(
                    cmd, prev, input.Tick, assets, emitted,
                    plantEmergencyActive, plantEmergencyPhase, nextUtilityBlackout,
                    nextSubstationTier, nextBessCapacityMwh, nextBessSocPct, nextThermalLockout,
                    nextIsUpsBuilt, nextIsAtsBuilt, nextIsDieselBuilt,
                    nextUpsMode, nextDieselMode, nextAtsMode,
                    nextUpsChargePct, nextUpsEnergizeTicks, nextUpsOutputV, ref nextDieselOutputV,
                    TriggerStationBlackoutLockout,
                    ref auxBusSource, ref bessMode, ref nextDieselSpoolUpTicks,
                    ref nextDieselTestTicks, ref nextDieselAtsAutoStarted,
                    ref nextDieselAtsRetransferTicks, ref nextDieselAtsStartDelayTicks,
                    ref justEnteredUpsThisTick, ref nextAtsBusV);
            }
            else if (cmd.CommandType == CommandType.DEBUG_GRID_ECONOMY_OVERRIDE
                && cmd.Payload.TryGetValue("action", out string? dbgGridAction))
            {
                switch (dbgGridAction.Trim().ToUpperInvariant())
                {
                    case "ADD_CASH":
                        if (cmd.Payload.TryGetValue("value", out string? rawAdd)
                            && double.TryParse(rawAdd, CultureInfo.InvariantCulture, out double addAmount))
                        {
                            debugCashDeltaUsd += addAmount;
                        }
                        break;
                    case "SET_CASH":
                        if (cmd.Payload.TryGetValue("value", out string? rawSet)
                            && double.TryParse(rawSet, CultureInfo.InvariantCulture, out double setAmount))
                        {
                            debugCashOverrideUsd = setAmount;
                        }
                        break;
                    case "SET_BESS_SOC":
                        if (cmd.Payload.TryGetValue("value", out string? rawSoc)
                            && double.TryParse(rawSoc, CultureInfo.InvariantCulture, out double setSoc))
                        {
                            debugBessSocOverridePct = Math.Clamp(setSoc, 0.0, 100.0);
                            nextBessSocPct = debugBessSocOverridePct.Value;
                        }
                        break;
                    case "FORCE_GRID_BLACKOUT":
                        nextUtilityBlackout = true;
                        nextUtilityBlackoutTicks = 0;
                        nextRampInActive = false;
                        nextRampInTicks = 0;
                        // BL-067: Match real utility blackouts (UtilityBlackoutActive + open SUB-001) without setting sticky EMERGENCY_PLANT_TRIP.
                        if (auxBusSource != AuxBusSource.UPS_BATTERY)
                        {
                            if (IsUpsAvailableForAux(nextIsUpsBuilt, assets, nextUpsMode, nextUpsChargePct))
                            {
                                auxBusSource = AuxBusSource.UPS_BATTERY;
                                nextDieselAtsStartDelayTicks = DispatchPricingPolicy.DieselAtsStartDelayMinutes;
                                justEnteredUpsThisTick = true;
                            }
                            else
                            {
                                TriggerStationBlackoutLockout("grid blackout injected while UPS-001 isolated or depleted");
                            }
                        }
                        int subIdx = assets.FindIndex(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
                        if (subIdx >= 0)
                        {
                            assets[subIdx] = assets[subIdx] with { BreakerClosed = false };
                        }
                        emitted.Add(new EventEnvelope(
                            EventId: $"dbg-grid-blackout-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "SUB-001",
                            EventType: "GRID_POI_BLACKOUT_DEBUG",
                            Severity: AlarmSeverity.CRITICAL,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "GRID-401",
                            Summary: "SUB-001: 138 kV utility grid blackout active. POI breaker opened, station aux bus on 125 V UPS.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "POI 138kV Protection IED (SUB-001-IED-POI) [Debug]",
                                ["sensorId"] = "SUB-001-POI-SYNC",
                                ["controllerModuleId"] = "SUB-001-IED-POI"
                            }));
                        break;
                    case "TOGGLE_BESS_HVAC_FAULT":
                        if (nextBessCapacityMwh <= 0.01)
                        {
                            break;
                        }
                        nextHvacFaulted = !nextHvacFaulted;
                        emitted.Add(new EventEnvelope(
                            EventId: $"dbg-bess-hvac-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "BES-001",
                            EventType: "BESS_HVAC_STATE_CHANGED",
                            Severity: nextHvacFaulted ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: nextHvacFaulted ? "BESS-201" : "BESS-103",
                            Summary: nextHvacFaulted
                                ? "BES-001: Container HVAC chiller fault active. Rack temperatures rising."
                                : "BES-001: Container HVAC chiller restored to nominal."));
                        break;
                    case "RESTORE_GRID":
                        nextUtilityBlackout = false;
                        nextUtilityBlackoutTicks = 0;
                        nextAgcCurtailmentTicks = 0;
                        nextFireDamageActive = false;
                        healAllBessSensors = true;
                        posture = PlantPosture.NORMAL_AUTO_DISPATCH;
                        targetPosture = null;
                        postureTicksRemaining = 0;
                        auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                        nextDieselAtsAutoStarted = false;
                        nextDieselAtsRetransferTicks = 0;
                        nextDieselAtsStartDelayTicks = 0;
                        nextDieselSpoolUpTicks = 0;
                        for (int ai = 0; ai < assets.Count; ai++)
                        {
                            assets[ai] = assets[ai] with { BreakerClosed = true, LotoLocked = false, Faulted = false, FireActive = false, EmergencyLockout = false };
                        }
                        if (bessMode == BessPcsMode.FAULT_ISOLATED)
                        {
                            bessMode = BessPcsMode.IDLE;
                        }
                        break;
                    case "SET_AGC_CURTAILMENT_CAP":
                        nextAgcCurtailmentTicks = 0;
                        if (cmd.Payload.TryGetValue("value", out var rawAgc)
                            && double.TryParse(rawAgc, CultureInfo.InvariantCulture, out double parsedAgc)
                            && parsedAgc >= 0.0)
                        {
                            nextAgcCap = parsedAgc;
                        }
                        else
                        {
                            nextAgcCap = null;
                        }
                        break;
                    case "SET_TRANSMISSION_CONGESTION_CAP":
                        if (cmd.Payload.TryGetValue("value", out var rawTx)
                            && double.TryParse(rawTx, CultureInfo.InvariantCulture, out double parsedTx)
                            && parsedTx >= 0.0)
                        {
                            nextTransmissionCap = parsedTx;
                        }
                        else
                        {
                            nextTransmissionCap = _market.TransmissionLineCapMw;
                        }
                        break;
                    case "TRIGGER_BASELOAD_OUTAGE":
                        nextBaseloadBoostMw = cmd.Payload.TryGetValue("boostMw", out var rawBm) && double.TryParse(rawBm, CultureInfo.InvariantCulture, out double bm) ? Math.Max(0.0, bm) : 14.0;
                        nextBaseloadPriceMult = cmd.Payload.TryGetValue("priceMultiplier", out var rawPm) && double.TryParse(rawPm, CultureInfo.InvariantCulture, out double pm) ? Math.Clamp(pm, 1.0, 3.0) : 1.45;
                        nextBaseloadTicks = cmd.Payload.TryGetValue("durationTicks", out var rawDt) && int.TryParse(rawDt, CultureInfo.InvariantCulture, out int dt) ? Math.Max(10, dt) : 720;
                        nextBaseloadLabel = cmd.Payload.TryGetValue("label", out var rawLbl) && !string.IsNullOrWhiteSpace(rawLbl) ? rawLbl : "Regional Baseload Outage Capacity Request";
                        emitted.Add(new EventEnvelope(
                            EventId: $"grid-209-dbg-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "SUB-001",
                            EventType: "ISO_BASELOAD_CAPACITY_REQUEST",
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "GRID-209",
                            Summary: $"SYSOP: ISO capacity call active. {nextBaseloadLabel} (+{nextBaseloadBoostMw:F1} MW demand, {nextBaseloadPriceMult:F2}x spot LMP).",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = "SUB-001-IED-POI",
                                ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)"
                            }));
                        break;
                }
            }
            else if (cmd.CommandType == CommandType.SET_ECONOMIC_CURTAILMENT_RULE)
            {
                if (cmd.Payload.TryGetValue("enabled", out var rawEcEn) && bool.TryParse(rawEcEn, out bool parsedEcEn))
                {
                    nextEconCurtailEnabled = parsedEcEn;
                }
                if (cmd.Payload.TryGetValue("floorUsdPerMwh", out var rawFl) && double.TryParse(rawFl, CultureInfo.InvariantCulture, out double parsedFl))
                {
                    nextEconCurtailFloor = Math.Clamp(parsedFl, -100.0, 150.0);
                }
                emitted.Add(new EventEnvelope(
                    EventId: $"econ-curt-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "ECONOMIC_CURTAILMENT_RULE_UPDATED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-105",
                    Summary: nextEconCurtailEnabled
                        ? $"[SUB-001] PPC Economic Curtailment ENABLED (Floor: ${nextEconCurtailFloor:F0}/MWh)."
                        : "[SUB-001] PPC Economic Curtailment DISABLED.",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)" }));
            }
            else if (cmd.CommandType == CommandType.SET_MANUAL_POI_CAP)
            {
                if (cmd.Payload.TryGetValue("capMw", out var rawCap)
                    && !string.IsNullOrWhiteSpace(rawCap)
                    && !string.Equals(rawCap, "CLEAR", StringComparison.OrdinalIgnoreCase)
                    && double.TryParse(rawCap, CultureInfo.InvariantCulture, out double parsedCap)
                    && parsedCap >= 0.0)
                {
                    nextManualPoiCap = Math.Round(parsedCap, 2);
                }
                else
                {
                    nextManualPoiCap = null;
                }
                emitted.Add(new EventEnvelope(
                    EventId: $"manual-poi-cap-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "MANUAL_POI_CAP_UPDATED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-106",
                    Summary: nextManualPoiCap.HasValue
                        ? $"Manual POI export ceiling set to {nextManualPoiCap.Value:F1} MW."
                        : "Manual POI export ceiling cleared.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["commandSource"] = "SET_MANUAL_POI_CAP",
                        ["sensorSource"] = "CMD: SET_MANUAL_POI_CAP"
                    }));
            }
            else if (cmd.CommandType == CommandType.EXPAND_BESS_BLOCK)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"bess-exp-dep-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "BES-001",
                    EventType: "BESS_EXPANSION_DEPRECATED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "BESS-203",
                    Summary: "BES-001: Legacy instant BESS expansion command deprecated. Sequential 3-day BESS rack construction active.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "BES-001-PLC-BMS",
                        ["sensorSource"] = "BESS Master BMS PLC (BES-001-PLC-BMS)"
                    }));
            }
        }

        if (targetPosture.HasValue)
        {
            postureTicksRemaining--;
            if (postureTicksRemaining <= 0)
            {
                posture = targetPosture.Value;
                targetPosture = null;
                postureTicksRemaining = 0;
                emitted.Add(new EventEnvelope(
                    EventId: $"posture-applied-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "plant-ppc",
                    EventType: "PLANT_POSTURE_APPLIED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                    AlarmCode: null,
                    Summary: $"SUB-001: PPC dispatch ramp complete. Global plant posture active: {posture}."));
            }
        }

        // BL-081: Ordered, step-gated Plant Emergency Shutdown V2 state machine (Steps 1 -> 4 -> 5 -> 6 -> 7 -> 8 -> 9).
        AdvancePlantEmergencyStateMachine(
            input,
            assets,
            emitted,
            plantEmergencyJustInitiatedThisTick,
            plantSysArmJustInitiatedThisTick,
            ref plantEmergencyActive,
            ref plantEmergencyInitiatedTick,
            ref plantEmergencyHoldMinutesRemaining,
            ref plantSafetyInspectionPassed,
            ref plantEmergencyPhase,
            ref plantEmergencyArmingTicksRemaining,
            ref posture,
            ref targetPosture,
            ref postureTicksRemaining,
            ref bessMode,
            ref nextRampInActive,
            ref nextRampInTicks);

        var bessAsset = assets.FirstOrDefault(a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
        var subAsset = assets.FirstOrDefault(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
        bool substationOpen = subAsset is not null && (!subAsset.BreakerClosed || subAsset.LotoLocked || subAsset.Faulted);

        if (bessAsset is not null && (bessAsset.Faulted || bessAsset.LotoLocked || (!bessAsset.BreakerClosed && !plantEmergencyActive)))
        {
            bessMode = BessPcsMode.FAULT_ISOLATED;
        }
        else if (bessMode == BessPcsMode.FAULT_ISOLATED)
        {
            bessMode = BessPcsMode.IDLE;
        }

        double tickHours = input.SimulatedMinutesPerTick / 60.0;
        double availableTurbineMw = 0.0;
        double totalRatedMw = 0.0;
        double lostWindDeficitMwh = 0.0;
        double lostAgcCurtailMwh = 0.0;
        double lostCongestionCurtailMwh = 0.0;
        double lostEconCurtailMwh = 0.0;
        double lostFaultMwh = 0.0;
        double lostMaintMwh = 0.0;
        var weatherNow = input.ReadOnlyWorld.WeatherSite;

        foreach (var turbine in input.ReadOnlyWorld.TurbineFleet.Turbines)
        {
            totalRatedMw += turbine.RatedPowerMw;
            var feederAsset = assets.FirstOrDefault(a => string.Equals(a.AssetId, turbine.FeederId, StringComparison.OrdinalIgnoreCase));
            bool feederIsolated = feederAsset is not null && (!feederAsset.BreakerClosed || feederAsset.LotoLocked || feederAsset.Faulted);

            double exportedFromTurbine = (substationOpen || feederIsolated || nextUtilityBlackout) ? 0.0 : Math.Max(0.0, turbine.ActivePowerMw);
            availableTurbineMw += exportedFromTurbine;

            double localWindMps = weatherNow.TurbineWindSamples.TryGetValue(turbine.TurbineId, out var ws)
                ? ws.EffectiveWindSpeedMps
                : weatherNow.FreeStreamWindSpeedMps;
            double windPotentialMw = Math.Max(exportedFromTurbine, EstimateWindPotentialMw(turbine.RatedPowerMw, localWindMps));
            lostWindDeficitMwh += Math.Max(0.0, turbine.RatedPowerMw - windPotentialMw) * tickHours;

            double gapMw = Math.Max(0.0, windPotentialMw - exportedFromTurbine);
            if (gapMw <= 1e-6) continue;

            if (substationOpen || feederIsolated || turbine.LotoLocked || turbine.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE)
            {
                lostMaintMwh += gapMw * tickHours;
            }
            else if (turbine.OperationalState is TurbineOperationalState.FAULT_TRIP or TurbineOperationalState.DERATED
                || turbine.CatastrophicFailure
                || turbine.EmergencyStopLockout)
            {
                lostFaultMwh += gapMw * tickHours;
            }
            else
            {
                // Turbine-level PPC curtailment attributed cleanly to binding cause (never double-counted with plant spill).
                switch (prev.ActiveCurtailmentCause)
                {
                    case CurtailmentCause.TRANSMISSION_CONGESTION:
                        lostCongestionCurtailMwh += gapMw * tickHours;
                        break;
                    case CurtailmentCause.ECONOMIC_FLOOR:
                        lostEconCurtailMwh += gapMw * tickHours;
                        break;
                    default:
                        lostAgcCurtailMwh += gapMw * tickHours;
                        break;
                }
            }
        }

        // BL-047: Continuous 24-hour seasonal diurnal demand, multi-month secular growth & regional wholesale spot price.
        double hourOfDay = weatherNow.MinuteOfDay / 60.0;
        int dayNum = Math.Max(1, weatherNow.DayNumber);
        int seasonStartDoy = weatherNow.SeasonStartDayOfYear;
        SeasonPreset seasonPreset = ResolveSeasonPreset(dayNum, seasonStartDoy);
        double nextDemandNoiseOffsetRatio = Math.Clamp(
            (prevPlantInt.DemandNoiseOffsetRatio * 0.94) + input.Rng.NextRange(-0.015, 0.015),
            -0.04,
            0.04);

        var (nextDemandMw, nextSpotPrice, demandWeight) = ComputeDiurnalMarketPoint(
            dayNumber: dayNum,
            hourOfDay: hourOfDay,
            economy: _economy,
            market: _market,
            totalRatedMw: totalRatedMw,
            noiseOffset: nextDemandNoiseOffsetRatio,
            baseloadBoostMw: nextBaseloadBoostMw,
            baseloadPriceMult: nextBaseloadPriceMult,
            seasonStartDayOfYear: seasonStartDoy);

        // Enforce dynamic 3-cause POI maxExportMW ceiling (AGC, Transmission Congestion, Economic Floor, Manual POI Cap).
        var currentUpgrades = prev.SafeInstalledPlantUpgrades;
        double poiExportScale = ComputePlantUpgradePoiExportScale(currentUpgrades);
        double effectiveTxCap = Math.Max(0.0, nextTransmissionCap * poiExportScale);
        double? effectiveAgcCap = nextAgcCap;
        if (!effectiveAgcCap.HasValue && posture == PlantPosture.CURTAILMENT_GRID_HOLD)
        {
            effectiveAgcCap = Math.Round(totalRatedMw * 0.50, 2);
        }
        double? economicCapMw = (nextEconCurtailEnabled && nextSpotPrice < nextEconCurtailFloor) ? 0.0 : null;

        double maxExportMw = effectiveTxCap;
        CurtailmentCause activeCurtailmentCause = CurtailmentCause.NONE;
        if (effectiveTxCap < availableTurbineMw - 0.01 || effectiveTxCap < _market.TransmissionLineCapMw - 0.01)
        {
            activeCurtailmentCause = CurtailmentCause.TRANSMISSION_CONGESTION;
        }
        if (effectiveAgcCap.HasValue && effectiveAgcCap.Value <= maxExportMw)
        {
            maxExportMw = effectiveAgcCap.Value;
            activeCurtailmentCause = CurtailmentCause.AGC_GRID_ORDER;
        }
        if (economicCapMw.HasValue && economicCapMw.Value <= maxExportMw)
        {
            maxExportMw = economicCapMw.Value;
            activeCurtailmentCause = CurtailmentCause.ECONOMIC_FLOOR;
        }
        if (nextManualPoiCap.HasValue && nextManualPoiCap.Value <= maxExportMw)
        {
            maxExportMw = nextManualPoiCap.Value;
            activeCurtailmentCause = CurtailmentCause.MANUAL_POI_CAP;
        }
        if (nextUtilityBlackout || substationOpen)
        {
            maxExportMw = 0.0;
        }

        // BL-048: Edge-triggered Tracked Grid Controller demand-cycle & curtailment alarms (SUB-001-IED-POI).
        if (prev.Tick > 0 && !nextUtilityBlackout && !substationOpen)
        {
            double peakAlertThreshold = Math.Max(55.0, _market.PpaPriceUsdPerMwh * 1.35);
            if ((prev.SpotPriceUsdPerMwh >= 5.0 && nextSpotPrice < 5.0)
                || (prev.SpotPriceUsdPerMwh >= 0.0 && nextSpotPrice < 0.0))
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"grid-110-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "ISO_DEMAND_TROUGH_ENTERED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-110",
                    Summary: nextSpotPrice < 0.0
                        ? $"SYSOP: ISO negative-price trough active. Spot LMP ${nextSpotPrice:F1}/MWh (Demand {nextDemandMw:F1} MW)."
                        : $"SYSOP: ISO low-demand trough active. Spot LMP ${nextSpotPrice:F1}/MWh (Demand {nextDemandMw:F1} MW).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-IED-POI",
                        ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)"
                    }));
            }
            else if (prev.SpotPriceUsdPerMwh < peakAlertThreshold && nextSpotPrice >= peakAlertThreshold)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"grid-111-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "ISO_PEAK_DEMAND_RAMP_ENTERED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-111",
                    Summary: $"SYSOP: ISO peak demand window active. Spot LMP ${nextSpotPrice:F1}/MWh (Demand {nextDemandMw:F1} MW).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-IED-POI",
                        ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)"
                    }));
            }

            if (prev.ActiveCurtailmentCause != CurtailmentCause.AGC_GRID_ORDER
                && activeCurtailmentCause == CurtailmentCause.AGC_GRID_ORDER)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"grid-206-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "ISO_AGC_CURTAILMENT_ENGAGED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-206",
                    Summary: $"Utility AGC active-power curtailment order active. Plant POI export ceiling automatically reduced to {maxExportMw:F1} MW.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-IED-POI",
                        ["sensorSource"] = "Utility AGC Dispatch"
                    }));
            }
            else if (prev.ActiveCurtailmentCause == CurtailmentCause.AGC_GRID_ORDER
                && activeCurtailmentCause != CurtailmentCause.AGC_GRID_ORDER)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"grid-112-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "ISO_AGC_CURTAILMENT_CLEARED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-112",
                    Summary: $"SYSOP: Utility AGC curtailment order cleared. POI export ceiling restored to {maxExportMw:F1} MW.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-IED-POI",
                        ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)"
                    }));
            }

            if (prev.ActiveCurtailmentCause != CurtailmentCause.TRANSMISSION_CONGESTION
                && activeCurtailmentCause == CurtailmentCause.TRANSMISSION_CONGESTION)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"grid-207-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "TRANSMISSION_CONGESTION_ENGAGED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-207",
                    Summary: $"Local 138 kV transmission line congestion active. Plant POI export ceiling automatically reduced to {maxExportMw:F1} MW.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-IED-POI",
                        ["sensorSource"] = "Transmission Congestion"
                    }));
            }
        }

        // Apply Sequential Ramp-In power ceiling during post-blackout restoration (BL-005).
        double preBessFarmMw = availableTurbineMw;
        if (nextRampInActive)
        {
            double rampFactor = Math.Clamp(1.0 - (nextRampInTicks / 12.0), 0.15, 1.0);
            preBessFarmMw *= rampFactor;
            nextRampInTicks = Math.Max(0, nextRampInTicks - 1);
            if (nextRampInTicks == 0)
            {
                nextRampInActive = false;
                emitted.Add(new EventEnvelope(
                    EventId: $"ramp-done-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "SEQUENTIAL_RAMP_IN_COMPLETED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-104",
                    Summary: "SUB-001: Sequential Ramp-In complete. Plant export synchronized with 138 kV POI."));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick: input.Tick,
                    sourceEngine: EngineId.PLANT_BESS_GRID,
                    actionBtnTag: "ACTION_BTN:PLANT:SEQUENTIAL_RAMP_IN",
                    commandType: CommandType.START_SEQUENTIAL_RAMP_IN,
                    kind: ActionButtonKind.ONE_SHOT,
                    targetEntityId: "SUB-001",
                    mutexGroupKey: "PLANT:RAMP_IN",
                    progressState: ActuatorProgressState.COMPLETED,
                    statusMessage: "SUB-001: Sequential Ramp-In complete."));
            }
        }

        // Unified Auto mode (AUTO_PLANT_BALANCE) evaluates Arbitrage rules internally; manual modes are pure overrides.
        bool bessHealthyForCycling = bessMode != BessPcsMode.FAULT_ISOLATED
            && !nextThermalLockout
            && !nextUtilityBlackout
            && !substationOpen;
        double surplusAboveCapMw = Math.Max(0.0, preBessFarmMw - maxExportMw);

        // Derive active (non-EOL-isolated) BESS rack totals BEFORE charge/discharge physics so EOL racks drop offline automatically.
        var activeWorkingRacks = workingRacks.Where(static r => !r.IsEolIsolated).ToList();
        double activeTotalPowerMw = Math.Round(activeWorkingRacks.Sum(static r => r.NominalPowerMw), 3);
        double activeTotalEffectiveCapKwh = Math.Round(activeWorkingRacks.Sum(static r => r.EffectiveCapacityKwh), 1);
        double activeTotalStoredKwh = Math.Round(activeWorkingRacks.Sum(static r => r.StoredEnergyKwh), 1);
        nextBessRatedPowerMw = activeTotalPowerMw;
        nextBessCapacityMwh = Math.Round(activeTotalEffectiveCapKwh / 1000.0, 3);
        nextBessContainers = workingRacks.Count;
        if (workingRacks.Count > 0)
        {
            nextBessUnitEnergyMwh = Math.Round(workingRacks[0].NominalCapacityKwh / 1000.0, 2);
            nextBessSocPct = activeTotalEffectiveCapKwh > 1.0
                ? Math.Clamp((activeTotalStoredKwh / activeTotalEffectiveCapKwh) * 100.0, 0.0, 100.0)
                : 0.0;
        }
        else
        {
            nextBessSocPct = 0.0;
        }

        // Evaluate symmetric temperature-dependent RTE (90% at 18-25 °C -> 85% at <= 0 °C or >= 48 °C; +2% with BESS_PCS_EFFICIENCY).
        bool hasInstalledBess = activeWorkingRacks.Count > 0 && nextBessRatedPowerMw > 0.01 && nextBessCapacityMwh > 0.01;
        if (!hasInstalledBess)
        {
            bessMode = BessPcsMode.IDLE;
        }
        double avgActiveRackTempC = activeWorkingRacks.Count > 0
            ? activeWorkingRacks.Average(static r => r.RackTempC)
            : nextRackTempC;
        double minActiveRackTempC = activeWorkingRacks.Count > 0
            ? activeWorkingRacks.Min(static r => r.RackTempC)
            : nextRackTempC;
        double peakActiveRackTempC = activeWorkingRacks.Count > 0
            ? Math.Max(nextRackTempC, activeWorkingRacks.Max(static r => r.MaxTempC))
            : nextRackTempC;
        double bessLiveRte = ComputeBessRoundTripEfficiency(avgActiveRackTempC, currentUpgrades);
        double bessOneWayEff = Math.Sqrt(bessLiveRte);
        double dieselBurnScale = ComputeDieselFuelBurnScale(currentUpgrades);
        double bessMaxPowerMw = hasInstalledBess ? nextBessRatedPowerMw : 0.0;
        double bessCapacityMwh = hasInstalledBess ? Math.Max(0.1, nextBessCapacityMwh) : 1.0;

        // Cold-Charge Lockout (< 5.0 °C inhibits charging; >= 8.0 °C resumes). Always active for lithium-plating safety.
        if (hasInstalledBess)
        {
            if (!nextColdChargeLockout && minActiveRackTempC < BessColdChargeLockoutC)
            {
                nextColdChargeLockout = true;
            }
            else if (nextColdChargeLockout && minActiveRackTempC >= BessColdChargeResumeC)
            {
                nextColdChargeLockout = false;
            }

            // Thermal Auto-Pause (enforced across Auto + Manual Charge/Discharge when Thermal Management is enabled; exempts Islanded Black-Start).
            if (emsRules.ThermalManagementEnabled)
            {
                if (!nextThermalAutoPaused && peakActiveRackTempC >= emsRules.ThermalAutoPauseTempC)
                {
                    nextThermalAutoPaused = true;
                }
                else if (nextThermalAutoPaused && peakActiveRackTempC <= emsRules.ThermalAutoPauseTempC - BessThermalPauseHysteresisC)
                {
                    nextThermalAutoPaused = false;
                }
            }
            else
            {
                nextThermalAutoPaused = false;
            }
        }
        else
        {
            nextColdChargeLockout = false;
            nextThermalAutoPaused = false;
        }

        double effectiveMaxChargeMw = emsRules.ThermalManagementEnabled
            ? bessMaxPowerMw * Math.Clamp(emsRules.MaxChargePowerPct / 100.0, 0.25, 1.0)
            : bessMaxPowerMw;
        double effectiveMaxDischargeMw = emsRules.ThermalManagementEnabled
            ? bessMaxPowerMw * Math.Clamp(emsRules.MaxDischargePowerPct / 100.0, 0.25, 1.0)
            : bessMaxPowerMw;

        double activeBessCycledMw = 0.0;
        double bessChargeMw = 0.0;
        double farmUsedForBessMw = 0.0;
        double dieselUsedForBessMw = 0.0;
        double bessGridImportMw = 0.0;
        double bessDischargeMw = 0.0;
        double bessCapturedCurtailMwh = 0.0;
        double minDischargeSoc = bessMode == BessPcsMode.AUTO_PLANT_BALANCE
            ? Math.Max(5.0, emsRules.ReserveSocFloorPct)
            : 5.0;
        double maxAutoChargeSoc = Math.Clamp(emsRules.MaxAutoSocPct, Math.Min(100.0, minDischargeSoc + 5.0), 100.0);
        double prevSocForDod = nextBessSocPct;
        BessAutoBalanceSubState autoBalanceSubState = BessAutoBalanceSubState.IDLE;

        if (nextThermalLockout && bessMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT or BessPcsMode.DISCHARGE_ARBITRAGE or BessPcsMode.DISCHARGE_FIRM)
        {
            bessMode = BessPcsMode.IDLE;
        }

        // Cancel an in-flight ATS-auto-started diesel spool-up if 138 kV utility power and SUB-001 restored before cranking finished.
        if (!nextUtilityBlackout && !substationOpen && nextDieselAtsAutoStarted && nextDieselSpoolUpTicks > 0)
        {
            nextDieselSpoolUpTicks = 0;
            nextDieselAtsAutoStarted = false;
            nextDieselAtsRetransferTicks = 0;
            nextDieselAtsStartDelayTicks = 0;
        }

        // Advance backup diesel generator spool-up sequence before BESS & aux bus physics so synchronization connects cleanly.
        if (nextDieselSpoolUpTicks > 0 && !dieselSpoolUpJustStartedThisTick)
        {
            nextDieselSpoolUpTicks = Math.Max(0, nextDieselSpoolUpTicks - Math.Max(1, input.SimulatedMinutesPerTick));
            nextDieselFuelPct = Math.Max(0.0, Math.Round(nextDieselFuelPct - (DispatchPricingPolicy.DieselFuelBurnPctPerHour * 0.5 * tickHours * dieselBurnScale), 4));
            if (nextDieselSpoolUpTicks == 0)
            {
                bool bessFeedLiveNow = nextBessCapacityMwh > 0.01 && nextBessSocPct > 10.0 && !nextThermalLockout
                    && bessMode == BessPcsMode.ISLANDED_BLACK_START
                    && IsAssetAvailable(assets, "BES-001") && IsBessAuxTieClosed(assets);
                CompleteDieselSpoolUp(
                    input.Tick, assets, emitted,
                    nextIsDieselBuilt, nextIsAtsBuilt, nextSubstationTier, nextUtilityBlackout, substationOpen,
                    bessFeedLiveNow, nextDieselMode, ref nextAtsMode, nextDieselAtsAutoStarted,
                    ref auxBusSource, ref bessMode, ref nextDieselOutputV, ref nextDieselAtsStartDelayTicks);
            }
        }

        // Reconcile station auxiliary bus transfer across all live sources (AUTO priority: 1. Grid -> 2. BESS -> 3. Diesel -> 4. UPS).
        ReconcileAtsAuxBus(
            input.Tick, input.SimulatedMinutesPerTick, assets, emitted,
            nextSubstationTier, nextUtilityBlackout, substationOpen,
            nextIsAtsBuilt, nextIsDieselBuilt, nextIsUpsBuilt,
            nextBessCapacityMwh, nextBessSocPct, nextThermalLockout,
            bessMode, nextUpsMode, nextDieselMode, nextAtsMode,
            nextUpsChargePct, nextUpsOutputV, nextDieselOutputV,
            TriggerStationBlackoutLockout,
            ref auxBusSource, ref nextAtsBusV,
            ref nextDieselAtsAutoStarted, ref nextDieselAtsRetransferTicks,
            ref nextDieselAtsStartDelayTicks, ref nextDieselSpoolUpTicks,
            ref justEnteredUpsThisTick);

        // Compute centralized ATS-owned auxiliary bus load once per tick (0 kW when DE_ENERGIZED; base 350 kW + UPS float + BESS thermal loop).
        var thermalLoopOut = EvaluateBessThermalLoop(
            emsRules: emsRules,
            racks: workingRacks,
            fallbackRackTempC: nextRackTempC,
            ambientTempC: input.ReadOnlyWorld.WeatherSite.AmbientTempC,
            recentLoadMw: prev.BessNetPowerMw,
            bessCapacityMwh: bessCapacityMwh,
            hasInstalledBess: hasInstalledBess,
            isBesLotoLocked: bessAsset is { LotoLocked: true },
            isAuxDeEnergized: auxBusSource == AuxBusSource.DE_ENERGIZED,
            hvacFaulted: nextHvacFaulted,
            installedUpgrades: currentUpgrades);
        bool upsActivelyFloatCharging = auxBusSource is AuxBusSource.GRID_STATION_SERVICE
                or AuxBusSource.BESS_ISLANDED_PCS
                or AuxBusSource.BACKUP_DIESEL_GENERATOR
            && nextIsUpsBuilt
            && nextUpsMode == AuxUnitOperatingMode.AUTO_STANDBY
            && IsAssetAvailable(assets, "UPS-001")
            && nextUpsChargePct < 99.5;
        double atsBaseLoadKw = auxBusSource == AuxBusSource.DE_ENERGIZED
            ? 0.0
            : DispatchPricingPolicy.StationAuxBaseLoadKw
                + (upsActivelyFloatCharging ? DispatchPricingPolicy.UpsFloatChargeLoadKw : 0.0)
                + thermalLoopOut.LoadKw;

        // Dynamic Diesel-to-BESS charging headroom scales automatically with ATS demand (never exceeds 1.50 MW genset rating).
        // Internal BESS charge controller auto-selects Substation (Wind/Grid) first; Diesel via ATS -> BES-AUX only when Substation is unavailable.
        double dieselBessChargeHeadroomMw = Math.Max(0.0, DispatchPricingPolicy.DieselRatedPowerKw - atsBaseLoadKw) / 1000.0;
        bool substationChargePathAvailable = !substationOpen && !nextUtilityBlackout;
        double dieselBessChargeSupplyMw = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
                && !substationChargePathAvailable
                && IsBessAuxTieClosed(assets)
            ? dieselBessChargeHeadroomMw
            : 0.0;

        if (bessMode == BessPcsMode.AUTO_PLANT_BALANCE)
        {
            // Unified Auto mode: runs Arbitrage rules when enabled, or simple wind-surplus capture when disabled.
            // Never draws from GEN-001 diesel automatically.
            bool criticalControllerFaulted = (prev.SensorHealth ?? Array.Empty<SensorHealthRecord>()).Any(static s =>
                s.HardwareFaultActive
                && s.ControllerModuleId is "BES-001-PLC-BMS" or "BES-001-PLC-PCS" or "SUB-001-IED-POI");
            bool bessToGridPathHealthy = bessAsset is not null
                && subAsset is not null
                && bessAsset.BreakerClosed && !bessAsset.LotoLocked && !bessAsset.Faulted && !bessAsset.FireActive && !bessAsset.EmergencyLockout
                && subAsset.BreakerClosed && !subAsset.LotoLocked && !subAsset.Faulted && !subAsset.FireActive && !subAsset.EmergencyLockout
                && !nextUtilityBlackout
                && !nextThermalLockout
                && !nextThermalAutoPaused
                && !criticalControllerFaulted;

            if (!bessToGridPathHealthy)
            {
                autoBalanceSubState = BessAutoBalanceSubState.INHIBITED;
            }
            else
            {
                if (nextAtsMode == AtsTransferMode.AUTO && auxBusSource is AuxBusSource.DE_ENERGIZED or AuxBusSource.UPS_BATTERY)
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    nextDieselAtsStartDelayTicks = 0;
                }
                double deliverableDemandMw = Math.Min(nextDemandMw, maxExportMw);
                double excessWindMw = Math.Max(0.0, preBessFarmMw - deliverableDemandMw);
                double deficitDemandMw = Math.Max(0.0, deliverableDemandMw - preBessFarmMw);
                double maxChargeToCeilMw = nextBessSocPct < maxAutoChargeSoc
                    ? ((maxAutoChargeSoc - nextBessSocPct) / 100.0) * bessCapacityMwh / Math.Max(1e-6, tickHours * bessOneWayEff)
                    : 0.0;
                double chargeCeilingMw = Math.Min(effectiveMaxChargeMw, Math.Max(0.0, maxChargeToCeilMw));

                if (emsRules.AutoArbitrageEnabled)
                {
                    bool gridPriceMet = nextSpotPrice <= emsRules.ChargeBelowUsdPerMwh;
                    bool dischargePriceMet = nextSpotPrice >= emsRules.DischargeAboveUsdPerMwh;
                    bool canChargeNow = !nextColdChargeLockout && nextBessSocPct < maxAutoChargeSoc && chargeCeilingMw > 0.0;

                    var (plannedWindMw, plannedGridMw) = ComputeAutoArbitrageChargePlan(
                        emsRules.ChargeSourcePriority,
                        canChargeNow,
                        gridPriceMet,
                        chargeCeilingMw,
                        preBessFarmMw,
                        excessWindMw);

                    double totalPlannedChargeMw = plannedWindMw + plannedGridMw;
                    if (totalPlannedChargeMw > 0.05)
                    {
                        bessChargeMw = totalPlannedChargeMw;
                        farmUsedForBessMw = plannedWindMw;
                        bessGridImportMw = plannedGridMw;
                        activeBessCycledMw = totalPlannedChargeMw;
                        double deltaSoc = ((totalPlannedChargeMw * tickHours * bessOneWayEff) / bessCapacityMwh) * 100.0;
                        nextBessSocPct = Math.Clamp(nextBessSocPct + deltaSoc, 0.0, maxAutoChargeSoc);
                        bessCapturedCurtailMwh = Math.Min(surplusAboveCapMw, farmUsedForBessMw) * tickHours;
                        autoBalanceSubState = BessAutoBalanceSubState.CHARGING;
                    }
                    else if (dischargePriceMet && nextBessSocPct > minDischargeSoc && maxExportMw > 0.05)
                    {
                        double exportHeadroomMw = Math.Max(0.0, maxExportMw - preBessFarmMw);
                        double maxDischargeToFloorMw = ((nextBessSocPct - minDischargeSoc) / 100.0) * bessCapacityMwh * bessOneWayEff / Math.Max(1e-6, tickHours);
                        double dischargeMw = Math.Min(effectiveMaxDischargeMw, Math.Min(exportHeadroomMw, Math.Max(0.0, maxDischargeToFloorMw)));
                        if (dischargeMw > 0.0)
                        {
                            bessDischargeMw = dischargeMw;
                            activeBessCycledMw = dischargeMw;
                            double deltaSoc = ((dischargeMw * tickHours / bessOneWayEff) / bessCapacityMwh) * 100.0;
                            nextBessSocPct = Math.Clamp(nextBessSocPct - deltaSoc, minDischargeSoc, 100.0);
                            autoBalanceSubState = BessAutoBalanceSubState.DISCHARGING;
                        }
                        else
                        {
                            autoBalanceSubState = BessAutoBalanceSubState.IDLE;
                        }
                    }
                    else
                    {
                        autoBalanceSubState = BessAutoBalanceSubState.IDLE;
                    }
                }
                else
                {
                    if (!nextColdChargeLockout && excessWindMw > 0.05 && nextBessSocPct < maxAutoChargeSoc)
                    {
                        double chargeMw = Math.Min(chargeCeilingMw, excessWindMw);
                        if (chargeMw > 0.0)
                        {
                            bessChargeMw = chargeMw;
                            farmUsedForBessMw = chargeMw;
                            activeBessCycledMw = chargeMw;
                            double deltaSoc = ((chargeMw * tickHours * bessOneWayEff) / bessCapacityMwh) * 100.0;
                            nextBessSocPct = Math.Clamp(nextBessSocPct + deltaSoc, 0.0, maxAutoChargeSoc);
                            bessCapturedCurtailMwh = Math.Min(surplusAboveCapMw, chargeMw) * tickHours;
                            autoBalanceSubState = BessAutoBalanceSubState.CHARGING;
                        }
                        else
                        {
                            autoBalanceSubState = BessAutoBalanceSubState.IDLE;
                        }
                    }
                    else if (deficitDemandMw > 0.05 && nextBessSocPct > minDischargeSoc)
                    {
                        double maxDischargeToFloorMw = ((nextBessSocPct - minDischargeSoc) / 100.0) * bessCapacityMwh * bessOneWayEff / Math.Max(1e-6, tickHours);
                        double dischargeMw = Math.Min(effectiveMaxDischargeMw, Math.Min(deficitDemandMw, Math.Max(0.0, maxDischargeToFloorMw)));
                        if (dischargeMw > 0.0)
                        {
                            bessDischargeMw = dischargeMw;
                            activeBessCycledMw = dischargeMw;
                            double deltaSoc = ((dischargeMw * tickHours / bessOneWayEff) / bessCapacityMwh) * 100.0;
                            nextBessSocPct = Math.Clamp(nextBessSocPct - deltaSoc, minDischargeSoc, 100.0);
                            autoBalanceSubState = BessAutoBalanceSubState.DISCHARGING;
                        }
                        else
                        {
                            autoBalanceSubState = BessAutoBalanceSubState.IDLE;
                        }
                    }
                    else
                    {
                        autoBalanceSubState = BessAutoBalanceSubState.IDLE;
                    }
                }
            }
        }
        else if (bessMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT
            && auxBusSource != AuxBusSource.BESS_ISLANDED_PCS)
        {
            if (nextColdChargeLockout || nextThermalAutoPaused)
            {
                // Keep manual mode selected while safety/thermal inhibit blocks active charging power flow.
            }
            else if (nextBessSocPct >= 99.999)
            {
                var previousChargeMode = bessMode;
                nextBessSocPct = 100.0;
                bessMode = BessPcsMode.IDLE;
                EmitBessFullChargeAutoIdleAlarm(emitted, input.Tick, previousChargeMode);
            }
            else
            {
                var previousChargeMode = bessMode;
                bool bessPathHealthy = bessAsset is not null
                    && bessAsset.BreakerClosed && !bessAsset.LotoLocked && !bessAsset.Faulted && !bessAsset.FireActive && !bessAsset.EmergencyLockout;
                bool canImportFromGrid = bessMode == BessPcsMode.CHARGE_ARBITRAGE
                    && bessPathHealthy
                    && substationChargePathAvailable;
                double maxChargeToFullMw = ((100.0 - nextBessSocPct) / 100.0) * bessCapacityMwh / Math.Max(1e-6, tickHours * bessOneWayEff);
                double availableSupplyMw = substationChargePathAvailable
                    ? (canImportFromGrid ? effectiveMaxChargeMw : Math.Max(0.0, preBessFarmMw))
                    : (bessPathHealthy ? dieselBessChargeSupplyMw : 0.0);
                double chargeMw = Math.Min(effectiveMaxChargeMw, Math.Min(availableSupplyMw, Math.Max(0.0, maxChargeToFullMw)));
                if (chargeMw > 0.0)
                {
                    bessChargeMw = chargeMw;
                    if (substationChargePathAvailable)
                    {
                        farmUsedForBessMw = Math.Min(Math.Max(0.0, preBessFarmMw), chargeMw);
                        dieselUsedForBessMw = 0.0;
                        bessGridImportMw = canImportFromGrid ? Math.Max(0.0, chargeMw - farmUsedForBessMw) : 0.0;
                    }
                    else
                    {
                        farmUsedForBessMw = 0.0;
                        bessGridImportMw = 0.0;
                        dieselUsedForBessMw = bessPathHealthy ? Math.Min(dieselBessChargeSupplyMw, chargeMw) : 0.0;
                    }
                    activeBessCycledMw = chargeMw;
                    double deltaSoc = ((chargeMw * tickHours * bessOneWayEff) / bessCapacityMwh) * 100.0;
                    nextBessSocPct = Math.Clamp(nextBessSocPct + deltaSoc, 0.0, 100.0);
                    bessCapturedCurtailMwh = Math.Min(surplusAboveCapMw, farmUsedForBessMw) * tickHours;
                    if (nextBessSocPct >= 99.999)
                    {
                        nextBessSocPct = 100.0;
                        bessMode = BessPcsMode.IDLE;
                        EmitBessFullChargeAutoIdleAlarm(emitted, input.Tick, previousChargeMode);
                    }
                }
            }
        }
        else if (bessMode is BessPcsMode.DISCHARGE_FIRM or BessPcsMode.DISCHARGE_ARBITRAGE)
        {
            if (nextThermalAutoPaused)
            {
                // Keep manual mode selected while soft Thermal Auto-Pause inhibits discharging.
            }
            else if (nextBessSocPct <= minDischargeSoc)
            {
                bessMode = BessPcsMode.IDLE;
            }
            else if (!substationOpen && !nextUtilityBlackout)
            {
                double headroomMw = Math.Max(0.0, maxExportMw - preBessFarmMw);
                double maxDischargeToFloorMw = ((nextBessSocPct - minDischargeSoc) / 100.0) * bessCapacityMwh * bessOneWayEff / Math.Max(1e-6, tickHours);
                double dischargeMw = Math.Min(effectiveMaxDischargeMw, Math.Min(headroomMw > 0.0 || activeCurtailmentCause == CurtailmentCause.NONE ? Math.Max(0.0, maxExportMw - Math.Min(preBessFarmMw, maxExportMw)) : 0.0, Math.Max(0.0, maxDischargeToFloorMw)));
                if (dischargeMw > 0.0)
                {
                    bessDischargeMw = dischargeMw;
                    activeBessCycledMw = dischargeMw;
                    double deltaSoc = ((dischargeMw * tickHours / bessOneWayEff) / bessCapacityMwh) * 100.0;
                    nextBessSocPct = Math.Clamp(nextBessSocPct - deltaSoc, minDischargeSoc, 100.0);
                }
            }
        }
        // BESS Black-Start draw uses centralized ATS load when actively feeding ATS; unit standby trickle when unused.
        double bessAuxDrawMw = 0.0;
        if (bessMode == BessPcsMode.ISLANDED_BLACK_START
            && nextBessCapacityMwh > 0.01
            && !nextThermalLockout
            && IsAssetAvailable(assets, "BES-001")
            && IsBessAuxTieClosed(assets))
        {
            bessAuxDrawMw = auxBusSource == AuxBusSource.BESS_ISLANDED_PCS
                ? (atsBaseLoadKw / 1000.0)
                : (DispatchPricingPolicy.BessBlackStartStandbyKw / 1000.0);
            activeBessCycledMw = bessAuxDrawMw;
            double deltaSoc = ((bessAuxDrawMw * tickHours) / bessCapacityMwh) * 100.0;
            nextBessSocPct = Math.Clamp(nextBessSocPct - deltaSoc, 0.0, 100.0);
            if (nextBessSocPct <= 8.0)
            {
                bessMode = BessPcsMode.IDLE;
                bessAuxDrawMw = 0.0;
                if (auxBusSource == AuxBusSource.BESS_ISLANDED_PCS)
                {
                    bool gridAvailOnDrop = nextSubstationTier >= 1 && !nextUtilityBlackout && !substationOpen;
                    bool upsAvailOnDrop = IsUpsAvailableForAux(nextIsUpsBuilt, assets, nextUpsMode, nextUpsChargePct) && nextUpsOutputV >= 100.0;
                    if (gridAvailOnDrop && nextAtsMode != AtsTransferMode.MANUAL_BESS)
                    {
                        auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    }
                    else if (nextAtsMode != AtsTransferMode.MANUAL_BESS && TryStartDieselGenerator("BESS depletion ATS transfer"))
                    {
                        auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                        nextDieselAtsAutoStarted = true;
                        nextDieselAtsRetransferTicks = 0;
                    }
                    else if (nextAtsMode != AtsTransferMode.MANUAL_BESS && upsAvailOnDrop)
                    {
                        auxBusSource = AuxBusSource.UPS_BATTERY;
                        nextDieselAtsStartDelayTicks = DispatchPricingPolicy.DieselAtsStartDelayMinutes;
                        justEnteredUpsThisTick = true;
                    }
                    else
                    {
                        TriggerStationBlackoutLockout("BESS depleted and backup sources unavailable");
                        atsBaseLoadKw = 0.0;
                    }
                }
            }
        }

        // Compute POI export strictly bounded by maxExportMw & plant POI ramp-rate cap (MW/min)!
        double netAvailableAfterBessMw = Math.Max(0.0, preBessFarmMw - farmUsedForBessMw + bessDischargeMw);
        double uncappedTargetPoiMw = (nextUtilityBlackout || substationOpen) ? 0.0 : Math.Min(maxExportMw, netAvailableAfterBessMw);
        double totalMw = uncappedTargetPoiMw;

        double rampLimitMwPerMin = Math.Max(1.0, _market.PoiRampRateLimitMwPerMin * ComputePlantUpgradePoiRampScale(currentUpgrades));
        double maxRampStepMw = rampLimitMwPerMin * Math.Max(1, input.SimulatedMinutesPerTick);
        if (prev.Tick > 2
            && prev.PoiExportMw > 0.05
            && !nextUtilityBlackout
            && !substationOpen
            && posture != PlantPosture.EMERGENCY_PLANT_TRIP
            && Math.Abs(uncappedTargetPoiMw - prev.PoiExportMw) > maxRampStepMw + 0.05)
        {
            // On upward spikes the PPC physically clamps export down to prev + maxRampStepMw;
            // on abrupt downward drops (e.g., sudden fault/breaker trip) the plant cannot fabricate
            // power it no longer generates, so totalMw stays at actual uncappedTargetPoiMw.
            totalMw = uncappedTargetPoiMw > prev.PoiExportMw
                ? Math.Min(maxExportMw, prev.PoiExportMw + maxRampStepMw)
                : uncappedTargetPoiMw;
            nextRampViolations++;
            rampViolationPenaltyUsd = 500.0;
            emitted.Add(new EventEnvelope(
                EventId: $"poi-ramp-viol-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "SUB-001",
                EventType: "POI_RAMP_RATE_VIOLATION",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "GRID-208",
                Summary: uncappedTargetPoiMw > prev.PoiExportMw
                    ? $"POI ramp-rate limit ({rampLimitMwPerMin:F1} MW/min) exceeded. PPC automatically clamped plant export to {totalMw:F2} MW ($500 utility penalty)."
                    : $"POI downward ramp-rate limit ({rampLimitMwPerMin:F1} MW/min) exceeded. Plant export dropped to {totalMw:F2} MW ($500 utility penalty).",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "SUB-001-IED-POI",
                    ["sensorSource"] = "Plant Power Controller",
                    ["costUsd"] = "500"
                }));
        }

        // Plant-level unstored excess generation (spilled/curtailed above maxExportMw or above consumer demand).
        double plantCurtailedMw = Math.Max(0.0, preBessFarmMw - farmUsedForBessMw - Math.Min(maxExportMw, Math.Max(0.0, preBessFarmMw - farmUsedForBessMw)));
        double plantCurtailedMwh = plantCurtailedMw * tickHours;
        if (plantCurtailedMwh > 1e-6)
        {
            switch (activeCurtailmentCause)
            {
                case CurtailmentCause.TRANSMISSION_CONGESTION:
                    lostCongestionCurtailMwh += plantCurtailedMwh;
                    break;
                case CurtailmentCause.ECONOMIC_FLOOR:
                    lostEconCurtailMwh += plantCurtailedMwh;
                    break;
                default:
                    lostAgcCurtailMwh += plantCurtailedMwh;
                    break;
            }
        }

        double paidExportMw = (nextUtilityBlackout || substationOpen) ? 0.0 : Math.Min(totalMw, nextDemandMw);
        double externalGridFeedMw = (nextUtilityBlackout || substationOpen) ? 0.0 : Math.Max(0.0, Math.Round(nextDemandMw - paidExportMw, 3));
        double spilledAboveDemandMw = Math.Max(0.0, totalMw - paidExportMw);
        double spilledExcessMwh = (plantCurtailedMw + spilledAboveDemandMw) * tickHours;
        double lostCurtailMwh = lostAgcCurtailMwh + lostCongestionCurtailMwh + lostEconCurtailMwh;
        double effectivePoiCapForTurbines = Math.Max(0.0, maxExportMw + (bessHealthyForCycling && nextBessSocPct < 99.5 && (bessMode is BessPcsMode.CHARGE_CURTAILMENT or BessPcsMode.CHARGE_ARBITRAGE || (bessMode == BessPcsMode.AUTO_PLANT_BALANCE && nextBessSocPct < 95.0) || emsRules.AutoArbitrageEnabled) ? bessMaxPowerMw : 0.0));

        // Advance Aux Bus fuel / runtime / service interval / UPS charge & BESS thermal / SoH / off-gas escalation loop (BL-005 / BL-104 / BL-116).
        bool genManualRunLive = nextIsDieselBuilt
            && nextDieselMode == AuxUnitOperatingMode.START_RUN
            && nextDieselSpoolUpTicks == 0
            && nextDieselFuelPct > 0.5
            && !nextDieselLocked
            && !assets.Any(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase) && (a.LotoLocked || a.Faulted || a.FireActive || a.EmergencyLockout));
        double dieselBessChargeLoadRatio = 0.0;
        double dieselFuelLoadMultiplier = 1.0;
        if (auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR)
        {
            dieselBessChargeLoadRatio = dieselUsedForBessMw > 0.0
                ? Math.Clamp(dieselUsedForBessMw / Math.Max(0.01, dieselBessChargeHeadroomMw), 0.0, 1.0)
                : 0.0;
            double dieselStrainPenaltyScale = ComputeDieselBessStrainPenaltyScale(currentUpgrades);
            dieselFuelLoadMultiplier = 1.0 + (DispatchPricingPolicy.DieselBessChargeMaxExtraFuelMultiplier * dieselBessChargeLoadRatio * dieselStrainPenaltyScale);
            double dieselServiceWearMultiplier = 1.0 + (DispatchPricingPolicy.DieselBessChargeMaxExtraServiceWearMultiplier * dieselBessChargeLoadRatio * dieselStrainPenaltyScale);
            double dieselLifespanWearMultiplier = 1.0 + (DispatchPricingPolicy.DieselBessChargeMaxExtraLifespanWearMultiplier * dieselBessChargeLoadRatio * dieselStrainPenaltyScale);

            if (nextIsUpsBuilt && nextUpsMode == AuxUnitOperatingMode.AUTO_STANDBY && IsAssetAvailable(assets, "UPS-001"))
            {
                nextUpsChargePct = Math.Min(100.0, Math.Round(nextUpsChargePct + (25.0 * tickHours), 2));
            }
            nextDieselFuelPct = Math.Max(0.0, Math.Round(nextDieselFuelPct - (DispatchPricingPolicy.DieselFuelBurnPctPerHour * tickHours * dieselBurnScale * dieselFuelLoadMultiplier), 4));
            nextDieselTotalHours = Math.Round(nextDieselTotalHours + tickHours, 4);
            nextDieselServiceHours = Math.Round(nextDieselServiceHours + (tickHours * dieselServiceWearMultiplier), 4);
            nextDieselHealthPct = Math.Max(0.0, Math.Round(100.0 * (1.0 - (nextDieselServiceHours / DispatchPricingPolicy.DieselServiceIntervalHours)), 2));
            double lifespanDropPct = (tickHours / DispatchPricingPolicy.DieselLifespanHours) * 100.0 * dieselLifespanWearMultiplier;
            nextDieselLifespanPct = Math.Max(0.0, Math.Round(nextDieselLifespanPct - lifespanDropPct, 4));

            if (nextDieselLifespanPct <= 0.0)
            {
                nextDieselLocked = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"dsl-life-trip-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_OVERHAUL_REQUIRED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-404",
                    Summary: "SUB-001: Backup diesel generator shut down. Cumulative engine lifespan exhausted (0.0%); major overhaul required.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorId"] = "GEN-001-DSL-HRS",
                        ["sensorSource"] = "Backup Diesel Total Runtime Hours (SUB-001-RTU-AUX)"
                    }));
                if (nextUtilityBlackout || substationOpen)
                {
                    TriggerStationBlackoutLockout("backup diesel cumulative engine lifespan exhausted");
                }
                else
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    nextDieselAtsAutoStarted = false;
                    nextDieselAtsRetransferTicks = 0;
                }
            }
            else if (nextDieselServiceHours >= DispatchPricingPolicy.DieselServiceIntervalHours)
            {
                nextDieselLocked = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"dsl-svc-trip-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_SERVICE_LOCKOUT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-404",
                    Summary: "SUB-001: Backup diesel generator shut down after exceeding 720-hour (30-day) continuous service limit.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorId"] = "GEN-001-DSL-HRS",
                        ["sensorSource"] = "Backup Diesel Total Runtime Hours (SUB-001-RTU-AUX)"
                    }));
                if (nextUtilityBlackout || substationOpen)
                {
                    TriggerStationBlackoutLockout("backup diesel 30-day service limit exceeded");
                }
                else
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    nextDieselAtsAutoStarted = false;
                    nextDieselAtsRetransferTicks = 0;
                }
            }
            else if (nextDieselFuelPct <= 0.0)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"dsl-fuel-empty-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_FUEL_DEPLETED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-401",
                    Summary: "SUB-001: Backup diesel generator shut down. Fuel tank depleted (0.0%).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorId"] = "GEN-001-AUX-DSL",
                        ["sensorSource"] = "Black-Start Diesel Fuel Level (SUB-001-RTU-AUX)"
                    }));
                if (nextUtilityBlackout || substationOpen)
                {
                    TriggerStationBlackoutLockout("backup diesel fuel depleted");
                }
                else
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                    nextDieselAtsAutoStarted = false;
                    nextDieselAtsRetransferTicks = 0;
                }
            }
        }
        else if (auxBusSource == AuxBusSource.UPS_BATTERY)
        {
            nextUpsChargePct = Math.Max(0.0, Math.Round(nextUpsChargePct - (ComputeUpsDischargeRatePctPerHour(currentUpgrades, atsBaseLoadKw) * tickHours), 2));
            if (nextUpsChargePct <= 0.0 || !IsUpsAvailableForAux(nextIsUpsBuilt, assets, nextUpsMode, nextUpsChargePct))
            {
                TriggerStationBlackoutLockout("station 125 V UPS battery depleted or isolated before backup power synchronized");
            }
            else if (!justEnteredUpsThisTick
                && nextDieselSpoolUpTicks == 0
                && nextDieselAtsStartDelayTicks > 0
                && nextAtsMode == AtsTransferMode.AUTO
                && nextIsDieselBuilt
                && nextDieselMode != AuxUnitOperatingMode.IDLE_OFF)
            {
                nextDieselAtsStartDelayTicks = Math.Max(0, nextDieselAtsStartDelayTicks - Math.Max(1, input.SimulatedMinutesPerTick));
                if (nextDieselAtsStartDelayTicks <= 0)
                {
                    if (TryStartDieselGenerator("ATS transfer"))
                    {
                        nextDieselSpoolUpTicks = 3;
                        dieselSpoolUpJustStartedThisTick = true;
                        nextDieselAtsAutoStarted = true;
                        nextDieselAtsRetransferTicks = 0;
                        emitted.Add(new EventEnvelope(
                            EventId: $"ats-auto-diesel-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "SUB-001",
                            EventType: "AUX_BUS_ATS_AUTO_DIESEL",
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "GRID-205",
                            Summary: "SUB-001: Substation ATS auto-started backup diesel generator after 125 V UPS confirmation window; engine cranking and synchronizing.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["controllerModuleId"] = "SUB-001-RTU-AUX",
                                ["sensorId"] = "GEN-001-DSL-RUN",
                                ["sensorSource"] = "Substation Aux RTU (SUB-001-RTU-AUX)"
                            }));
                    }
                }
            }
        }
        else if (auxBusSource is AuxBusSource.GRID_STATION_SERVICE or AuxBusSource.BESS_ISLANDED_PCS
            && nextIsUpsBuilt
            && nextUpsMode == AuxUnitOperatingMode.AUTO_STANDBY
            && IsAssetAvailable(assets, "UPS-001"))
        {
            nextUpsChargePct = Math.Min(100.0, Math.Round(nextUpsChargePct + (25.0 * tickHours), 2));
        }

        // UPS manual START_RUN inverter parasitic trickle draw (1.0%/hr) when energized but not selected by ATS.
        if (auxBusSource != AuxBusSource.UPS_BATTERY
            && nextIsUpsBuilt
            && nextUpsMode == AuxUnitOperatingMode.START_RUN
            && nextUpsEnergizeTicks == 0
            && nextUpsChargePct > 0.0
            && IsAssetAvailable(assets, "UPS-001"))
        {
            nextUpsChargePct = Math.Max(0.0, Math.Round(nextUpsChargePct - (DispatchPricingPolicy.UpsStandbyTricklePctPerHour * tickHours), 2));
        }

        // Unloaded manual START_RUN burns light idle fuel and advances runtime/service hours while keeping ATS untouched.
        if (auxBusSource != AuxBusSource.BACKUP_DIESEL_GENERATOR && genManualRunLive)
        {
            AdvanceDieselUnloadedManualRun(
                input.Tick, tickHours, dieselBurnScale, emitted,
                ref nextDieselMode, ref nextDieselOutputV,
                ref nextDieselFuelPct, ref nextDieselTotalHours,
                ref nextDieselServiceHours, ref nextDieselHealthPct, ref nextDieselLifespanPct,
                ref nextDieselLocked);
        }

        // BL-116 / BL-133: Starting battery lifecycle — paused only while GEN-001 is unbuilt.
        if (nextIsDieselBuilt)
        {
            bool dieselChargingStarterBattery = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
                || nextDieselTestTicks > 0
                || nextDieselSpoolUpTicks > 0
                || (genManualRunLive && nextDieselFuelPct > 0.5 && !nextDieselLocked);
            if (dieselChargingStarterBattery)
            {
                nextDieselStarterBattV = Math.Min(
                    DispatchPricingPolicy.DieselStarterBatteryFullChargeV,
                    Math.Round(nextDieselStarterBattV + (DispatchPricingPolicy.DieselStarterBatteryAlternatorChargeVPerHour * tickHours), 6));
            }
            else
            {
                nextDieselStarterBattV = Math.Max(
                    16.0,
                    Math.Round(nextDieselStarterBattV - ((DispatchPricingPolicy.DieselStarterBatteryIdleDecayVPerDay / 24.0) * tickHours), 6));
            }
        }

        double cRate = activeBessCycledMw / Math.Max(1.0, bessCapacityMwh);
        double ambientC = input.ReadOnlyWorld.WeatherSite.AmbientTempC;
        AdvanceBessContainerThermalAndSafety(
            input.Tick, input.SimulatedMinutesPerTick, nextBessCapacityMwh, cRate, ambientC,
            currentUpgrades, assets, workingRacks, emitted,
            ref bessMode, ref nextRackTempC, ref nextHvacFaulted, ref nextThermalLockout, ref nextOffGasDetected,
            ref nextFireDamageActive, out bool fireIgnitedThisTick);
        if (fireIgnitedThisTick)
        {
            faultBessEnclosureSensors = true;
        }

        // Settle all work-order maintenance costs, construction CapEx, staging cancellation fees, compliance/regulatory fines,
        // LOTO breach fines, aborted-work penalties, municipal authority fines, and BL-024 security losses/forensic recoveries
        // into mutually exclusive accounting buckets so every settled dollar reconciles 1:1 with the financial ledger.
        double maintenanceEventCostUsd = 0.0;
        double capexEventCostUsd = 0.0;
        double penaltyEventCostUsd = 0.0;
        double securityForensicRecoveryUsd = 0.0;
        foreach (var ev in input.IncomingEvents)
        {
            if (ev.Metadata is null
                || !ev.Metadata.TryGetValue("costUsd", out string? rawCost)
                || !double.TryParse(rawCost, CultureInfo.InvariantCulture, out double cost)
                || cost <= 0.0)
            {
                continue;
            }

            if (ev.EventType is "WORK_ORDER_COMPLETED"
                or "WORK_ORDER_CANCELLED"
                or "PARTS_EXPEDITE_FEE"
                or "CRANE_STANDBY_FEE")
            {
                maintenanceEventCostUsd += cost;
            }
            else if (ev.EventType is "CONSTRUCTION_CAPEX"
                or "SUBSTATION_UPGRADE_CAPEX"
                or "BESS_CONSTRUCTION_CAPEX"
                or "PLANT_UPGRADE_CAPEX"
                or "PLANT_CREW_HIRED")
            {
                capexEventCostUsd += cost;
            }
            else if (ev.EventType is "COMPLIANCE_FINE_LEVIED"
                or "LOTO_BREACH_EMERGENCY"
                or "OSHA_LOTO_PROCEDURAL_VIOLATION"
                or "WORK_ORDER_ABORTED_PENALTY"
                or "AUTHORITY_FALSE_DISPATCH_FINE"
                or "SECURITY_FINANCIAL_LOSS"
                or "PROTEST_REGULATORY_FINE"
                or "WILDLIFE_PROTECTED_SPECIES_FINE"
                or "SHADOW_FLICKER_PERMIT_FINE"
                or "FAA_AVIATION_BEACON_FINE")
            {
                penaltyEventCostUsd += cost;
            }
        }

        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == "SECURITY_FORENSIC_RECOVERY"))
        {
            if (ev.Metadata is not null
                && ev.Metadata.TryGetValue("recoveryUsd", out string? rawRec)
                && double.TryParse(rawRec, CultureInfo.InvariantCulture, out double rec))
            {
                securityForensicRecoveryUsd += rec;
            }
        }

        int commissionedTurbines = input.ReadOnlyWorld.TurbineFleet.Turbines.Count;
        // BL-047 + Grid Arbitrage: Wind export settles by PPA vs. Spot split; BESS discharge settles at 100% Spot price;
        // Grid-to-BESS import settles at 100% Spot price (positive = OpEx cost; negative = revenue earned absorbing oversupply).
        double ppaShare = Math.Clamp(_market.PpaShareRatio, 0.0, 1.0);
        double ppaPrice = Math.Max(0.0, _market.PpaPriceUsdPerMwh);
        double windNetExportMw = Math.Max(0.0, preBessFarmMw - farmUsedForBessMw);
        double paidWindMw = Math.Min(paidExportMw, windNetExportMw);
        double paidBessDischargeMw = Math.Max(0.0, paidExportMw - paidWindMw);
        double paidWindMwh = paidWindMw * tickHours;
        double paidBessDischargeMwh = paidBessDischargeMw * tickHours;
        double gridImportMwh = bessGridImportMw * tickHours;
        double gridImportChargeUsd = gridImportMwh * nextSpotPrice;
        double gridImportOpexUsd = Math.Max(0.0, gridImportChargeUsd);
        double gridImportCreditUsd = gridImportChargeUsd < 0.0 ? -gridImportChargeUsd : 0.0;
        // BL-072: 138 kV POI Reactive Power / Voltage Support & Ancillary Revenue (WindFREE™ / STATCOM)
        double poiReactiveTargetMvar = 0.0;
        double poiReactiveSupportMvar = 0.0;
        double poiVoltagePu = 1.0;
        double ancillaryReactiveRevenueUsd = 0.0;
        double voltageDeviationPenaltyUsd = 0.0;
        if (!nextUtilityBlackout && commissionedTurbines > 0)
        {
            bool calmLull = weatherNow.FreeStreamWindSpeedMps is > 0.1 and < 3.5;
            bool stormHighWind = weatherNow.FreeStreamWindSpeedMps >= 22.0;
            poiReactiveTargetMvar = (calmLull || stormHighWind)
                ? Math.Round(Math.Clamp(commissionedTurbines * 0.95, 2.5, 10.0), 2)
                : Math.Round(Math.Clamp(commissionedTurbines * 0.25, 0.8, 3.0), 2);
            poiReactiveSupportMvar = Math.Round(
                input.ReadOnlyWorld.TurbineFleet.Turbines.Sum(static t => t.ReactivePowerMvar), 2);
            double unmetMvar = poiReactiveTargetMvar - poiReactiveSupportMvar;
            poiVoltagePu = Math.Round(Math.Clamp(1.0 - (unmetMvar * 0.011), 0.90, 1.10), 4);

            // Ancillary grid-support revenue ($6.50 / MVArh) for aligned reactive power support
            double alignedMvar = Math.Sign(poiReactiveTargetMvar) == Math.Sign(poiReactiveSupportMvar)
                ? Math.Min(Math.Abs(poiReactiveTargetMvar) * 1.25, Math.Abs(poiReactiveSupportMvar))
                : 0.0;
            if (alignedMvar >= 0.05)
            {
                ancillaryReactiveRevenueUsd = Math.Round(alignedMvar * 6.50 * tickHours, 2);
            }

            // Utility POI voltage deviation penalty (GRID-210, resolved collision with ISO Capacity Call GRID-209)
            if ((calmLull || stormHighWind) && Math.Abs(poiVoltagePu - 1.0) >= 0.05)
            {
                voltageDeviationPenaltyUsd = Math.Round(120.0 * tickHours, 2);
                if (Math.Abs(prev.PoiVoltagePu - 1.0) < 0.05)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"grid-210-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "POI_VOLTAGE_DEVIATION_PENALTY",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GRID-210",
                        Summary: $"138 kV POI bus voltage at {poiVoltagePu:F3} p.u. (nominal band 0.950 to 1.050 p.u.; reactive deficit {unmetMvar:F1} MVAr).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = "SUB-001-IED-POI",
                            ["sensorId"] = "SUB-001-POI-KV",
                            ["readingDisplay"] = $"{poiVoltagePu:F3} p.u. (band 0.950..1.050)",
                            ["sensorSource"] = "138 kV POI Bus Voltage Sensor (SUB-001-IED-POI)"
                        }));
                }
            }
        }

        double collectorEffBonus = ComputeCollectorEfficiencyBonusFactor(currentUpgrades);
        double revCaptureMult = ComputeRevenueCaptureMultiplier(currentUpgrades);
        double hqDailyTourRevUsd = UpgradeCatalog.ComputeTotalDailyTourRevenueUsd(currentUpgrades) * (tickHours / 24.0);
        double hqHourlyStaffOpexUsd = UpgradeCatalog.ComputeTotalHqHourlyOverheadUsd(currentUpgrades) * tickHours;
        double tickRevenueUsd = ((((paidWindMwh * collectorEffBonus * ppaShare * ppaPrice)
            + (paidWindMwh * collectorEffBonus * (1.0 - ppaShare) * nextSpotPrice)
            + (paidBessDischargeMwh * nextSpotPrice)) * revCaptureMult)
            + gridImportCreditUsd
            + ancillaryReactiveRevenueUsd
            + hqDailyTourRevUsd);
        double baseOpexUsd = (commissionedTurbines * 14.0 * _economy.CrewPayrollMultiplier * tickHours * ComputeBaseFixedOpexMultiplier(currentUpgrades))
            + hqHourlyStaffOpexUsd;
        int extraPlantCrews = Math.Max(0,
            (input.ReadOnlyWorld.WorkEmergency.CrewRoster?.Count(static c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE) ?? 1) - 1);
        // BL-008/BL-041: 0-Turbine "From Scratch" careers waive fixed starter crew payroll until Turbine #1 is commissioned!
        double extraCrewPayrollUsd = commissionedTurbines == 0
            ? 0.0
            : extraPlantCrews * 145.0 * _economy.CrewPayrollMultiplier * tickHours;
        double settledRevenueUsd = Math.Round(tickRevenueUsd, 2);
        double settledBaseAndPayrollOpexUsd = Math.Round(baseOpexUsd + extraCrewPayrollUsd + gridImportOpexUsd, 2);
        double settledMaintenanceUsd = Math.Round(maintenanceEventCostUsd, 2);
        double settledCapexUsd = Math.Round(capexEventCostUsd + bessExpansionCapexUsd, 2);
        double settledPenaltyUsd = Math.Round(penaltyEventCostUsd + rampViolationPenaltyUsd + voltageDeviationPenaltyUsd, 2);
        double settledOperatingOpexUsd = Math.Round(settledBaseAndPayrollOpexUsd + settledMaintenanceUsd + settledPenaltyUsd, 2);
        double settledCashAdjustmentUsd = Math.Round(securityForensicRecoveryUsd + debugCashDeltaUsd, 2);
        double settledCashBalanceUsd = Math.Round(
            prev.CashBalanceUsd
            + settledRevenueUsd
            + settledCashAdjustmentUsd
            - settledBaseAndPayrollOpexUsd
            - settledMaintenanceUsd
            - settledCapexUsd
            - settledPenaltyUsd, 2);
        if (debugCashOverrideUsd.HasValue)
        {
            double targetCash = Math.Round(debugCashOverrideUsd.Value, 2);
            settledCashAdjustmentUsd = Math.Round(settledCashAdjustmentUsd + (targetCash - settledCashBalanceUsd), 2);
            settledCashBalanceUsd = targetCash;
        }

        var forecast24h = BuildForecast24h(
            dayNumber: dayNum,
            hourOfDay: hourOfDay,
            currentWindMps: weatherNow.FreeStreamWindSpeedMps,
            totalRatedMw: totalRatedMw,
            currentSocPct: debugBessSocOverridePct ?? nextBessSocPct,
            bessRatedMw: bessMaxPowerMw,
            bessCapacityMwh: bessCapacityMwh,
            emsRules: emsRules,
            econCurtailEnabled: nextEconCurtailEnabled,
            econCurtailFloor: nextEconCurtailFloor,
            txCapMw: effectiveTxCap,
            agcCapMw: effectiveAgcCap,
            manualCapMw: nextManualPoiCap,
            baseloadBoostMw: nextBaseloadBoostMw,
            baseloadPriceMult: nextBaseloadPriceMult,
            economy: _economy,
            market: _market,
            seasonStartDayOfYear: seasonStartDoy);

        bool hasSubTxOnafCooling = currentUpgrades.Contains("SUB_TX_ONAF_COOLING", StringComparer.OrdinalIgnoreCase)
            || input.IncomingEvents.Any(static ev =>
                string.Equals(ev.EventType, "PLANT_UPGRADE_COMMISSIONED", StringComparison.Ordinal)
                && ev.Metadata is not null
                && ev.Metadata.TryGetValue("upgradeId", out string? uid)
                && string.Equals(uid?.Trim(), "SUB_TX_ONAF_COOLING", StringComparison.OrdinalIgnoreCase));

        var telResult = EvaluatePlantTelemetryAndSecurity(new PlantTelemetryInputs(
            Input: input,
            Prev: prev,
            WeatherNow: weatherNow,
            Assets: assets,
            Emitted: emitted,
            WorkingRacks: workingRacks,
            BessAsset: bessAsset,
            SubAsset: subAsset,
            Posture: posture,
            AuxBusSource: auxBusSource,
            BessMode: bessMode,
            InjectPlantSensorGlitch: injectPlantSensorGlitch,
            SubstationOpen: substationOpen,
            SubstationCoolingServiced: substationCoolingServiced,
            XfmrDgaCreepTriggered: xfmrDgaCreepTriggered,
            NextHvacFaulted: nextHvacFaulted,
            DebugBessSocOverridePct: debugBessSocOverridePct,
            NextBessSocPct: nextBessSocPct,
            NextBessSohPct: nextBessSohPct,
            NextRackTempC: nextRackTempC,
            BessCapacityMwh: bessCapacityMwh,
            BessChargeMw: bessChargeMw,
            BessDischargeMw: bessDischargeMw,
            BessGridImportMw: bessGridImportMw,
            ActiveTotalPowerMw: activeTotalPowerMw,
            TotalMw: totalMw,
            TickHours: tickHours,
            NextDieselHealthPct: nextDieselHealthPct,
            NextDieselLifespanPct: nextDieselLifespanPct,
            DieselBessChargeLoadRatio: dieselBessChargeLoadRatio,
            DieselUsedForBessMw: dieselUsedForBessMw,
            DieselTankCapGal: dieselTankCapGal,
            DieselBurnScale: dieselBurnScale,
            DieselFuelLoadMultiplier: dieselFuelLoadMultiplier,
            NextDieselTestTicks: nextDieselTestTicks,
            NextDieselSpoolUpTicks: nextDieselSpoolUpTicks,
            NextUpsChargePct: nextUpsChargePct,
            NextBessRatedPowerMw: nextBessRatedPowerMw,
            NextBessCapacityMwh: nextBessCapacityMwh,
            NextBessContainers: nextBessContainers,
            PlantEmergencyActive: plantEmergencyActive,
            DieselManualRunLive: genManualRunLive && nextDieselFuelPct > 0.5 && !nextDieselLocked,
            BessAuxDrawMw: bessAuxDrawMw,
            StationAuxLoadKw: atsBaseLoadKw,
            BessOneWayEff: bessOneWayEff,
            ThermalLoopState: thermalLoopOut.State,
            ThermalLoopBaselineTempC: thermalLoopOut.TargetBaselineTempC,
            ThermalLoopCoolantFlowPct: thermalLoopOut.CoolantFlowPct,
            HasSubTxOnafCooling: hasSubTxOnafCooling,
            NextSubstationTier: nextSubstationTier,
            NextOffGasDetected: nextOffGasDetected,
            BessFireExtinguishedThisTick: bessFireExtinguishedThisTick,
            FaultBessEnclosureSensors: faultBessEnclosureSensors,
            HealAllBessSensors: healAllBessSensors,
            ClearSoftGlitchAssetIds: clearSoftGlitchAssetIds));
        var plantSensors = telResult.PlantSensors;
        var nextInstalledUpgrades = ApplyPlantUpgradeCommissioningEvents(
            currentUpgrades,
            input.IncomingEvents,
            plantSensors,
            Math.Max(1, weatherNow.DayNumber));
        var nextSubTelemetry = telResult.NextSubTelemetry with
        {
            PoiDynamicLineRatingMw = nextInstalledUpgrades.Contains("INF_TX_LINE_UPRATE", StringComparer.OrdinalIgnoreCase)
                ? Math.Round(effectiveTxCap, 1)
                : 0.0
        };
        var nextRacks = telResult.NextRacks;
        double effectiveSoc = telResult.EffectiveSoc;
        nextBessRatedPowerMw = telResult.NextBessRatedPowerMw;
        nextBessCapacityMwh = telResult.NextBessCapacityMwh;
        nextBessContainers = telResult.NextBessContainers;
        nextBessSohPct = telResult.NextBessSohPct;
        nextRackTempC = telResult.NextRackTempC;
        double sysCapKwh = telResult.SysCapKwh;
        double sysStoredKwh = telResult.SysStoredKwh;
        double sysChargeA = telResult.SysChargeA;
        double sysDischargeA = telResult.SysDischargeA;
        double sysAvgVoltV = telResult.SysAvgVoltV;

        double nextLostAgcMwh = Math.Round(prev.LostMwhByAgcCurtailment + lostAgcCurtailMwh, 4);
        double nextLostCongestionMwh = Math.Round(prev.LostMwhByTransmissionCongestion + lostCongestionCurtailMwh, 4);
        double nextLostEconMwh = Math.Round(prev.LostMwhByEconomicCurtailment + lostEconCurtailMwh, 4);
        double nextLostCurtailTotalMwh = Math.Round(nextLostAgcMwh + nextLostCongestionMwh + nextLostEconMwh, 4);

        // Update live output bus voltages for sensor-verified breaker control power (BL-133).
        if (!nextIsUpsBuilt || nextUpsMode == AuxUnitOperatingMode.IDLE_OFF || nextUpsChargePct <= 0.1 || nextUpsEnergizeTicks > 0)
        {
            nextUpsOutputV = 0.0;
        }
        else
        {
            nextUpsOutputV = 125.0;
        }

        bool genWarmupLive = genManualRunLive && nextDieselFuelPct > 0.5 && !nextDieselLocked;
        nextDieselOutputV = nextIsDieselBuilt && (auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR || genWarmupLive)
            ? 480.0
            : 0.0;

        nextAtsBusV = !IsAtsOnline(nextIsAtsBuilt, assets, nextAtsMode) || auxBusSource == AuxBusSource.DE_ENERGIZED
            ? 0.0
            : (auxBusSource == AuxBusSource.UPS_BATTERY ? 125.0 : 480.0);

        var nextPlant = prev with
        {
            Tick = input.Tick,
            PlantPosture = posture,
            TargetPlantPosture = targetPosture,
            PostureTransitionTicksRemaining = postureTicksRemaining,
            AuxBusSource = auxBusSource,
            IsUpsBuilt = nextIsUpsBuilt,
            IsAtsBuilt = nextIsAtsBuilt,
            IsDieselBuilt = nextIsDieselBuilt,
            UpsOperatingMode = nextUpsMode,
            DieselOperatingMode = nextDieselMode,
            AtsTransferMode = nextAtsMode,
            UpsEnergizeTicksRemaining = nextUpsEnergizeTicks,
            UpsOutputVoltageV = nextUpsOutputV,
            DieselOutputVoltageV = nextDieselOutputV,
            AtsBusVoltageV = nextAtsBusV,
            StationAuxLoadKw = Math.Round(atsBaseLoadKw, 1),
            BessNetPowerMw = Math.Round(bessDischargeMw + bessAuxDrawMw - bessChargeMw, 3),
            BessActiveChargeSource = ClassifyChargeSource(farmUsedForBessMw, bessGridImportMw, dieselUsedForBessMw),
            BessRoundTripEfficiencyRatio = bessLiveRte,
            BessThermalAutoPaused = nextThermalAutoPaused,
            BessColdChargeLockoutActive = nextColdChargeLockout,
            BessThermalLoopState = thermalLoopOut.State,
            BessThermalLoopLoadKw = thermalLoopOut.LoadKw,
            BessPcsMode = bessMode,
            BessSocPct = Math.Round(effectiveSoc, 2),
            BessSohPct = Math.Round(nextBessSohPct, 4),
            PoiExportMw = Math.Round(totalMw, 3),
            GridDemandMw = nextDemandMw,
            SpotPriceUsdPerMwh = nextSpotPrice,
            TickRevenueUsd = settledRevenueUsd,
            TickOpexUsd = settledOperatingOpexUsd,
            CashBalanceUsd = settledCashBalanceUsd,
            TickBaseAndPayrollOpexUsd = settledBaseAndPayrollOpexUsd,
            TickMaintenanceUsd = settledMaintenanceUsd,
            TickCapexUsd = settledCapexUsd,
            TickPenaltyUsd = settledPenaltyUsd,
            TickCashAdjustmentUsd = settledCashAdjustmentUsd,
            LostMwhByCurtailment = nextLostCurtailTotalMwh,
            LostMwhByFaultDerate = Math.Round(prev.LostMwhByFaultDerate + lostFaultMwh, 3),
            LostMwhByMaintenanceLoto = Math.Round(prev.LostMwhByMaintenanceLoto + lostMaintMwh, 3),
            ElectricalAssets = assets,
            SensorHealth = plantSensors,
            BessSubstationTelemetry = nextSubTelemetry,
            EmsArbitrageRules = emsRules,
            BessRackTempC = nextRackTempC,
            BessHvacFaulted = nextHvacFaulted,
            BessThermalLockoutActive = nextThermalLockout,
            BessOffGasDetected = nextOffGasDetected,
            BessFireDamageActive = nextFireDamageActive,
            UtilityBlackoutActive = nextUtilityBlackout,
            UtilityBlackoutTicksRemaining = nextUtilityBlackoutTicks,
            AgcCurtailmentEventTicksRemaining = nextAgcCurtailmentTicks,
            DieselFuelReservePct = nextDieselFuelPct,
            DieselTankCapacityGal = dieselTankCapGal,
            DieselTotalRuntimeHours = nextDieselTotalHours,
            DieselHoursSinceLastService = nextDieselServiceHours,
            DieselStarterBatteryVoltageV = Math.Round(nextDieselStarterBattV, 6),
            DieselAtsAutoStarted = nextDieselAtsAutoStarted,
            DieselAtsRetransferTicksRemaining = nextDieselAtsRetransferTicks,
            DieselAtsStartDelayTicksRemaining = nextDieselAtsStartDelayTicks,
            DieselLastTestDay = nextDieselLastTestDay,
            DieselLastTestMinuteOfDay = nextDieselLastTestMin,
            DieselFailedToStartLocked = nextDieselLocked,
            DieselTestRunTicksRemaining = nextDieselTestTicks,
            DieselSpoolUpTicksRemaining = nextDieselSpoolUpTicks,
            PoiVoltagePu = poiVoltagePu,
            PoiReactiveTargetMvar = poiReactiveTargetMvar,
            PoiReactiveSupportMvar = poiReactiveSupportMvar,
            AncillaryReactiveRevenueUsd = ancillaryReactiveRevenueUsd,
            PlantEmergencyActive = plantEmergencyActive,
            PlantEmergencyInitiatedTick = plantEmergencyInitiatedTick,
            PlantEmergencyHoldMinutesRemaining = plantEmergencyHoldMinutesRemaining,
            PlantEmergencyPhase = plantEmergencyPhase,
            PlantSafetyInspectionPassed = plantSafetyInspectionPassed,
            PlantEmergencyArmingTicksRemaining = plantEmergencyArmingTicksRemaining,
            UpsChargePct = nextUpsChargePct,
            SequentialRampInActive = nextRampInActive,
            SequentialRampInRemainingTicks = nextRampInTicks,
            SubstationTier = nextSubstationTier,
            ExternalGridFeedMw = externalGridFeedMw,
            MaxExportMw = Math.Round(maxExportMw, 3),
            EffectivePoiCapMw = Math.Round(effectivePoiCapForTurbines, 3),
            ActiveCurtailmentCause = activeCurtailmentCause,
            AgcCurtailmentCapMw = nextAgcCap,
            TransmissionCongestionCapMw = Math.Round(effectiveTxCap, 3),
            ManualPoiCapMw = nextManualPoiCap,
            EconomicCurtailmentEnabled = nextEconCurtailEnabled,
            EconomicCurtailmentFloorUsdPerMwh = nextEconCurtailFloor,
            PpaShareRatio = ppaShare,
            PpaPriceUsdPerMwh = ppaPrice,
            PoiRampRateLimitMwPerMin = rampLimitMwPerMin,
            RampRateViolationCount = nextRampViolations,
            SpilledExcessMwh = Math.Round(prev.SpilledExcessMwh + spilledExcessMwh, 4),
            BessCapturedCurtailmentMwh = Math.Round(prev.BessCapturedCurtailmentMwh + bessCapturedCurtailMwh, 4),
            LostMwhByWindDeficit = Math.Round(prev.LostMwhByWindDeficit + lostWindDeficitMwh, 4),
            LostMwhByAgcCurtailment = nextLostAgcMwh,
            LostMwhByTransmissionCongestion = nextLostCongestionMwh,
            LostMwhByEconomicCurtailment = nextLostEconMwh,
            SeasonPreset = seasonPreset,
            BaseloadCapacityBoostMw = nextBaseloadBoostMw,
            BaseloadPriceMultiplier = nextBaseloadPriceMult,
            BaseloadEventTicksRemaining = nextBaseloadTicks,
            ActiveBaseloadEventLabel = nextBaseloadLabel,
            BessRatedPowerMw = nextBessRatedPowerMw,
            BessCapacityMwh = nextBessCapacityMwh,
            BessContainerCount = nextBessContainers,
            BessUnitEnergyMwh = nextBessUnitEnergyMwh,
            BessFootprintAcres = BessSizingCatalog.ComputeFootprintAcres(nextBessRatedPowerMw, nextBessCapacityMwh),
            BessUseCaseProfile = BessSizingCatalog.ClassifyUseCase(nextBessRatedPowerMw, nextBessCapacityMwh),
            AutoBalanceSubState = autoBalanceSubState,
            PoiImportMw = Math.Round(bessGridImportMw, 3),
            TickGridImportCostUsd = Math.Round(gridImportChargeUsd, 2),
            SystemCapacityKwh = sysCapKwh,
            SystemStoredEnergyKwh = sysStoredKwh,
            SystemChargeCurrentA = sysChargeA,
            SystemDischargeCurrentA = sysDischargeA,
            SystemAvgVoltageV = sysAvgVoltV,
            Forecast24h = forecast24h,
            InstalledPlantUpgrades = nextInstalledUpgrades
        };

        var plantControllerRecords = BuildPlantControllerSupervision(
            input,
            nextRacks,
            plantSensors,
            assets,
            bessAsset,
            isSubstationBuilt: nextSubstationTier >= 1,
            isBessBuilt: nextRacks.Count > 0 || nextBessCapacityMwh > 0.01,
            isUpsBuilt: nextIsUpsBuilt,
            isAtsBuilt: nextIsAtsBuilt,
            isDieselBuilt: nextIsDieselBuilt);

        var nextPlantInternal = new PlantBessGridInternalState(
            DieselHealthPct: nextDieselHealthPct,
            DieselLifespanPct: nextDieselLifespanPct,
            DemandNoiseOffsetRatio: nextDemandNoiseOffsetRatio);

        return Task.FromResult(new EngineTickOutput(
            ModuleId: ModuleId,
            OwnerEngine: EngineId,
            ProducedAtTick: input.Tick,
            DeliverAtTick: input.Tick + SimulatedLatencyTicks,
            StatePatch: world => world with
            {
                PlantBessGrid = nextPlant,
                DomainInternal = world.SafeDomainInternal with
                {
                    Tick = input.Tick,
                    PlantBessGrid = nextPlantInternal
                }
            },
            EmittedEvents: emitted,
            ChildSupervisionRecords: plantControllerRecords));
    }
}
