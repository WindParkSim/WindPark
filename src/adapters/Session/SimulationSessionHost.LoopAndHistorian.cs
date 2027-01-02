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

        return cmd.CommandType switch
        {
            // Parameterized setting / value commands
            CommandType.SET_PLANT_POSTURE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdValueSet(
                safeEngine, eventId, tick, target, target, "op_set.posture",
                CommandPayloadKeys.ReadPosture(cmd.Payload) ?? "UNKNOWN",
                noticeTag: NoticeTag.PLANT_STATE, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_BESS_PCS_MODE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdValueSet(
                safeEngine, eventId, tick, target, target, "op_set.bess_pcs_mode",
                CommandPayloadKeys.ReadBessMode(cmd.Payload) ?? "UNKNOWN",
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_AUX_BLACK_START_SOURCE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdValueSet(
                safeEngine, eventId, tick, target, target, "op_set.aux_source",
                CommandPayloadKeys.ReadAuxSource(cmd.Payload) ?? "UNKNOWN",
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_AUX_UNIT_MODE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdValueSet(
                safeEngine, eventId, tick, target, target, "op_set.aux_unit_mode",
                cmd.Payload.TryGetValue("mode", out var auxM) ? auxM : "UPDATED",
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_ATS_TRANSFER_MODE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdValueSet(
                safeEngine, eventId, tick, target, target, "op_set.ats_mode",
                cmd.Payload.TryGetValue("mode", out var atsM) ? atsM : "AUTO",
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_MANUAL_POI_CAP => ScadaEventEmitter.SessionUi.EmitNtcUiCmdValueSet(
                safeEngine, eventId, tick, target, target, "op_set.poi_cap",
                CommandPayloadKeys.ReadManualPoiCapMw(cmd.Payload) ?? "CLEAR",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_TURBINE_PITCH_ALGORITHM => ScadaEventEmitter.SessionUi.EmitNtcUiCmdValueSet(
                safeEngine, eventId, tick, target, target, "op_set.pitch_algo",
                CommandPayloadKeys.ReadPitchAlgorithm(cmd.Payload) ?? "?",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.POST_OPEN_POSITION => ScadaEventEmitter.SessionUi.EmitNtcUiCmdValueSet(
                safeEngine, eventId, tick, target, target, "op_set.open_pos",
                cmd.Payload.TryGetValue("targetTier", out var pt) && CrewExperiencePolicy.TryParseTier(pt, out var parsedTier)
                    ? CrewExperiencePolicy.GetDisplayTitle(parsedTier)
                    : "Plant Field Crew",
                noticeTag: NoticeTag.WORK_ORDER, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.ORDER_NEW_TURBINE or CommandType.ORDER_TURBINE_REPOWER or CommandType.ORDER_TURBINE_RETROFIT
                or CommandType.ORDER_TURBINE_BEARING_REPLACEMENT or CommandType.ORDER_SUBSTATION_UPGRADE
                or CommandType.ORDER_NEW_BESS_RACK or CommandType.ORDER_BESS_RACK_REPOWER
                or CommandType.ORDER_PLANT_UPGRADE or CommandType.EXPAND_BESS_BLOCK => ScadaEventEmitter.SessionUi.EmitNtcUiCmdValueSet(
                safeEngine, eventId, tick, target, target, "op_set.capital_order",
                cmd.CommandType.ToString(),
                noticeTag: NoticeTag.CONSTRUCTION, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),

            // Static-text commands (localized via session-ui.json localeTerms)
            CommandType.SET_BESS_EMS_RULES => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.bess_ems_rules",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.START_SEQUENTIAL_RAMP_IN => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.seq_ramp_in",
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_ECONOMIC_CURTAILMENT_RULE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.econ_curtail_rule",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_CURTAILMENT_MODE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.wildlife_policy",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.ENFORCE_EXCLUSION_LOCKOUT => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.ice_exclusion",
                noticeTag: NoticeTag.PLANT_STATE, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_TURBINE_PITCH_MANUAL_FEATHER => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.pitch_manual_feather",
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.COMMAND_TURBINE_PITCH_EXERCISE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.pitch_exercise",
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_TURBINE_ROTOR_LOCK_PIN => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.rotor_lock_pin",
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.COMMAND_TURBINE_ROTOR_INDEX => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.rotor_index",
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_TURBINE_BLADE_HEATER_MODE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.blade_heater_mode",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_TURBINE_HVAC_MODE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.hvac_mode",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_TURBINE_HVAC_COOLING_MODE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.hvac_cooling_mode",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_COOLING_LOOP_MODE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.cooling_loop_mode",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SWITCH_COOLING_STANDBY_PUMP => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.standby_pump_switch",
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_TURBINE_HIGH_WIND_MODE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.high_wind_mode",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_TURBINE_REACTIVE_MODE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.reactive_mode",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_TURBINE_ENV_OVERRIDES => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.env_overrides",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.fleet_auto_programs",
                noticeTag: NoticeTag.AUTOMATION, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_TURBINE_REMOTE_CONTROL => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.remote_control",
                noticeTag: NoticeTag.AUTOMATION, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.COMMAND_YAW_UNTWIST => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.yaw_untwist",
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.SET_WAKE_STEERING_OFFSET => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.wake_steering",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.REBOOT_TURBINE_CONTROLLER => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.plc_reboot",
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.EMERGENCY_STOP_TURBINE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.unit_estop",
                noticeTag: NoticeTag.PLANT_STATE, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.ARM_TURBINE_EMERGENCY => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.unit_sys_arm",
                noticeTag: NoticeTag.PLANT_STATE, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.PLANT_EMERGENCY_STOP => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.plant_estop",
                noticeTag: NoticeTag.PLANT_STATE, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.RESET_PLANT_EMERGENCY => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.plant_sys_arm",
                noticeTag: NoticeTag.PLANT_STATE, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.HIRE_PLANT_CREW => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.hire_crew",
                noticeTag: NoticeTag.WORK_ORDER, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.DISMISS_PLANT_CREW => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.dismiss_crew",
                noticeTag: NoticeTag.WORK_ORDER, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.ORDER_CREW_REST => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.crew_rest",
                noticeTag: NoticeTag.WORK_ORDER, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.RENAME_PLANT_CREW => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.rename_crew",
                noticeTag: NoticeTag.WORK_ORDER, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.RENAME_TURBINE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.rename_turbine",
                noticeTag: NoticeTag.SYSTEM, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.ACCEPT_CONTRACT => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.accept_contract",
                noticeTag: NoticeTag.PLANT_STATE, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.ABANDON_CONTRACT => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.abandon_contract",
                noticeTag: NoticeTag.PLANT_STATE, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),
            CommandType.DEBUG_CLEAR_TURBINE_FAULTS => ScadaEventEmitter.SessionUi.EmitNtcUiCmdSimpleAction(
                safeEngine, eventId, tick, target, target, "op_cmd.debug_clear_faults",
                noticeTag: NoticeTag.ADJUSTMENT, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind),

            // Controller & sensor commands
            CommandType.REBOOT_OT_CONTROLLER => ScadaEventEmitter.SessionUi.EmitNtcUiCmdCtrlAction(
                safeEngine, eventId, tick, target, target, "op_ctrl.reboot",
                cmd.Payload.TryGetValue("controllerModuleId", out var rbc) ? rbc : target,
                actorKind: actorKind),
            CommandType.RUN_CONTROLLER_DIAGNOSTIC => ScadaEventEmitter.SessionUi.EmitNtcUiCmdCtrlAction(
                safeEngine, eventId, tick, target, target, "op_ctrl.diag",
                cmd.Payload.TryGetValue("controllerModuleId", out var dgc) ? dgc : target,
                actorKind: actorKind),
            CommandType.FORCE_POLL_RTU => ScadaEventEmitter.SessionUi.EmitNtcUiCmdCtrlAction(
                safeEngine, eventId, tick, target, target, "op_ctrl.poll",
                cmd.Payload.TryGetValue("controllerModuleId", out var prc) ? prc : target,
                actorKind: actorKind),
            CommandType.RESET_IED_86_LOCKOUT => ScadaEventEmitter.SessionUi.EmitNtcUiCmdCtrlAction(
                safeEngine, eventId, tick, target, target, "op_ctrl.reset_86",
                cmd.Payload.TryGetValue("controllerModuleId", out var r86) ? r86 : target,
                actorKind: actorKind),
            CommandType.REBOOT_SENSOR => ScadaEventEmitter.SessionUi.EmitNtcUiCmdCtrlAction(
                safeEngine, eventId, tick, target, target, "op_ctrl.reboot_sensor",
                cmd.Payload.TryGetValue("sensorId", out var rsid) ? rsid : target,
                actorKind: actorKind),
            CommandType.SET_PIDS_ZONE_BYPASS => ScadaEventEmitter.SessionUi.EmitNtcUiCmdCtrlParam(
                safeEngine, eventId, tick, target, target, "op_ctrl_p.pids_bypass",
                cmd.Payload.TryGetValue("bypassed", out var pbp) ? pbp : "?",
                cmd.Payload.TryGetValue("controllerModuleId", out var pidsc) ? pidsc : target,
                actorKind: actorKind),
            CommandType.SET_PACS_ACCESS_CONTROL => ScadaEventEmitter.SessionUi.EmitNtcUiCmdCtrlParam(
                safeEngine, eventId, tick, target, target, "op_ctrl_p.pacs_access",
                cmd.Payload.TryGetValue("action", out var pact) ? pact : "UPDATE",
                cmd.Payload.TryGetValue("controllerModuleId", out var pacsc) ? pacsc : target,
                actorKind: actorKind),
            CommandType.SET_OT_IDS_ISOLATION => ScadaEventEmitter.SessionUi.EmitNtcUiCmdCtrlParam(
                safeEngine, eventId, tick, target, target, "op_ctrl_p.ot_ids_iso",
                cmd.Payload.TryGetValue("isolated", out var idsi) ? idsi : "?",
                cmd.Payload.TryGetValue("controllerModuleId", out var idsc) ? idsc : target,
                actorKind: actorKind),

            // Work order & emergency dispatch commands
            CommandType.DISPATCH_EMERGENCY_SERVICE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdEmergencyDispatched(
                safeEngine, eventId, tick, target, target,
                cmd.Payload.TryGetValue("emergencyAgency", out var ag) ? ag : "911",
                cmd.Payload.TryGetValue("emergencyRole", out var rl) ? rl : "UNIT",
                actorKind: actorKind),
            CommandType.CREATE_WORK_ORDER => ScadaEventEmitter.SessionUi.EmitNtcUiCmdWorkOrderCreated(
                safeEngine, eventId, tick, target, target,
                cmd.Payload.TryGetValue("workType", out var wt) ? wt : "WORK",
                cmd.Payload.TryGetValue("targetSubsystem", out var sub) ? sub : "UNIT",
                cmd.Payload.TryGetValue("schedulingMode", out var sm) ? sm : "PLANNED",
                actorKind: actorKind),
            CommandType.BOOK_INSPECTION_SERVICE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdInspectionBooked(
                safeEngine, eventId, tick, target, target,
                cmd.Payload.TryGetValue("targetSubsystem", out var isub) ? isub : "NACELLE",
                actorKind: actorKind),
            CommandType.UPDATE_WORK_ORDER_PRIORITY => ScadaEventEmitter.SessionUi.EmitNtcUiCmdWorkOrderPriority(
                safeEngine, eventId, tick, target, target,
                cmd.Payload.TryGetValue("workOrderId", out var uwo) ? uwo : target,
                cmd.Payload.TryGetValue("dispatchPriority", out var upri) ? upri : "?",
                actorKind: actorKind),
            CommandType.UPDATE_WORK_ORDER_METADATA => ScadaEventEmitter.SessionUi.EmitNtcUiCmdWorkOrderAction(
                safeEngine, eventId, tick, target, target,
                cmd.Payload.TryGetValue("workOrderId", out var mwo) ? mwo : target,
                "op_wo.update_meta", actorKind: actorKind),
            CommandType.EXPEDITE_WORK_ORDER => ScadaEventEmitter.SessionUi.EmitNtcUiCmdWorkOrderAction(
                safeEngine, eventId, tick, target, target,
                cmd.Payload.TryGetValue("workOrderId", out var ewo) ? ewo : target,
                "op_wo.expedite", actorKind: actorKind),
            CommandType.APPROVE_WORK_ORDER => ScadaEventEmitter.SessionUi.EmitNtcUiCmdWorkOrderAction(
                safeEngine, eventId, tick, target, target,
                cmd.Payload.TryGetValue("workOrderId", out var awo) ? awo : target,
                "op_wo.approve", actorKind: actorKind),
            CommandType.CANCEL_WORK_ORDER => ScadaEventEmitter.SessionUi.EmitNtcUiCmdWorkOrderAction(
                safeEngine, eventId, tick, target, target,
                cmd.Payload.TryGetValue("workOrderId", out var cwo) ? cwo : target,
                "op_wo.cancel", actorKind: actorKind),
            CommandType.CANCEL_OPEN_POSITION => ScadaEventEmitter.SessionUi.EmitNtcUiCmdWorkOrderAction(
                safeEngine, eventId, tick, target, target,
                cmd.Payload.TryGetValue("postingId", out var pid) ? pid : target,
                "op_wo.cancel_posting", actorKind: actorKind),

            // Debug override commands
            CommandType.DEBUG_SET_WEATHER => ScadaEventEmitter.SessionUi.EmitNtcUiCmdDebugOverride(
                safeEngine, eventId, tick, target, target, "op_dbg.weather",
                cmd.Payload.TryGetValue("preset", out var wx) ? wx : "?", actorKind: actorKind),
            CommandType.DEBUG_SET_WIND_STYLE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdDebugOverride(
                safeEngine, eventId, tick, target, target, "op_dbg.wind_style",
                cmd.Payload.TryGetValue("style", out var ws) ? ws : "?", actorKind: actorKind),
            CommandType.DEBUG_INJECT_TURBINE_FAULT => ScadaEventEmitter.SessionUi.EmitNtcUiCmdDebugOverride(
                safeEngine, eventId, tick, target, target, "op_dbg.inject_fault",
                cmd.Payload.TryGetValue("faultType", out var ft) ? ft : "?", actorKind: actorKind),
            CommandType.DEBUG_SET_SENSOR_STATE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdDebugTargetOverride(
                safeEngine, eventId, tick, target, target, "op_dbg_t.sensor",
                cmd.Payload.TryGetValue("sensorId", out var dsid) ? dsid : target,
                cmd.Payload.TryGetValue("action", out var dsact) ? dsact : "?", actorKind: actorKind),
            CommandType.DEBUG_SET_CONTROLLER_STATE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdDebugTargetOverride(
                safeEngine, eventId, tick, target, target, "op_dbg_t.controller",
                cmd.Payload.TryGetValue("controllerModuleId", out var dcid) ? dcid : target,
                cmd.Payload.TryGetValue("action", out var dcact) ? dcact : "?", actorKind: actorKind),
            CommandType.DEBUG_WORKFORCE_OVERRIDE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdDebugOverride(
                safeEngine, eventId, tick, target, target, "op_dbg.workforce",
                cmd.Payload.TryGetValue("action", out var wfAct) ? wfAct : "?", actorKind: actorKind),
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdDebugOverride(
                safeEngine, eventId, tick, target, target, "op_dbg.grid_economy",
                cmd.Payload.TryGetValue("action", out var geAct) ? geAct : "?", actorKind: actorKind),
            CommandType.DEBUG_SECURITY_OVERRIDE => ScadaEventEmitter.SessionUi.EmitNtcUiCmdDebugOverride(
                safeEngine, eventId, tick, target, target, "op_dbg.security",
                cmd.Payload.TryGetValue("action", out var secAct) ? secAct : "?", actorKind: actorKind),

            // Generic fallback
            _ => ScadaEventEmitter.SessionUi.EmitNtcUiCmdValueSet(
                safeEngine, eventId, tick, target, target, "op_set.generic_cmd",
                cmd.CommandType.ToString(),
                noticeTag: NoticeTag.COMMAND, noticePriority: NoticePriority.OP_LOG, actorKind: actorKind)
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
