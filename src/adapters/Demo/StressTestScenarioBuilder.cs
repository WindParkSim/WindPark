using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;

namespace WindPark.Adapters.Demo;

/// <summary>
/// Canonical peak-scale deterministic stress-test scenario builder (BL-057).
/// Reuses ScenarioBuildoutHelper (FULL_48_SCALE on nebraska-great-plains: 48 turbines, 8 MV feeders,
/// Tier-4 substation, full BESS buildout, 16 plant crews, $1T cash) and enqueues concurrent non-LOTO
/// work orders, a non-disruptive perimeter responder dispatch, dynamic storm weather, and 25+ custom
/// USR-* alerts &amp; watchlist entries without halting fleet generation or touching player save slots.
/// </summary>
public static class StressTestScenarioBuilder
{
    public const string DefaultStressMapId = "nebraska-great-plains";
    public const ulong DefaultStressSeed = 57_048UL;
    public const double StressBudgetUsd = 1_000_000_000_000.0; // $1T stress budget

    public static (LoadedMapBundle Bundle, SimulationWorldState World) BuildPeakScaleWorld(string dataDir)
    {
        var bundle = MapPresetLoader.LoadMap(dataDir, DefaultStressMapId);
        var world = ScenarioBuildoutHelper.CreateScaledWorld(
            bundle,
            new ScenarioBuildoutOptions(
                Preset: ScenarioBuildoutPreset.FULL_48_SCALE,
                TargetTurbineCount: 48,
                TargetPlantCrewCount: 16,
                CashOverrideUsd: StressBudgetUsd));

        return (bundle, world);
    }

    /// <summary>
    /// Enqueues realistic concurrent non-LOTO operational stressors (keeping all 48 turbines spinning
    /// while crews, responders, BESS auto-balancing, and convective weather execute in parallel).
    /// </summary>
    public static void EnqueuePeakLoadStressors(SimulationOrchestrator orchestrator, long baseTick = 0)
    {
        // 1. Dynamic convective weather/rain front + wake overlap.
        orchestrator.EnqueueCommand(new CommandEnvelope(
            CommandId: "stress-wx-1",
            IssuedAtTick: baseTick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "MET-001",
            CommandType: CommandType.DEBUG_SET_WEATHER,
            Payload: new Dictionary<string, string> { ["preset"] = "LIGHT_RAIN_FORECAST" }));

        // 2. BESS AUTO_PLANT_BALANCE cycling across volatile market & curtailment windows.
        orchestrator.EnqueueCommand(new CommandEnvelope(
            CommandId: "stress-bess-1",
            IssuedAtTick: baseTick,
            Issuer: CommandIssuer.SCENARIO_SCRIPT,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "BES-001",
            CommandType: CommandType.SET_BESS_PCS_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.AUTO_PLANT_BALANCE) }));

        // 3. Six concurrent non-LOTO work orders (zero LOTO lockout so fleet stays generating!).
        (string Target, string TemplateId, string Subsystem)[] nonLotoOrders =
        [
            ("FNC-001", "pw-perimeter-security-sweep", nameof(WorkOrderSubsystem.CIVIL_ROAD_PAD)),
            ("ADM-001", "pw-site-compliance-walkdown", nameof(WorkOrderSubsystem.CMS_ANCILLARY)),
            ("TUR-001", "pw-drone-blade-optical-survey", nameof(WorkOrderSubsystem.ROTOR_BLADES_PITCH)),
            ("TUR-012", "pw-drone-blade-optical-survey", nameof(WorkOrderSubsystem.ROTOR_BLADES_PITCH)),
            ("TUR-024", "pw-sensor-calibration-check", nameof(WorkOrderSubsystem.CMS_ANCILLARY)),
            ("TUR-036", "pw-sensor-calibration-check", nameof(WorkOrderSubsystem.CMS_ANCILLARY))
        ];

        for (int i = 0; i < nonLotoOrders.Length; i++)
        {
            var order = nonLotoOrders[i];
            orchestrator.EnqueueCommand(new CommandEnvelope(
                CommandId: $"stress-wo-{i + 1}",
                IssuedAtTick: baseTick,
                Issuer: CommandIssuer.SCENARIO_SCRIPT,
                TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: order.Target,
                CommandType: CommandType.CREATE_WORK_ORDER,
                Payload: new Dictionary<string, string>
                {
                    ["templateId"] = order.TemplateId,
                    ["targetSubsystem"] = order.Subsystem,
                    ["workType"] = nameof(WorkOrderType.ROUTINE_COMPLIANCE),
                    ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                    ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
                }));
        }

        // 4. Non-disruptive perimeter trespass incident + police responder dispatch (does not halt generation!).
        orchestrator.EnqueueCommand(new CommandEnvelope(
            CommandId: "stress-sec-1",
            IssuedAtTick: baseTick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "FNC-001",
            CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
            Payload: new Dictionary<string, string>
            {
                ["action"] = "TRIGGER_TRESPASS",
                ["zoneId"] = "FNC-001"
            }));

        orchestrator.EnqueueCommand(new CommandEnvelope(
            CommandId: "stress-pd-1",
            IssuedAtTick: baseTick,
            Issuer: CommandIssuer.SCENARIO_SCRIPT,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "FNC-001",
            CommandType: CommandType.DISPATCH_EMERGENCY_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "es-police-squad",
                ["resourceType"] = nameof(DispatchResourceType.EMERGENCY_SERVICES),
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY),
                ["emergencyAgency"] = nameof(EmergencyAgencyType.POLICE),
                ["emergencyRole"] = nameof(EmergencyUnitRole.POLICE_SQUAD)
            }));
    }

    /// <summary>
    /// Seeds 25 custom USR-* sensor alert rules and 25 Watchlist entries on an active session host
    /// so custom rule evaluation and Watchlist rendering run at peak load during --stress-test.
    /// </summary>
    public static int SeedCustomAlertsAndWatchlist(ISimulationSessionHost session)
    {
        var turbines = session.CurrentSnapshot.TurbineFleet.Turbines;
        int seeded = 0;

        for (int i = 0; i < Math.Min(25, turbines.Count); i++)
        {
            string uid = turbines[i].TurbineId;
            string sensorId = (i % 3) switch
            {
                0 => $"{uid}-GBX-VIB",
                1 => $"{uid}-GEN-TMP",
                _ => $"{uid}-WIND-01"
            };
            double threshold = (i % 3) switch
            {
                0 => 2.5,
                1 => 85.0,
                _ => 18.0
            };

            session.AddUserAlarmRule(
                sensorId: sensorId,
                comparisonOp: SensorAlarmComparisonOp.GREATER_OR_EQUAL,
                thresholdValue: threshold,
                severity: AlarmSeverity.ADVISORY,
                customLabel: $"Stress Monitor #{i + 1}");
            session.SetSensorWatched(sensorId, true);
            seeded++;
        }

        return seeded;
    }
}
