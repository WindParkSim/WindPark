using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Rng;

namespace WindPark.Adapters.Demo;

public sealed record StressPhaseDefinition(
    int PhaseIndex,
    string PhaseId,
    string PhaseName,
    double StartFraction,
    string Summary);

/// <summary>
/// Canonical 6-phase deterministic ultra-hard stress-test plan (BL-141) shared across interactive
/// WPF --stress-test, WindPark.Headless --stress-test, and automated integration tests.
/// </summary>
public static class StressTestPhasePlan
{
    public const int Phase1FleetFeather = 1;
    public const int Phase2OtCommsLoss = 2;
    public const int Phase3MultiSystemSaturation = 3;
    public const int Phase4SerializationHistory = 4;
    public const int Phase5UiFilterPeak = 5;
    public const int Phase6PlantEmergencyFinale = 6;

    public static readonly IReadOnlyList<StressPhaseDefinition> Phases =
    [
        new(
            Phase1FleetFeather,
            "P1_FLEET_FEATHER_POLICIES",
            "Fleet Feathering & Policy Wave",
            0.00,
            "48-unit pitch profile, wake steering, blade heater, HVAC, and even-unit derate commands"),
        new(
            Phase2OtCommsLoss,
            "P2_OT_COMMS_LOSS_REBOOT",
            "OT Controller COMMS_LOSS & Reboot",
            0.16,
            "12-turbine PLC_COMMS_LOSS burst followed by staged REBOOT_TURBINE_CONTROLLER recovery"),
        new(
            Phase3MultiSystemSaturation,
            "P3_MULTI_SYSTEM_SATURATION",
            "Weather, BESS & 16-Crew Saturation",
            0.32,
            "FREEZING_RAIN->SEVERE_GALE, BESS PCS cycling, 16 concurrent work orders, 4-unit park wave"),
        new(
            Phase4SerializationHistory,
            "P4_SERIALIZATION_AND_HISTORY",
            "In-Memory Serialization & History Sweep",
            0.56,
            "Mid-storm pitch/derate reversal + 3x in-memory SaveGameSerializer & SensorHistoryStore sweeps"),
        new(
            Phase5UiFilterPeak,
            "P5_UI_AND_FILTER_PEAK",
            "UI Console & Cascading Filter Peak",
            0.66,
            "Fleet policy flip + peak 2,600+ row Sensors/Watchlist filter churn & child console cycling"),
        new(
            Phase6PlantEmergencyFinale,
            "P6_PLANT_EMERGENCY_FINALE",
            "Plant-Wide Emergency Shutdown Finale",
            0.78,
            "PLANT_EMERGENCY_STOP cascade across fleet, switchyard breakers, and UPS/diesel aux bus")
    ];

    public static IReadOnlyList<CommandEnvelope> BuildPhaseCommands(
        int phaseIndex,
        ScadaSnapshot snapshot,
        ulong seed)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        long tick = snapshot.Tick;
        var turbines = snapshot.TurbineFleet.Turbines;
        var rng = new DeterministicRng(seed, $"stress-phase-{phaseIndex}", tick);
        var cmds = new List<CommandEnvelope>();

        string NextId(string tag) => $"sp{phaseIndex}-{tag}-t{tick}-{cmds.Count + 1}";

        switch (phaseIndex)
        {
            case Phase1FleetFeather:
            {
                for (int i = 0; i < turbines.Count; i++)
                {
                    string uid = turbines[i].TurbineId;
                    cmds.Add(new CommandEnvelope(
                        NextId("pitch"),
                        tick,
                        CommandIssuer.DEBUG_TOOLS,
                        EngineId.TURBINE_SUBSYSTEMS,
                        uid,
                        CommandType.SET_TURBINE_PITCH_ALGORITHM,
                        new Dictionary<string, string>
                        {
                            ["algorithm"] = nameof(PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT)
                        }));

                    double yawOffset = (i % 2 == 0) ? -10.0 : 10.0;
                    cmds.Add(new CommandEnvelope(
                        NextId("yaw"),
                        tick,
                        CommandIssuer.DEBUG_TOOLS,
                        EngineId.TURBINE_SUBSYSTEMS,
                        uid,
                        CommandType.SET_WAKE_STEERING_OFFSET,
                        new Dictionary<string, string>
                        {
                            ["offsetDeg"] = yawOffset.ToString("F0", System.Globalization.CultureInfo.InvariantCulture)
                        }));

                    cmds.Add(new CommandEnvelope(
                        NextId("htr"),
                        tick,
                        CommandIssuer.DEBUG_TOOLS,
                        EngineId.TURBINE_SUBSYSTEMS,
                        uid,
                        CommandType.SET_TURBINE_BLADE_HEATER_MODE,
                        new Dictionary<string, string>
                        {
                            ["mode"] = nameof(BladeHeaterMode.MANUAL_ON)
                        }));

                    cmds.Add(new CommandEnvelope(
                        NextId("hvac"),
                        tick,
                        CommandIssuer.DEBUG_TOOLS,
                        EngineId.TURBINE_SUBSYSTEMS,
                        uid,
                        CommandType.SET_TURBINE_HVAC_MODE,
                        new Dictionary<string, string>
                        {
                            ["mode"] = nameof(HvacRecirculationMode.SMOKE_RECIRC)
                        }));

                    if (i % 2 == 0)
                    {
                        cmds.Add(new CommandEnvelope(
                            NextId("derate"),
                            tick,
                            CommandIssuer.DEBUG_TOOLS,
                            EngineId.TURBINE_SUBSYSTEMS,
                            uid,
                            CommandType.SET_TURBINE_DERATE_CAP,
                            new Dictionary<string, string> { ["derateCapPct"] = "70" }));
                    }
                }
                break;
            }

            case Phase2OtCommsLoss:
            {
                int burstCount = Math.Min(12, turbines.Count);
                for (int i = 0; i < burstCount; i++)
                {
                    string uid = turbines[i].TurbineId;
                    cmds.Add(new CommandEnvelope(
                        NextId("plc-loss"),
                        tick,
                        CommandIssuer.DEBUG_TOOLS,
                        EngineId.TURBINE_SUBSYSTEMS,
                        uid,
                        CommandType.DEBUG_INJECT_TURBINE_FAULT,
                        new Dictionary<string, string> { ["faultType"] = "PLC_COMMS_LOSS" }));
                }
                break;
            }

            case Phase3MultiSystemSaturation:
            {
                cmds.Add(new CommandEnvelope(
                    NextId("wx-ice"),
                    tick,
                    CommandIssuer.DEBUG_TOOLS,
                    EngineId.WEATHER_SITE,
                    "MET-001",
                    CommandType.DEBUG_SET_WEATHER,
                    new Dictionary<string, string> { ["preset"] = "FREEZING_RAIN" }));

                cmds.Add(new CommandEnvelope(
                    NextId("bess-chg"),
                    tick,
                    CommandIssuer.SCENARIO_SCRIPT,
                    EngineId.PLANT_BESS_GRID,
                    "BES-001",
                    CommandType.SET_BESS_PCS_MODE,
                    new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.CHARGE_ARBITRAGE) }));

                // 16 concurrent work orders using verified templates from data/dispatch/dispatch-catalog.json.
                (string Target, string TemplateId, string Subsystem, string WorkType)[] orders =
                [
                    ("FNC-001", "pw-security-patrol", nameof(WorkOrderSubsystem.CIVIL_ROAD_PAD), nameof(WorkOrderType.ROUTINE_COMPLIANCE)),
                    ("ADM-001", "pw-grounds-facility-check", nameof(WorkOrderSubsystem.CMS_ANCILLARY), nameof(WorkOrderType.ROUTINE_COMPLIANCE)),
                    ("MET-001", "pw-site-asset-inspection", nameof(WorkOrderSubsystem.CMS_ANCILLARY), nameof(WorkOrderType.ROUTINE_COMPLIANCE)),
                    ("FNC-001", "pw-site-security-sweep", nameof(WorkOrderSubsystem.CIVIL_ROAD_PAD), nameof(WorkOrderType.ROUTINE_COMPLIANCE)),
                    ("ADM-001", "pw-site-grounds-wildlife-survey", nameof(WorkOrderSubsystem.CMS_ANCILLARY), nameof(WorkOrderType.ROUTINE_COMPLIANCE)),
                    ("SUB-001", "pw-electrical-yard-inspection", nameof(WorkOrderSubsystem.MV_FEEDER_SUBSTATION), nameof(WorkOrderType.ROUTINE_COMPLIANCE)),
                    ("BES-001", "pw-substation-cooling", nameof(WorkOrderSubsystem.BESS_PCS), nameof(WorkOrderType.PREVENTIVE)),
                    ("TUR-002", "pw-blade-heater-test", nameof(WorkOrderSubsystem.ROTOR_BLADES_PITCH), nameof(WorkOrderType.ROUTINE_COMPLIANCE)),
                    ("TUR-005", "pw-hvac-damper-test", nameof(WorkOrderSubsystem.NACELLE_HOUSING_SEAL), nameof(WorkOrderType.ROUTINE_COMPLIANCE)),
                    ("TUR-008", "pw-yaw-battery-test", nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE), nameof(WorkOrderType.ROUTINE_COMPLIANCE)),
                    ("TUR-014", "pw-gearbox-oil-service", nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX), nameof(WorkOrderType.PREVENTIVE)),
                    ("TUR-018", "pw-nacelle-seal-repair", nameof(WorkOrderSubsystem.NACELLE_HOUSING_SEAL), nameof(WorkOrderType.CORRECTIVE)),
                    ("TUR-022", "pw-cooling-filter-service", nameof(WorkOrderSubsystem.NACELLE_HOUSING_SEAL), nameof(WorkOrderType.PREVENTIVE)),
                    ("TUR-026", "pw-routine-compliance", nameof(WorkOrderSubsystem.CMS_ANCILLARY), nameof(WorkOrderType.ROUTINE_COMPLIANCE)),
                    ("TUR-030", "pw-sensor-service", nameof(WorkOrderSubsystem.CMS_ANCILLARY), nameof(WorkOrderType.CORRECTIVE)),
                    ("TUR-034", "pw-cms-sensor-calibration", nameof(WorkOrderSubsystem.CMS_ANCILLARY), nameof(WorkOrderType.PREVENTIVE))
                ];

                for (int i = 0; i < orders.Length; i++)
                {
                    var o = orders[i];
                    string target = o.Target;
                    if (target.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase)
                        && turbines.Count > 0
                        && turbines.All(t => !string.Equals(t.TurbineId, target, StringComparison.OrdinalIgnoreCase)))
                    {
                        target = turbines[(int)(rng.NextUInt64() % (ulong)turbines.Count)].TurbineId;
                    }

                    cmds.Add(new CommandEnvelope(
                        NextId($"wo-{i + 1}"),
                        tick,
                        CommandIssuer.SCENARIO_SCRIPT,
                        EngineId.WORK_FLEET_EMERGENCY,
                        target,
                        CommandType.CREATE_WORK_ORDER,
                        new Dictionary<string, string>
                        {
                            ["templateId"] = o.TemplateId,
                            ["targetSubsystem"] = o.Subsystem,
                            ["workType"] = o.WorkType,
                            ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                            ["dispatchPriority"] = (i % 3 == 0)
                                ? nameof(DispatchPriority.SCHEDULE)
                                : nameof(DispatchPriority.NORMAL)
                        }));
                }

                // Spin down 4 units to exercise parking/LOTO queues alongside active work orders.
                string[] parkTargets = ["TUR-014", "TUR-018", "TUR-022", "TUR-026"];
                foreach (string pt in parkTargets)
                {
                    if (turbines.Any(t => string.Equals(t.TurbineId, pt, StringComparison.OrdinalIgnoreCase)))
                    {
                        cmds.Add(new CommandEnvelope(
                            NextId("park"),
                            tick,
                            CommandIssuer.PLAYER_OPERATOR,
                            EngineId.TURBINE_SUBSYSTEMS,
                            pt,
                            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK,
                            new Dictionary<string, string>()));
                    }
                }
                break;
            }

            case Phase4SerializationHistory:
            {
                cmds.Add(new CommandEnvelope(
                    NextId("wx-gale"),
                    tick,
                    CommandIssuer.DEBUG_TOOLS,
                    EngineId.WEATHER_SITE,
                    "MET-001",
                    CommandType.DEBUG_SET_WEATHER,
                    new Dictionary<string, string> { ["preset"] = "SEVERE_GALE" }));

                cmds.Add(new CommandEnvelope(
                    NextId("bess-auto"),
                    tick,
                    CommandIssuer.SCENARIO_SCRIPT,
                    EngineId.PLANT_BESS_GRID,
                    "BES-001",
                    CommandType.SET_BESS_PCS_MODE,
                    new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.AUTO_PLANT_BALANCE) }));

                for (int i = 0; i < turbines.Count; i++)
                {
                    string uid = turbines[i].TurbineId;
                    string algo = (i % 2 == 0)
                        ? nameof(PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED)
                        : nameof(PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR);
                    cmds.Add(new CommandEnvelope(
                        NextId("pitch-rev"),
                        tick,
                        CommandIssuer.DEBUG_TOOLS,
                        EngineId.TURBINE_SUBSYSTEMS,
                        uid,
                        CommandType.SET_TURBINE_PITCH_ALGORITHM,
                        new Dictionary<string, string> { ["algorithm"] = algo }));

                    cmds.Add(new CommandEnvelope(
                        NextId("derate-100"),
                        tick,
                        CommandIssuer.DEBUG_TOOLS,
                        EngineId.TURBINE_SUBSYSTEMS,
                        uid,
                        CommandType.SET_TURBINE_DERATE_CAP,
                        new Dictionary<string, string> { ["derateCapPct"] = "100" }));
                }
                break;
            }

            case Phase5UiFilterPeak:
            {
                cmds.Add(new CommandEnvelope(
                    NextId("bess-dis"),
                    tick,
                    CommandIssuer.SCENARIO_SCRIPT,
                    EngineId.PLANT_BESS_GRID,
                    "BES-001",
                    CommandType.SET_BESS_PCS_MODE,
                    new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.DISCHARGE_FIRM) }));

                for (int i = 0; i < turbines.Count; i++)
                {
                    string uid = turbines[i].TurbineId;
                    cmds.Add(new CommandEnvelope(
                        NextId("pitch-wsr"),
                        tick,
                        CommandIssuer.DEBUG_TOOLS,
                        EngineId.TURBINE_SUBSYSTEMS,
                        uid,
                        CommandType.SET_TURBINE_PITCH_ALGORITHM,
                        new Dictionary<string, string>
                        {
                            ["algorithm"] = nameof(PitchFeatherAlgorithm.WAKE_SHADOW_RECOVERY)
                        }));

                    cmds.Add(new CommandEnvelope(
                        NextId("hvac-fresh"),
                        tick,
                        CommandIssuer.DEBUG_TOOLS,
                        EngineId.TURBINE_SUBSYSTEMS,
                        uid,
                        CommandType.SET_TURBINE_HVAC_MODE,
                        new Dictionary<string, string>
                        {
                            ["mode"] = nameof(HvacRecirculationMode.FRESH_AIR)
                        }));
                }
                break;
            }

            case Phase6PlantEmergencyFinale:
            {
                cmds.Add(new CommandEnvelope(
                    NextId("plant-estop"),
                    tick,
                    CommandIssuer.PLAYER_OPERATOR,
                    EngineId.PLANT_BESS_GRID,
                    "SUB-001",
                    CommandType.PLANT_EMERGENCY_STOP,
                    new Dictionary<string, string>()));
                break;
            }
        }

        return cmds;
    }

    /// <summary>
    /// Builds follow-up sub-wave commands for multi-step phases (PLC reboot recovery after Phase 2
    /// COMMS_LOSS burst, and mid-phase SEVERE_GALE + BESS discharge switch inside Phase 3).
    /// </summary>
    public static IReadOnlyList<CommandEnvelope> BuildPhaseSubWaveCommands(
        int phaseIndex,
        ScadaSnapshot snapshot)
    {
        ArgumentNullException.ThrowIfNull(snapshot);
        long tick = snapshot.Tick;
        var turbines = snapshot.TurbineFleet.Turbines;
        var cmds = new List<CommandEnvelope>();

        if (phaseIndex == Phase2OtCommsLoss)
        {
            int burstCount = Math.Min(12, turbines.Count);
            for (int i = 0; i < burstCount; i++)
            {
                string uid = turbines[i].TurbineId;
                cmds.Add(new CommandEnvelope(
                    $"sp2-reboot-{i + 1}-t{tick}",
                    tick,
                    CommandIssuer.PLAYER_OPERATOR,
                    EngineId.TURBINE_SUBSYSTEMS,
                    uid,
                    CommandType.REBOOT_TURBINE_CONTROLLER,
                    new Dictionary<string, string>()));
            }
        }
        else if (phaseIndex == Phase3MultiSystemSaturation)
        {
            cmds.Add(new CommandEnvelope(
                $"sp3-wx-gale-t{tick}",
                tick,
                CommandIssuer.DEBUG_TOOLS,
                EngineId.WEATHER_SITE,
                "MET-001",
                CommandType.DEBUG_SET_WEATHER,
                new Dictionary<string, string> { ["preset"] = "SEVERE_GALE" }));

            cmds.Add(new CommandEnvelope(
                $"sp3-bess-dis-t{tick}",
                tick,
                CommandIssuer.SCENARIO_SCRIPT,
                EngineId.PLANT_BESS_GRID,
                "BES-001",
                CommandType.SET_BESS_PCS_MODE,
                new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.DISCHARGE_FIRM) }));
        }

        return cmds;
    }
}
