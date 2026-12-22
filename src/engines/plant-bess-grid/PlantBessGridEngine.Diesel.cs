using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    private static void ProcessDieselWorkOrderCompletions(
        EngineTickInput input,
        List<EventEnvelope> emitted,
        double dieselTankCapGal,
        int dieselCurrentDay,
        int dieselCurrentMin,
        Func<string, bool> tryStartDieselGenerator,
        ref AuxBusSource auxBusSource,
        ref double nextUpsChargePct,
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
            else if (string.Equals(dslTpl, "pw-diesel-gen-service", StringComparison.OrdinalIgnoreCase))
            {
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
                        ["sensorSource"] = "Field Crew Service Sign-Off (GEN-001 Backup Diesel)"
                    }));

                if (auxBusSource == AuxBusSource.DE_ENERGIZED && nextDieselFuelPct > 0.5)
                {
                    auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                    nextDieselAtsAutoStarted = true;
                    nextDieselAtsRetransferTicks = 0;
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
                            ["controllerModuleId"] = "GEN-001-RTU-AUX",
                            ["sensorSource"] = "Backup Diesel Aux RTU (GEN-001-RTU-AUX)"
                        }));
                }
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
                            ["sensorId"] = "SUB-001-DSL-RUN",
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
                        ["sensorId"] = "SUB-001-AUX-DSL",
                        ["sensorSource"] = "Black-Start Diesel Fuel Level (GEN-001-RTU-AUX)"
                    }));

                if (auxBusSource == AuxBusSource.DE_ENERGIZED && tryStartDieselGenerator("post-refuel ATS start"))
                {
                    auxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR;
                    nextDieselAtsAutoStarted = true;
                    nextDieselAtsRetransferTicks = 0;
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
                            ["controllerModuleId"] = "GEN-001-RTU-AUX",
                            ["sensorSource"] = "Backup Diesel Aux RTU (GEN-001-RTU-AUX)"
                        }));
                }
            }
        }
    }
}
