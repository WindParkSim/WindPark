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

    private void AppendOperationalLogLocked(
        long tick,
        int dayNumber,
        int minuteOfDay,
        OperationalLogCategory category,
        string actor,
        string targetEntityId,
        string summary)
    {
        _ = dayNumber;
        _ = minuteOfDay;
        string target = string.IsNullOrWhiteSpace(targetEntityId) ? "PLANT-WIDE" : targetEntityId;
        var actorKind = actor.Contains("DEBUG", StringComparison.OrdinalIgnoreCase)
            ? NoticeActorKind.DEBUG_TOOLS
            : (actor.Contains("Operator", StringComparison.OrdinalIgnoreCase)
                ? NoticeActorKind.OPERATOR
                : NoticeActorKind.SCADA_SYSTEM);

        var (tag, prio) = category switch
        {
            OperationalLogCategory.OPERATOR_NOTE => (NoticeTag.OPERATOR_NOTE, NoticePriority.MILESTONE_NOTE),
            OperationalLogCategory.SYSTEM_MILESTONE => (NoticeTag.SYSTEM, NoticePriority.MILESTONE_NOTE),
            OperationalLogCategory.EMERGENCY => (NoticeTag.PLANT_STATE, NoticePriority.OP_LOG),
            OperationalLogCategory.WORK_ORDER => (NoticeTag.WORK_ORDER, NoticePriority.OP_LOG),
            OperationalLogCategory.ADJUSTMENT => (NoticeTag.ADJUSTMENT, NoticePriority.OP_LOG),
            OperationalLogCategory.PLANT_POSTURE => (NoticeTag.PLANT_STATE, NoticePriority.OP_LOG),
            _ => (NoticeTag.COMMAND, NoticePriority.OP_LOG)
        };

        var ev = category == OperationalLogCategory.OPERATOR_NOTE
            ? ScadaEventEmitter.SessionUi.EmitNtcUiOperatorNote(
                sourceEngine: EngineId.PLANT_BESS_GRID,
                eventId: $"oplog-{Interlocked.Increment(ref _logSequence)}",
                tick: tick,
                targetEntityId: target,
                noteText: summary,
                actorKind: actorKind)
            : ScadaEventEmitter.SessionUi.EmitNtcSysLegacyMigrated(
                sourceEngine: EngineId.PLANT_BESS_GRID,
                eventId: $"oplog-{Interlocked.Increment(ref _logSequence)}",
                tick: tick,
                targetEntityId: target,
                rawText: summary,
                noticeTag: tag,
                noticePriority: prio,
                actorKind: actorKind,
                eventTypeOverride: "OPERATOR_COMMAND_DISPATCHED");

        IngestPlayerEventLocked(ev, out _);
    }

    private static (OperationalLogCategory Category, string Summary) DescribeDispatchedCommand(CommandEnvelope cmd)
    {
        string target = string.IsNullOrWhiteSpace(cmd.TargetEntityId) ? "ALL UNITS" : cmd.TargetEntityId;
        return cmd.CommandType switch
        {
            CommandType.SET_PLANT_POSTURE => (
                OperationalLogCategory.PLANT_POSTURE,
                $"Global posture ordered: {CommandPayloadKeys.ReadPosture(cmd.Payload) ?? "UNKNOWN"}."),
            CommandType.SET_BESS_PCS_MODE => (
                OperationalLogCategory.COMMAND,
                $"BESS PCS operating mode ordered: {CommandPayloadKeys.ReadBessMode(cmd.Payload) ?? "UNKNOWN"}."),
            CommandType.SET_AUX_BLACK_START_SOURCE => (
                OperationalLogCategory.COMMAND,
                $"Station auxiliary power source ordered: {CommandPayloadKeys.ReadAuxSource(cmd.Payload) ?? "UNKNOWN"}."),
            CommandType.SET_MANUAL_POI_CAP => (
                OperationalLogCategory.ADJUSTMENT,
                $"Ordered manual POI export cap {CommandPayloadKeys.ReadManualPoiCapMw(cmd.Payload) ?? "CLEAR"} MW on {target}."),
            CommandType.SET_TURBINE_DERATE_CAP => (
                OperationalLogCategory.ADJUSTMENT,
                $"Ordered output derate cap {CommandPayloadKeys.ReadDerateCapPct(cmd.Payload) ?? "?"}% on {target} (ramping)."),
            CommandType.SET_TURBINE_PITCH_ALGORITHM => (
                OperationalLogCategory.ADJUSTMENT,
                $"Ordered prop feathering algorithm '{CommandPayloadKeys.ReadPitchAlgorithm(cmd.Payload) ?? "?"}' on {target} (slewing)."),
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK => (
                OperationalLogCategory.COMMAND,
                $"Ordered safe spin-down & park on {target} (pitching blades, unloading breaker, engaging brake)."),
            CommandType.ENGAGE_TURBINE_LOTO => (
                OperationalLogCategory.COMMAND,
                $"Engaged Lock-Out / Tag-Out (LOTO) on {target}."),
            CommandType.REMOVE_TURBINE_LOTO => (
                OperationalLogCategory.COMMAND,
                $"Removed Lock-Out / Tag-Out (LOTO) on {target}."),
            CommandType.ISOLATE_ELECTRICAL_ASSET => (
                OperationalLogCategory.COMMAND,
                $"Opened breaker & electrically isolated {target}."),
            CommandType.RESTORE_ELECTRICAL_ASSET => (
                OperationalLogCategory.COMMAND,
                $"Closed breaker & re-energized {target}."),
            CommandType.ENGAGE_ELECTRICAL_LOTO => (
                OperationalLogCategory.COMMAND,
                $"Engaged Electrical Lock-Out / Tag-Out (LOTO) on {target}."),
            CommandType.REMOVE_ELECTRICAL_LOTO => (
                OperationalLogCategory.COMMAND,
                $"Removed Electrical Lock-Out / Tag-Out (LOTO) on {target}."),
            CommandType.DISPATCH_EMERGENCY_SERVICE => (
                OperationalLogCategory.EMERGENCY,
                $"Dispatched Emergency Services ({(cmd.Payload.TryGetValue("emergencyAgency", out var ag) ? ag : "911")} / {(cmd.Payload.TryGetValue("emergencyRole", out var rl) ? rl : "UNIT")}) to {target}."),
            CommandType.COMMAND_TURBINE_RESTART => (
                OperationalLogCategory.COMMAND,
                $"Ordered staged startup & grid sync on {target}."),
            CommandType.REBOOT_TURBINE_CONTROLLER => (
                OperationalLogCategory.COMMAND,
                $"Ordered local PLC controller reboot on {target}."),
            CommandType.REBOOT_OT_CONTROLLER => (
                OperationalLogCategory.COMMAND,
                $"Ordered Tier-3 controller reboot on {(cmd.Payload.TryGetValue("controllerModuleId", out var rbc) ? rbc : target)}."),
            CommandType.RUN_CONTROLLER_DIAGNOSTIC => (
                OperationalLogCategory.COMMAND,
                $"Ran PLC logic/calibration self-test on {(cmd.Payload.TryGetValue("controllerModuleId", out var dgc) ? dgc : target)}."),
            CommandType.FORCE_POLL_RTU => (
                OperationalLogCategory.COMMAND,
                $"Ordered force poll & buffer flush on RTU {(cmd.Payload.TryGetValue("controllerModuleId", out var prc) ? prc : target)}."),
            CommandType.RESET_IED_86_LOCKOUT => (
                OperationalLogCategory.COMMAND,
                $"Ordered ANSI 86 lockout reset on IED {(cmd.Payload.TryGetValue("controllerModuleId", out var r86) ? r86 : target)}."),
            CommandType.SET_PIDS_ZONE_BYPASS => (
                OperationalLogCategory.COMMAND,
                $"Set PIDS zone bypass={(cmd.Payload.TryGetValue("bypassed", out var pbp) ? pbp : "?")} on {(cmd.Payload.TryGetValue("controllerModuleId", out var pidsc) ? pidsc : target)}."),
            CommandType.SET_PACS_ACCESS_CONTROL => (
                OperationalLogCategory.COMMAND,
                $"Issued PACS access control '{(cmd.Payload.TryGetValue("action", out var pact) ? pact : "UPDATE")}' on {(cmd.Payload.TryGetValue("controllerModuleId", out var pacsc) ? pacsc : target)}."),
            CommandType.SET_OT_IDS_ISOLATION => (
                OperationalLogCategory.COMMAND,
                $"Set OT-IDS segment isolation={(cmd.Payload.TryGetValue("isolated", out var idsi) ? idsi : "?")} on {(cmd.Payload.TryGetValue("controllerModuleId", out var idsc) ? idsc : target)}."),
            CommandType.EMERGENCY_STOP_TURBINE => (
                OperationalLogCategory.EMERGENCY,
                $"Unit Emergency Stop triggered on {target}. Mechanical brake engaged and unit locked out."),
            CommandType.ARM_TURBINE_EMERGENCY => (
                OperationalLogCategory.EMERGENCY,
                $"Unit Emergency SYS ARM ordered on {target}."),
            CommandType.PLANT_EMERGENCY_STOP => (
                OperationalLogCategory.EMERGENCY,
                "GENERAL ALARM: Plant Emergency Shutdown initiated by operator. Sequential isolation and safety inspection required."),
            CommandType.RESET_PLANT_EMERGENCY => (
                OperationalLogCategory.EMERGENCY,
                "Plant Emergency SYS ARM ordered by operator."),
            CommandType.CREATE_WORK_ORDER => (
                OperationalLogCategory.WORK_ORDER,
                $"Dispatched {(cmd.Payload.TryGetValue("workType", out var wt) ? wt : "WORK")} crew on {target} ({(cmd.Payload.TryGetValue("targetSubsystem", out var sub) ? sub : "UNIT")}, {(cmd.Payload.TryGetValue("schedulingMode", out var sm) ? sm : "PLANNED")})."),
            CommandType.BOOK_INSPECTION_SERVICE => (
                OperationalLogCategory.WORK_ORDER,
                $"Booked field inspection crew on {target} ({(cmd.Payload.TryGetValue("targetSubsystem", out var isub) ? isub : "NACELLE")})."),
            CommandType.UPDATE_WORK_ORDER_PRIORITY => (
                OperationalLogCategory.WORK_ORDER,
                $"Updated work order {(cmd.Payload.TryGetValue("workOrderId", out var uwo) ? uwo : target)} priority to {(cmd.Payload.TryGetValue("dispatchPriority", out var upri) ? upri : "?")}"),
            CommandType.APPROVE_WORK_ORDER => (
                OperationalLogCategory.WORK_ORDER,
                $"Approved and dispatched work order {(cmd.Payload.TryGetValue("workOrderId", out var awo) ? awo : target)}."),
            CommandType.CANCEL_WORK_ORDER => (
                OperationalLogCategory.WORK_ORDER,
                $"Cancelled / stood down work order {(cmd.Payload.TryGetValue("workOrderId", out var cwo) ? cwo : target)}."),
            CommandType.REBOOT_SENSOR => (
                OperationalLogCategory.COMMAND,
                $"Sent remote SCADA reboot command to sensor {(cmd.Payload.TryGetValue("sensorId", out var rsid) ? rsid : target)}."),
            CommandType.HIRE_PLANT_CREW => (
                OperationalLogCategory.WORK_ORDER,
                "Ordered hiring of an additional on-site Plant Field Crew."),
            CommandType.POST_OPEN_POSITION => (
                OperationalLogCategory.WORK_ORDER,
                $"Posted open position for {(cmd.Payload.TryGetValue("targetTier", out var pt) && CrewExperiencePolicy.TryParseTier(pt, out var parsedTier) ? CrewExperiencePolicy.GetDisplayTitle(parsedTier) : "Plant Field Crew")} (100% onboarding escrow)."),
            CommandType.CANCEL_OPEN_POSITION => (
                OperationalLogCategory.WORK_ORDER,
                $"Cancelled open position posting {(cmd.Payload.TryGetValue("postingId", out var pid) ? pid : target)} (80% escrow refund)."),
            CommandType.DISMISS_PLANT_CREW => (
                OperationalLogCategory.WORK_ORDER,
                $"Ordered dismissal of idle on-site Plant Field Crew ({target})."),
            CommandType.ORDER_CREW_REST => (
                OperationalLogCategory.WORK_ORDER,
                $"Ordered mandatory 24-hour CREW REST for {target} (unavailable for 24h; 5x fatigue recovery)."),
            CommandType.DEBUG_SET_WEATHER => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Weather preset '{(cmd.Payload.TryGetValue("preset", out var wx) ? wx : "?")}' triggered."),
            CommandType.DEBUG_INJECT_TURBINE_FAULT => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Injected '{(cmd.Payload.TryGetValue("faultType", out var ft) ? ft : "?")}' on {target}."),
            CommandType.DEBUG_CLEAR_TURBINE_FAULTS => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Cleared faults & restored nominal state on {target}."),
            CommandType.DEBUG_SET_SENSOR_STATE => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Sensor '{(cmd.Payload.TryGetValue("sensorId", out var dsid) ? dsid : target)}' override: {(cmd.Payload.TryGetValue("action", out var dsact) ? dsact : "?")}"),
            CommandType.DEBUG_SET_CONTROLLER_STATE => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Controller '{(cmd.Payload.TryGetValue("controllerModuleId", out var dcid) ? dcid : target)}' override: {(cmd.Payload.TryGetValue("action", out var dcact) ? dcact : "?")}"),
            CommandType.DEBUG_WORKFORCE_OVERRIDE => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Workforce override: {(cmd.Payload.TryGetValue("action", out var wfAct) ? wfAct : "?")}"),
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Grid/Economy override: {(cmd.Payload.TryGetValue("action", out var geAct) ? geAct : "?")}"),
            CommandType.DEBUG_TRIGGER_EVENT => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Triggered scenario '{(cmd.Payload.TryGetValue("eventId", out var dbgEvId) ? dbgEvId : "?")}' targeting {target}."),
            CommandType.DEBUG_TRIGGER_WRENCH => (
                OperationalLogCategory.ADJUSTMENT,
                $"[DEBUG] Triggered wrench '{(cmd.Payload.TryGetValue("wrenchId", out var dbgWrId) ? dbgWrId : "?")}' targeting {target}."),
            _ => (
                OperationalLogCategory.COMMAND,
                $"Dispatched {cmd.CommandType} targeting {target}.")
        };
    }

    private static bool ShouldRecordEventInOperationalLog(EventEnvelope ev) => ev.EventType is
        "TURBINE_PARK_INITIATED" or
        "TURBINE_BREAKER_OPENED_PARK" or
        "TURBINE_PARK_COMPLETED" or
        "TURBINE_LOTO_ENGAGED" or
        "TURBINE_LOTO_REMOVED" or
        "CREW_LOTO_REQUESTED" or
        "WORK_ORDER_CREW_ENTERED" or
        "WORK_ORDER_CREW_CLEAR" or
        "LOTO_BREACH_EMERGENCY" or
        "OSHA_LOTO_PROCEDURAL_VIOLATION" or
        "EMERGENCY_RESCUE_COMPLETED" or
        "EMERGENCY_UNIT_ON_SCENE" or
        "SCHEDULED_DISPATCH_HEADS_UP" or
        "WORK_ORDER_ABORTED_PENALTY" or
        "CREW_FATIGUED_LOCKOUT" or
        "CREW_COOLDOWN_COMPLETE" or
        "PLANT_CREW_HIRED" or
        "CREW_POSITION_POSTED" or
        "CREW_POSITION_CANCELLED" or
        "CREW_PROMOTED" or
        "PLANT_CREW_DISMISSED" or
        "PLANT_CREW_RENAMED" or
        "AUTHORITY_FALSE_DISPATCH_WARNING" or
        "AUTHORITY_FALSE_DISPATCH_FINE" or
        "ELECTRICAL_ASSET_ISOLATED" or
        "ELECTRICAL_ASSET_RESTORED" or
        "ELECTRICAL_LOTO_ENGAGED" or
        "ELECTRICAL_LOTO_REMOVED" or
        "BESS_PCS_MODE_CHANGED" or
        "TURBINE_STARTUP_INITIATED" or
        "TURBINE_STARTUP_COMPLETED" or
        "TURBINE_DERATE_APPLIED" or
        "TURBINE_PITCH_ALGORITHM_APPLIED" or
        "TURBINE_CONTROLLER_REBOOTED" or
        "PLANT_POSTURE_APPLIED" or
        "WORK_ORDER_CREATED" or
        "WORK_ORDER_APPROVED" or
        "WORK_ORDER_PENDING_APPROVAL" or
        "POST_INCIDENT_INSPECTION_REPORT" or
        "FIRE_OVERHAUL_COMPLETE" or
        "FIRE_SCENE_RELEASED" or
        "WORK_ORDER_COMPLETED" or
        "TURBINE_COMMISSIONED" or
        "TURBINE_REPOWERED" or
        "BESS_RACK_COMMISSIONED" or
        "SUBSTATION_UPGRADED" or
        "PLANT_UPGRADE_COMMISSIONED" or
        "CONSTRUCTION_STAGE_ADVANCED" or
        "CRANE_RELEASED" or
        "AUTHORIZED_CREW_PACS_ENTRY" or
        "AUTHORIZED_CREW_PACS_EXIT" or
        "CREW_PACS_ACCESS" or
        "PIDS_ZONE_REARMED" or
        "PACS_REMOTE_RELOCK" or
        "PACS_ACCESS_LOCKDOWN_CLEARED" or
        "AVIAN_CURTAILMENT_POLICY_UPDATED" or
        "BAT_CURTAILMENT_POLICY_UPDATED" or
        "ISO_AGC_CURTAILMENT_NOTICE" or
        "TRANSMISSION_CONGESTION_NOTICE" or
        "WORK_ORDER_PRIORITY_UPDATED" or
        "WORK_ORDER_CANCELLED" or
        "SENSOR_REBOOT_INITIATED" or
        "SENSOR_REBOOT_COMPLETED" or
        "SENSOR_REBOOT_HARDWARE_FAULT_PERSISTS" or
        "SENSOR_HEALTH_DEGRADED" or
        "SENSOR_SOFT_GLITCH" or
        "SENSOR_HARDWARE_FAILED" or
        "SENSOR_SERVICED_REPLACED" or
        "ROUTINE_INSPECTION_STARTED" or
        "ROUTINE_INSPECTION_CANCELLED_WEATHER" or
        "ROUTINE_COMPLIANCE_PASSED" or
        "EMERGENCY_LOCKOUT_CLEARED" or
        "EMERGENCY_STOP_NACELLE_FIRE" or
        "TURBINE_NACELLE_FIRE" or
        "TURBINE_CATASTROPHIC_FAILURE" or
        "COMPLIANCE_FINE_LEVIED";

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
