using System.Globalization;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;

namespace WindPark.Adapters.Demo;

/// <summary>
/// Deterministically executes a DemoScenarioRecipe's prewarm ticks and scripted actions against
/// any ISimulationSessionHost (shared across headless demo-save generation and future stress setups).
/// </summary>
public static class ScenarioActionExecutor
{
    public static async Task ExecuteAsync(
        ISimulationSessionHost session,
        DemoScenarioRecipe recipe,
        CancellationToken cancellationToken = default)
    {
        int cmdSeq = 0;
        string NextId(string prefix) => $"demo-{recipe.ScenarioId}-{prefix}-{++cmdSeq:D4}";

        if (!string.IsNullOrWhiteSpace(recipe.CustomPlantName))
        {
            session.SetCustomPlantName(recipe.CustomPlantName);
        }

        // Always execute at least 1 initial tick so all 4-tier OT/SCADA sensors & controllers materialize.
        int prewarm = Math.Max(1, recipe.PrewarmTicks);
        await AdvanceTicksAsync(session, prewarm, cancellationToken).ConfigureAwait(false);

        foreach (var action in recipe.Actions)
        {
            cancellationToken.ThrowIfCancellationRequested();
            string type = (action.ActionType ?? string.Empty).Trim().ToUpperInvariant();
            long tick = session.CurrentSnapshot.Tick;

            switch (type)
            {
                case "ADVANCE_TICKS":
                    await AdvanceTicksAsync(session, Math.Max(1, action.Ticks ?? 1), cancellationToken).ConfigureAwait(false);
                    break;

                case "SET_WEATHER":
                {
                    string preset = !string.IsNullOrWhiteSpace(action.WeatherPreset)
                        ? action.WeatherPreset.Trim().ToUpperInvariant()
                        : InferWeatherPreset(action);
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("wx"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: null,
                        CommandType: CommandType.DEBUG_SET_WEATHER,
                        Payload: new Dictionary<string, string> { ["preset"] = preset }));
                    await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "SET_BESS_MODE":
                {
                    string mode = string.IsNullOrWhiteSpace(action.BessMode) ? nameof(BessPcsMode.AUTO_PLANT_BALANCE) : action.BessMode.Trim().ToUpperInvariant();
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("bess"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "BES-001",
                        CommandType: CommandType.SET_BESS_PCS_MODE,
                        Payload: new Dictionary<string, string> { ["mode"] = mode }));
                    await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "SET_CURTAILMENT_LIMIT":
                {
                    string capStr = action.CurtailmentLimitMw.HasValue
                        ? action.CurtailmentLimitMw.Value.ToString("F2", CultureInfo.InvariantCulture)
                        : "CLEAR";
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("cap"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "SUB-001",
                        CommandType: CommandType.SET_MANUAL_POI_CAP,
                        Payload: new Dictionary<string, string> { ["capMw"] = capStr }));
                    await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "SET_YAW_STEERING":
                {
                    string target = ResolveTurbineId(session, action.TargetEntityId);
                    double offset = Math.Clamp(action.YawOffsetDeg ?? -15.0, -25.0, 25.0);
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("yaw"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: target,
                        CommandType: CommandType.SET_WAKE_STEERING_OFFSET,
                        Payload: new Dictionary<string, string>
                        {
                            ["offsetDeg"] = offset.ToString("F1", CultureInfo.InvariantCulture)
                        }));
                    await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "SET_TURBINE_DERATE":
                {
                    string target = ResolveTurbineId(session, action.TargetEntityId);
                    double cap = Math.Clamp(action.DeratePct ?? 70.0, 0.0, 100.0);
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("derate"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: target,
                        CommandType: CommandType.SET_TURBINE_DERATE_CAP,
                        Payload: new Dictionary<string, string>
                        {
                            ["derateCapPct"] = cap.ToString("F1", CultureInfo.InvariantCulture)
                        }));
                    await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "PARK_TURBINE":
                {
                    string target = ResolveTurbineId(session, action.TargetEntityId);
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("park"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: target,
                        CommandType: CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK,
                        Payload: new Dictionary<string, string>()));
                    await AdvanceTicksAsync(session, 4, cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "ENGAGE_TURBINE_LOTO":
                {
                    string target = ResolveTurbineId(session, action.TargetEntityId);
                    // Ensure parked first if currently spinning.
                    var unit = session.CurrentSnapshot.TurbineFleet.Turbines
                        .FirstOrDefault(t => string.Equals(t.TurbineId, target, StringComparison.OrdinalIgnoreCase));
                    if (unit is not null && !unit.ParkedByOperator && (unit.Telemetry?.RotorRpm ?? 0.0) > 0.2)
                    {
                        SubmitChecked(session, new CommandEnvelope(
                            CommandId: NextId("park-loto"),
                            IssuedAtTick: tick,
                            Issuer: CommandIssuer.SCENARIO_SCRIPT,
                            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                            TargetEntityId: target,
                            CommandType: CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK,
                            Payload: new Dictionary<string, string>()));
                        await AdvanceTicksAsync(session, 5, cancellationToken).ConfigureAwait(false);
                    }

                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("loto"),
                        IssuedAtTick: session.CurrentSnapshot.Tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: target,
                        CommandType: CommandType.ENGAGE_TURBINE_LOTO,
                        Payload: new Dictionary<string, string>()));
                    await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "INJECT_TURBINE_FAULT":
                {
                    string target = ResolveTurbineId(session, action.TargetEntityId);
                    string faultType = !string.IsNullOrWhiteSpace(action.FaultType)
                        ? action.FaultType.Trim().ToUpperInvariant()
                        : (!string.IsNullOrWhiteSpace(action.FaultCode) ? action.FaultCode.Trim().ToUpperInvariant() : "GROUND_FAULT");
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("flt"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.DEBUG_TOOLS,
                        TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: target,
                        CommandType: CommandType.DEBUG_INJECT_TURBINE_FAULT,
                        Payload: new Dictionary<string, string> { ["faultType"] = faultType }));
                    await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "SET_SENSOR_STATE":
                {
                    string sensorId = action.SensorId ?? action.TargetEntityId ?? string.Empty;
                    var sensor = ScadaSensorStatusBuilder.FindSensorById(session.CurrentSnapshot, sensorId);
                    if (sensor is not null)
                    {
                        string mappedAction = (action.SensorState ?? "GLITCH").Trim().ToUpperInvariant() switch
                        {
                            "COMMS_LOSS" => "GLITCH",
                            "DRIFT" => "DEGRADE_LOW",
                            "STUCK" => "FAIL",
                            "NORMAL" => "HEAL",
                            var other => other
                        };
                        SubmitChecked(session, new CommandEnvelope(
                            CommandId: NextId("sens"),
                            IssuedAtTick: tick,
                            Issuer: CommandIssuer.DEBUG_TOOLS,
                            TargetEngine: sensor.OwnerEngine,
                            TargetEntityId: sensor.HostEntityId,
                            CommandType: CommandType.DEBUG_SET_SENSOR_STATE,
                            Payload: new Dictionary<string, string>
                            {
                                ["sensorId"] = sensor.SensorId,
                                ["action"] = mappedAction
                            }));
                        await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
                    }
                    break;
                }

                case "GRID_ECONOMY_OVERRIDE":
                {
                    string mode = (action.Mode ?? "RESTORE_GRID").Trim().ToUpperInvariant();
                    var payload = new Dictionary<string, string> { ["action"] = mode };
                    if (action.ValueNumber.HasValue)
                    {
                        payload["value"] = action.ValueNumber.Value.ToString("G", CultureInfo.InvariantCulture);
                    }

                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("grid"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.DEBUG_TOOLS,
                        TargetEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: null,
                        CommandType: CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
                        Payload: payload));
                    await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "SECURITY_OVERRIDE":
                {
                    string mode = (action.Mode ?? "TRIGGER_INTRUSION").Trim().ToUpperInvariant();
                    string target = ResolveTurbineId(session, action.TargetEntityId);
                    var targetEngine = mode == "FORCE_TURBINE_DOOR_TAMPER"
                        ? EngineId.TURBINE_SUBSYSTEMS
                        : EngineId.WEATHER_SITE;
                    var payload = new Dictionary<string, string>
                    {
                        ["action"] = mode,
                        ["targetEntityId"] = target
                    };
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("sec"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.DEBUG_TOOLS,
                        TargetEngine: targetEngine,
                        TargetEntityId: targetEngine == EngineId.TURBINE_SUBSYSTEMS ? target : null,
                        CommandType: CommandType.DEBUG_SECURITY_OVERRIDE,
                        Payload: payload));
                    await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "DISPATCH_WORK_ORDER":
                {
                    string target = string.IsNullOrWhiteSpace(action.TargetEntityId) ? "SITE-WIDE" : action.TargetEntityId.Trim();
                    var payload = new Dictionary<string, string>();
                    if (!string.IsNullOrWhiteSpace(action.JobActionId)) payload["templateId"] = action.JobActionId.Trim();
                    if (!string.IsNullOrWhiteSpace(action.ResponderPool)) payload["resourceType"] = action.ResponderPool.Trim();
                    if (!string.IsNullOrWhiteSpace(action.PriorityTier)) payload["priority"] = action.PriorityTier.Trim();
                    if (!string.IsNullOrWhiteSpace(action.Notes)) payload["notes"] = action.Notes.Trim();

                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("wo"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: target,
                        CommandType: CommandType.CREATE_WORK_ORDER,
                        Payload: payload));
                    await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "ORDER_TURBINE_CONSTRUCTION":
                {
                    var payload = new Dictionary<string, string>();
                    if (!string.IsNullOrWhiteSpace(action.ModelId)) payload["modelId"] = action.ModelId.Trim();
                    if (!string.IsNullOrWhiteSpace(action.PadId)) payload["padId"] = action.PadId.Trim();
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("build"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: action.PadId ?? "SITE",
                        CommandType: CommandType.ORDER_NEW_TURBINE,
                        Payload: payload));
                    await AdvanceTicksAsync(session, 2, cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "ORDER_TURBINE_REPOWER":
                {
                    string target = ResolveTurbineId(session, action.TargetEntityId);
                    var payload = new Dictionary<string, string> { ["turbineId"] = target };
                    if (!string.IsNullOrWhiteSpace(action.ModelId)) payload["modelId"] = action.ModelId.Trim();
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("repower"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: target,
                        CommandType: CommandType.ORDER_TURBINE_REPOWER,
                        Payload: payload));
                    await AdvanceTicksAsync(session, 2, cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "ADD_USER_ALERT":
                {
                    string sensorId = action.SensorId ?? action.TargetEntityId ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(sensorId))
                    {
                        var op = string.Equals(action.Condition, "BELOW", StringComparison.OrdinalIgnoreCase)
                            ? SensorAlarmComparisonOp.LESS_OR_EQUAL
                            : SensorAlarmComparisonOp.GREATER_OR_EQUAL;
                        var severity = Enum.TryParse<AlarmSeverity>(action.Severity, true, out var parsedSev)
                            ? parsedSev
                            : AlarmSeverity.WARNING;
                        session.AddUserAlarmRule(sensorId, op, action.Threshold ?? 75.0, severity, action.Label);
                    }
                    break;
                }

                case "PIN_WATCHLIST":
                {
                    string targetId = action.TargetId ?? action.SensorId ?? action.TargetEntityId ?? string.Empty;
                    if (!string.IsNullOrWhiteSpace(targetId))
                    {
                        session.SetSensorWatched(targetId, watched: true);
                    }
                    break;
                }

                case "ACK_ALL_ALARMS":
                {
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("ack"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: null,
                        CommandType: CommandType.ACKNOWLEDGE_ALARM,
                        Payload: new Dictionary<string, string>()));
                    break;
                }

                case "SET_GLOBAL_POSTURE":
                {
                    string posture = string.IsNullOrWhiteSpace(action.Posture)
                        ? nameof(PlantPosture.NORMAL_AUTO_DISPATCH)
                        : action.Posture.Trim().ToUpperInvariant();
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("posture"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "PLANT-WIDE",
                        CommandType: CommandType.SET_PLANT_POSTURE,
                        Payload: new Dictionary<string, string> { ["posture"] = posture }));
                    await AdvanceTicksAsync(session, 3, cancellationToken).ConfigureAwait(false);
                    break;
                }

                case "ACCEPT_CONTRACT":
                {
                    string contractId = (action.ContractId ?? action.TargetId ?? string.Empty).Trim();
                    SubmitChecked(session, new CommandEnvelope(
                        CommandId: NextId("cont"),
                        IssuedAtTick: tick,
                        Issuer: CommandIssuer.SCENARIO_SCRIPT,
                        TargetEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: "PLANT-WIDE",
                        CommandType: CommandType.ACCEPT_CONTRACT,
                        Payload: new Dictionary<string, string> { ["contractId"] = contractId }));
                    await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
                    break;
                }
            }
        }
    }

    private static async Task AdvanceTicksAsync(
        ISimulationSessionHost session,
        int ticks,
        CancellationToken cancellationToken)
    {
        for (int i = 0; i < ticks; i++)
        {
            await session.StepOnceAsync(cancellationToken).ConfigureAwait(false);
        }
    }

    private static string ResolveTurbineId(ISimulationSessionHost session, string? requested)
    {
        if (!string.IsNullOrWhiteSpace(requested))
        {
            return requested.Trim();
        }

        return session.CurrentSnapshot.TurbineFleet.Turbines.FirstOrDefault()?.TurbineId ?? "TUR-001";
    }

    private static string InferWeatherPreset(DemoScenarioAction action)
    {
        if ((action.PrecipitationMmph ?? 0) >= 18.0) return "FLOOD";
        if ((action.PrecipitationMmph ?? 0) >= 12.0) return "SEVERE_RAIN";
        if ((action.PrecipitationMmph ?? 0) >= 4.0) return "RAIN";
        if ((action.PrecipitationMmph ?? 0) > 0.0) return "LIGHT_RAIN";
        if ((action.WindSpeedMps ?? 0) >= 24.0) return "SEVERE_GALE";
        if ((action.WindSpeedMps ?? 0) >= 15.0) return "HIGH_WIND";
        if ((action.DustSmokeIndex ?? 0) >= 50.0) return "SMOKE_PLUME";
        if ((action.IcingSeverityPct ?? 0) >= 25.0) return "FREEZING_RAIN";
        return "CLEAR";
    }

    private static void SubmitChecked(ISimulationSessionHost session, CommandEnvelope cmd)
    {
        var result = session.SubmitCommand(cmd);
        if (!result.IsValid)
        {
            throw new InvalidOperationException($"Demo scenario command '{cmd.CommandType}' ({cmd.CommandId}) rejected: {result.RejectionReason}");
        }
    }
}
