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
    private readonly IReadOnlyDictionary<string, TurbineModelPreset>? _turbineModels;
    private readonly SiteAccessMode _siteAccessMode;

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
        int mapMaxPads = 48,
        IReadOnlyDictionary<string, TurbineModelPreset>? turbineModels = null,
        SiteAccessMode siteAccessMode = SiteAccessMode.ONSHORE)
    {
        SimulatedLatencyTicks = simulatedLatencyTicks;
        WatchdogTimeout = watchdogTimeout ?? TimeSpan.FromSeconds(2);
        _economy = economyProfile ?? MapEconomyProfile.Default;
        _market = marketProfile ?? MapMarketProfile.Default;
        _mapMaxPads = Math.Max(1, mapMaxPads);
        _turbineModels = turbineModels;
        _siteAccessMode = siteAccessMode;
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
        bool bessOffGasClearedThisTick = false;
        bool nextFireDamageActive = prev.BessFireDamageActive;
        bool faultBessEnclosureSensors = false;
        bool healAllBessSensors = false;
        var clearSoftGlitchAssetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        ApplyIncomingElectricalSafetyAndRepairEvents(
            input.IncomingEvents,
            prev.BessOffGasDetected,
            plantEmergencyActive,
            assets,
            clearSoftGlitchAssetIds,
            ref plantSafetyInspectionPassed,
            ref plantEmergencyPhase,
            ref bessFireExtinguishedThisTick,
            ref nextFireDamageActive,
            ref faultBessEnclosureSensors,
            ref healAllBessSensors,
            ref bessOffGasClearedThisTick);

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
                    InitialCapexUsd: 240_000.0));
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
            bessMode = BessPcsMode.FAULT_ISOLATED;
            ApplyBessFireSuppressionQuench(input.ReadOnlyWorld.WeatherSite.AmbientTempC, workingRacks, ref nextOffGasDetected, ref nextThermalLockout, ref nextRackTempC);
        }
        if (bessOffGasClearedThisTick)
        {
            nextOffGasDetected = false;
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
        var prevAssetsSnapshot = assets.ToList();
        var operatorOpenedAssetIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var plantControllerStates = InitializeAndAdvancePlantControllers(
            prev,
            input,
            workingRacks,
            assets,
            isSubstationBuilt: nextSubstationTier >= 1,
            isBessBuilt: workingRacks.Count > 0 || prev.BessCapacityMwh > 0.01,
            isUpsBuilt: nextIsUpsBuilt,
            isAtsBuilt: nextIsAtsBuilt,
            isDieselBuilt: nextIsDieselBuilt,
            emitted,
            out var activePlantControllers);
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
                    Metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi)));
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
                    double initCapex = ev.Metadata.TryGetValue("capexUsd", out var rawCapex) && double.TryParse(rawCapex, CultureInfo.InvariantCulture, out var pcap) ? pcap : 272_000.0;
                    int slotIdx = ev.Metadata.TryGetValue("slotIndex", out var rawSlot) && int.TryParse(rawSlot, CultureInfo.InvariantCulture, out var pslot)
                        ? pslot
                        : (workingRacks.Count + 1);
                    string? modelId = ev.Metadata.TryGetValue("modelId", out var rawModel) ? rawModel : null;
                    double? rte = ev.Metadata.TryGetValue("roundTripEfficiencyRatio", out var rawRte) && double.TryParse(rawRte, CultureInfo.InvariantCulture, out var prte) ? prte : null;
                    double? wearMult = ev.Metadata.TryGetValue("cycleWearMultiplier", out var rawWear) && double.TryParse(rawWear, CultureInfo.InvariantCulture, out var pwear) ? pwear : null;
                    workingRacks.Add(BessRackTelemetry.CreateCommissionedRack(rackId, slotIdx, nomPow, nomCapKwh, initCapex, modelId, rte, wearMult));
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
        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == EventTypes.BessRackRepowered))
        {
            if (ev.Metadata is not null && ev.Metadata.TryGetValue("rackId", out var rackId) && !string.IsNullOrWhiteSpace(rackId))
            {
                int rIdx = workingRacks.FindIndex(r => string.Equals(r.RackId, rackId, StringComparison.OrdinalIgnoreCase));
                if (rIdx >= 0)
                {
                    var oldRack = workingRacks[rIdx];
                    double nomPow = ev.Metadata.TryGetValue("nominalPowerMw", out var rawP) && double.TryParse(rawP, CultureInfo.InvariantCulture, out var pp) ? pp : oldRack.NominalPowerMw;
                    double nomCapKwh = ev.Metadata.TryGetValue("nominalCapacityKwh", out var rawC) && double.TryParse(rawC, CultureInfo.InvariantCulture, out var pc) ? pc : oldRack.NominalCapacityKwh;
                    double initCapex = ev.Metadata.TryGetValue("capexUsd", out var rawCapex) && double.TryParse(rawCapex, CultureInfo.InvariantCulture, out var pcap) ? pcap : oldRack.InitialCapexUsd;
                    string? modelId = ev.Metadata.TryGetValue("modelId", out var rawModel) ? rawModel : oldRack.ModelId;
                    double? rte = ev.Metadata.TryGetValue("roundTripEfficiencyRatio", out var rawRte) && double.TryParse(rawRte, CultureInfo.InvariantCulture, out var prte) ? prte : oldRack.RoundTripEfficiencyRatio;
                    double? wearMult = ev.Metadata.TryGetValue("cycleWearMultiplier", out var rawWear) && double.TryParse(rawWear, CultureInfo.InvariantCulture, out var pwear) ? pwear : oldRack.CycleWearMultiplier;

                    for (int ri = 0; ri < workingRacks.Count; ri++)
                    {
                        workingRacks[ri] = ri == rIdx
                            ? BessRackTelemetry.CreateCommissionedRack(oldRack.RackId, oldRack.SlotIndex, nomPow, nomCapKwh, initCapex, modelId, rte, wearMult)
                            : BessRackTelemetry.EqualizeToStorageSoc(workingRacks[ri]);
                    }
                    nextBessSocPct = BessRackTelemetry.ConstructionMaxSocPct;
                }
            }
        }

        bool bessRackBankEqualized = ApplyBessRackCellRefreshedEvents(
            input.Tick, input.IncomingEvents, assets, workingRacks, emitted,
            ref nextFireDamageActive, ref healAllBessSensors);
        if (bessRackBankEqualized)
        {
            nextBessSocPct = BessRackTelemetry.ConstructionMaxSocPct;
        }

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
            nextOffGasDetected = false;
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
                        Metadata: OtMetadata.ForSensor(nextIsAtsBuilt ? PlantSensorIds.AtsBusV : PlantSensorIds.SubAuxBusV, nextIsAtsBuilt ? PlantControllerIds.AtsPlc : PlantControllerIds.SubRtuAux, readingDisplay: "0 V (de-energized)")));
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
                    Summary: $"UPS-001: 125 V DC output stabilized and energized ({PlantSensorIds.UpsOutV}: 125.0 V DC).",
                    Metadata: OtMetadata.ForSensor(PlantSensorIds.UpsOutV, PlantControllerIds.UpsPlc)));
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

        ApplyIncomingPlantChaosEffects(
            input, assets, emitted, nextBessCapacityMwh, nextSubstationTier,
            ref nextHvacFaulted, ref nextRackTempC,
            ref nextBaseloadBoostMw, ref nextBaseloadPriceMult, ref nextBaseloadTicks, ref nextBaseloadLabel,
            ref nextAgcCap, ref nextAgcCurtailmentTicks, ref xfmrDgaCreepTriggered,
            ref nextUtilityBlackout, ref nextUtilityBlackoutTicks,
            out bool injectPlantSensorGlitch, out HashSet<string>? requestedPlantSensorGlitchIds);

        ApplyPlantControllerChaosEffects(input.Tick, input.IncomingEvents, plantControllerStates, assets, nextBessCapacityMwh, nextSubstationTier, ref bessMode, emitted);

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
                    AlarmCode: "AUX-208",
                    Summary: "SUB-001: Remote switching command blocked. Station auxiliary bus de-energized (Station Blackout).",
                    Metadata: nextSubstationTier >= 1
                        ? OtMetadata.ForController(PlantControllerIds.SubRtuAux)
                        : new Dictionary<string, string> { ["sensorSource"] = "Plant Control Room Interlock" }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.REJECTED,
                    "SUB-001: Station auxiliary bus de-energized."));
                continue;
            }

            // BL-153: Block remote SCADA switching on SUB-001/BES-001/FDR-* while SUB-001-IDS-GW segment is isolated.
            bool subIdsIsolatedNow = OtControllerPolicy.FindState(plantControllerStates, PlantControllerIds.SubIdsGw)?.OtIdsSegmentIsolated == true;
            bool isRemoteSubSwitching = cmd.CommandType is CommandType.OPEN_ELECTRICAL_BREAKER
                or CommandType.CLOSE_ELECTRICAL_BREAKER
                or CommandType.ISOLATE_ELECTRICAL_ASSET
                or CommandType.RESTORE_ELECTRICAL_ASSET
                or CommandType.SET_BESS_PCS_MODE;
            bool targetsProtectedSubSegment = cmd.CommandType == CommandType.SET_BESS_PCS_MODE
                || (!string.IsNullOrWhiteSpace(cmd.TargetEntityId)
                    && (string.Equals(cmd.TargetEntityId, "SUB-001", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(cmd.TargetEntityId, "BES-001", StringComparison.OrdinalIgnoreCase)
                        || cmd.TargetEntityId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase)));
            if (subIdsIsolatedNow && isRemoteSubSwitching && targetsProtectedSubSegment && cmd.Issuer != CommandIssuer.DEBUG_TOOLS)
            {
                string targetLabel = cmd.TargetEntityId ?? "SUB-001";
                emitted.Add(new EventEnvelope(
                    EventId: $"ids-iso-blk-{targetLabel}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: targetLabel,
                    EventType: "OT_IDS_ISOLATED_COMMAND_BLOCKED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "CYB-216",
                    Summary: $"{targetLabel}: Remote SCADA command blocked while {PlantControllerIds.SubIdsGw} segment is isolated. Restore segment first.",
                    Metadata: OtMetadata.ForController(PlantControllerIds.SubIdsGw)));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.REJECTED,
                    $"{targetLabel}: Blocked while {PlantControllerIds.SubIdsGw} is isolated."));
                continue;
            }

            if (TryHandlePlantControllerCommand(
                cmd,
                input.Tick,
                plantControllerStates,
                activePlantControllers,
                assets,
                prev.SensorHealth ?? Array.Empty<SensorHealthRecord>(),
                ref bessMode,
                emitted))
            {
                continue;
            }

            if (cmd.CommandType is CommandType.ACCEPT_CONTRACT or CommandType.ABANDON_CONTRACT)
            {
                continue;
            }
            if (TryHandleEmergencyPostureOrCapCommand(
                cmd, input, assets, emitted, nextUtilityBlackout,
                ref plantEmergencyActive, ref plantEmergencyInitiatedTick, ref plantEmergencyHoldMinutesRemaining,
                ref plantSafetyInspectionPassed, ref plantEmergencyPhase, ref plantEmergencyJustInitiatedThisTick,
                ref plantSysArmJustInitiatedThisTick, ref plantEmergencyArmingTicksRemaining,
                ref posture, ref targetPosture, ref postureTicksRemaining,
                ref nextRampInActive, ref nextRampInTicks,
                ref nextDieselSpoolUpTicks, ref nextDieselTestTicks, ref nextDieselAtsStartDelayTicks,
                ref auxBusSource, ref nextAtsMode, ref bessMode,
                ref nextEconCurtailEnabled, ref nextEconCurtailFloor, ref nextManualPoiCap))
            {
                continue;
            }
            if (TryHandleBessPcsOrEmsCommand(
                cmd, input, bessAssetPre, plantEmergencyActive, plantEmergencyPhase, nextThermalLockout,
                auxBusSource, nextAtsMode, nextBessSocPct, emitted, ref bessMode, ref emsRules))
            {
                continue;
            }
            if (cmd.CommandType == CommandType.SET_AUX_UNIT_MODE)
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
            else if (TryHandleAtsOrBlackStartCommand(
                cmd, input, assets, bessAssetPre, emitted,
                nextIsAtsBuilt, nextIsDieselBuilt, nextIsUpsBuilt, nextSubstationTier, nextUtilityBlackout,
                nextBessCapacityMwh, nextBessSocPct, nextThermalLockout,
                nextUpsMode, nextDieselMode, nextUpsChargePct, nextUpsOutputV, nextDieselOutputV,
                TryStartDieselGenerator, TriggerStationBlackoutLockout,
                ref nextAtsMode, ref auxBusSource, ref bessMode, ref nextAtsBusV,
                ref nextDieselAtsAutoStarted, ref nextDieselAtsRetransferTicks, ref nextDieselAtsStartDelayTicks,
                ref nextDieselSpoolUpTicks, ref nextDieselTestTicks, ref dieselSpoolUpJustStartedThisTick, ref justEnteredUpsThisTick))
            {
                continue;
            }
            else if (cmd.CommandType is CommandType.ISOLATE_ELECTRICAL_ASSET
                or CommandType.OPEN_ELECTRICAL_BREAKER
                or CommandType.RESTORE_ELECTRICAL_ASSET
                or CommandType.CLOSE_ELECTRICAL_BREAKER
                or CommandType.ENGAGE_ELECTRICAL_LOTO
                or CommandType.REMOVE_ELECTRICAL_LOTO
                && !string.IsNullOrWhiteSpace(cmd.TargetEntityId))
            {
                if (cmd.CommandType is CommandType.OPEN_ELECTRICAL_BREAKER or CommandType.ISOLATE_ELECTRICAL_ASSET)
                {
                    operatorOpenedAssetIds.Add(cmd.TargetEntityId);
                }
                if (cmd.CommandType == CommandType.REMOVE_ELECTRICAL_LOTO)
                {
                    var we = input.ReadOnlyWorld.WorkEmergency;
                    bool bessDemobBlock = we.ActiveBessConstructionProject is { IsDemobilizing: true } bessDemob
                        && (string.Equals(cmd.TargetEntityId, "BES-001", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(cmd.TargetEntityId, "BES-AUX", StringComparison.OrdinalIgnoreCase));
                    bool subDemobBlock = we.ActiveSubstationUpgrade is { IsDemobilizing: true } subDemob
                        && string.Equals(cmd.TargetEntityId, "SUB-001", StringComparison.OrdinalIgnoreCase);
                    if (bessDemobBlock || subDemobBlock)
                    {
                        int remTicks = bessDemobBlock
                            ? we.ActiveBessConstructionProject!.TicksRemaining
                            : we.ActiveSubstationUpgrade!.TicksRemaining;
                        emitted.Add(new EventEnvelope(
                            EventId: $"elec-loto-demob-blk-{cmd.TargetEntityId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: cmd.TargetEntityId,
                            EventType: "LOTO_COMMAND_BLOCKED",
                            Severity: AlarmSeverity.ADVISORY,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "LOTO-203",
                            Summary: $"{cmd.TargetEntityId}: LOTO removal held: construction crew still demobilizing ({remTicks} min remaining).",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = $"Switchyard Safety Interlock ({cmd.TargetEntityId})",
                                ["isLoto"] = "true"
                            }));
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.PLANT_BESS_GRID,
                            cmd,
                            ActuatorProgressState.REJECTED,
                            $"{cmd.TargetEntityId}: Construction crew still demobilizing."));
                        continue;
                    }
                }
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
                    ref justEnteredUpsThisTick, ref nextAtsBusV,
                    plantControllerStates);
            }
            else if (TryHandleDebugGridEconomyOverrideCommand(
                cmd, input, assets, emitted, nextIsUpsBuilt, nextUpsMode, nextUpsChargePct, nextBessCapacityMwh,
                TriggerStationBlackoutLockout,
                ref debugCashDeltaUsd, ref debugCashOverrideUsd, ref debugBessSocOverridePct, ref nextBessSocPct,
                ref nextUtilityBlackout, ref nextUtilityBlackoutTicks, ref nextRampInActive, ref nextRampInTicks,
                ref auxBusSource, ref nextDieselAtsStartDelayTicks, ref justEnteredUpsThisTick, ref nextHvacFaulted,
                ref nextAgcCurtailmentTicks, ref nextFireDamageActive, ref healAllBessSensors,
                ref posture, ref targetPosture, ref postureTicksRemaining,
                ref nextDieselAtsAutoStarted, ref nextDieselAtsRetransferTicks, ref nextDieselSpoolUpTicks,
                ref bessMode, ref nextAgcCap, ref nextTransmissionCap,
                ref nextBaseloadBoostMw, ref nextBaseloadPriceMult, ref nextBaseloadTicks, ref nextBaseloadLabel))
            {
                continue;
            }
        }

        // Advance 3-tick electrical LOTO engage/remove verification transitions (Playtest #9 / #21).
        int lotoStepMin = Math.Max(1, input.SimulatedMinutesPerTick);
        for (int ai = 0; ai < assets.Count; ai++)
        {
            var a = assets[ai];
            if (a.LotoTransitionTicksRemaining <= 0 || !a.PendingLotoTarget.HasValue)
            {
                continue;
            }
            int nextRem = Math.Max(0, a.LotoTransitionTicksRemaining - lotoStepMin);
            if (nextRem > 0)
            {
                assets[ai] = a with { LotoTransitionTicksRemaining = nextRem };
                continue;
            }
            bool targetLocked = a.PendingLotoTarget.Value;
            assets[ai] = a with
            {
                LotoLocked = targetLocked,
                BreakerClosed = false,
                LotoTransitionTicksRemaining = 0,
                PendingLotoTarget = null
            };
            string scope = a.AssetId.ToUpperInvariant();
            string tag = targetLocked ? "ACTION_BTN:SWITCHYARD:LOTO:ON" : "ACTION_BTN:SWITCHYARD:LOTO:OFF";
            var cmdType = targetLocked ? CommandType.ENGAGE_ELECTRICAL_LOTO : CommandType.REMOVE_ELECTRICAL_LOTO;
            emitted.Add(new EventEnvelope(
                EventId: targetLocked ? $"elec-loto-on-{a.AssetId}-t{input.Tick}" : $"elec-loto-off-{a.AssetId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: a.AssetId,
                EventType: targetLocked ? "ELECTRICAL_LOTO_ENGAGED" : "ELECTRICAL_LOTO_REMOVED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: targetLocked ? "LOTO-101" : "LOTO-104",
                Summary: targetLocked
                    ? $"{a.AssetId}: Electrical LOTO engaged on {a.DisplayName}."
                    : $"{a.AssetId}: Electrical LOTO removed from {a.DisplayName}. Asset remains isolated.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Switchyard Safety Interlock ({a.AssetId})",
                    ["isLoto"] = "true"
                }));
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                input.Tick,
                EngineId.PLANT_BESS_GRID,
                tag,
                cmdType,
                ActionButtonKind.STATEFUL,
                a.AssetId,
                $"{scope}:LOTO",
                ActuatorProgressState.COMPLETED,
                targetLocked ? $"{a.AssetId}: Electrical LOTO engaged." : $"{a.AssetId}: Electrical LOTO removed."));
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
            else if (turbine.OperationalState == TurbineOperationalState.FAULT_TRIP
                || turbine.ThermalDerateActive
                || turbine.CatastrophicFailure
                || turbine.EmergencyStopLockout)
            {
                lostFaultMwh += gapMw * tickHours;
            }
            else if (turbine.OperationalState == TurbineOperationalState.CURTAILMENT
                || prev.ActiveCurtailmentCause != CurtailmentCause.NONE)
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
            // Voluntary manual/scheduled operator derate (DERATED with !ThermalDerateActive and no grid curtailment)
            // is intentionally excluded from both lostFaultMwh and grid curtailment loss buckets.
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
        // Keep operator-initiated CURTAILMENT_GRID_HOLD separate from ISO AGC curtailment orders so deliberate posture never triggers GRID-206.
        double? isoAgcCap = nextAgcCap;
        double? postureCapMw = posture == PlantPosture.CURTAILMENT_GRID_HOLD
            ? Math.Round(totalRatedMw * 0.50, 2)
            : null;
        double? economicCapMw = (nextEconCurtailEnabled && nextSpotPrice < nextEconCurtailFloor) ? 0.0 : null;

        double maxExportMw = effectiveTxCap;
        CurtailmentCause activeCurtailmentCause = CurtailmentCause.NONE;
        if (effectiveTxCap < availableTurbineMw - 0.01 || effectiveTxCap < _market.TransmissionLineCapMw - 0.01)
        {
            activeCurtailmentCause = CurtailmentCause.TRANSMISSION_CONGESTION;
        }
        if (isoAgcCap.HasValue && isoAgcCap.Value <= maxExportMw)
        {
            maxExportMw = isoAgcCap.Value;
            activeCurtailmentCause = CurtailmentCause.AGC_GRID_ORDER;
        }
        if (postureCapMw.HasValue && postureCapMw.Value <= maxExportMw)
        {
            maxExportMw = postureCapMw.Value;
            activeCurtailmentCause = CurtailmentCause.MANUAL_POI_CAP;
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

        // BL-048 / Playtest #4: Multi-trigger Tracked Grid Controller curtailment alarms (SUB-001-IED-POI).
        // - Operator CURTAILMENT_GRID_HOLD never emits GRID-206.
        // - Non-constraining ISO cap/congestion arrival emits INFO notice (GRID-115 / GRID-116) for Ops Log.
        // - Active generation clipping emits WARNING (never CRITICAL) on the rising edge when live output exceeds cap.
        bool isActivelyConstrained = availableTurbineMw > maxExportMw + 0.05;
        bool agcActivelyConstraining = isActivelyConstrained && activeCurtailmentCause == CurtailmentCause.AGC_GRID_ORDER;
        bool prevAgcActivelyConstraining = prev.ActiveCurtailmentCause == CurtailmentCause.AGC_GRID_ORDER
            && (prev.MaxExportMw <= 0.05 || prev.PoiExportMw >= prev.MaxExportMw - 0.05);
        bool txActivelyConstraining = isActivelyConstrained && activeCurtailmentCause == CurtailmentCause.TRANSMISSION_CONGESTION;
        bool prevTxActivelyConstraining = prev.ActiveCurtailmentCause == CurtailmentCause.TRANSMISSION_CONGESTION
            && (prev.MaxExportMw <= 0.05 || prev.PoiExportMw >= prev.MaxExportMw - 0.05);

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
                    Metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi)));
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
                    Metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi)));
            }

            if (agcActivelyConstraining && !prevAgcActivelyConstraining)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"grid-206-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "ISO_AGC_CURTAILMENT_ENGAGED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-206",
                    Summary: $"Utility AGC active-power curtailment limiting live output ({availableTurbineMw:F1} MW available, capped at {maxExportMw:F1} MW).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = PlantControllerIds.SubIedPoi,
                        ["sensorSource"] = "Utility AGC Dispatch"
                    }));
            }
            else if (!prev.AgcCurtailmentCapMw.HasValue && isoAgcCap.HasValue && !agcActivelyConstraining)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"grid-115-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: EventTypes.IsoAgcCurtailmentNotice,
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-115",
                    Summary: $"SYSOP: Utility AGC export ceiling posted at {isoAgcCap.Value:F1} MW (current output {availableTurbineMw:F1} MW not constrained).",
                    Metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi)));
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
                    AlarmCode: "GRID-117",
                    Summary: $"SYSOP: Utility AGC curtailment order cleared. POI export ceiling restored to {maxExportMw:F1} MW.",
                    Metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi)));
            }

            if (txActivelyConstraining && !prevTxActivelyConstraining)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"grid-207-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "TRANSMISSION_CONGESTION_ENGAGED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-207",
                    Summary: $"Local 138 kV transmission congestion limiting live output ({availableTurbineMw:F1} MW available, capped at {maxExportMw:F1} MW).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = PlantControllerIds.SubIedPoi,
                        ["sensorSource"] = "Transmission Congestion"
                    }));
            }
            else if (prev.ActiveCurtailmentCause != CurtailmentCause.TRANSMISSION_CONGESTION
                && activeCurtailmentCause == CurtailmentCause.TRANSMISSION_CONGESTION
                && !txActivelyConstraining)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"grid-116-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: EventTypes.TransmissionCongestionNotice,
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-116",
                    Summary: $"SYSOP: Local 138 kV transmission ceiling lowered to {effectiveTxCap:F1} MW (current output {availableTurbineMw:F1} MW not constrained).",
                    Metadata: OtMetadata.ForController(PlantControllerIds.SubIedPoi)));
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
        double weightedBaseRte = ComputeWeightedBaseRoundTripEfficiency(activeWorkingRacks);
        double bessLiveRte = ComputeBessRoundTripEfficiency(avgActiveRackTempC, currentUpgrades, weightedBaseRte);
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
        double atsBaseLoadKw = ComputeDynamicStationAuxLoadKw(
            auxBusSource: auxBusSource,
            turbines: input.ReadOnlyWorld.TurbineFleet.Turbines,
            assets: assets,
            ambientTempC: input.ReadOnlyWorld.WeatherSite.AmbientTempC,
            mainXfmrTopOilTempC: prev.SafeSubstationTelemetry.MainXfmrTopOilTempC,
            hasSubTxOnafCooling: currentUpgrades.Contains("SUB_TX_ONAF_COOLING", StringComparer.OrdinalIgnoreCase),
            upsActivelyFloatCharging: upsActivelyFloatCharging,
            bessThermalLoopLoadKw: thermalLoopOut.LoadKw);

        // Dynamic Diesel-to-BESS charging headroom scales automatically with ATS demand (never exceeds 1.50 MW genset rating).
        // Internal BESS charge controller auto-selects Substation (Wind/Grid) first; Diesel via ATS -> BES-AUX only when Substation is unavailable.
        double dieselBessChargeHeadroomMw = Math.Max(0.0, DispatchPricingPolicy.DieselRatedPowerKw - atsBaseLoadKw) / 1000.0;
        bool substationChargePathAvailable = !substationOpen && !nextUtilityBlackout;
        double dieselBessChargeSupplyMw = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
                && !substationChargePathAvailable
                && IsBessAuxTieClosed(assets)
            ? dieselBessChargeHeadroomMw
            : 0.0;

        EvaluateBessPowerFlowAndIslandedAux(
            input, prev, assets, bessAsset, subAsset, emitted, emsRules,
            substationOpen, nextUtilityBlackout, nextThermalLockout, nextThermalAutoPaused, nextColdChargeLockout,
            nextSubstationTier, nextIsUpsBuilt, nextUpsMode, nextAtsMode, nextUpsChargePct, nextUpsOutputV,
            nextDemandMw, maxExportMw, preBessFarmMw, surplusAboveCapMw, nextBessCapacityMwh, bessCapacityMwh,
            bessOneWayEff, tickHours, effectiveMaxChargeMw, effectiveMaxDischargeMw, minDischargeSoc, maxAutoChargeSoc,
            nextSpotPrice, substationChargePathAvailable, dieselBessChargeSupplyMw, activeCurtailmentCause,
            TryStartDieselGenerator, TriggerStationBlackoutLockout,
            ref bessMode, ref auxBusSource, ref nextBessSocPct, ref atsBaseLoadKw,
            ref nextDieselAtsStartDelayTicks, ref nextDieselAtsAutoStarted, ref nextDieselAtsRetransferTicks, ref justEnteredUpsThisTick,
            ref activeBessCycledMw, ref bessChargeMw, ref farmUsedForBessMw, ref dieselUsedForBessMw, ref bessGridImportMw,
            ref bessDischargeMw, ref bessCapturedCurtailMwh, ref autoBalanceSubState,
            out double bessAuxDrawMw);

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
                    ["controllerModuleId"] = PlantControllerIds.SubIedPoi,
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

        AdvanceAuxBusRuntimeAndStarterBattery(
            input, assets, currentUpgrades, emitted,
            nextIsDieselBuilt, nextIsUpsBuilt, nextUpsMode, nextUpsEnergizeTicks, nextAtsMode,
            nextUtilityBlackout, substationOpen, justEnteredUpsThisTick,
            tickHours, dieselBurnScale, dieselUsedForBessMw, dieselBessChargeHeadroomMw, atsBaseLoadKw, nextDieselTestTicks,
            TryStartDieselGenerator, TriggerStationBlackoutLockout,
            ref auxBusSource, ref nextDieselMode, ref nextDieselOutputV, ref nextUpsChargePct,
            ref nextDieselFuelPct, ref nextDieselTotalHours, ref nextDieselServiceHours,
            ref nextDieselHealthPct, ref nextDieselLifespanPct, ref nextDieselLocked,
            ref nextDieselAtsAutoStarted, ref nextDieselAtsRetransferTicks, ref nextDieselAtsStartDelayTicks,
            ref nextDieselSpoolUpTicks, ref dieselSpoolUpJustStartedThisTick, ref nextDieselStarterBattV,
            out bool genManualRunLive, out double dieselBessChargeLoadRatio, out double dieselFuelLoadMultiplier);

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

        var fin = SettleTickFinancials(
            input, prev, weatherNow, currentUpgrades,
            preBessFarmMw, farmUsedForBessMw, paidExportMw, bessGridImportMw,
            nextSpotPrice, tickHours, nextUtilityBlackout,
            bessExpansionCapexUsd, rampViolationPenaltyUsd, debugCashDeltaUsd, debugCashOverrideUsd,
            emitted);
        var (
            ppaShare, ppaPrice, gridImportChargeUsd,
            poiReactiveTargetMvar, poiReactiveSupportMvar, poiVoltagePu, ancillaryReactiveRevenueUsd,
            settledRevenueUsd, settledPtcRevenueUsd, settledRecRevenueUsd,
            paidExportMwhForContracts, arbitrageNetProfitForContracts,
            settledBaseAndPayrollOpexUsd, settledMaintenanceUsd,
            settledCapexUsd, settledPenaltyUsd, settledOperatingOpexUsd,
            settledCashAdjustmentUsd, settledCashBalanceUsd) = fin;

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
            agcCapMw: isoAgcCap ?? postureCapMw,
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
            RequestedPlantSensorGlitchIds: requestedPlantSensorGlitchIds,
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
            ControllerStates: plantControllerStates,
            ClearSoftGlitchAssetIds: clearSoftGlitchAssetIds,
            ZeroBessOffGas: bessOffGasClearedThisTick || majorOverhaulCompleted || healAllBessSensors,
            InitialAlarmHysteresisMask: prevPlantInt.AlarmHysteresisMask,
            TotalFleetRatedMw: totalRatedMw));
        var plantSensors = telResult.PlantSensors;
        var nextInstalledUpgrades = ApplyPlantUpgradeCommissioningEvents(
            currentUpgrades,
            input.IncomingEvents,
            plantSensors,
            Math.Max(1, weatherNow.DayNumber));
        bool subIdsCompromised = plantControllerStates.Any(static c => c.OtIdsBlockedProbeCount > 0 && c.HardwareFaultActive);
        double nextCumulativeFaultLostMwh = Math.Round(prev.LostMwhByFaultDerate + lostFaultMwh, 3);
        var (nextContractsState, tickContractAwardUsd) = EvaluateContractsTick(
            input,
            prev,
            nextInstalledUpgrades,
            nextIsUpsBuilt,
            nextIsAtsBuilt,
            nextIsDieselBuilt,
            nextDieselLastTestDay,
            settledRevenueUsd,
            settledBaseAndPayrollOpexUsd,
            settledMaintenanceUsd,
            settledPenaltyUsd,
            paidExportMwhForContracts,
            arbitrageNetProfitForContracts,
            nextCumulativeFaultLostMwh,
            subIdsCompromised,
            emitted);
        if (tickContractAwardUsd > 0.0)
        {
            settledCashBalanceUsd = Math.Round(settledCashBalanceUsd + tickContractAwardUsd, 2);
        }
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

        ReconcileIedAnsi86AfterTick(
            input.Tick,
            prevAssetsSnapshot,
            assets,
            operatorOpenedAssetIds,
            plantEmergencyActive,
            plantControllerStates);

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
            TickPtcRevenueUsd = settledPtcRevenueUsd,
            TickRecRevenueUsd = settledRecRevenueUsd,
            TickContractAwardUsd = tickContractAwardUsd,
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
            InstalledPlantUpgrades = nextInstalledUpgrades,
            ControllerStates = plantControllerStates,
            ContractsState = nextContractsState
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
            isDieselBuilt: nextIsDieselBuilt,
            controllerStates: plantControllerStates);

        var nextPlantInternal = new PlantBessGridInternalState(
            DieselHealthPct: nextDieselHealthPct,
            DieselLifespanPct: nextDieselLifespanPct,
            DemandNoiseOffsetRatio: nextDemandNoiseOffsetRatio,
            AlarmHysteresisMask: telResult.NextAlarmHysteresisMask);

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
