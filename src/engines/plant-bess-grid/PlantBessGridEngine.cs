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
    private double _demandNoiseOffset;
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
            if (ev.EventType == "LOTO_BREACH_EMERGENCY"
                && ev.Metadata is not null
                && ev.Metadata.TryGetValue("lotoScope", out var scope)
                && string.Equals(scope, nameof(LotoScope.ELECTRICAL_ASSET), StringComparison.OrdinalIgnoreCase))
            {
                int idx = assets.FindIndex(a => string.Equals(a.AssetId, ev.TargetEntityId, StringComparison.OrdinalIgnoreCase));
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
                }
            }
            else if (ev.EventType == "WORK_ORDER_COMPLETED"
                && ev.Metadata is not null
                && !(ev.Metadata.TryGetValue("templateId", out var compTpl) && compTpl.StartsWith("pw-security-", StringComparison.OrdinalIgnoreCase))
                && ev.Metadata.TryGetValue("lotoScope", out var compScope)
                && string.Equals(compScope, nameof(LotoScope.ELECTRICAL_ASSET), StringComparison.OrdinalIgnoreCase))
            {
                int idx = assets.FindIndex(a => string.Equals(a.AssetId, ev.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0)
                {
                    assets[idx] = assets[idx] with
                    {
                        Faulted = false,
                        FireActive = false,
                        EmergencyLockout = false
                    };
                }
            }
            else if (ev.EventType == "EMERGENCY_RESCUE_COMPLETED"
                && ev.Metadata is not null
                && ev.Metadata.TryGetValue("emergencyAgency", out var ag)
                && string.Equals(ag, nameof(EmergencyAgencyType.FIRE), StringComparison.OrdinalIgnoreCase))
            {
                int idx = assets.FindIndex(a => string.Equals(a.AssetId, ev.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                if (idx >= 0 && assets[idx].FireActive)
                {
                    assets[idx] = assets[idx] with { FireActive = false };
                }
            }
        }

        // Ensure every active turbine feeder (FDR-001..FDR-008) is represented dynamically in ElectricalAssets (BL-005/BL-041).
        foreach (string fid in input.ReadOnlyWorld.TurbineFleet.Turbines
            .Select(static t => t.FeederId)
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderBy(static f => f, StringComparer.OrdinalIgnoreCase))
        {
            if (!assets.Any(a => string.Equals(a.AssetId, fid, StringComparison.OrdinalIgnoreCase)))
            {
                assets.Add(new ElectricalAssetState(
                    AssetId: fid,
                    DisplayName: $"MV Collector Feeder {fid} (34.5 kV)",
                    VoltageClass: "34.5 kV AC",
                    LinkedFeederOrScope: fid));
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
        bool nextOffGasDetected = prev.BessOffGasDetected;
        bool nextUtilityBlackout = prev.UtilityBlackoutActive;
        double nextDieselFuelPct = prev.DieselFuelReservePct;
        double dieselTankCapGal = prev.DieselTankCapacityGal > 0.0 ? prev.DieselTankCapacityGal : DispatchPricingPolicy.DieselTankCapacityGal;
        double nextDieselTotalHours = prev.DieselTotalRuntimeHours;
        double nextDieselServiceHours = prev.DieselHoursSinceLastService;
        double nextDieselHealthPct = prev.DieselHealthPct;
        double nextDieselLifespanPct = Math.Clamp(prev.DieselLifespanPct, 0.0, 100.0);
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

                // Greenfield Tier 0 -> Tier 1 Substation commissioning: bring SUB-001 and starter MV feeders online (BESS remains unbuilt until first BESS block).
                if (prevTier <= 0 && nextSubstationTier >= 1)
                {
                    if (!assets.Any(a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase)))
                    {
                        assets.Add(new ElectricalAssetState("SUB-001", "Central Switchyard & Main Substation", "34.5 kV → 138 kV", "POI Main HV Breaker"));
                    }
                    if (!assets.Any(a => string.Equals(a.AssetId, "FDR-001", StringComparison.OrdinalIgnoreCase)))
                    {
                        assets.Add(new ElectricalAssetState("FDR-001", "MV Collector Feeder A (South Line)", "34.5 kV AC", "FDR-001"));
                    }
                    if (!assets.Any(a => string.Equals(a.AssetId, "FDR-002", StringComparison.OrdinalIgnoreCase)))
                    {
                        assets.Add(new ElectricalAssetState("FDR-002", "MV Collector Feeder B (North Line)", "34.5 kV AC", "FDR-002"));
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
                    assets.Insert(0, new ElectricalAssetState("BES-001", "BESS Battery Storage Yard", "34.5 kV / 1500V DC", "BESS PCS & LFP Racks"));
                }
            }
        }

        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == "BESS_RACK_CELLS_REFRESHED"))
        {
            string? targetRackId = ev.Metadata is not null && ev.Metadata.TryGetValue("rackId", out var rId) ? rId : ev.TargetEntityId;
            int rIdx = !string.IsNullOrWhiteSpace(targetRackId) && targetRackId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase)
                ? workingRacks.FindIndex(r => string.Equals(r.RackId, targetRackId, StringComparison.OrdinalIgnoreCase))
                : (workingRacks.Count > 0
                    ? workingRacks.Select((r, idx) => (r, idx)).OrderBy(static x => x.r.CellHealthPct).First().idx
                    : -1);
            if (rIdx >= 0)
            {
                var oldRack = workingRacks[rIdx];
                double restoredCap = oldRack.NominalCapacityKwh;
                workingRacks[rIdx] = oldRack with
                {
                    CellHealthPct = 100.0,
                    EquivalentChargeCycles = 0.0,
                    EffectiveCapacityKwh = restoredCap,
                    StoredEnergyKwh = Math.Round(restoredCap * (oldRack.RackSocPct / 100.0), 1),
                    IsEolIsolated = false,
                    CellHealthWarnRaised = false,
                    CellHealthEolRaised = false
                };
                emitted.Add(new EventEnvelope(
                    EventId: $"bess-refresh-ok-{oldRack.RackId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: oldRack.RackId,
                    EventType: "BESS_RACK_CELLS_RESTORED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "BESS-108",
                    Summary: $"{oldRack.RackId}: LFP cell module refresh complete. Cell Health restored to 100.0%, Cycles reset to 0, Usable Capacity restored to {restoredCap:N0} kWh.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{oldRack.RackId}-IO-CELL",
                        ["sensorId"] = $"{oldRack.RackId}-CELL-HLTH",
                        ["sensorSource"] = $"BESS Rack {oldRack.RackId} Cell Health ({oldRack.RackId}-IO-CELL)"
                    }));
            }
        }

        double debugCashDeltaUsd = 0.0;
        double? debugCashOverrideUsd = null;
        double? debugBessSocOverridePct = null;

        // Clear BESS HVAC fault / thermal lockout / off-gas whenever BESS OEM maintenance completes on BES-001.
        if (input.IncomingEvents.Any(static ev =>
            ev.EventType == "WORK_ORDER_COMPLETED"
            && string.Equals(ev.TargetEntityId, "BES-001", StringComparison.OrdinalIgnoreCase)))
        {
            nextHvacFaulted = false;
            nextThermalLockout = false;
            nextOffGasDetected = false;
            nextRackTempC = Math.Min(nextRackTempC, 26.0);
        }

        // BL-032: Track main 138kV substation transformer radiator fouling & DGA cleanup on pw-substation-cooling / HV maintenance (exclude diesel generator jobs).
        bool substationCoolingServiced = input.IncomingEvents.Any(static ev =>
            ev.EventType == "WORK_ORDER_COMPLETED"
            && ((ev.Metadata is not null && ev.Metadata.TryGetValue("templateId", out var tid)
                    && (string.Equals(tid, "pw-substation-cooling", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(tid, "ec-hv-electrical-contractor", StringComparison.OrdinalIgnoreCase)))
                || (string.Equals(ev.TargetEntityId, "SUB-001", StringComparison.OrdinalIgnoreCase)
                    && !(ev.Metadata is not null && ev.Metadata.TryGetValue("templateId", out var dTid)
                        && (dTid.StartsWith("pw-diesel-gen-", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(dTid, "ec-diesel-fuel-delivery", StringComparison.OrdinalIgnoreCase))))));
        bool xfmrDgaCreepTriggered = false;

        bool TryStartDieselGenerator(string contextLabel)
        {
            if (nextDieselFuelPct <= 0.5)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"aux-dsl-empty-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "AUX_BUS_SWITCH_BLOCKED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-401",
                    Summary: "SUB-001: Backup diesel generator start failed. Fuel tank empty.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorId"] = "SUB-001-AUX-DSL",
                        ["sensorSource"] = "Black-Start Diesel Fuel Level (SUB-001-RTU-AUX)"
                    }));
                return false;
            }

            if (nextDieselLocked)
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"aux-dsl-lock-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_START_FAILED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-402",
                    Summary: "SUB-001: Backup diesel generator start failed. Mechanical/start lockout active.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorId"] = "SUB-001-DSL-RUN",
                        ["sensorSource"] = "Backup Diesel Run State (SUB-001-RTU-AUX)"
                    }));
                return false;
            }

            if (nextDieselLifespanPct <= 0.0)
            {
                nextDieselLocked = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"aux-dsl-life-lock-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_OVERHAUL_REQUIRED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-404",
                    Summary: "SUB-001: Backup diesel generator start failed. Cumulative engine lifespan exhausted (0.0%); major overhaul required.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorId"] = "SUB-001-DSL-HRS",
                        ["sensorSource"] = "Backup Diesel Total Runtime Hours (SUB-001-RTU-AUX)"
                    }));
                return false;
            }

            if (nextDieselServiceHours >= DispatchPricingPolicy.DieselServiceIntervalHours)
            {
                nextDieselLocked = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"aux-dsl-svc-lock-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_SERVICE_LOCKOUT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-404",
                    Summary: "SUB-001: Backup diesel generator start failed. 720-hour (30-day) continuous service limit exceeded.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorId"] = "SUB-001-DSL-HRS",
                        ["sensorSource"] = "Backup Diesel Total Runtime Hours (SUB-001-RTU-AUX)"
                    }));
                return false;
            }

            int daysSinceTest = Math.Max(0, dieselCurrentDay - nextDieselLastTestDay);
            if (daysSinceTest >= DispatchPricingPolicy.DieselTestIntervalDays
                && dieselRng.NextUnitDouble() < DispatchPricingPolicy.DieselUntestedFailToStartProbability)
            {
                nextDieselLocked = true;
                emitted.Add(new EventEnvelope(
                    EventId: $"aux-dsl-untested-fail-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_START_FAILED",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-402",
                    Summary: $"SUB-001: Backup diesel generator failed to start during {contextLabel} ({daysSinceTest} days since last test; > 90-day test window). Start fault latched.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorId"] = "SUB-001-DSL-RUN",
                        ["sensorSource"] = "Backup Diesel Run State (SUB-001-RTU-AUX)"
                    }));
                return false;
            }

            return true;
        }

        void TriggerStationBlackoutLockout(string causeSummary)
        {
            if (auxBusSource != AuxBusSource.DE_ENERGIZED)
            {
                auxBusSource = AuxBusSource.DE_ENERGIZED;
                nextUpsChargePct = 0.0;
                emitted.Add(new EventEnvelope(
                    EventId: $"aux-blackout-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "STATION_AUX_BLACKOUT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-403",
                    Summary: $"SUB-001: Station auxiliary bus de-energized ({causeSummary}). Remote SCADA controls locked out.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorId"] = "SUB-001-DC-125V",
                        ["sensorSource"] = "Station 125 V DC Control Bus Voltage (SUB-001-RTU-AUX)"
                    }));
            }
        }

        // Process Backup Diesel Generator work order completions (Inspect, Service, Test, Bulk Fuel Delivery)
        foreach (var ev in input.IncomingEvents.Where(static e => e.EventType == "WORK_ORDER_COMPLETED" && e.Metadata is not null))
        {
            if (!ev.Metadata!.TryGetValue("templateId", out var dslTpl) || string.IsNullOrWhiteSpace(dslTpl))
            {
                continue;
            }

            if (string.Equals(dslTpl, "pw-diesel-gen-inspect", StringComparison.OrdinalIgnoreCase))
            {
                double gallonsRem = Math.Round((nextDieselFuelPct / 100.0) * dieselTankCapGal, 0);
                double daysFuelRem = Math.Round((nextDieselFuelPct / DispatchPricingPolicy.DieselFuelBurnPctPerHour) / 24.0, 1);
                double serviceRemHrs = Math.Max(0.0, Math.Round(DispatchPricingPolicy.DieselServiceIntervalHours - nextDieselServiceHours, 1));
                string testTimeStr = $"Day {nextDieselLastTestDay} {nextDieselLastTestMin / 60:D2}:{nextDieselLastTestMin % 60:D2}";
                string lockStr = nextDieselLocked
                    ? (nextDieselLifespanPct <= 0.0 ? "LOCKED OUT (major overhaul required)" : "LOCKED OUT (service required)")
                    : "READY";
                emitted.Add(new EventEnvelope(
                    EventId: $"dsl-insp-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_INSPECTION_REPORT",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-105",
                    Summary: $"SUB-001: Backup diesel inspection report — Health: {nextDieselHealthPct:F1}%, Engine Lifespan: {nextDieselLifespanPct:F1}%, Service Interval: {nextDieselServiceHours:F1}/{DispatchPricingPolicy.DieselServiceIntervalHours:F0} hr ({serviceRemHrs:F1} hr remaining), Total Hours: {nextDieselTotalHours:F1} hr, Fuel: {nextDieselFuelPct:F1}% ({gallonsRem:N0} gal, ~{daysFuelRem:F1}d), Last Test: {testTimeStr}, Status: {lockStr}.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Field Crew Inspection Report (SUB-001 Backup Diesel)"
                    }));
            }
            else if (string.Equals(dslTpl, "pw-diesel-gen-service", StringComparison.OrdinalIgnoreCase))
            {
                bool majorOverhaulPerformed = nextDieselLifespanPct <= 10.0;
                nextDieselServiceHours = 0.0;
                nextDieselHealthPct = 100.0;
                if (majorOverhaulPerformed)
                {
                    nextDieselLifespanPct = 100.0;
                }
                nextDieselLocked = false;
                emitted.Add(new EventEnvelope(
                    EventId: $"dsl-svc-done-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_SERVICED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-106",
                    Summary: majorOverhaulPerformed
                        ? "SUB-001: Backup diesel generator major overhaul complete. Engine lifespan restored to 100.0%, service interval reset (0.0/720 hr), health 100.0%, start lockout cleared."
                        : $"SUB-001: Backup diesel generator service complete. Oil/filters changed, 30-day service interval reset (0.0/720 hr), health 100.0%, remaining engine lifespan {nextDieselLifespanPct:F1}%, start lockout cleared.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Field Crew Service Sign-Off (SUB-001 Backup Diesel)"
                    }));

                if (auxBusSource == AuxBusSource.DE_ENERGIZED && nextDieselFuelPct > 0.5)
                {
                    auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                    nextUpsChargePct = Math.Max(nextUpsChargePct, 50.0);
                    emitted.Add(new EventEnvelope(
                        EventId: $"aux-restored-svc-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "STATION_AUX_RESTORED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "AUX-102",
                        Summary: "SUB-001: Backup diesel generator started after service. Station auxiliary bus re-energized.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = "SUB-001-RTU-AUX",
                            ["sensorSource"] = "Substation Aux RTU (SUB-001-RTU-AUX)"
                        }));
                }
            }
            else if (string.Equals(dslTpl, "pw-diesel-gen-test", StringComparison.OrdinalIgnoreCase))
            {
                if (TryStartDieselGenerator("load test"))
                {
                    double burnedPct = Math.Min(nextDieselFuelPct, DispatchPricingPolicy.DieselTestFuelBurnPct);
                    double burnedGal = Math.Round((burnedPct / 100.0) * dieselTankCapGal, 0);
                    nextDieselFuelPct = Math.Max(0.0, Math.Round(nextDieselFuelPct - burnedPct, 4));
                    nextDieselTotalHours = Math.Round(nextDieselTotalHours + DispatchPricingPolicy.DieselTestRuntimeHours, 4);
                    nextDieselServiceHours = Math.Round(nextDieselServiceHours + DispatchPricingPolicy.DieselTestRuntimeHours, 4);
                    nextDieselHealthPct = Math.Max(0.0, Math.Round(100.0 * (1.0 - (nextDieselServiceHours / DispatchPricingPolicy.DieselServiceIntervalHours)), 2));
                    nextDieselLifespanPct = Math.Max(0.0, Math.Round(nextDieselLifespanPct - ((DispatchPricingPolicy.DieselTestRuntimeHours / DispatchPricingPolicy.DieselLifespanHours) * 100.0), 4));
                    nextDieselLastTestDay = dieselCurrentDay;
                    nextDieselLastTestMin = dieselCurrentMin;
                    nextDieselTestTicks = 15;
                    emitted.Add(new EventEnvelope(
                        EventId: $"dsl-test-ok-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "DIESEL_GEN_TEST_COMPLETED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "AUX-107",
                        Summary: $"SUB-001: Backup diesel generator load test passed ({burnedGal:N0} gal consumed; fuel {nextDieselFuelPct:F1}%, runtime {nextDieselTotalHours:F1} hr, tested Day {dieselCurrentDay} {dieselCurrentMin / 60:D2}:{dieselCurrentMin % 60:D2}).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = "SUB-001-RTU-AUX",
                            ["sensorId"] = "SUB-001-DSL-RUN",
                            ["sensorSource"] = "Backup Diesel Run State (SUB-001-RTU-AUX)"
                        }));
                }
            }
            else if (string.Equals(dslTpl, "ec-diesel-fuel-delivery", StringComparison.OrdinalIgnoreCase))
            {
                double gallonsAdded = Math.Round((Math.Max(0.0, 100.0 - nextDieselFuelPct) / 100.0) * dieselTankCapGal, 0);
                nextDieselFuelPct = 100.0;
                emitted.Add(new EventEnvelope(
                    EventId: $"dsl-refuel-done-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: "DIESEL_GEN_REFUELED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-108",
                    Summary: $"SUB-001: Bulk diesel delivery completed ({gallonsAdded:N0} gal delivered; tank 100.0% / {dieselTankCapGal:N0} gal).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorId"] = "SUB-001-AUX-DSL",
                        ["sensorSource"] = "Black-Start Diesel Fuel Level (SUB-001-RTU-AUX)"
                    }));

                if (auxBusSource == AuxBusSource.DE_ENERGIZED && TryStartDieselGenerator("post-refuel ATS start"))
                {
                    auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                    nextUpsChargePct = Math.Max(nextUpsChargePct, 50.0);
                    emitted.Add(new EventEnvelope(
                        EventId: $"aux-restored-fuel-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "STATION_AUX_RESTORED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "AUX-102",
                        Summary: "SUB-001: Backup diesel generator started after bulk refueling. Station auxiliary bus re-energized.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = "SUB-001-RTU-AUX",
                            ["sensorSource"] = "Substation Aux RTU (SUB-001-RTU-AUX)"
                        }));
                }
            }
        }

        // Apply ChaosEngine INTERNAL_EVENT_EFFECT & INTERNAL_WRENCH_EFFECT targeting BESS / Substation / MV Feeders.
        bool injectPlantSensorGlitch = false;
        foreach (var ev in input.IncomingEvents.Where(e =>
            e.Tick == input.Tick
            && e.Metadata is not null
            && e.EventType is "INTERNAL_EVENT_EFFECT" or "INTERNAL_WRENCH_EFFECT"))
        {
            if (ev.EventType == "INTERNAL_EVENT_EFFECT" && ev.Metadata!.TryGetValue("eventId", out var eid))
            {
                if (string.Equals(eid, "bess-thermal-runaway-cascade", StringComparison.OrdinalIgnoreCase))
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
                            Summary: "FDR-001: Subsea 66 kV collector cable ground-fault / anchor drag protective trip.",
                            Metadata: new Dictionary<string, string> { ["sensorSource"] = "Feeder A Protection IED (FDR-001-IED-01)" }));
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
                }
                else if (string.Equals(eid, "substation-xfmr-cooling-dga-creep", StringComparison.OrdinalIgnoreCase))
                {
                    xfmrDgaCreepTriggered = true;
                }
                else if (string.Equals(eid, "regional-grid-blackout", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(eid, "utility-psps-blackout", StringComparison.OrdinalIgnoreCase))
                {
                    bool isPsps = string.Equals(eid, "utility-psps-blackout", StringComparison.OrdinalIgnoreCase);
                    nextUtilityBlackout = true;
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
                            ? "SUB-001: Utility PSPS de-energized 138 kV transmission line. POI breaker opened."
                            : "SUB-001: Regional 138 kV utility grid blackout. Transmission voltage lost, POI breaker opened.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = "SUB-001-IED-POI",
                            ["sensorSource"] = "POI 138kV Protection & Synchroscope IED (SUB-001-IED-POI)"
                        }));
                }
            }
            else if (ev.EventType == "INTERNAL_WRENCH_EFFECT" && ev.Metadata!.TryGetValue("targetEntityId", out var wTarget))
            {
                bool isPlantTarget = wTarget.Contains("bess", StringComparison.OrdinalIgnoreCase)
                    || wTarget.Contains("BES-", StringComparison.OrdinalIgnoreCase)
                    || wTarget.Contains("sub", StringComparison.OrdinalIgnoreCase)
                    || wTarget.Contains("SUB-", StringComparison.OrdinalIgnoreCase)
                    || wTarget.Contains("feeder", StringComparison.OrdinalIgnoreCase)
                    || wTarget.Contains("FDR-", StringComparison.OrdinalIgnoreCase);
                if (isPlantTarget)
                {
                    ev.Metadata.TryGetValue("category", out var wCat);
                    if (string.Equals(wCat, "SENSORS_TELEMETRY", StringComparison.OrdinalIgnoreCase)
                        || string.Equals(wCat, "OT_CONTROLLERS", StringComparison.OrdinalIgnoreCase))
                    {
                        injectPlantSensorGlitch = true;
                    }
                    else if (string.Equals(wCat, "MECHANICAL_ELECTRICAL_GLITCHES", StringComparison.OrdinalIgnoreCase)
                        && (wTarget.Contains("bess", StringComparison.OrdinalIgnoreCase) || wTarget.Contains("BES-", StringComparison.OrdinalIgnoreCase)))
                    {
                        nextHvacFaulted = true;
                    }
                }
            }
        }

        // 2. Process operator PPC posture, BESS PCS mode & electrical isolation/LOTO commands.
        foreach (var cmd in input.Commands)
        {
            if (auxBusSource == AuxBusSource.DE_ENERGIZED
                && cmd.Issuer != CommandIssuer.DEBUG_TOOLS
                && cmd.CommandType != CommandType.SET_AUX_BLACK_START_SOURCE
                && cmd.CommandType != CommandType.PLANT_EMERGENCY_STOP
                && cmd.CommandType != CommandType.RESET_PLANT_EMERGENCY)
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

                    // BL-081 Step 1: Immediate GENERAL ALARM CRITICAL alert (triggers ANSI S3.41 klaxon) + crew evacuation broadcast.
                    emitted.Add(new EventEnvelope(
                        EventId: $"plant-emerg-init-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "PLANT_EMERGENCY_SHUTDOWN_INITIATED",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-400",
                        Summary: "GENERAL ALARM: ALL CREWS EVACUATE TO SAFETY ZONES. IMMEDIATE PLANT ISOLATION AND SHUTDOWN.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Plant Emergency Shutdown Annunciator (SUB-001-IED-POI)",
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
                if (plantEmergencyActive && parsedBess != BessPcsMode.IDLE)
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
                else if (auxBusSource == AuxBusSource.BESS_ISLANDED_PCS && parsedBess != BessPcsMode.ISLANDED_BLACK_START)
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
                        Summary: "BES-001: PCS mode change blocked. BESS Islanded PCS is energizing the station auxiliary bus.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Power Conversion System (PCS)" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, "BES-001: BESS Islanded PCS active on auxiliary bus."));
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
                    if (parsedBess == BessPcsMode.ISLANDED_BLACK_START)
                    {
                        bool dieselWasActive = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
                            || nextDieselSpoolUpTicks > 0
                            || nextDieselTestTicks > 0;
                        nextDieselSpoolUpTicks = 0;
                        nextDieselTestTicks = 0;
                        auxBusSource = AuxBusSource.BESS_ISLANDED_PCS;
                        if (dieselWasActive)
                        {
                            emitted.Add(new EventEnvelope(
                                EventId: $"aux-bus-sw-bess-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.PLANT_BESS_GRID,
                                TargetEntityId: "SUB-001",
                                EventType: "AUX_BUS_SOURCE_CHANGED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "AUX-101",
                                Summary: "SUB-001: Station auxiliary bus transferred to BESS_ISLANDED_PCS. Backup diesel generator shut down.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["controllerModuleId"] = "SUB-001-RTU-AUX",
                                    ["sensorSource"] = "Substation Aux RTU (SUB-001-RTU-AUX)"
                                }));
                        }
                    }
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
                bool autoEnabled = cmd.Payload.TryGetValue("autoArbitrageEnabled", out var rawAuto)
                    ? string.Equals(rawAuto, "true", StringComparison.OrdinalIgnoreCase)
                    : emsRules.AutoArbitrageEnabled;
                double chargeBelow = cmd.Payload.TryGetValue("chargeBelowUsdPerMwh", out var rawCharge)
                    && double.TryParse(rawCharge, CultureInfo.InvariantCulture, out var parsedCharge)
                    ? Math.Clamp(parsedCharge, -100.0, 250.0)
                    : emsRules.ChargeBelowUsdPerMwh;
                double dischargeAbove = cmd.Payload.TryGetValue("dischargeAboveUsdPerMwh", out var rawDis)
                    && double.TryParse(rawDis, CultureInfo.InvariantCulture, out var parsedDis)
                    ? Math.Clamp(parsedDis, chargeBelow + 1.0, 400.0)
                    : emsRules.DischargeAboveUsdPerMwh;
                double reserveFloor = cmd.Payload.TryGetValue("reserveSocFloorPct", out var rawFloor)
                    && double.TryParse(rawFloor, CultureInfo.InvariantCulture, out var parsedFloor)
                    ? Math.Clamp(parsedFloor, 10.0, 80.0)
                    : emsRules.ReserveSocFloorPct;

                emsRules = new BessEmsRules(autoEnabled, chargeBelow, dischargeAbove, reserveFloor);
                emitted.Add(new EventEnvelope(
                    EventId: $"bess-ems-rules-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "BES-001",
                    EventType: "BESS_EMS_RULES_UPDATED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "BESS-102",
                    Summary: $"BES-001: EMS Auto-Arbitrage {(autoEnabled ? "ENABLED" : "DISABLED")} (Charge <= ${chargeBelow:F0}/MWh, Discharge >= ${dischargeAbove:F0}/MWh, Reserve {reserveFloor:F0}%).",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Master BMS PLC (BES-001-PLC-BMS)" }));
            }
            else if (cmd.CommandType == CommandType.SET_AUX_BLACK_START_SOURCE
                && cmd.Payload.TryGetValue("source", out string? rawAuxSource)
                && Enum.TryParse<AuxBusSource>(rawAuxSource, true, out var parsedAux))
            {
                bool bessAvailForBlackStart = bessAssetPre is null || (bessAssetPre.BreakerClosed && !bessAssetPre.LotoLocked && !bessAssetPre.Faulted && !nextThermalLockout && nextBessSocPct > 10.0);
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
                        Summary: "SUB-001: Aux Bus transfer to BESS Islanded PCS blocked. BESS unavailable, locked out, or SoC <= 10%."));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        "SUB-001: BESS Islanded PCS unavailable."));
                }
                else if (parsedAux == AuxBusSource.BACKUP_DIESEL_GENERATOR)
                {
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
                                ["sensorId"] = "SUB-001-DSL-RUN",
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
                    auxBusSource = parsedAux;
                    if (parsedAux == AuxBusSource.BESS_ISLANDED_PCS)
                    {
                        bessMode = BessPcsMode.ISLANDED_BLACK_START;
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
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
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
                or CommandType.RESTORE_ELECTRICAL_ASSET
                or CommandType.ENGAGE_ELECTRICAL_LOTO
                or CommandType.REMOVE_ELECTRICAL_LOTO
                && !string.IsNullOrWhiteSpace(cmd.TargetEntityId))
            {
                int idx = assets.FindIndex(a => string.Equals(a.AssetId, cmd.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                if (idx < 0)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                        input.Tick,
                        EngineId.PLANT_BESS_GRID,
                        cmd,
                        ActuatorProgressState.REJECTED,
                        $"{cmd.TargetEntityId}: Unknown switchyard asset."));
                    continue;
                }
                var asset = assets[idx];

                switch (cmd.CommandType)
                {
                    case CommandType.ISOLATE_ELECTRICAL_ASSET:
                        if (asset.BreakerClosed)
                        {
                            assets[idx] = asset with { BreakerClosed = false };
                            emitted.Add(new EventEnvelope(
                                EventId: $"elec-iso-{asset.AssetId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.PLANT_BESS_GRID,
                                TargetEntityId: asset.AssetId,
                                EventType: "ELECTRICAL_ASSET_ISOLATED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "ELEC-101",
                                Summary: $"{asset.AssetId}: {asset.DisplayName} breaker opened and isolated.",
                                Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Substation Switchgear PLC ({asset.AssetId})" }));
                        }
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.PLANT_BESS_GRID,
                            cmd,
                            ActuatorProgressState.COMPLETED,
                            $"{asset.AssetId}: Breaker opened and isolated."));
                        break;

                    case CommandType.ENGAGE_ELECTRICAL_LOTO:
                        if (asset.LotoLocked)
                        {
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                                input.Tick,
                                EngineId.PLANT_BESS_GRID,
                                cmd,
                                ActuatorProgressState.COMPLETED,
                                $"{asset.AssetId}: Electrical LOTO already active."));
                            break;
                        }
                        if (asset.BreakerClosed)
                        {
                            emitted.Add(new EventEnvelope(
                                EventId: $"elec-loto-need-iso-{asset.AssetId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.PLANT_BESS_GRID,
                                TargetEntityId: asset.AssetId,
                                EventType: "ELECTRICAL_LOTO_REQUIRES_ISOLATION",
                                Severity: AlarmSeverity.ADVISORY,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "LOTO-202",
                                Summary: $"{asset.AssetId}: Electrical LOTO rejected. {asset.DisplayName} breaker closed.",
                                Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Switchyard Safety Interlock ({asset.AssetId})" }));
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                                input.Tick,
                                EngineId.PLANT_BESS_GRID,
                                cmd,
                                ActuatorProgressState.REJECTED,
                                $"{asset.AssetId}: Electrical LOTO rejected. Breaker closed."));
                            break;
                        }

                        assets[idx] = asset with { LotoLocked = true, BreakerClosed = false };
                        emitted.Add(new EventEnvelope(
                            EventId: $"elec-loto-on-{asset.AssetId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: asset.AssetId,
                            EventType: "ELECTRICAL_LOTO_ENGAGED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "LOTO-101",
                            Summary: $"{asset.AssetId}: Electrical LOTO engaged on {asset.DisplayName}.",
                            Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Switchyard Safety Interlock ({asset.AssetId})" }));
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.PLANT_BESS_GRID,
                            cmd,
                            ActuatorProgressState.COMPLETED,
                            $"{asset.AssetId}: Electrical LOTO engaged."));
                        break;

                    case CommandType.REMOVE_ELECTRICAL_LOTO:
                        if (asset.LotoLocked)
                        {
                            assets[idx] = asset with { LotoLocked = false, BreakerClosed = false };
                            emitted.Add(new EventEnvelope(
                                EventId: $"elec-loto-off-{asset.AssetId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.PLANT_BESS_GRID,
                                TargetEntityId: asset.AssetId,
                                EventType: "ELECTRICAL_LOTO_REMOVED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "LOTO-104",
                                Summary: $"{asset.AssetId}: Electrical LOTO removed from {asset.DisplayName}. Asset remains isolated.",
                                Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Switchyard Safety Interlock ({asset.AssetId})" }));
                        }
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.PLANT_BESS_GRID,
                            cmd,
                            ActuatorProgressState.COMPLETED,
                            $"{asset.AssetId}: Electrical LOTO removed."));
                        break;

                    case CommandType.RESTORE_ELECTRICAL_ASSET:
                        if (plantEmergencyActive)
                        {
                            emitted.Add(new EventEnvelope(
                                EventId: $"emerg-brk-blk-{asset.AssetId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.PLANT_BESS_GRID,
                                TargetEntityId: asset.AssetId,
                                EventType: "PLANT_EMERGENCY_COMMAND_BLOCKED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "EMERG-203",
                                Summary: $"{asset.AssetId}: Breaker close command failed. Plant Emergency isolation is active.",
                                Metadata: new Dictionary<string, string> { ["sensorSource"] = "Plant Emergency Shutdown Controller" }));
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                                input.Tick,
                                EngineId.PLANT_BESS_GRID,
                                cmd,
                                ActuatorProgressState.REJECTED,
                                $"{asset.AssetId}: Breaker close failed. Plant Emergency isolation is active."));
                            break;
                        }
                        if (asset.LotoLocked)
                        {
                            emitted.Add(new EventEnvelope(
                                EventId: $"elec-loto-blk-{asset.AssetId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.PLANT_BESS_GRID,
                                TargetEntityId: asset.AssetId,
                                EventType: "LOTO_COMMAND_BLOCKED",
                                Severity: AlarmSeverity.ADVISORY,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "LOTO-203",
                                Summary: $"{asset.AssetId}: Breaker close rejected. Electrical LOTO active on {asset.DisplayName}.",
                                Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Switchyard Safety Interlock ({asset.AssetId})" }));
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                                input.Tick,
                                EngineId.PLANT_BESS_GRID,
                                cmd,
                                ActuatorProgressState.REJECTED,
                                $"{asset.AssetId}: Breaker close rejected. Electrical LOTO active."));
                            break;
                        }
                        if (asset.EmergencyLockout || asset.FireActive || asset.Faulted)
                        {
                            emitted.Add(new EventEnvelope(
                                EventId: $"elec-fault-blk-{asset.AssetId}-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.PLANT_BESS_GRID,
                                TargetEntityId: asset.AssetId,
                                EventType: "ELECTRICAL_RESTORE_BLOCKED",
                                Severity: AlarmSeverity.WARNING,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "ELEC-204",
                                Summary: $"{asset.AssetId}: Breaker close rejected. Fault/fire lockout active on {asset.DisplayName}.",
                                Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Switchyard Protection Relay ({asset.AssetId})" }));
                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                                input.Tick,
                                EngineId.PLANT_BESS_GRID,
                                cmd,
                                ActuatorProgressState.REJECTED,
                                $"{asset.AssetId}: Breaker close rejected. Fault/fire lockout active."));
                            break;
                        }

                        assets[idx] = asset with { BreakerClosed = true };
                        emitted.Add(new EventEnvelope(
                            EventId: $"elec-restored-{asset.AssetId}-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: asset.AssetId,
                            EventType: "ELECTRICAL_ASSET_RESTORED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "ELEC-102",
                            Summary: $"{asset.AssetId}: {asset.DisplayName} breaker closed and re-energized.",
                            Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Substation Switchgear PLC ({asset.AssetId})" }));
                        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                            input.Tick,
                            EngineId.PLANT_BESS_GRID,
                            cmd,
                            ActuatorProgressState.COMPLETED,
                            $"{asset.AssetId}: Breaker closed and re-energized."));
                        break;
                }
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
                        nextRampInActive = false;
                        nextRampInTicks = 0;
                        // BL-067: Match real utility blackouts (UtilityBlackoutActive + open SUB-001) without setting sticky EMERGENCY_PLANT_TRIP.
                        auxBusSource = AuxBusSource.UPS_BATTERY;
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
                        posture = PlantPosture.NORMAL_AUTO_DISPATCH;
                        targetPosture = null;
                        postureTicksRemaining = 0;
                        auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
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
                        ? $"[SUB-001] Operator Manual POI Export Cap set to {nextManualPoiCap.Value:F1} MW."
                        : "[SUB-001] Operator Manual POI Export Cap cleared.",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)" }));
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

        // BL-081: Ordered, step-gated Plant Emergency Shutdown V2 state machine (Steps 1 -> 4 -> 5 -> 6 -> 7 -> 8).
        if (plantEmergencyActive && !plantEmergencyJustInitiatedThisTick)
        {
            switch (plantEmergencyPhase)
            {
                case PlantEmergencyPhase.STEP_1_GENERAL_ALARM_EVACUATION:
                    plantEmergencyPhase = PlantEmergencyPhase.STEP_4_BESS_IDLE;
                    bessMode = BessPcsMode.IDLE;
                    nextRampInActive = false;
                    nextRampInTicks = 0;
                    emitted.Add(new EventEnvelope(
                        EventId: $"plant-emerg-step4-bess-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-001",
                        EventType: "PLANT_EMERGENCY_BESS_IDLE",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-102",
                        Summary: "BESS set to idle due to GENERAL ALARM.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "BESS Power Conversion System (BES-001-PLC-PCS)",
                            ["controllerModuleId"] = "BES-001-PLC-PCS"
                        }));
                    break;

                case PlantEmergencyPhase.STEP_4_BESS_IDLE:
                    if (bessMode is BessPcsMode.IDLE or BessPcsMode.FAULT_ISOLATED)
                    {
                        plantEmergencyPhase = PlantEmergencyPhase.STEP_5_TURBINE_SPIN_DOWN;
                        emitted.Add(new EventEnvelope(
                            EventId: $"plant-emerg-step5-tur-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "FLEET",
                            EventType: "PLANT_EMERGENCY_TURBINES_PARKED",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "EMERG-101",
                            Summary: "All turbines set to Spin-Down / Park due to GENERAL ALARM.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Plant Emergency Shutdown Controller"
                            }));
                        emitted.Add(new EventEnvelope(
                            EventId: $"int-plant-emerg-park-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "FLEET",
                            EventType: "INTERNAL_PLANT_EMERGENCY_PARK_TURBINES",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                            AlarmCode: null,
                            Summary: "Internal bus broadcast: Step 5 Spin-Down / Park all turbines."));
                    }
                    break;

                case PlantEmergencyPhase.STEP_5_TURBINE_SPIN_DOWN:
                    bool allTurbinesStopped = input.ReadOnlyWorld.TurbineFleet.Turbines.All(static t =>
                        t.LotoLocked
                        || t.CatastrophicFailure
                        || t.NacelleFireActive
                        || t.EmergencyStopLockout
                        || (t.ParkedByOperator && t.TransitionPhase == TurbineTransitionPhase.NONE && t.SafeTelemetry.RotorRpm <= 0.5));
                    if (allTurbinesStopped)
                    {
                        plantEmergencyPhase = PlantEmergencyPhase.STEP_6_ISOLATE_SWITCHYARD;
                        int openedBreakers = 0;
                        for (int ai = 0; ai < assets.Count; ai++)
                        {
                            if (assets[ai].BreakerClosed)
                            {
                                assets[ai] = assets[ai] with { BreakerClosed = false };
                                openedBreakers++;
                            }
                        }
                        emitted.Add(new EventEnvelope(
                            EventId: $"plant-emerg-step6-iso-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "SUB-001",
                            EventType: "PLANT_EMERGENCY_ELECTRICAL_ISOLATED",
                            Severity: AlarmSeverity.WARNING,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "EMERG-103",
                            Summary: "Isolate all electrical stations due to GENERAL ALARM.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Substation Switchgear & Aux RTU (SUB-001-RTU-AUX)",
                                ["controllerModuleId"] = "SUB-001-RTU-AUX",
                                ["openedBreakers"] = openedBreakers.ToString(CultureInfo.InvariantCulture)
                            }));
                    }
                    break;

                case PlantEmergencyPhase.STEP_6_ISOLATE_SWITCHYARD:
                    if (assets.All(static a => !a.BreakerClosed))
                    {
                        plantEmergencyPhase = PlantEmergencyPhase.STEP_7_NORMALIZE_CONTROLS;
                        emitted.Add(new EventEnvelope(
                            EventId: $"plant-emerg-step7-norm-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "FLEET",
                            EventType: "PLANT_EMERGENCY_FLEET_NORMALIZED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.PLAYER_SCADA,
                            AlarmCode: "EMERG-104",
                            Summary: "Normalizing all turbine controls.",
                            Metadata: new Dictionary<string, string>
                            {
                                ["sensorSource"] = "Plant Emergency Shutdown Controller"
                            }));
                        emitted.Add(new EventEnvelope(
                            EventId: $"int-plant-emerg-norm-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.PLANT_BESS_GRID,
                            TargetEntityId: "PLANT",
                            EventType: "INTERNAL_PLANT_EMERGENCY_NORMALIZE_CONTROLS",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                            AlarmCode: null,
                            Summary: "Internal bus broadcast: Step 7 normalize fleet and compliance controls."));
                    }
                    break;

                case PlantEmergencyPhase.STEP_7_NORMALIZE_CONTROLS:
                    plantEmergencyPhase = PlantEmergencyPhase.STEP_8_AWAITING_SAFETY_INSPECTION;
                    emitted.Add(new EventEnvelope(
                        EventId: $"plant-emerg-step8-insp-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "PLANT_EMERGENCY_SAFETY_INSPECTION_REQUIRED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "EMERG-105",
                        Summary: "Plant-wide safety inspection required.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "Plant Emergency Shutdown Controller"
                        }));
                    break;

                case PlantEmergencyPhase.STEP_9_SYS_ARMING:
                    if (!plantSysArmJustInitiatedThisTick)
                    {
                        plantEmergencyArmingTicksRemaining = Math.Max(0, plantEmergencyArmingTicksRemaining - 1);
                        if (plantEmergencyArmingTicksRemaining <= 0)
                        {
                            plantEmergencyActive = false;
                            plantEmergencyInitiatedTick = null;
                            plantEmergencyHoldMinutesRemaining = 0;
                            plantSafetyInspectionPassed = false;
                            plantEmergencyPhase = PlantEmergencyPhase.NONE;
                            plantEmergencyArmingTicksRemaining = 0;
                            posture = PlantPosture.NORMAL_AUTO_DISPATCH;
                            targetPosture = null;
                            postureTicksRemaining = 0;

                            emitted.Add(new EventEnvelope(
                                EventId: $"plant-emerg-rst-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.PLANT_BESS_GRID,
                                TargetEntityId: "SUB-001",
                                EventType: "PLANT_EMERGENCY_SYSTEM_RESET",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.PLAYER_SCADA,
                                AlarmCode: "EMERG-100",
                                Summary: "PLANT: Plant Emergency System armed and verified across substations, BESS, and fleet interlocks. Global emergency posture cleared; electrical breakers and turbines remain isolated/parked.",
                                Metadata: new Dictionary<string, string>
                                {
                                    ["sensorSource"] = "Plant Emergency Shutdown Controller"
                                }));

                            emitted.Add(new EventEnvelope(
                                EventId: $"int-plant-emerg-rst-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.PLANT_BESS_GRID,
                                TargetEntityId: "PLANT",
                                EventType: "INTERNAL_PLANT_EMERGENCY_RESET",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                AlarmCode: null,
                                Summary: "Internal bus broadcast: Plant Emergency System armed and cleared."));

                            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                                input.Tick,
                                EngineId.PLANT_BESS_GRID,
                                "ACTION_BTN:PLANT:SYS_ARM",
                                CommandType.RESET_PLANT_EMERGENCY,
                                ActionButtonKind.SYS_ARM_RED,
                                null,
                                "PLANT:EMERGENCY",
                                ActuatorProgressState.COMPLETED,
                                "PLANT: Emergency interlocks armed."));
                        }
                    }
                    break;
            }
        }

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
        _demandNoiseOffset = Math.Clamp((_demandNoiseOffset * 0.94) + input.Rng.NextRange(-0.015, 0.015), -0.04, 0.04);

        var (nextDemandMw, nextSpotPrice, demandWeight) = ComputeDiurnalMarketPoint(
            dayNumber: dayNum,
            hourOfDay: hourOfDay,
            economy: _economy,
            market: _market,
            totalRatedMw: totalRatedMw,
            noiseOffset: _demandNoiseOffset,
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
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-206",
                    Summary: $"SYSOP: Utility AGC active-power curtailment order active. POI export cap: {maxExportMw:F1} MW.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-IED-POI",
                        ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)"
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
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GRID-207",
                    Summary: $"SYSOP: Local 138 kV transmission line congestion active. POI export cap: {maxExportMw:F1} MW.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-IED-POI",
                        ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)"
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

        // Apply EMS Auto-Arbitrage & Curtailment Capture rules when enabled and BESS is healthy & grid-connected (BL-005 / BL-047).
        bool bessHealthyForCycling = bessMode != BessPcsMode.FAULT_ISOLATED
            && !nextThermalLockout
            && !nextUtilityBlackout
            && !substationOpen;
        double surplusAboveCapMw = Math.Max(0.0, preBessFarmMw - maxExportMw);
        if (emsRules.AutoArbitrageEnabled
            && bessHealthyForCycling
            && bessMode is not (BessPcsMode.ISLANDED_BLACK_START or BessPcsMode.AUTO_PLANT_BALANCE))
        {
            if ((surplusAboveCapMw > 0.05 || nextSpotPrice <= emsRules.ChargeBelowUsdPerMwh) && nextBessSocPct < 99.999)
            {
                bessMode = surplusAboveCapMw > 0.05 ? BessPcsMode.CHARGE_CURTAILMENT : BessPcsMode.CHARGE_ARBITRAGE;
            }
            else if (nextSpotPrice >= emsRules.DischargeAboveUsdPerMwh && nextBessSocPct > emsRules.ReserveSocFloorPct && maxExportMw > 0.05)
            {
                bessMode = BessPcsMode.DISCHARGE_ARBITRAGE;
            }
            else
            {
                bool autoIdleDueToFullCharge = bessMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT
                    && nextBessSocPct >= 99.999;
                var prevAutoChargeMode = bessMode;
                bessMode = BessPcsMode.IDLE;
                if (autoIdleDueToFullCharge)
                {
                    nextBessSocPct = 100.0;
                    EmitBessFullChargeAutoIdleAlarm(emitted, input.Tick, prevAutoChargeMode);
                }
            }
        }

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

        // Apply live Map-sized / modular-expanded BESS PCS charge/discharge/black-start physics (~89% round-trip efficiency, SoC strictly clamped [0, 100]).
        bool hasInstalledBess = activeWorkingRacks.Count > 0 && nextBessRatedPowerMw > 0.01 && nextBessCapacityMwh > 0.01;
        if (!hasInstalledBess)
        {
            bessMode = BessPcsMode.IDLE;
        }
        double bessOneWayEff = ComputeBessOneWayEfficiency(currentUpgrades);
        double dieselBurnScale = ComputeDieselFuelBurnScale(currentUpgrades);
        double bessMaxPowerMw = hasInstalledBess ? nextBessRatedPowerMw : 0.0;
        double bessCapacityMwh = hasInstalledBess ? Math.Max(0.1, nextBessCapacityMwh) : 1.0;
        double activeBessCycledMw = 0.0;
        double bessChargeMw = 0.0;
        double farmUsedForBessMw = 0.0;
        double dieselUsedForBessMw = 0.0;
        double bessGridImportMw = 0.0;
        double bessDischargeMw = 0.0;
        double bessCapturedCurtailMwh = 0.0;
        double minDischargeSoc = (emsRules.AutoArbitrageEnabled || bessMode == BessPcsMode.AUTO_PLANT_BALANCE)
            ? Math.Max(5.0, emsRules.ReserveSocFloorPct)
            : 5.0;
        double prevSocForDod = nextBessSocPct;
        BessAutoBalanceSubState autoBalanceSubState = BessAutoBalanceSubState.IDLE;

        if (nextThermalLockout && bessMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT or BessPcsMode.DISCHARGE_ARBITRAGE or BessPcsMode.DISCHARGE_FIRM)
        {
            bessMode = BessPcsMode.IDLE;
        }

        // Advance backup diesel generator spool-up sequence before BESS & aux bus physics so synchronization connects cleanly.
        if (nextDieselSpoolUpTicks > 0 && !dieselSpoolUpJustStartedThisTick)
        {
            nextDieselSpoolUpTicks = Math.Max(0, nextDieselSpoolUpTicks - Math.Max(1, input.SimulatedMinutesPerTick));
            nextDieselFuelPct = Math.Max(0.0, Math.Round(nextDieselFuelPct - (DispatchPricingPolicy.DieselFuelBurnPctPerHour * 0.5 * tickHours * dieselBurnScale), 4));
            if (nextDieselSpoolUpTicks == 0)
            {
                bool wasBlackout = auxBusSource == AuxBusSource.DE_ENERGIZED;
                if (bessMode == BessPcsMode.ISLANDED_BLACK_START)
                {
                    bessMode = BessPcsMode.IDLE;
                }
                auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                emitted.Add(new EventEnvelope(
                    EventId: $"aux-dsl-online-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "SUB-001",
                    EventType: wasBlackout ? "STATION_AUX_RESTORED" : "AUX_BUS_SOURCE_CHANGED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: wasBlackout ? "AUX-102" : "AUX-101",
                    Summary: wasBlackout
                        ? "SUB-001: Backup diesel generator synchronized and online. Station auxiliary bus re-energized."
                        : "SUB-001: Backup diesel generator synchronized and online. Station auxiliary bus transferred to BACKUP_DIESEL_GENERATOR.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-RTU-AUX",
                        ["sensorId"] = "SUB-001-DSL-RUN",
                        ["sensorSource"] = "Backup Diesel Run State (SUB-001-RTU-AUX)"
                    }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick: input.Tick,
                    sourceEngine: EngineId.PLANT_BESS_GRID,
                    actionBtnTag: "ACTION_BTN:AUX:SOURCE:BACKUP_DIESEL_GENERATOR",
                    commandType: CommandType.SET_AUX_BLACK_START_SOURCE,
                    kind: ActionButtonKind.STATEFUL,
                    targetEntityId: "SUB-001",
                    mutexGroupKey: "PLANT:AUX_SOURCE",
                    progressState: ActuatorProgressState.COMPLETED,
                    statusMessage: "SUB-001: Backup diesel generator synchronized and online."));
            }
        }

        // Net surplus power from the 1.5 MW station backup diesel generator (1.50 MW rated - 0.35 MW station aux load = 1.15 MW available to charge BESS).
        double dieselBessChargeSupplyMw = auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR ? DispatchPricingPolicy.DieselBessChargeMaxMw : 0.0;

        if (bessMode == BessPcsMode.AUTO_PLANT_BALANCE)
        {
            // BL-042: Gate AUTO_PLANT_BALANCE on complete healthy BESS-to-POI continuity & tracked PLC/IED health.
            bool criticalControllerFaulted = (prev.SensorHealth ?? Array.Empty<SensorHealthRecord>()).Any(static s =>
                s.HardwareFaultActive
                && s.ControllerModuleId is "BES-001-PLC-BMS" or "BES-001-PLC-PCS" or "SUB-001-IED-POI");
            bool bessToGridPathHealthy = bessAsset is not null
                && subAsset is not null
                && bessAsset.BreakerClosed && !bessAsset.LotoLocked && !bessAsset.Faulted && !bessAsset.FireActive && !bessAsset.EmergencyLockout
                && subAsset.BreakerClosed && !subAsset.LotoLocked && !subAsset.Faulted && !subAsset.FireActive && !subAsset.EmergencyLockout
                && !nextUtilityBlackout
                && !nextThermalLockout
                && !criticalControllerFaulted;

            if (!bessToGridPathHealthy)
            {
                autoBalanceSubState = BessAutoBalanceSubState.INHIBITED;
            }
            else
            {
                if (auxBusSource is AuxBusSource.DE_ENERGIZED or AuxBusSource.UPS_BATTERY)
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                }
                double deliverableDemandMw = Math.Min(nextDemandMw, maxExportMw);
                double excessGenMw = Math.Max(0.0, preBessFarmMw - deliverableDemandMw);
                double deficitDemandMw = Math.Max(0.0, deliverableDemandMw - preBessFarmMw);

                if (excessGenMw > 0.05 && nextBessSocPct < 95.0)
                {
                    double maxChargeTo95Mw = ((95.0 - nextBessSocPct) / 100.0) * bessCapacityMwh / Math.Max(1e-6, tickHours * bessOneWayEff);
                    double chargeMw = Math.Min(bessMaxPowerMw, Math.Min(excessGenMw, Math.Max(0.0, maxChargeTo95Mw)));
                    if (chargeMw > 0.0)
                    {
                        bessChargeMw = chargeMw;
                        farmUsedForBessMw = chargeMw;
                        activeBessCycledMw = chargeMw;
                        double deltaSoc = ((chargeMw * tickHours * bessOneWayEff) / bessCapacityMwh) * 100.0;
                        nextBessSocPct = Math.Clamp(nextBessSocPct + deltaSoc, 0.0, 100.0);
                        bessCapturedCurtailMwh = Math.Min(surplusAboveCapMw, chargeMw) * tickHours;
                        autoBalanceSubState = BessAutoBalanceSubState.CHARGING;
                    }
                    else
                    {
                        autoBalanceSubState = BessAutoBalanceSubState.IDLE;
                    }
                }
                else if (excessGenMw > 0.05 && nextBessSocPct >= 95.0)
                {
                    autoBalanceSubState = BessAutoBalanceSubState.IDLE;
                }
                else if (deficitDemandMw > 0.05 && nextBessSocPct > minDischargeSoc)
                {
                    double maxDischargeToFloorMw = ((nextBessSocPct - minDischargeSoc) / 100.0) * bessCapacityMwh * bessOneWayEff / Math.Max(1e-6, tickHours);
                    double dischargeMw = Math.Min(bessMaxPowerMw, Math.Min(deficitDemandMw, Math.Max(0.0, maxDischargeToFloorMw)));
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
        else if (bessMode is BessPcsMode.CHARGE_ARBITRAGE or BessPcsMode.CHARGE_CURTAILMENT
            && auxBusSource != AuxBusSource.BESS_ISLANDED_PCS)
        {
            var previousChargeMode = bessMode;
            if (nextBessSocPct >= 99.999)
            {
                nextBessSocPct = 100.0;
                bessMode = BessPcsMode.IDLE;
                EmitBessFullChargeAutoIdleAlarm(emitted, input.Tick, previousChargeMode);
            }
            else
            {
                bool bessPathHealthy = bessAsset is not null
                    && bessAsset.BreakerClosed && !bessAsset.LotoLocked && !bessAsset.Faulted && !bessAsset.FireActive && !bessAsset.EmergencyLockout;
                bool canImportFromGrid = bessMode == BessPcsMode.CHARGE_ARBITRAGE
                    && bessPathHealthy
                    && !substationOpen
                    && !nextUtilityBlackout;
                double maxChargeToFullMw = ((100.0 - nextBessSocPct) / 100.0) * bessCapacityMwh / Math.Max(1e-6, tickHours * bessOneWayEff);
                double availableSupplyMw = canImportFromGrid
                    ? bessMaxPowerMw
                    : Math.Max(0.0, preBessFarmMw) + (bessPathHealthy ? dieselBessChargeSupplyMw : 0.0);
                double chargeMw = Math.Min(bessMaxPowerMw, Math.Min(availableSupplyMw, Math.Max(0.0, maxChargeToFullMw)));
                if (chargeMw > 0.0)
                {
                    bessChargeMw = chargeMw;
                    farmUsedForBessMw = Math.Min(Math.Max(0.0, preBessFarmMw), chargeMw);
                    dieselUsedForBessMw = bessPathHealthy
                        ? Math.Min(dieselBessChargeSupplyMw, Math.Max(0.0, chargeMw - farmUsedForBessMw))
                        : 0.0;
                    bessGridImportMw = canImportFromGrid ? Math.Max(0.0, chargeMw - farmUsedForBessMw - dieselUsedForBessMw) : 0.0;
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
            if (nextBessSocPct <= minDischargeSoc)
            {
                bessMode = BessPcsMode.IDLE;
            }
            else if (!substationOpen && !nextUtilityBlackout)
            {
                double headroomMw = Math.Max(0.0, maxExportMw - preBessFarmMw);
                double maxDischargeToFloorMw = ((nextBessSocPct - minDischargeSoc) / 100.0) * bessCapacityMwh * bessOneWayEff / Math.Max(1e-6, tickHours);
                double dischargeMw = Math.Min(bessMaxPowerMw, Math.Min(headroomMw > 0.0 || activeCurtailmentCause == CurtailmentCause.NONE ? Math.Max(0.0, maxExportMw - Math.Min(preBessFarmMw, maxExportMw)) : 0.0, Math.Max(0.0, maxDischargeToFloorMw)));
                if (dischargeMw > 0.0)
                {
                    bessDischargeMw = dischargeMw;
                    activeBessCycledMw = dischargeMw;
                    double deltaSoc = ((dischargeMw * tickHours / bessOneWayEff) / bessCapacityMwh) * 100.0;
                    nextBessSocPct = Math.Clamp(nextBessSocPct - deltaSoc, minDischargeSoc, 100.0);
                }
            }
        }
        else if (bessMode == BessPcsMode.ISLANDED_BLACK_START)
        {
            auxBusSource = AuxBusSource.BESS_ISLANDED_PCS;
            double auxDrawMw = 0.35;
            activeBessCycledMw = auxDrawMw;
            double deltaSoc = ((auxDrawMw * tickHours) / bessCapacityMwh) * 100.0;
            nextBessSocPct = Math.Clamp(nextBessSocPct - deltaSoc, 0.0, 100.0);
            if (nextBessSocPct <= 8.0)
            {
                bessMode = BessPcsMode.IDLE;
                if (TryStartDieselGenerator("BESS depletion ATS transfer"))
                {
                    auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                }
                else if (nextUtilityBlackout || substationOpen)
                {
                    TriggerStationBlackoutLockout("BESS depleted and backup diesel unavailable");
                }
                else
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                }
            }
        }

        // Reconcile station auxiliary bus grid-restore / blackout-fallback independently of BESS mode,
        // without ever overwriting an operator-selected Backup Diesel or BESS Islanded source.
        if (bessMode != BessPcsMode.ISLANDED_BLACK_START)
        {
            if (!nextUtilityBlackout && !substationOpen)
            {
                if (auxBusSource == AuxBusSource.DE_ENERGIZED)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"aux-grid-restored-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "STATION_AUX_RESTORED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "AUX-102",
                        Summary: "SUB-001: Utility 138 kV station service restored. Station auxiliary bus re-energized.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = "SUB-001-RTU-AUX",
                            ["sensorSource"] = "Substation Aux RTU (SUB-001-RTU-AUX)"
                        }));
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                }
                else if (auxBusSource == AuxBusSource.UPS_BATTERY)
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                }
            }
            else if (auxBusSource == AuxBusSource.GRID_STATION_SERVICE)
            {
                auxBusSource = AuxBusSource.UPS_BATTERY;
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
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "GRID-208",
                Summary: uncappedTargetPoiMw > prev.PoiExportMw
                    ? $"SUB-001: POI upward ramp-rate limit ({rampLimitMwPerMin:F1} MW/min) exceeded. PPC clamped export to {totalMw:F2} MW ($500 utility penalty)."
                    : $"SUB-001: POI downward ramp-rate limit ({rampLimitMwPerMin:F1} MW/min) exceeded. Export dropped to {totalMw:F2} MW ($500 utility penalty).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "POI 138kV Protection & PPC Controller (SUB-001-IED-POI)",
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

        // Advance Aux Bus fuel / runtime / service interval / UPS charge & BESS thermal / SoH / off-gas escalation loop (BL-005 / BL-104).
        double dieselBessChargeLoadRatio = 0.0;
        if (auxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR)
        {
            dieselBessChargeLoadRatio = dieselUsedForBessMw > 0.0
                ? Math.Clamp(dieselUsedForBessMw / DispatchPricingPolicy.DieselBessChargeMaxMw, 0.0, 1.0)
                : 0.0;
            double dieselStrainPenaltyScale = ComputeDieselBessStrainPenaltyScale(currentUpgrades);
            double dieselFuelLoadMultiplier = 1.0 + (DispatchPricingPolicy.DieselBessChargeMaxExtraFuelMultiplier * dieselBessChargeLoadRatio * dieselStrainPenaltyScale);
            double dieselServiceWearMultiplier = 1.0 + (DispatchPricingPolicy.DieselBessChargeMaxExtraServiceWearMultiplier * dieselBessChargeLoadRatio * dieselStrainPenaltyScale);
            double dieselLifespanWearMultiplier = 1.0 + (DispatchPricingPolicy.DieselBessChargeMaxExtraLifespanWearMultiplier * dieselBessChargeLoadRatio * dieselStrainPenaltyScale);

            nextUpsChargePct = Math.Min(100.0, Math.Round(nextUpsChargePct + (25.0 * tickHours), 2));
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
                        ["sensorId"] = "SUB-001-DSL-HRS",
                        ["sensorSource"] = "Backup Diesel Total Runtime Hours (SUB-001-RTU-AUX)"
                    }));
                if (nextUtilityBlackout || substationOpen)
                {
                    TriggerStationBlackoutLockout("backup diesel cumulative engine lifespan exhausted");
                }
                else
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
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
                        ["sensorId"] = "SUB-001-DSL-HRS",
                        ["sensorSource"] = "Backup Diesel Total Runtime Hours (SUB-001-RTU-AUX)"
                    }));
                if (nextUtilityBlackout || substationOpen)
                {
                    TriggerStationBlackoutLockout("backup diesel 30-day service limit exceeded");
                }
                else
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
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
                        ["sensorId"] = "SUB-001-AUX-DSL",
                        ["sensorSource"] = "Black-Start Diesel Fuel Level (SUB-001-RTU-AUX)"
                    }));
                if (nextUtilityBlackout || substationOpen)
                {
                    TriggerStationBlackoutLockout("backup diesel fuel depleted");
                }
                else
                {
                    auxBusSource = AuxBusSource.GRID_STATION_SERVICE;
                }
            }
        }
        else if (auxBusSource == AuxBusSource.UPS_BATTERY)
        {
            nextUpsChargePct = Math.Max(0.0, Math.Round(nextUpsChargePct - (ComputeUpsDischargeRatePctPerHour(currentUpgrades) * tickHours), 2));
            if (nextUpsChargePct <= 96.5)
            {
                // Substation Automatic Transfer Switch (ATS) attempts to auto-start backup diesel after ~12 simulated minutes on 125V DC UPS.
                if (TryStartDieselGenerator("ATS transfer"))
                {
                    auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                    emitted.Add(new EventEnvelope(
                        EventId: $"ats-auto-diesel-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "AUX_BUS_ATS_AUTO_DIESEL",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GRID-205",
                        Summary: "SUB-001: Substation ATS auto-started backup diesel generator after 125 V UPS hold window.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = "Substation Aux RTU (SUB-001-RTU-AUX)" }));
                }
                else
                {
                    TriggerStationBlackoutLockout("backup diesel unavailable on ATS transfer");
                }
            }
        }
        else if (auxBusSource == AuxBusSource.GRID_STATION_SERVICE)
        {
            nextUpsChargePct = Math.Min(100.0, Math.Round(nextUpsChargePct + (25.0 * tickHours), 2));
        }

        double cRate = activeBessCycledMw / Math.Max(1.0, bessCapacityMwh);
        double ambientC = input.ReadOnlyWorld.WeatherSite.AmbientTempC;
        if (nextHvacFaulted)
        {
            double heatRisePerTick = (0.35 + (cRate * 1.4) + Math.Max(0.0, (ambientC - 25.0) * 0.03)) * (input.SimulatedMinutesPerTick);
            nextRackTempC = Math.Min(82.0, Math.Round(nextRackTempC + heatRisePerTick, 2));
        }
        else
        {
            double targetRackC = Math.Clamp(23.5 + ComputeBessChillerOffsetC(currentUpgrades) + (cRate * 8.0) + Math.Max(0.0, (ambientC - 32.0) * 0.25), 16.0, 42.0);
            nextRackTempC = Math.Round(nextRackTempC + ((targetRackC - nextRackTempC) * 0.15), 2);
            if (nextRackTempC < 44.0)
            {
                nextThermalLockout = false;
            }
        }

        // Container-level HVAC runaway escalation drives extreme temperature lockout/off-gas/fire,
        // while individual rack cell health & 20% capacity fade are computed per-rack via thermal-inrush cycle aging below.

        if (nextRackTempC >= 55.0 && !nextThermalLockout)
        {
            nextThermalLockout = true;
            bessMode = BessPcsMode.IDLE;
            emitted.Add(new EventEnvelope(
                EventId: $"bess-therm-lock-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "BES-001",
                EventType: "BESS_THERMAL_LOCKOUT",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "BESS-301",
                Summary: $"BES-001: BMS thermal lockout engaged at {nextRackTempC:F1} °C. PCS forced IDLE.",
                Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Master BMS PLC (BES-001-PLC-BMS)" }));
        }

        if (nextRackTempC >= 65.0 && !nextOffGasDetected)
        {
            nextOffGasDetected = true;
            emitted.Add(new EventEnvelope(
                EventId: $"bess-offgas-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "BES-001",
                EventType: "BESS_OFFGAS_DETECTED",
                Severity: AlarmSeverity.EMERGENCY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "BESS-401",
                Summary: $"BES-001: LFP battery off-gas (H2/CO) detected at {nextRackTempC:F1} °C.",
                Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Off-Gas Detector (BES-001-RTU-SAFE)" }));
        }

        if (nextRackTempC >= 74.0)
        {
            int bessIdx = assets.FindIndex(a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
            if (bessIdx >= 0 && !assets[bessIdx].FireActive)
            {
                assets[bessIdx] = assets[bessIdx] with { FireActive = true, Faulted = true, BreakerClosed = false };
                emitted.Add(new EventEnvelope(
                    EventId: $"bess-fire-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "BES-001",
                    EventType: "BESS_THERMAL_FIRE",
                    Severity: AlarmSeverity.EMERGENCY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "FIRE-402",
                    Summary: "BES-001: Container thermal runaway fire detected.",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = "BESS Safety RTU (BES-001-RTU-SAFE)" }));
            }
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
            long expectedEventTick = ev.SourceEngine == EngineId.WORK_FLEET_EMERGENCY
                ? input.Tick - 1
                : input.Tick;
            if (ev.Tick != expectedEventTick
                || ev.Metadata is null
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
            if (ev.Tick == input.Tick
                && ev.Metadata is not null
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

            // Utility POI voltage deviation penalty (GRID-209) if outside 0.95..1.05 p.u. during high reactive demand (lull/storm)
            if ((calmLull || stormHighWind) && Math.Abs(poiVoltagePu - 1.0) >= 0.05)
            {
                voltageDeviationPenaltyUsd = Math.Round(120.0 * tickHours, 2);
                if (Math.Abs(prev.PoiVoltagePu - 1.0) < 0.05)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"grid-209-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        EventType: "POI_VOLTAGE_DEVIATION_PENALTY",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "GRID-209",
                        Summary: $"SUB-001: 138 kV POI bus voltage deviated to {poiVoltagePu:F3} p.u. (target 0.95–1.05; reactive deficit {unmetMvar:F1} MVAr). Engage Auto Q(V) or WindFREE™ STATCOM to earn ancillary revenue and avoid penalties.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = "SUB-001-IED-POI",
                            ["sensorSource"] = "138 kV POI Voltage & Reactive Monitor (SUB-001-IED-POI)"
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
            NextDieselFuelPct: nextDieselFuelPct,
            NextDieselHealthPct: nextDieselHealthPct,
            NextDieselLifespanPct: nextDieselLifespanPct,
            DieselBessChargeLoadRatio: dieselBessChargeLoadRatio,
            NextDieselTotalHours: nextDieselTotalHours,
            NextDieselTestTicks: nextDieselTestTicks,
            NextDieselSpoolUpTicks: nextDieselSpoolUpTicks,
            NextUpsChargePct: nextUpsChargePct,
            NextBessRatedPowerMw: nextBessRatedPowerMw,
            NextBessCapacityMwh: nextBessCapacityMwh,
            NextBessContainers: nextBessContainers));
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
                : 0.0,
            MainXfmrTopOilTempC = nextInstalledUpgrades.Contains("SUB_TX_ONAF_COOLING", StringComparer.OrdinalIgnoreCase)
                ? Math.Round(Math.Max(22.0, telResult.NextSubTelemetry.MainXfmrTopOilTempC - 8.0), 1)
                : telResult.NextSubTelemetry.MainXfmrTopOilTempC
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
        double sysAvgTempC = telResult.SysAvgTempC;
        double sysAvgVoltV = telResult.SysAvgVoltV;

        double nextLostAgcMwh = Math.Round(prev.LostMwhByAgcCurtailment + lostAgcCurtailMwh, 4);
        double nextLostCongestionMwh = Math.Round(prev.LostMwhByTransmissionCongestion + lostCongestionCurtailMwh, 4);
        double nextLostEconMwh = Math.Round(prev.LostMwhByEconomicCurtailment + lostEconCurtailMwh, 4);
        double nextLostCurtailTotalMwh = Math.Round(nextLostAgcMwh + nextLostCongestionMwh + nextLostEconMwh, 4);

        var nextPlant = prev with
        {
            Tick = input.Tick,
            PlantPosture = posture,
            TargetPlantPosture = targetPosture,
            PostureTransitionTicksRemaining = postureTicksRemaining,
            AuxBusSource = auxBusSource,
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
            UtilityBlackoutActive = nextUtilityBlackout,
            DieselFuelReservePct = nextDieselFuelPct,
            DieselTankCapacityGal = dieselTankCapGal,
            DieselTotalRuntimeHours = nextDieselTotalHours,
            DieselHoursSinceLastService = nextDieselServiceHours,
            DieselHealthPct = nextDieselHealthPct,
            DieselLifespanPct = nextDieselLifespanPct,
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
            SystemAvgTempC = sysAvgTempC,
            SystemAvgVoltageV = sysAvgVoltV,
            Forecast24h = forecast24h,
            InstalledPlantUpgrades = nextInstalledUpgrades
        };

        var plantControllerRecords = BuildPlantControllerSupervision(input, nextRacks, plantSensors, assets, bessAsset);

        return Task.FromResult(new EngineTickOutput(
            ModuleId: ModuleId,
            OwnerEngine: EngineId,
            ProducedAtTick: input.Tick,
            DeliverAtTick: input.Tick + SimulatedLatencyTicks,
            StatePatch: world => world with { PlantBessGrid = nextPlant },
            EmittedEvents: emitted,
            ChildSupervisionRecords: plantControllerRecords));
    }
}
