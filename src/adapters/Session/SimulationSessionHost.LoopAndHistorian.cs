using System.Diagnostics;
using System.IO;
using System.Text.Json;
using System.Text.Json.Serialization;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Persistence;

namespace WindPark.Adapters.Session;

public sealed partial class SimulationSessionHost
{
    /// <summary>
    /// Strictly -debug-ui-only read-only inspector for hidden Chaos, equipment properties, and raw sensor health.
    /// Always returns null in production (when DebugUiEnabled is false).
    /// </summary>
    public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics()
    {
        if (!DebugUiEnabled)
        {
            return null;
        }

        var world = _orchestrator.CurrentState;
        var chaos = world.ChaosInternal;

        var rootCauses = (chaos.ActiveHiddenRootCauses ?? Array.Empty<ActiveHiddenRootCause>())
            .Select(static r => new DebugHiddenRootCauseRow(
                r.InstanceId,
                r.RuleId,
                r.TargetEntityId,
                r.RequiredWorkOrderSubsystem,
                r.SurfaceAlarmCode,
                Math.Round(r.IngressProgress, 3)))
            .ToList();

        var hiddenProps = (chaos.HiddenProperties ?? Array.Empty<HiddenPropertyRecord>())
            .Select(static p => new DebugHiddenPropertyRow(
                p.EntityId,
                p.PropertyKey,
                p.Kind.ToString(),
                p.Kind switch
                {
                    HiddenPropertyKind.BOOL_FLAG => p.BoolValue ? "TRUE" : "FALSE",
                    HiddenPropertyKind.HEALTH_PCT => $"{p.NumericValue:F1}%",
                    HiddenPropertyKind.COUNTDOWN_TIMER => $"{p.TicksRemaining} ticks",
                    HiddenPropertyKind.RATE_MODIFIER => $"{p.NumericValue:F2}x",
                    _ => $"{p.NumericValue:F2}"
                }))
            .ToList();

        var sensors = new List<DebugHiddenSensorRow>();
        foreach (var t in world.TurbineFleet.Turbines)
        {
            foreach (var s in t.Sensors ?? Array.Empty<SensorHealthRecord>())
            {
                sensors.Add(ToDebugSensorRow(s));
            }
        }
        foreach (var s in world.WeatherSite.SensorHealth ?? Array.Empty<SensorHealthRecord>())
        {
            sensors.Add(ToDebugSensorRow(s));
        }
        foreach (var s in world.PlantBessGrid.SensorHealth ?? Array.Empty<SensorHealthRecord>())
        {
            sensors.Add(ToDebugSensorRow(s));
        }

        var trackers = (chaos.EventTrackers ?? Array.Empty<EventRuntimeTracker>())
            .Select(static t => new DebugEventTrackerRow(
                t.EventId,
                t.ZoneScope,
                t.TriggerCount,
                (int)Math.Ceiling(t.CooldownTicksRemaining / 1440.0),
                t.LastTriggerSource ?? "-",
                t.Active))
            .ToList();

        var wrenchHistory = (chaos.WrenchHistory ?? Array.Empty<WrenchHistoryRecord>())
            .Select(static w => new DebugWrenchHistoryRow(
                w.WrenchId,
                w.TargetEntityId,
                w.TriggerCount,
                (int)Math.Ceiling(w.CooldownTicksRemaining / 1440.0),
                w.LastTriggeredTick))
            .ToList();

        return new DebugHiddenDiagnosticsSnapshot(
            Tick: world.Tick,
            DayNumber: world.WeatherSite.DayNumber,
            MinuteOfDay: world.WeatherSite.MinuteOfDay,
            CalmStreakTicks: chaos.CalmStreakTicks,
            CurrentStressScore: chaos.CurrentStressScore,
            MaxAllowedStressScore: chaos.MaxAllowedStressScore,
            CooldownTicksRemaining: chaos.CooldownTicksRemaining,
            PublicSentimentScore: Math.Round(chaos.PublicSentimentScore, 1),
            ActiveRootCauses: rootCauses,
            HiddenProperties: hiddenProps,
            HiddenSensors: sensors,
            EventTrackers: trackers,
            WrenchHistory: wrenchHistory);
    }

    /// <summary>
    /// Strictly -debug-ui-only one-click diagnostic dump export (.json) for bug reports &amp; troubleshooting.
    /// Always returns null when DebugUiEnabled is false.
    /// </summary>
    public string? ExportDebugDiagnosticDump(string? outputDirectory = null)
    {
        if (!DebugUiEnabled)
        {
            return null;
        }

        string dir = string.IsNullOrWhiteSpace(outputDirectory)
            ? Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "WindPark",
                "diagnostics")
            : outputDirectory;
        Directory.CreateDirectory(dir);

        var world = _orchestrator.CurrentState;
        string stamp = DateTimeOffset.UtcNow.ToString("yyyyMMdd-HHmmss");
        string filePath = Path.Combine(dir, $"windpark-diag-Day{world.WeatherSite.DayNumber}-T{world.Tick}-{stamp}.json");

        object dumpPayload;
        lock (_bufferLock)
        {
            EnsureEventProjectionsFreshLocked();
            dumpPayload = new
            {
                exportedAtUtc = DateTimeOffset.UtcNow.ToString("O"),
                mapId = MapId,
                mapTitle = MapTitle,
                masterSeed = _orchestrator.MasterSeed,
                tick = world.Tick,
                hiddenDiagnostics = GetDebugHiddenDiagnostics(),
                worldState = world,
                activeAlerts = _activeAlerts.ToList(),
                activeMessages = _activeMessages.ToList(),
                masterHistory = _cachedMasterHistory.Take(150).ToList(),
                userAlarmRules = _userAlarms.GetRules()
            };
        }

        File.WriteAllText(filePath, JsonSerializer.Serialize(dumpPayload, DebugDumpJsonOptions));
        return filePath;
    }

    private static readonly JsonSerializerOptions DebugDumpJsonOptions = new()
    {
        WriteIndented = true,
        Converters = { new JsonStringEnumConverter() }
    };

    private static DebugHiddenSensorRow ToDebugSensorRow(SensorHealthRecord s)
    {
        string fault = s.HardwareFaultActive
            ? "HARD FAULT"
            : (s.SoftGlitchActive
                ? "COMMS TIMEOUT"
                : (s.RebootTicksRemaining > 0
                    ? $"REBOOT ({s.RebootTicksRemaining}t)"
                    : (s.HealthPct <= SensorCatalog.DegradedHealthWarningPct ? "DEGRADED" : "NOMINAL")));

        return new DebugHiddenSensorRow(
            s.SensorId,
            s.HostEntityId,
            s.Category,
            s.DisplayName,
            Math.Round(s.HealthPct, 1),
            s.ExpectedLifespanDays,
            s.HighMechanicalStrain,
            fault);
    }

    /// <summary>
    /// Computes the real-time wall-clock delay between 1-minute simulation ticks.
    /// At 1x speed: 10,000 ms/tick -> 60 ticks (1 game hour) = 600,000 ms (10 real minutes).
    /// </summary>
    private Contracts.Presets.MapEconomyProfile ResolveMapEconomyProfile() =>
        _cachedEconomyProfile ??= Catalog.MapCatalogAdapter.ResolveEconomyProfileSafe(MapId);

    public static int GetTickIntervalMs(int speedMultiplier) =>
        speedMultiplier <= 0 ? 0 : Math.Max(50, BaseTickIntervalMsAt1x / speedMultiplier);

    private async Task RunLoopAsync(CancellationToken cancellationToken)
    {
        var tickIntervalWatch = new Stopwatch();
        bool waitingForNextTick = false;

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                int speed = _speedMultiplier;
                if (_isPaused || speed <= 0)
                {
                    if (tickIntervalWatch.IsRunning)
                    {
                        tickIntervalWatch.Stop();
                    }
                    // Event-driven wait: zero ThreadPool/TimerQueue wakeups while paused,
                    // waking instantaneously when SetPaused(false) or SetSpeedMultiplier(>0) signals.
                    await _pacingSignal.WaitAsync(cancellationToken).ConfigureAwait(false);
                    continue;
                }

                if (waitingForNextTick)
                {
                    if (!tickIntervalWatch.IsRunning)
                    {
                        tickIntervalWatch.Start();
                    }

                    int targetDelayMs = GetTickIntervalMs(speed);
                    long remainingMs = targetDelayMs - tickIntervalWatch.ElapsedMilliseconds;
                    if (remainingMs > 0)
                    {
                        int waitMs = (int)Math.Min(int.MaxValue, remainingMs);
                        await _pacingSignal.WaitAsync(waitMs, cancellationToken).ConfigureAwait(false);
                        continue;
                    }
                }

                long runEpoch = Volatile.Read(ref _pauseEpoch);
                var stepped = await StepOnceCoreAsync(runEpoch, cancellationToken).ConfigureAwait(false);
                if (stepped is null)
                {
                    continue;
                }

                waitingForNextTick = true;
                if (_isPaused || _speedMultiplier <= 0)
                {
                    tickIntervalWatch.Reset();
                }
                else
                {
                    tickIntervalWatch.Restart();
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
        }
    }

    /// <summary>
    /// Builds a typed OP_LOG Notice for commands that mutate physical simulation world state.
    /// Returns null for UI/dialog acknowledgment clicks, LOTO commands (logged once via authoritative
    /// engine LOTO-101/LOTO-104 notices), and hidden Chaos scenario/wrench debug triggers.
    /// </summary>
    private static EventEnvelope? TryBuildDispatchedCommandOpLogNotice(
        CommandEnvelope cmd,
        long tick,
        long sequence)
    {
        if (CommandMetadataCatalog.IsSessionInterceptedCommand(cmd.CommandType)
            || cmd.CommandType is CommandType.ENGAGE_TURBINE_LOTO
                or CommandType.REMOVE_TURBINE_LOTO
                or CommandType.ENGAGE_ELECTRICAL_LOTO
                or CommandType.REMOVE_ELECTRICAL_LOTO
                or CommandType.ACKNOWLEDGE_AUTHORITY_FINE
                or CommandType.ACKNOWLEDGE_CREW_RESIGNATION
                or CommandType.DEBUG_TRIGGER_EVENT
                or CommandType.DEBUG_TRIGGER_WRENCH)
        {
            return null;
        }

        EngineId safeEngine = cmd.TargetEngine == EngineId.CHAOS_ENGINE
            ? EngineId.PLANT_BESS_GRID
            : cmd.TargetEngine;
        string target = string.IsNullOrWhiteSpace(cmd.TargetEntityId) ? "PLANT-WIDE" : cmd.TargetEntityId.Trim();
        string eventId = $"oplog-{sequence}";
        NoticeActorKind actorKind = cmd.Issuer switch
        {
            CommandIssuer.PLAYER_OPERATOR => NoticeActorKind.OPERATOR,
            CommandIssuer.AUTOMATION_PPC => NoticeActorKind.PPC_AUTO,
            CommandIssuer.AUTOMATION_EMS => NoticeActorKind.FLEET_AUTOMATION,
            CommandIssuer.DEBUG_TOOLS => NoticeActorKind.DEBUG_TOOLS,
            _ => NoticeActorKind.SCADA_SYSTEM
        };

        switch (cmd.CommandType)
        {
            case CommandType.COMMAND_TURBINE_RESTART:
                return ScadaEventEmitter.SessionUi.EmitNtcUiCmdTurbineSpinUp(
                    safeEngine, eventId, tick, target, target, actorKind: actorKind);

            case CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK:
                return ScadaEventEmitter.SessionUi.EmitNtcUiCmdTurbineSpinDownPark(
                    safeEngine, eventId, tick, target, target, actorKind: actorKind);

            case CommandType.SET_TURBINE_DERATE_CAP:
                return ScadaEventEmitter.SessionUi.EmitNtcUiCmdTurbineDerateCap(
                    safeEngine,
                    eventId,
                    tick,
                    target,
                    target,
                    CommandPayloadKeys.ReadDerateCapPct(cmd.Payload) ?? "?",
                    actorKind: actorKind);

            case CommandType.ISOLATE_ELECTRICAL_ASSET:
            case CommandType.OPEN_ELECTRICAL_BREAKER:
                return ScadaEventEmitter.SessionUi.EmitNtcUiCmdBreakerIsolate(
                    safeEngine, eventId, tick, target, target, actorKind: actorKind);

            case CommandType.RESTORE_ELECTRICAL_ASSET:
            case CommandType.CLOSE_ELECTRICAL_BREAKER:
                return ScadaEventEmitter.SessionUi.EmitNtcUiCmdBreakerRestore(
                    safeEngine, eventId, tick, target, target, actorKind: actorKind);
        }

        var (tag, actionSummary) = DescribeStateMutatingCommand(cmd, target);
        return ScadaEventEmitter.SessionUi.EmitNtcUiCmdStateMutation(
            sourceEngine: safeEngine,
            eventId: eventId,
            tick: tick,
            targetEntityId: target,
            targetId: target,
            actionSummary: actionSummary,
            noticeTag: tag,
            noticePriority: NoticePriority.OP_LOG,
            actorKind: actorKind);
    }

    private static (NoticeTag Tag, string ActionSummary) DescribeStateMutatingCommand(CommandEnvelope cmd, string target)
    {
        return cmd.CommandType switch
        {
            CommandType.SET_PLANT_POSTURE => (
                NoticeTag.PLANT_STATE,
                $"Global posture ordered: {CommandPayloadKeys.ReadPosture(cmd.Payload) ?? "UNKNOWN"}."),
            CommandType.SET_BESS_PCS_MODE => (
                NoticeTag.COMMAND,
                $"BESS PCS operating mode ordered: {CommandPayloadKeys.ReadBessMode(cmd.Payload) ?? "UNKNOWN"}."),
            CommandType.SET_BESS_EMS_RULES => (
                NoticeTag.ADJUSTMENT,
                "BESS EMS arbitrage and thermal rules updated."),
            CommandType.SET_AUX_BLACK_START_SOURCE => (
                NoticeTag.COMMAND,
                $"Station auxiliary power source ordered: {CommandPayloadKeys.ReadAuxSource(cmd.Payload) ?? "UNKNOWN"}."),
            CommandType.SET_AUX_UNIT_MODE => (
                NoticeTag.COMMAND,
                $"Auxiliary unit mode updated ({(cmd.Payload.TryGetValue("mode", out var auxM) ? auxM : "UPDATED")})."),
            CommandType.SET_ATS_TRANSFER_MODE => (
                NoticeTag.COMMAND,
                $"ATS transfer mode set to {(cmd.Payload.TryGetValue("mode", out var atsM) ? atsM : "AUTO")}."),
            CommandType.START_SEQUENTIAL_RAMP_IN => (
                NoticeTag.COMMAND,
                "Sequential feeder and turbine ramp-in initiated."),
            CommandType.SET_MANUAL_POI_CAP => (
                NoticeTag.ADJUSTMENT,
                $"Manual POI export cap set to {CommandPayloadKeys.ReadManualPoiCapMw(cmd.Payload) ?? "CLEAR"} MW."),
            CommandType.SET_ECONOMIC_CURTAILMENT_RULE => (
                NoticeTag.ADJUSTMENT,
                "Economic curtailment price floor rule updated."),
            CommandType.SET_CURTAILMENT_MODE => (
                NoticeTag.ADJUSTMENT,
                "Site wildlife curtailment policy updated."),
            CommandType.ENFORCE_EXCLUSION_LOCKOUT => (
                NoticeTag.PLANT_STATE,
                "Site ice-throw exclusion zone posture updated."),
            CommandType.SET_TURBINE_PITCH_ALGORITHM => (
                NoticeTag.ADJUSTMENT,
                $"Blade pitch algorithm set to '{CommandPayloadKeys.ReadPitchAlgorithm(cmd.Payload) ?? "?"}'."),
            CommandType.SET_TURBINE_PITCH_MANUAL_FEATHER => (
                NoticeTag.COMMAND,
                "Manual blade feather setpoint updated."),
            CommandType.COMMAND_TURBINE_PITCH_EXERCISE => (
                NoticeTag.COMMAND,
                "Blade pitch actuator exercise cycle activated."),
            CommandType.SET_TURBINE_ROTOR_LOCK_PIN => (
                NoticeTag.COMMAND,
                "Mechanical rotor lock pin command issued."),
            CommandType.COMMAND_TURBINE_ROTOR_INDEX => (
                NoticeTag.COMMAND,
                "Rotor indexing turn command activated."),
            CommandType.SET_TURBINE_BLADE_HEATER_MODE => (
                NoticeTag.ADJUSTMENT,
                "Blade anti-ice heater mode updated."),
            CommandType.SET_TURBINE_HVAC_MODE => (
                NoticeTag.ADJUSTMENT,
                "Nacelle HVAC damper mode updated."),
            CommandType.SET_TURBINE_HVAC_COOLING_MODE => (
                NoticeTag.ADJUSTMENT,
                "Nacelle active chiller mode updated."),
            CommandType.SET_COOLING_LOOP_MODE => (
                NoticeTag.ADJUSTMENT,
                "Thermal cooling loop mode updated."),
            CommandType.SWITCH_COOLING_STANDBY_PUMP => (
                NoticeTag.COMMAND,
                "Standby cooling pump switchover activated."),
            CommandType.SET_TURBINE_HIGH_WIND_MODE => (
                NoticeTag.ADJUSTMENT,
                "High-wind ride-through mode updated."),
            CommandType.SET_TURBINE_REACTIVE_MODE => (
                NoticeTag.ADJUSTMENT,
                "Converter reactive power mode updated."),
            CommandType.SET_TURBINE_ENV_OVERRIDES => (
                NoticeTag.ADJUSTMENT,
                "Unit environmental control overrides updated."),
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS => (
                NoticeTag.AUTOMATION,
                "Fleet automation program configuration updated."),
            CommandType.SET_TURBINE_REMOTE_CONTROL => (
                NoticeTag.AUTOMATION,
                "Unit remote/local control authority updated."),
            CommandType.COMMAND_YAW_UNTWIST => (
                NoticeTag.COMMAND,
                "Nacelle yaw cable untwist cycle activated."),
            CommandType.SET_WAKE_STEERING_OFFSET => (
                NoticeTag.ADJUSTMENT,
                "Wake-steering yaw offset setpoint updated."),
            CommandType.DISPATCH_EMERGENCY_SERVICE => (
                NoticeTag.PLANT_STATE,
                $"Emergency Services ({(cmd.Payload.TryGetValue("emergencyAgency", out var ag) ? ag : "911")} / {(cmd.Payload.TryGetValue("emergencyRole", out var rl) ? rl : "UNIT")}) dispatched."),
            CommandType.REBOOT_TURBINE_CONTROLLER => (
                NoticeTag.COMMAND,
                "Local PLC controller reboot activated."),
            CommandType.REBOOT_OT_CONTROLLER => (
                NoticeTag.COMMAND,
                $"Tier-3 controller reboot activated on {(cmd.Payload.TryGetValue("controllerModuleId", out var rbc) ? rbc : target)}."),
            CommandType.RUN_CONTROLLER_DIAGNOSTIC => (
                NoticeTag.COMMAND,
                $"PLC self-test diagnostic activated on {(cmd.Payload.TryGetValue("controllerModuleId", out var dgc) ? dgc : target)}."),
            CommandType.FORCE_POLL_RTU => (
                NoticeTag.COMMAND,
                $"RTU force poll and buffer flush activated on {(cmd.Payload.TryGetValue("controllerModuleId", out var prc) ? prc : target)}."),
            CommandType.RESET_IED_86_LOCKOUT => (
                NoticeTag.COMMAND,
                $"ANSI 86 lockout reset ordered on {(cmd.Payload.TryGetValue("controllerModuleId", out var r86) ? r86 : target)}."),
            CommandType.SET_PIDS_ZONE_BYPASS => (
                NoticeTag.COMMAND,
                $"PIDS zone bypass={(cmd.Payload.TryGetValue("bypassed", out var pbp) ? pbp : "?")} set on {(cmd.Payload.TryGetValue("controllerModuleId", out var pidsc) ? pidsc : target)}."),
            CommandType.SET_PACS_ACCESS_CONTROL => (
                NoticeTag.COMMAND,
                $"PACS access control '{(cmd.Payload.TryGetValue("action", out var pact) ? pact : "UPDATE")}' issued on {(cmd.Payload.TryGetValue("controllerModuleId", out var pacsc) ? pacsc : target)}."),
            CommandType.SET_OT_IDS_ISOLATION => (
                NoticeTag.COMMAND,
                $"OT-IDS segment isolation={(cmd.Payload.TryGetValue("isolated", out var idsi) ? idsi : "?")} set on {(cmd.Payload.TryGetValue("controllerModuleId", out var idsc) ? idsc : target)}."),
            CommandType.EMERGENCY_STOP_TURBINE => (
                NoticeTag.PLANT_STATE,
                "Unit Emergency Stop activated."),
            CommandType.ARM_TURBINE_EMERGENCY => (
                NoticeTag.PLANT_STATE,
                "Unit Emergency SYS ARM ordered."),
            CommandType.PLANT_EMERGENCY_STOP => (
                NoticeTag.PLANT_STATE,
                "Plant Emergency Shutdown activated."),
            CommandType.RESET_PLANT_EMERGENCY => (
                NoticeTag.PLANT_STATE,
                "Plant Emergency SYS ARM ordered."),
            CommandType.CREATE_WORK_ORDER => (
                NoticeTag.WORK_ORDER,
                $"Work order submitted ({(cmd.Payload.TryGetValue("workType", out var wt) ? wt : "WORK")}, {(cmd.Payload.TryGetValue("targetSubsystem", out var sub) ? sub : "UNIT")}, {(cmd.Payload.TryGetValue("schedulingMode", out var sm) ? sm : "PLANNED")})."),
            CommandType.BOOK_INSPECTION_SERVICE => (
                NoticeTag.WORK_ORDER,
                $"Field inspection booked ({(cmd.Payload.TryGetValue("targetSubsystem", out var isub) ? isub : "NACELLE")})."),
            CommandType.UPDATE_WORK_ORDER_PRIORITY => (
                NoticeTag.WORK_ORDER,
                $"Work order {(cmd.Payload.TryGetValue("workOrderId", out var uwo) ? uwo : target)} priority updated to {(cmd.Payload.TryGetValue("dispatchPriority", out var upri) ? upri : "?")}."),
            CommandType.UPDATE_WORK_ORDER_METADATA => (
                NoticeTag.WORK_ORDER,
                $"Work order {(cmd.Payload.TryGetValue("workOrderId", out var mwo) ? mwo : target)} ticket details updated."),
            CommandType.EXPEDITE_WORK_ORDER => (
                NoticeTag.WORK_ORDER,
                $"Work order {(cmd.Payload.TryGetValue("workOrderId", out var ewo) ? ewo : target)} expedited."),
            CommandType.APPROVE_WORK_ORDER => (
                NoticeTag.WORK_ORDER,
                $"Work order {(cmd.Payload.TryGetValue("workOrderId", out var awo) ? awo : target)} approved and dispatched."),
            CommandType.CANCEL_WORK_ORDER => (
                NoticeTag.WORK_ORDER,
                $"Work order {(cmd.Payload.TryGetValue("workOrderId", out var cwo) ? cwo : target)} cancelled."),
            CommandType.REBOOT_SENSOR => (
                NoticeTag.COMMAND,
                $"Remote SCADA reboot activated on sensor {(cmd.Payload.TryGetValue("sensorId", out var rsid) ? rsid : target)}."),
            CommandType.HIRE_PLANT_CREW => (
                NoticeTag.WORK_ORDER,
                "Additional on-site plant crew hire ordered."),
            CommandType.POST_OPEN_POSITION => (
                NoticeTag.WORK_ORDER,
                $"Open position posted for {(cmd.Payload.TryGetValue("targetTier", out var pt) && CrewExperiencePolicy.TryParseTier(pt, out var parsedTier) ? CrewExperiencePolicy.GetDisplayTitle(parsedTier) : "Plant Field Crew")}."),
            CommandType.CANCEL_OPEN_POSITION => (
                NoticeTag.WORK_ORDER,
                $"Open position posting {(cmd.Payload.TryGetValue("postingId", out var pid) ? pid : target)} cancelled."),
            CommandType.DISMISS_PLANT_CREW => (
                NoticeTag.WORK_ORDER,
                "Idle on-site plant crew dismissal ordered."),
            CommandType.ORDER_CREW_REST => (
                NoticeTag.WORK_ORDER,
                "Mandatory 24-hour crew rest ordered."),
            CommandType.RENAME_PLANT_CREW => (
                NoticeTag.WORK_ORDER,
                "Plant crew callsign updated."),
            CommandType.RENAME_TURBINE => (
                NoticeTag.SYSTEM,
                "Turbine display alias updated."),
            CommandType.ORDER_NEW_TURBINE or CommandType.ORDER_TURBINE_REPOWER or CommandType.ORDER_TURBINE_RETROFIT
                or CommandType.ORDER_TURBINE_BEARING_REPLACEMENT or CommandType.ORDER_SUBSTATION_UPGRADE
                or CommandType.ORDER_NEW_BESS_RACK or CommandType.ORDER_BESS_RACK_REPOWER
                or CommandType.ORDER_PLANT_UPGRADE or CommandType.EXPAND_BESS_BLOCK => (
                NoticeTag.CONSTRUCTION,
                $"Capital project order submitted ({cmd.CommandType})."),
            CommandType.ACCEPT_CONTRACT => (
                NoticeTag.PLANT_STATE,
                "Power delivery contract accepted."),
            CommandType.ABANDON_CONTRACT => (
                NoticeTag.PLANT_STATE,
                "Power delivery contract terminated."),
            CommandType.DEBUG_SET_WEATHER => (
                NoticeTag.ADJUSTMENT,
                $"[DEBUG] Weather preset '{(cmd.Payload.TryGetValue("preset", out var wx) ? wx : "?")}' activated."),
            CommandType.DEBUG_SET_WIND_STYLE => (
                NoticeTag.ADJUSTMENT,
                $"[DEBUG] Wind regime override '{(cmd.Payload.TryGetValue("style", out var ws) ? ws : "?")}' activated."),
            CommandType.DEBUG_INJECT_TURBINE_FAULT => (
                NoticeTag.ADJUSTMENT,
                $"[DEBUG] Fault '{(cmd.Payload.TryGetValue("faultType", out var ft) ? ft : "?")}' injected."),
            CommandType.DEBUG_CLEAR_TURBINE_FAULTS => (
                NoticeTag.ADJUSTMENT,
                "[DEBUG] Unit faults cleared and nominal state restored."),
            CommandType.DEBUG_SET_SENSOR_STATE => (
                NoticeTag.ADJUSTMENT,
                $"[DEBUG] Sensor '{(cmd.Payload.TryGetValue("sensorId", out var dsid) ? dsid : target)}' override: {(cmd.Payload.TryGetValue("action", out var dsact) ? dsact : "?")}."),
            CommandType.DEBUG_SET_CONTROLLER_STATE => (
                NoticeTag.ADJUSTMENT,
                $"[DEBUG] Controller '{(cmd.Payload.TryGetValue("controllerModuleId", out var dcid) ? dcid : target)}' override: {(cmd.Payload.TryGetValue("action", out var dcact) ? dcact : "?")}."),
            CommandType.DEBUG_WORKFORCE_OVERRIDE => (
                NoticeTag.ADJUSTMENT,
                $"[DEBUG] Workforce override: {(cmd.Payload.TryGetValue("action", out var wfAct) ? wfAct : "?")}."),
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE => (
                NoticeTag.ADJUSTMENT,
                $"[DEBUG] Grid/economy override: {(cmd.Payload.TryGetValue("action", out var geAct) ? geAct : "?")}."),
            CommandType.DEBUG_SECURITY_OVERRIDE => (
                NoticeTag.ADJUSTMENT,
                $"[DEBUG] Security override: {(cmd.Payload.TryGetValue("action", out var secAct) ? secAct : "?")}."),
            _ => (
                NoticeTag.COMMAND,
                $"Command {cmd.CommandType} activated.")
        };
    }

    private bool TryAutoResetCustomInspectionTrackersLocked(
        IReadOnlyList<EventEnvelope> emittedEvents,
        IReadOnlyList<WorkOrderRecord>? currentOrders,
        int currentDay)
    {
        var orders = currentOrders ?? Array.Empty<WorkOrderRecord>();
        if (_customInspectionTrackers.Count == 0)
        {
            // Still record completed master order IDs so they won't trigger if a tracker is added later.
            foreach (var order in orders)
            {
                if (order.IsMasterWorkOrder && order.Status == WorkOrderStatus.COMPLETED)
                {
                    _processedCompletedMasterOrderIds.Add(order.WorkOrderId);
                }
            }
            return false;
        }

        bool anyReset = false;
        int day = Math.Max(1, currentDay);

        foreach (var ev in emittedEvents)
        {
            if (!string.Equals(ev.EventType, "WORK_ORDER_COMPLETED", StringComparison.Ordinal))
            {
                continue;
            }

            if (ev.Metadata is null || !ev.Metadata.TryGetValue("templateId", out var completedTpl) || string.IsNullOrWhiteSpace(completedTpl))
            {
                continue;
            }

            string targetLoc = string.IsNullOrWhiteSpace(ev.TargetEntityId) ? "SITE-WIDE" : ev.TargetEntityId.Trim();
            for (int i = 0; i < _customInspectionTrackers.Count; i++)
            {
                var tracker = _customInspectionTrackers[i];
                if (string.IsNullOrWhiteSpace(tracker.LinkedTemplateId))
                {
                    continue;
                }

                if (!string.Equals(tracker.LinkedTemplateId, completedTpl, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                bool locMatch = string.Equals(tracker.LocationId, targetLoc, StringComparison.OrdinalIgnoreCase)
                    || (string.Equals(tracker.LocationId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase)
                        && (string.Equals(targetLoc, "SITE-WIDE", StringComparison.OrdinalIgnoreCase)
                            || string.Equals(targetLoc, "PLANT-WIDE", StringComparison.OrdinalIgnoreCase)));
                if (locMatch && tracker.LastCompletedDay != day)
                {
                    _customInspectionTrackers[i] = tracker with { LastCompletedDay = day };
                    anyReset = true;
                }
            }
        }

        foreach (var order in orders)
        {
            if (!order.IsMasterWorkOrder || order.Status != WorkOrderStatus.COMPLETED)
            {
                continue;
            }

            if (!_processedCompletedMasterOrderIds.Add(order.WorkOrderId))
            {
                continue;
            }

            if (string.IsNullOrWhiteSpace(order.TemplateId))
            {
                continue;
            }

            for (int i = 0; i < _customInspectionTrackers.Count; i++)
            {
                var tracker = _customInspectionTrackers[i];
                if (string.IsNullOrWhiteSpace(tracker.LinkedTemplateId))
                {
                    continue;
                }

                if (string.Equals(tracker.LocationId, "SITE-WIDE", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(tracker.LinkedTemplateId, order.TemplateId, StringComparison.OrdinalIgnoreCase)
                    && tracker.LastCompletedDay != day)
                {
                    _customInspectionTrackers[i] = tracker with { LastCompletedDay = day };
                    anyReset = true;
                }
            }
        }

        return anyReset;
    }

    private void BuildDeterministicPreStudyWindBuffersLocked(SimulationWorldState world, ulong masterSeed)
    {
        _preStudyWindHourly.Clear();
        _preStudyWind15Min.Clear();
        _preStudyWind1Min.Clear();

        var env = Catalog.MapCatalogAdapter.TryGetMapPreset(MapId)?.EnvironmentProfile
            ?? Contracts.Presets.MapEnvironmentProfile.DefaultTemperatePlains;

        double meanWind = Math.Clamp(env.MeanWindSpeedMps, 4.0, 18.0);
        double turb = Math.Clamp(env.TurbulenceIntensityRatio, 0.06, 0.28);
        double initialWind = double.IsFinite(world.WeatherSite.FreeStreamWindSpeedMps) && world.WeatherSite.FreeStreamWindSpeedMps >= 0.0
            ? world.WeatherSite.FreeStreamWindSpeedMps
            : meanWind;

        // Deterministic FNV-1a hash of MapId mixed with world masterSeed (never touches engine RNGs or wall clock).
        ulong hash = 14695981039346656037UL;
        string key = MapId ?? "default";
        for (int i = 0; i < key.Length; i++)
        {
            hash ^= char.ToLowerInvariant(key[i]);
            hash *= 1099511628211UL;
        }
        ulong rngState = hash ^ (masterSeed * 0x9E3779B97F4A7C15UL) ^ 0x517CC1B727220A95UL;

        double NextUnit()
        {
            rngState += 0x9E3779B97F4A7C15UL;
            ulong z = rngState;
            z = (z ^ (z >> 30)) * 0xBF58476D1CE4E5B9UL;
            z = (z ^ (z >> 27)) * 0x94D049BB133111EBUL;
            z ^= z >> 31;
            return (z >> 11) * (1.0 / (1UL << 53));
        }

        double NextSigned() => (NextUnit() * 2.0) - 1.0;

        // 1. 720 hourly pre-Day-1 wind-study samples (Tick = -43200 .. -60).
        double synopticWave = 0.0;
        double phaseOffset = NextUnit() * (2.0 * Math.PI);
        double frontPeriodHours = 72.0 + (NextUnit() * 36.0);
        double anchorWind = initialWind;
        int startMinuteOfDay = world.WeatherSite.MinuteOfDay;
        double[] hourlyWind = new double[MaxHistorianHourlySamples];

        for (int i = 0; i < MaxHistorianHourlySamples; i++)
        {
            int hoursBeforeZero = MaxHistorianHourlySamples - i; // 720 down to 1
            long tick = -hoursBeforeZero * 60L;
            double hourOfDay = (((startMinuteOfDay - (hoursBeforeZero * 60)) % 1440) + 1440) % 1440 / 60.0;

            double diurnal = (1.45 * Math.Cos((hourOfDay - 17.5) * (2.0 * Math.PI / 24.0)))
                + (0.35 * Math.Cos((hourOfDay - 9.5) * (4.0 * Math.PI / 24.0)));
            double front = (3.1 + (turb * 10.0)) * Math.Sin(((i * 2.0 * Math.PI) / frontPeriodHours) + phaseOffset);
            synopticWave = (synopticWave * 0.86) + (NextSigned() * (1.2 + (turb * 6.5)));
            double w = meanWind + diurnal + front + synopticWave;

            // Blend the last 6 hours smoothly into the live Tick 0 wind speed.
            if (hoursBeforeZero <= 6)
            {
                double t = (7.0 - hoursBeforeZero) / 7.0;
                w = (w * (1.0 - t)) + (anchorWind * t);
            }

            w = Math.Round(Math.Clamp(w, 0.6, 28.5), 2);
            hourlyWind[i] = w;
            _preStudyWindHourly.Add(new HistorianSample(
                Tick: tick,
                FreeStreamWindSpeedMps: w,
                PrecipitationMmph: 0.0,
                PoiExportMw: 0.0,
                CashBalanceUsd: 0.0));
        }

        // 2. 96 15-min samples spanning the last 24 study hours (Tick = -1440 .. -15).
        int hStart24 = MaxHistorianHourlySamples - 24;
        for (int i = 0; i < MaxHistorian15MinSamples; i++)
        {
            int minsBeforeZero = (MaxHistorian15MinSamples - i) * 15;
            long tick = -minsBeforeZero;
            double fracHour = i / 4.0;
            int idx0 = Math.Clamp(hStart24 + (int)Math.Floor(fracHour), 0, MaxHistorianHourlySamples - 1);
            int idx1 = Math.Clamp(idx0 + 1, 0, MaxHistorianHourlySamples - 1);
            double alpha = fracHour - Math.Floor(fracHour);
            double w = (hourlyWind[idx0] * (1.0 - alpha)) + (hourlyWind[idx1] * alpha);
            w += NextSigned() * (0.28 + (turb * 1.8));
            if (minsBeforeZero <= 90)
            {
                double t = (105.0 - minsBeforeZero) / 105.0;
                w = (w * (1.0 - t)) + (anchorWind * t);
            }

            w = Math.Round(Math.Clamp(w, 0.6, 28.5), 2);
            _preStudyWind15Min.Add(new HistorianSample(
                Tick: tick,
                FreeStreamWindSpeedMps: w,
                PrecipitationMmph: 0.0,
                PoiExportMw: 0.0,
                CashBalanceUsd: 0.0));
        }

        // 3. 120 1-min samples spanning the last 2 study hours (Tick = -120 .. -1).
        double start2h = _preStudyWind15Min.Count >= 8 ? _preStudyWind15Min[^8].FreeStreamWindSpeedMps : anchorWind;
        double fineWalk = 0.0;
        for (int i = 0; i < MaxHistorianSamples; i++)
        {
            int minsBeforeZero = MaxHistorianSamples - i;
            long tick = -minsBeforeZero;
            double progress = (i + 1.0) / (MaxHistorianSamples + 1.0);
            double baseLine = (start2h * (1.0 - progress)) + (anchorWind * progress);
            fineWalk = (fineWalk * 0.82) + (NextSigned() * (0.12 + (turb * 0.85)));
            double fade = 1.0 - Math.Pow(progress, 3.0);
            double w = Math.Round(Math.Clamp(baseLine + (fineWalk * fade), 0.6, 28.5), 2);
            _preStudyWind1Min.Add(new HistorianSample(
                Tick: tick,
                FreeStreamWindSpeedMps: w,
                PrecipitationMmph: 0.0,
                PoiExportMw: 0.0,
                CashBalanceUsd: 0.0));
        }
    }

    private void RecordHistorianSampleLocked(
        SimulationWorldState world,
        double ledgerCashBalance,
        bool isInitialBaseline = false)
    {
        var wx = world.WeatherSite;
        var plant = world.PlantBessGrid;
        double totalGenMw = world.TurbineFleet.Turbines.Sum(static t => t.ActivePowerMw);
        bool hasBess = plant.BessCapacityMwh > 0.01 && plant.BessRatedPowerMw > 0.01;
        double bessPowerMw = hasBess
            ? Math.Clamp((plant.PoiExportMw - plant.PoiImportMw) - totalGenMw, -plant.BessRatedPowerMw, plant.BessRatedPowerMw)
            : 0.0;

        double deltaCurtMwh = isInitialBaseline
            ? 0.0
            : Math.Max(0.0, plant.LostMwhByCurtailment - _lastLostMwhByCurtailment);
        _lastLostMwhByCurtailment = plant.LostMwhByCurtailment;
        double minsPerTick = Math.Max(1.0, _orchestrator.SimulatedMinutesPerTick);
        double curtailedMw = Math.Round(deltaCurtMwh * (60.0 / minsPerTick), 2);
        double netHourlyCashflowUsd = Math.Round((plant.TickRevenueUsd - plant.TickOpexUsd) * (60.0 / minsPerTick), 2);

        var sample = new HistorianSample(
            Tick: world.Tick,
            FreeStreamWindSpeedMps: Math.Round(wx.FreeStreamWindSpeedMps, 2),
            PrecipitationMmph: Math.Round(wx.PrecipitationMmph, 2),
            PoiExportMw: Math.Round(plant.PoiExportMw, 2),
            CashBalanceUsd: Math.Round(ledgerCashBalance, 2),
            TotalGenerationMw: Math.Round(totalGenMw, 2),
            GridDemandMw: Math.Round(plant.GridDemandMw, 2),
            SpotPriceUsdPerMwh: Math.Round(plant.SpotPriceUsdPerMwh, 2),
            BessPowerMw: Math.Round(bessPowerMw, 2),
            BessSocPct: Math.Round(plant.BessSocPct, 1),
            CurtailedMw: curtailedMw,
            EffectivePoiCeilingMw: Math.Round(plant.EffectivePoiCapMw, 2),
            NetHourlyCashflowUsd: netHourlyCashflowUsd);

        _historian.Add(sample);
        if (_historian.Count > MaxHistorianSamples)
        {
            _historian.RemoveAt(0);
        }

        if (!isInitialBaseline && world.Tick > 0)
        {
            if (world.Tick % 15 == 0)
            {
                _historian15Min.Add(AverageTailSamples(_historian, 15));
                if (_historian15Min.Count > MaxHistorian15MinSamples)
                {
                    _historian15Min.RemoveAt(0);
                }
            }

            if (world.Tick % 60 == 0)
            {
                _historianHourly.Add(AverageTailSamples(_historian, 60));
                if (_historianHourly.Count > MaxHistorianHourlySamples)
                {
                    _historianHourly.RemoveAt(0);
                }
            }
        }
    }

    private static HistorianSample AverageTailSamples(IReadOnlyList<HistorianSample> source, int windowSize)
    {
        int count = Math.Min(windowSize, source.Count);
        int start = source.Count - count;
        var latest = source[^1];
        double wind = 0, precip = 0, poi = 0, gen = 0, dem = 0, price = 0, bessP = 0, soc = 0, curt = 0, cap = 0, net = 0;
        for (int i = start; i < source.Count; i++)
        {
            var s = source[i];
            wind += s.FreeStreamWindSpeedMps;
            precip += s.PrecipitationMmph;
            poi += s.PoiExportMw;
            gen += s.TotalGenerationMw;
            dem += s.GridDemandMw;
            price += s.SpotPriceUsdPerMwh;
            bessP += s.BessPowerMw;
            soc += s.BessSocPct;
            curt += s.CurtailedMw;
            cap += s.EffectivePoiCeilingMw;
            net += s.NetHourlyCashflowUsd;
        }

        double inv = 1.0 / Math.Max(1, count);
        return new HistorianSample(
            Tick: latest.Tick,
            FreeStreamWindSpeedMps: Math.Round(wind * inv, 2),
            PrecipitationMmph: Math.Round(precip * inv, 2),
            PoiExportMw: Math.Round(poi * inv, 2),
            CashBalanceUsd: latest.CashBalanceUsd,
            TotalGenerationMw: Math.Round(gen * inv, 2),
            GridDemandMw: Math.Round(dem * inv, 2),
            SpotPriceUsdPerMwh: Math.Round(price * inv, 2),
            BessPowerMw: Math.Round(bessP * inv, 2),
            BessSocPct: Math.Round(soc * inv, 1),
            CurtailedMw: Math.Round(curt * inv, 2),
            EffectivePoiCeilingMw: Math.Round(cap * inv, 2),
            NetHourlyCashflowUsd: Math.Round(net * inv, 2));
    }

    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        _perfGaugeRegistration?.Dispose();
        _perfGaugeRegistration = null;
        _actionButtons.Dispose();
        await _loopCts.CancelAsync().ConfigureAwait(false);
        if (_backgroundLoopTask is not null)
        {
            try
            {
                await _backgroundLoopTask.ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                // Clean shutdown.
            }
        }

        // Automatic save on clean session exit when Autosave-on-Exit is enabled!
        if (_autosaveOnExit && _saveRepository is not null && _activeSaveSlotId is not null)
        {
            await _stepLock.WaitAsync().ConfigureAwait(false);
            try
            {
                SaveNowCore(_activeSaveSlotId);
            }
            catch (Exception ex)
            {
                DiagnosticLogger.Default.LogWarning("AUTOSAVE", $"Autosave-on-exit to '{_activeSaveSlotId}' failed: {ex.Message}");
            }
            finally
            {
                _stepLock.Release();
            }
        }

        _loopCts.Dispose();
        _pacingSignal.Dispose();
        _stepLock.Dispose();
        await _orchestrator.DisposeAsync().ConfigureAwait(false);
    }
}
