using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    private static bool TryStartDieselGeneratorCore(
        string contextLabel,
        long tick,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        double nextDieselFuelPct,
        double nextDieselLifespanPct,
        double nextDieselServiceHours,
        int dieselCurrentDay,
        int nextDieselLastTestDay,
        Func<double> nextRoll01,
        ref bool nextDieselLocked,
        ref double nextDieselStarterBattV,
        bool requireBreakerClosed = true)
    {
        var genAsset = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
        if (genAsset is not null && ((requireBreakerClosed && !genAsset.BreakerClosed) || genAsset.LotoLocked || genAsset.Faulted || genAsset.FireActive || genAsset.EmergencyLockout))
        {
            string blockReason = genAsset.LotoLocked
                ? "Electrical LOTO is active on GEN-001."
                : (!genAsset.BreakerClosed
                    ? "GEN-001 tie breaker is open/isolated."
                    : "GEN-001 fault/fire lockout is active.");
            emitted.Add(new EventEnvelope(
                EventId: $"aux-dsl-iso-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "GEN-001",
                EventType: "DIESEL_GEN_START_BLOCKED_ISOLATED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "AUX-204",
                Summary: $"GEN-001: Backup diesel generator start blocked during {contextLabel}. {blockReason}",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "GEN-001-RTU-AUX",
                    ["sensorId"] = "GEN-001-DSL-RUN",
                    ["sensorSource"] = "Backup Diesel Run State (GEN-001-RTU-AUX)"
                }));
            return false;
        }

        if (nextDieselFuelPct <= 0.5)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"aux-dsl-empty-t{tick}",
                Tick: tick,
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
                    ["sensorId"] = "GEN-001-AUX-DSL",
                    ["sensorSource"] = "Black-Start Diesel Fuel Level (SUB-001-RTU-AUX)"
                }));
            return false;
        }

        if (nextDieselLocked)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"aux-dsl-lock-t{tick}",
                Tick: tick,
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
                    ["sensorId"] = "GEN-001-DSL-RUN",
                    ["sensorSource"] = "Backup Diesel Run State (SUB-001-RTU-AUX)"
                }));
            return false;
        }

        if (nextDieselLifespanPct <= 0.0)
        {
            nextDieselLocked = true;
            emitted.Add(new EventEnvelope(
                EventId: $"aux-dsl-life-lock-t{tick}",
                Tick: tick,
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
                    ["sensorId"] = "GEN-001-DSL-HRS",
                    ["sensorSource"] = "Backup Diesel Total Runtime Hours (SUB-001-RTU-AUX)"
                }));
            return false;
        }

        if (nextDieselServiceHours >= DispatchPricingPolicy.DieselServiceIntervalHours)
        {
            nextDieselLocked = true;
            emitted.Add(new EventEnvelope(
                EventId: $"aux-dsl-svc-lock-t{tick}",
                Tick: tick,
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
                    ["sensorId"] = "GEN-001-DSL-HRS",
                    ["sensorSource"] = "Backup Diesel Total Runtime Hours (SUB-001-RTU-AUX)"
                }));
            return false;
        }

        if (nextDieselStarterBattV < DispatchPricingPolicy.DieselStarterBatteryMinCrankV)
        {
            nextDieselStarterBattV = Math.Max(15.0, Math.Round(nextDieselStarterBattV - 0.8, 2));
            nextDieselLocked = true;
            emitted.Add(new EventEnvelope(
                EventId: $"aux-dsl-lowbatt-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "GEN-001",
                EventType: "DIESEL_GEN_START_FAILED",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "AUX-402",
                Summary: $"Starting battery voltage at {nextDieselStarterBattV:F1} V DC during {contextLabel} (minimum {DispatchPricingPolicy.DieselStarterBatteryMinCrankV:F1} V DC). Automated start sequence aborted; start fault interlock engaged.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "GEN-001-RTU-AUX",
                    ["sensorId"] = "GEN-001-BATT-V",
                    ["readingDisplay"] = $"{nextDieselStarterBattV:F1} V DC (min {DispatchPricingPolicy.DieselStarterBatteryMinCrankV:F1} V)",
                    ["sensorSource"] = "Backup Diesel Starting Battery Voltage (GEN-001-RTU-AUX)"
                }));
            return false;
        }

        int daysSinceTest = Math.Max(0, dieselCurrentDay - nextDieselLastTestDay);
        if (daysSinceTest >= DispatchPricingPolicy.DieselTestIntervalDays
            && nextRoll01() < DispatchPricingPolicy.DieselUntestedFailToStartProbability)
        {
            nextDieselStarterBattV = Math.Max(16.0, Math.Round(nextDieselStarterBattV - DispatchPricingPolicy.DieselStarterBatteryCrankDropV, 2));
            nextDieselLocked = true;
            emitted.Add(new EventEnvelope(
                EventId: $"aux-dsl-untested-fail-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "SUB-001",
                EventType: "DIESEL_GEN_START_FAILED",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "AUX-402",
                Summary: $"Backup diesel generator failed to start during {contextLabel} ({daysSinceTest} days since last test). Start fault interlock engaged.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "GEN-001-RTU-AUX",
                    ["sensorId"] = "GEN-001-DSL-RUN",
                    ["readingDisplay"] = "FAILED TO START",
                    ["sensorSource"] = "Backup Diesel Run State (GEN-001-RTU-AUX)"
                }));
            return false;
        }

        // Cranking starter motor draws a real voltage drop that the engine alternator replenishes while running.
        nextDieselStarterBattV = Math.Max(16.0, Math.Round(nextDieselStarterBattV - DispatchPricingPolicy.DieselStarterBatteryCrankDropV, 2));
        return true;
    }

    private static void ProcessDieselWorkOrderCompletions(
        EngineTickInput input,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        double dieselTankCapGal,
        int dieselCurrentDay,
        int dieselCurrentMin,
        bool nextIsUpsBuilt,
        bool nextIsAtsBuilt,
        AtsTransferMode nextAtsMode,
        AuxUnitOperatingMode nextDieselMode,
        Func<string, bool> tryStartDieselGenerator,
        ref AuxBusSource auxBusSource,
        ref double nextUpsChargePct,
        ref double nextDieselOutputV,
        ref double nextDieselFuelPct,
        ref double nextDieselTotalHours,
        ref double nextDieselServiceHours,
        ref double nextDieselHealthPct,
        ref double nextDieselLifespanPct,
        ref double nextDieselStarterBattV,
        ref int nextDieselLastTestDay,
        ref int nextDieselLastTestMin,
        ref bool nextDieselLocked,
        ref int nextDieselTestTicks,
        ref bool nextDieselAtsAutoStarted,
        ref int nextDieselAtsRetransferTicks)
    {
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
                    Summary: $"SUB-001: Backup diesel inspection report: Health: {nextDieselHealthPct:F1}%, Engine Lifespan: {nextDieselLifespanPct:F1}%, Starter Battery: {nextDieselStarterBattV:F1} V DC, Service Interval: {nextDieselServiceHours:F1}/{DispatchPricingPolicy.DieselServiceIntervalHours:F0} hr ({serviceRemHrs:F1} hr remaining), Total Hours: {nextDieselTotalHours:F1} hr, Fuel: {nextDieselFuelPct:F1}% ({gallonsRem:N0} gal, ~{daysFuelRem:F1}d), Last Test: {testTimeStr}, Status: {lockStr}.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Field Crew Inspection Report (GEN-001 Backup Diesel)"
                    }));
            }
            else if (string.Equals(dslTpl, "pw-diesel-gen-service", StringComparison.OrdinalIgnoreCase)
                || string.Equals(dslTpl, "ec-diesel-gen-service", StringComparison.OrdinalIgnoreCase))
            {
                bool isExternalOem = string.Equals(dslTpl, "ec-diesel-gen-service", StringComparison.OrdinalIgnoreCase);
                bool majorOverhaulPerformed = nextDieselLifespanPct <= 10.0;
                nextDieselServiceHours = 0.0;
                nextDieselHealthPct = 100.0;
                nextDieselStarterBattV = DispatchPricingPolicy.DieselStarterBatteryNominalV;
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
                        ? $"SUB-001: Backup diesel generator major overhaul complete. Engine lifespan restored to 100.0%, service interval reset (0.0/720 hr), health 100.0%, starting battery restored to {nextDieselStarterBattV:F1} V DC, start lockout cleared."
                        : $"SUB-001: Backup diesel generator service complete. Oil/filters changed, 30-day service interval reset (0.0/720 hr), health 100.0%, starting battery restored to {nextDieselStarterBattV:F1} V DC, remaining engine lifespan {nextDieselLifespanPct:F1}%, start lockout cleared.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = isExternalOem
                            ? "OEM Diesel Contractor Service Sign-Off (GEN-001 Backup Diesel)"
                            : "Field Crew Service Sign-Off (GEN-001 Backup Diesel)"
                    }));

                if (isExternalOem)
                {
                    int genIdxOem = assets.FindIndex(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
                    if (genIdxOem >= 0)
                    {
                        assets[genIdxOem] = assets[genIdxOem] with { Faulted = false, EmergencyLockout = false };
                    }
                }

                var genAssetForSvc = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
                bool genTieReady = genAssetForSvc is null || (genAssetForSvc.BreakerClosed && !genAssetForSvc.LotoLocked && !genAssetForSvc.Faulted && !genAssetForSvc.FireActive && !genAssetForSvc.EmergencyLockout);
                if (auxBusSource == AuxBusSource.DE_ENERGIZED
                    && nextDieselFuelPct > 0.5
                    && genTieReady
                    && IsAtsOnline(nextIsAtsBuilt, assets, nextAtsMode)
                    && nextDieselMode != AuxUnitOperatingMode.IDLE_OFF)
                {
                    auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                    nextDieselOutputV = 480.0;
                    nextDieselAtsAutoStarted = true;
                    nextDieselAtsRetransferTicks = 0;
                    if (nextIsUpsBuilt && IsAssetAvailable(assets, "UPS-001"))
                    {
                        nextUpsChargePct = Math.Max(nextUpsChargePct, 50.0);
                    }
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
                            ["controllerModuleId"] = "GEN-001-RTU-AUX",
                            ["sensorSource"] = "Backup Diesel Aux RTU (GEN-001-RTU-AUX)"
                        }));
                }
            }
            else if (string.Equals(dslTpl, "pw-diesel-gen-overhaul", StringComparison.OrdinalIgnoreCase))
            {
                nextDieselServiceHours = 0.0;
                nextDieselHealthPct = 100.0;
                nextDieselLifespanPct = 100.0;
                nextDieselStarterBattV = DispatchPricingPolicy.DieselStarterBatteryNominalV;
                nextDieselLocked = false;
                int genIdx = assets.FindIndex(static a => string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
                if (genIdx >= 0)
                {
                    assets[genIdx] = assets[genIdx] with { Faulted = false, FireActive = false, EmergencyLockout = false };
                }
                emitted.Add(new EventEnvelope(
                    EventId: $"dsl-ovhl-done-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: "GEN-001",
                    EventType: "DIESEL_GEN_OVERHAUL_COMPLETED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "AUX-106",
                    Summary: $"GEN-001: Backup diesel generator major overhaul complete. Cumulative engine lifespan restored to 100.0%, service interval reset (0.0/720 hr), health 100.0%, starting battery restored to {nextDieselStarterBattV:F1} V DC, mechanical lockouts cleared.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "GEN-001-RTU-AUX",
                        ["sensorSource"] = "Field Crew Overhaul Sign-Off (GEN-001 Backup Diesel)"
                    }));
            }
            else if (string.Equals(dslTpl, "pw-diesel-gen-test", StringComparison.OrdinalIgnoreCase))
            {
                if (tryStartDieselGenerator("load test"))
                {
                    double burnedPct = Math.Min(nextDieselFuelPct, DispatchPricingPolicy.DieselTestFuelBurnPct);
                    double burnedGal = Math.Round((burnedPct / 100.0) * dieselTankCapGal, 0);
                    nextDieselFuelPct = Math.Max(0.0, Math.Round(nextDieselFuelPct - burnedPct, 4));
                    nextDieselTotalHours = Math.Round(nextDieselTotalHours + DispatchPricingPolicy.DieselTestRuntimeHours, 4);
                    nextDieselServiceHours = Math.Round(nextDieselServiceHours + DispatchPricingPolicy.DieselTestRuntimeHours, 4);
                    nextDieselHealthPct = Math.Max(0.0, Math.Round(100.0 * (1.0 - (nextDieselServiceHours / DispatchPricingPolicy.DieselServiceIntervalHours)), 2));
                    nextDieselLifespanPct = Math.Max(0.0, Math.Round(nextDieselLifespanPct - ((DispatchPricingPolicy.DieselTestRuntimeHours / DispatchPricingPolicy.DieselLifespanHours) * 100.0), 4));
                    nextDieselStarterBattV = Math.Min(
                        DispatchPricingPolicy.DieselStarterBatteryFullChargeV,
                        Math.Round(nextDieselStarterBattV + DispatchPricingPolicy.DieselStarterBatteryAlternatorChargeVPerHour, 2));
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
                        Summary: $"SUB-001: Backup diesel generator load test passed ({burnedGal:N0} gal consumed; fuel {nextDieselFuelPct:F1}%, runtime {nextDieselTotalHours:F1} hr, starter battery {nextDieselStarterBattV:F1} V DC, tested Day {dieselCurrentDay} {dieselCurrentMin / 60:D2}:{dieselCurrentMin % 60:D2}).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = "GEN-001-RTU-AUX",
                            ["sensorId"] = "GEN-001-DSL-RUN",
                            ["sensorSource"] = "Backup Diesel Run State (GEN-001-RTU-AUX)"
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
                        ["controllerModuleId"] = "GEN-001-RTU-AUX",
                        ["sensorId"] = "GEN-001-AUX-DSL",
                        ["sensorSource"] = "Black-Start Diesel Fuel Level (GEN-001-RTU-AUX)"
                    }));

                if (auxBusSource == AuxBusSource.DE_ENERGIZED
                    && IsAtsOnline(nextIsAtsBuilt, assets, nextAtsMode)
                    && nextDieselMode != AuxUnitOperatingMode.IDLE_OFF
                    && tryStartDieselGenerator("post-refuel ATS start"))
                {
                    auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                    nextDieselOutputV = 480.0;
                    nextDieselAtsAutoStarted = true;
                    nextDieselAtsRetransferTicks = 0;
                    if (nextIsUpsBuilt && IsAssetAvailable(assets, "UPS-001"))
                    {
                        nextUpsChargePct = Math.Max(nextUpsChargePct, 50.0);
                    }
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
                            ["controllerModuleId"] = "GEN-001-RTU-AUX",
                            ["sensorSource"] = "Backup Diesel Aux RTU (GEN-001-RTU-AUX)"
                        }));
                }
            }
        }
    }

    private static void CompleteDieselSpoolUp(
        long tick,
        List<ElectricalAssetState> assets,
        List<EventEnvelope> emitted,
        bool nextIsDieselBuilt,
        bool nextIsAtsBuilt,
        int nextSubstationTier,
        bool nextUtilityBlackout,
        bool substationOpen,
        bool bessFeedLiveNow,
        AuxUnitOperatingMode nextDieselMode,
        ref AtsTransferMode nextAtsMode,
        bool nextDieselAtsAutoStarted,
        ref AuxBusSource auxBusSource,
        ref BessPcsMode bessMode,
        ref double nextDieselOutputV,
        ref int nextDieselAtsStartDelayTicks)
    {
        nextDieselOutputV = 480.0;
        nextDieselAtsStartDelayTicks = 0;
        bool genBreakerClosedHealthy = nextIsDieselBuilt && IsAssetAvailable(assets, "GEN-001");
        bool atsOnlineForDiesel = IsAtsOnline(nextIsAtsBuilt, assets, nextAtsMode);
        bool gridFeedLiveNow = nextSubstationTier >= 1 && !nextUtilityBlackout && !substationOpen;
        bool shouldTransferAuxToDiesel = genBreakerClosedHealthy
            && atsOnlineForDiesel
            && (nextDieselMode != AuxUnitOperatingMode.START_RUN
                || nextDieselAtsAutoStarted
                || nextAtsMode == AtsTransferMode.MANUAL_DIESEL
                || (nextAtsMode == AtsTransferMode.AUTO && !gridFeedLiveNow && !bessFeedLiveNow));

        if (shouldTransferAuxToDiesel)
        {
            bool wasBlackout = auxBusSource == AuxBusSource.DE_ENERGIZED;
            if (bessMode == BessPcsMode.ISLANDED_BLACK_START)
            {
                bessMode = BessPcsMode.IDLE;
            }
            auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
            if (nextDieselMode != AuxUnitOperatingMode.START_RUN && !nextDieselAtsAutoStarted)
            {
                nextAtsMode = AtsTransferMode.MANUAL_DIESEL;
            }
            emitted.Add(new EventEnvelope(
                EventId: $"aux-dsl-online-t{tick}",
                Tick: tick,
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
                    ["sensorId"] = "GEN-001-DSL-RUN",
                    ["sensorSource"] = "Backup Diesel Run State (SUB-001-RTU-AUX)"
                }));
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick: tick,
                sourceEngine: EngineId.PLANT_BESS_GRID,
                actionBtnTag: "ACTION_BTN:AUX:SOURCE:BACKUP_DIESEL_GENERATOR",
                commandType: CommandType.SET_AUX_BLACK_START_SOURCE,
                kind: ActionButtonKind.STATEFUL,
                targetEntityId: "SUB-001",
                mutexGroupKey: "PLANT:AUX_SOURCE",
                progressState: ActuatorProgressState.COMPLETED,
                statusMessage: "SUB-001: Backup diesel generator synchronized and online."));
            return;
        }

        emitted.Add(new EventEnvelope(
            EventId: $"aux-dsl-stby-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "GEN-001",
            EventType: "DIESEL_GEN_ONLINE_STANDBY",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "AUX-101",
            Summary: "GEN-001: Backup diesel generator synchronized and energized at 480 V AC (standby feed ready).",
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = "GEN-001-RTU-AUX",
                ["sensorId"] = "GEN-001-DSL-RUN",
                ["sensorSource"] = "Backup Diesel Run State (GEN-001-RTU-AUX)"
            }));
    }

    private static void AdvanceDieselUnloadedManualRun(
        long tick,
        double tickHours,
        double dieselBurnScale,
        List<EventEnvelope> emitted,
        ref AuxUnitOperatingMode nextDieselMode,
        ref double nextDieselOutputV,
        ref double nextDieselFuelPct,
        ref double nextDieselTotalHours,
        ref double nextDieselServiceHours,
        ref double nextDieselHealthPct,
        ref double nextDieselLifespanPct,
        ref bool nextDieselLocked)
    {
        nextDieselFuelPct = Math.Max(0.0, Math.Round(nextDieselFuelPct - (0.25 * DispatchPricingPolicy.DieselFuelBurnPctPerHour * tickHours * dieselBurnScale), 4));
        nextDieselTotalHours = Math.Round(nextDieselTotalHours + tickHours, 4);
        nextDieselServiceHours = Math.Round(nextDieselServiceHours + tickHours, 4);
        nextDieselHealthPct = Math.Max(0.0, Math.Round(100.0 * (1.0 - (nextDieselServiceHours / DispatchPricingPolicy.DieselServiceIntervalHours)), 2));
        nextDieselLifespanPct = Math.Max(0.0, Math.Round(nextDieselLifespanPct - ((tickHours / DispatchPricingPolicy.DieselLifespanHours) * 100.0), 4));
        if (nextDieselFuelPct <= 0.0)
        {
            nextDieselMode = AuxUnitOperatingMode.IDLE_OFF;
            nextDieselOutputV = 0.0;
            emitted.Add(new EventEnvelope(
                EventId: $"dsl-fuel-empty-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "GEN-001",
                EventType: "DIESEL_GEN_FUEL_DEPLETED",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "AUX-401",
                Summary: "GEN-001: Backup diesel generator shut down. Fuel tank depleted (0.0%).",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "GEN-001-RTU-AUX",
                    ["sensorId"] = "GEN-001-AUX-DSL",
                    ["sensorSource"] = "Black-Start Diesel Fuel Level (GEN-001-RTU-AUX)"
                }));
        }
        else if (nextDieselLifespanPct <= 0.0)
        {
            nextDieselLocked = true;
            nextDieselMode = AuxUnitOperatingMode.IDLE_OFF;
            nextDieselOutputV = 0.0;
            emitted.Add(new EventEnvelope(
                EventId: $"dsl-life-trip-unloaded-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "GEN-001",
                EventType: "DIESEL_GEN_OVERHAUL_REQUIRED",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "AUX-404",
                Summary: "GEN-001: Backup diesel generator shut down. Cumulative engine lifespan exhausted (0.0%); major overhaul required.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "GEN-001-RTU-AUX",
                    ["sensorId"] = "GEN-001-DSL-HRS",
                    ["sensorSource"] = "Backup Diesel Total Runtime Hours (GEN-001-RTU-AUX)"
                }));
        }
        else if (nextDieselServiceHours >= DispatchPricingPolicy.DieselServiceIntervalHours)
        {
            nextDieselLocked = true;
            nextDieselMode = AuxUnitOperatingMode.IDLE_OFF;
            nextDieselOutputV = 0.0;
            emitted.Add(new EventEnvelope(
                EventId: $"dsl-svc-trip-unloaded-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "GEN-001",
                EventType: "DIESEL_GEN_SERVICE_LOCKOUT",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "AUX-404",
                Summary: "GEN-001: Backup diesel generator shut down after exceeding 720-hour (30-day) continuous service limit.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = "GEN-001-RTU-AUX",
                    ["sensorId"] = "GEN-001-DSL-HRS",
                    ["sensorSource"] = "Backup Diesel Total Runtime Hours (GEN-001-RTU-AUX)"
                }));
        }
    }
}
