namespace WindPark.Contracts.Common;

/// <summary>
/// Resolved canonical ACTION_BTN metadata for any dispatched operational command.
/// Keeps UI windows, ScadaActionButtonTracker, CommandRouter, and SnapshotProjector aligned on
/// identical tags, archetypes, and mutex group keys.
/// </summary>
public sealed record ActionButtonDescriptor(
    string ActionBtnTag,
    ActionButtonKind Kind,
    string MutexGroupKey);

/// <summary>
/// Single source of truth mapping operational CommandType (+ payload parameters) to canonical
/// ACTION_BTN:&lt;DOMAIN&gt;:&lt;ACTION&gt;[:&lt;PARAM&gt;] tags, archetypes, and mutex group keys.
/// </summary>
public static class ActionButtonCatalog
{
    public const string ActuatorReceiptEventType = "ACTUATOR_RECEIPT";

    public static ActionButtonDescriptor Resolve(CommandEnvelope command)
    {
        ArgumentNullException.ThrowIfNull(command);
        return Resolve(command.CommandType, command.TargetEntityId, command.Payload, command.ActionBtnTag);
    }

    public static EventEnvelope CreateReceiptEvent(
        long tick,
        EngineId sourceEngine,
        CommandEnvelope command,
        ActuatorProgressState progressState,
        string? statusMessage = null,
        int? estimatedTicksRemaining = null)
    {
        var desc = Resolve(command);
        return CreateReceiptEvent(
            tick: tick,
            sourceEngine: sourceEngine,
            actionBtnTag: desc.ActionBtnTag,
            commandType: command.CommandType,
            kind: desc.Kind,
            targetEntityId: command.TargetEntityId,
            mutexGroupKey: desc.MutexGroupKey,
            progressState: progressState,
            statusMessage: statusMessage,
            estimatedTicksRemaining: estimatedTicksRemaining,
            correlationId: command.CommandId);
    }

    public static EventEnvelope CreateReceiptEvent(
        long tick,
        EngineId sourceEngine,
        string actionBtnTag,
        CommandType commandType,
        ActionButtonKind kind,
        string? targetEntityId,
        string mutexGroupKey,
        ActuatorProgressState progressState,
        string? statusMessage = null,
        int? estimatedTicksRemaining = null,
        string? correlationId = null)
    {
        var meta = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["actionBtnTag"] = actionBtnTag,
            ["commandType"] = commandType.ToString(),
            ["kind"] = kind.ToString(),
            ["mutexGroupKey"] = mutexGroupKey,
            ["progressState"] = progressState.ToString()
        };
        if (estimatedTicksRemaining.HasValue)
        {
            meta["estimatedTicksRemaining"] = Math.Max(0, estimatedTicksRemaining.Value).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        if (!string.IsNullOrWhiteSpace(statusMessage))
        {
            meta["statusMessage"] = statusMessage.Length > 240 ? statusMessage[..240] : statusMessage;
        }

        string safeScope = string.IsNullOrWhiteSpace(targetEntityId) ? "PLANT" : targetEntityId;
        string token = ComputeDeterministicReceiptToken(tick, safeScope, actionBtnTag, mutexGroupKey, progressState, statusMessage, correlationId);
        return new EventEnvelope(
            EventId: $"act-rcpt-{safeScope}-{commandType}-{progressState}-t{tick}-{token}",
            Tick: tick,
            SourceEngine: sourceEngine,
            TargetEntityId: targetEntityId,
            EventType: ActuatorReceiptEventType,
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: statusMessage ?? $"{safeScope}: {commandType} -> {progressState}",
            Metadata: meta);
    }

    private static string ComputeDeterministicReceiptToken(
        long tick,
        string safeScope,
        string actionBtnTag,
        string mutexGroupKey,
        ActuatorProgressState progressState,
        string? statusMessage,
        string? correlationId)
    {
        uint hash = 2166136261u;
        void Mix(string? s)
        {
            if (string.IsNullOrEmpty(s)) return;
            for (int i = 0; i < s.Length; i++)
            {
                hash ^= s[i];
                hash *= 16777619u;
            }
            hash ^= '|';
            hash *= 16777619u;
        }

        hash ^= (uint)(tick & 0xFFFFFFFF);
        hash *= 16777619u;
        Mix(safeScope);
        Mix(actionBtnTag);
        Mix(mutexGroupKey);
        Mix(progressState.ToString());
        Mix(correlationId);
        if (string.IsNullOrWhiteSpace(correlationId))
        {
            Mix(statusMessage);
        }

        return hash.ToString("x8", System.Globalization.CultureInfo.InvariantCulture)[..6];
    }

    public static bool TryParseReceiptEvent(EventEnvelope ev, out ActiveActuatorRecord? record)
    {
        record = null;
        if (ev is null
            || ev.SourceEngine == EngineId.CHAOS_ENGINE
            || !string.Equals(ev.EventType, ActuatorReceiptEventType, StringComparison.Ordinal)
            || ev.Metadata is null)
        {
            return false;
        }

        if (!ev.Metadata.TryGetValue("actionBtnTag", out var tag) || !ActionButtonTagValidator.IsValid(tag))
        {
            return false;
        }
        if (!ev.Metadata.TryGetValue("commandType", out var rawCmd) || !Enum.TryParse<CommandType>(rawCmd, out var cmdType))
        {
            return false;
        }
        if (!ev.Metadata.TryGetValue("kind", out var rawKind) || !Enum.TryParse<ActionButtonKind>(rawKind, out var kind))
        {
            return false;
        }
        if (!ev.Metadata.TryGetValue("mutexGroupKey", out var mutex) || string.IsNullOrWhiteSpace(mutex))
        {
            return false;
        }
        if (!ev.Metadata.TryGetValue("progressState", out var rawState) || !Enum.TryParse<ActuatorProgressState>(rawState, out var progressState))
        {
            return false;
        }

        int? rem = null;
        if (ev.Metadata.TryGetValue("estimatedTicksRemaining", out var rawRem)
            && int.TryParse(rawRem, System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out int parsedRem))
        {
            rem = Math.Max(0, parsedRem);
        }

        ev.Metadata.TryGetValue("statusMessage", out var msg);
        record = new ActiveActuatorRecord(
            ActionBtnTag: tag,
            CommandType: cmdType,
            Kind: kind,
            TargetEntityId: ev.TargetEntityId,
            MutexGroupKey: mutex,
            ProgressState: progressState,
            StartedTick: ev.Tick,
            CompletedTick: progressState is ActuatorProgressState.COMPLETED or ActuatorProgressState.REJECTED or ActuatorProgressState.SUPERSEDED
                ? ev.Tick
                : null,
            EstimatedTicksRemaining: rem,
            StatusMessage: string.IsNullOrWhiteSpace(msg) ? null : msg);
        return true;
    }

    public static ActionButtonDescriptor Resolve(
        CommandType commandType,
        string? targetEntityId,
        IReadOnlyDictionary<string, string>? payload,
        string? explicitTag = null)
    {
        string scope = string.IsNullOrWhiteSpace(targetEntityId)
            ? "PLANT"
            : targetEntityId.Trim().ToUpperInvariant();
        string? GetParam(params string[] keys)
        {
            if (payload is null) return null;
            foreach (var k in keys)
            {
                if (payload.TryGetValue(k, out var val) && !string.IsNullOrWhiteSpace(val))
                {
                    return val.Trim();
                }
            }
            return null;
        }

        string SanitizeToken(string? raw, string fallback = "DEFAULT")
        {
            if (string.IsNullOrWhiteSpace(raw)) return fallback;
            var chars = raw.Trim().ToUpperInvariant()
                .Select(static c => char.IsLetterOrDigit(c) || c == '_' || c == '-' ? c : '_')
                .ToArray();
            string cleaned = new string(chars).Trim('_');
            return string.IsNullOrWhiteSpace(cleaned) ? fallback : cleaned;
        }

        ActionButtonDescriptor resolved = commandType switch
        {
            // ---- Turbine Unit & Fleet Run/Power/Mode Controls (Stateful) ----
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK => new(
                scope == "PLANT" ? "ACTION_BTN:FLEET:SPIN_DOWN_PARK" : "ACTION_BTN:TURBINE:SPIN_DOWN_PARK",
                ActionButtonKind.STATEFUL,
                $"{scope}:RUN_STATE"),

            CommandType.COMMAND_TURBINE_RESTART => new(
                scope == "PLANT" ? "ACTION_BTN:FLEET:SPIN_UP_RUN" : "ACTION_BTN:TURBINE:SPIN_UP_RUN",
                ActionButtonKind.STATEFUL,
                $"{scope}:RUN_STATE"),

            CommandType.ENGAGE_TURBINE_LOTO => new(
                scope == "PLANT" ? "ACTION_BTN:FLEET:LOTO:ON" : "ACTION_BTN:TURBINE:LOTO:ON",
                ActionButtonKind.STATEFUL,
                $"{scope}:LOTO"),

            CommandType.REMOVE_TURBINE_LOTO => new(
                scope == "PLANT" ? "ACTION_BTN:FLEET:LOTO:OFF" : "ACTION_BTN:TURBINE:LOTO:OFF",
                ActionButtonKind.STATEFUL,
                $"{scope}:LOTO"),

            CommandType.SET_TURBINE_DERATE_CAP => new(
                $"{(scope == "PLANT" ? "ACTION_BTN:FLEET:DERATE" : "ACTION_BTN:TURBINE:DERATE")}:{NormalizePercentToken(GetParam("derateCapPct", "pct", "capPct"))}",
                ActionButtonKind.STATEFUL,
                $"{scope}:DERATE"),

            CommandType.SET_TURBINE_PITCH_ALGORITHM => new(
                $"{(scope == "PLANT" ? "ACTION_BTN:FLEET:PITCH" : "ACTION_BTN:TURBINE:PITCH")}:{SanitizeToken(GetParam("algorithm", "pitchAlgorithm"), "BALANCED_NOMINAL")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:PITCH"),

            CommandType.SET_TURBINE_ROTOR_LOCK_PIN => new(
                $"ACTION_BTN:TURBINE:ROTOR_PIN:{(string.Equals(GetParam("engaged"), "true", StringComparison.OrdinalIgnoreCase) ? "ENGAGE" : "RELEASE")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:ROTOR_PIN"),

            CommandType.COMMAND_TURBINE_ROTOR_INDEX => new(
                $"ACTION_BTN:TURBINE:ROTOR_INDEX:{ResolveRotorIndexToken(GetParam("mode"), GetParam("angleDeg"))}",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:ROTOR_INDEX"),

            CommandType.SET_TURBINE_PITCH_MANUAL_FEATHER => new(
                $"ACTION_BTN:TURBINE:PITCH_MODE:{(string.Equals(GetParam("enabled"), "true", StringComparison.OrdinalIgnoreCase) ? "MANUAL_FEATHER" : "AUTO")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:PITCH_MODE"),

            CommandType.COMMAND_TURBINE_PITCH_EXERCISE => new(
                "ACTION_BTN:TURBINE:PITCH_EXERCISE",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:PITCH_EXERCISE"),

            CommandType.SET_TURBINE_BLADE_HEATER_MODE => new(
                $"{(scope == "PLANT" ? "ACTION_BTN:FLEET:BLADE_HEATER" : "ACTION_BTN:TURBINE:BLADE_HEATER")}:{SanitizeToken(GetParam("mode", "bladeHeaterMode"), "AUTO")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:BLADE_HEATER"),

            CommandType.SET_TURBINE_HVAC_MODE => new(
                $"{(scope == "PLANT" ? "ACTION_BTN:FLEET:HVAC_INTAKE" : "ACTION_BTN:TURBINE:HVAC_INTAKE")}:{SanitizeToken(GetParam("mode", "hvacRecirculationMode"), "FRESH_AIR")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:HVAC_INTAKE"),

            CommandType.SET_TURBINE_HVAC_COOLING_MODE => new(
                $"{(scope == "PLANT" ? "ACTION_BTN:FLEET:HVAC_CHILLER" : "ACTION_BTN:TURBINE:HVAC_CHILLER")}:{SanitizeToken(GetParam("mode", "hvacCoolingMode"), "AUTO")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:HVAC_CHILLER"),

            CommandType.SET_COOLING_LOOP_MODE => new(
                $"ACTION_BTN:TURBINE:COOLING_LOOP:{SanitizeToken(GetParam("loop"), "GENERATOR")}_{SanitizeToken(GetParam("mode"), "AUTO")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:COOLING_LOOP:{SanitizeToken(GetParam("loop"), "GENERATOR")}"),

            CommandType.SWITCH_COOLING_STANDBY_PUMP => new(
                $"ACTION_BTN:TURBINE:COOLING_PUMP:{SanitizeToken(GetParam("loop"), "GEARBOX_OIL")}_{SanitizeToken(GetParam("pump"), "PRIMARY")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:COOLING_PUMP:{SanitizeToken(GetParam("loop"), "GEARBOX_OIL")}"),

            CommandType.SET_TURBINE_HIGH_WIND_MODE => new(
                $"{(scope == "PLANT" ? "ACTION_BTN:FLEET:HIGH_WIND" : "ACTION_BTN:TURBINE:HIGH_WIND")}:{SanitizeToken(GetParam("mode", "highWindOperationMode"), "STANDARD_CUTOUT")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:HIGH_WIND"),

            CommandType.SET_TURBINE_REACTIVE_MODE => new(
                $"{(scope == "PLANT" ? "ACTION_BTN:FLEET:REACTIVE" : "ACTION_BTN:TURBINE:REACTIVE")}:{SanitizeToken(GetParam("mode", "reactivePowerMode"), "UNITY_PF")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:REACTIVE"),

            CommandType.SET_WAKE_STEERING_OFFSET => new(
                $"ACTION_BTN:TURBINE:WAKE_STEER:{SanitizeToken(GetParam("offsetDeg", "wakeSteeringOffsetDeg"), "0")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:WAKE_STEER"),

            CommandType.SET_TURBINE_ENV_OVERRIDES => ResolveEnvOverrideAction(scope, payload),

            CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS => ResolveFleetAutomationAction(payload),

            CommandType.SET_TURBINE_REMOTE_CONTROL => string.Equals(GetParam("returnAllEligible"), "true", StringComparison.OrdinalIgnoreCase)
                ? new(
                    "ACTION_BTN:FLEET:REMOTE_RETURN_ALL",
                    ActionButtonKind.ONE_SHOT,
                    "PLANT:FLEET_REMOTE_RETURN")
                : new(
                    $"ACTION_BTN:TURBINE:REMOTE_CONTROL:{(string.Equals(GetParam("enabled"), "true", StringComparison.OrdinalIgnoreCase) ? "REMOTE" : "LOCAL")}",
                    ActionButtonKind.STATEFUL,
                    $"{scope}:REMOTE_CONTROL"),

            // ---- Turbine One-Shot Actions ----
            CommandType.REBOOT_TURBINE_CONTROLLER => new(
                "ACTION_BTN:TURBINE:REBOOT_PLC",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:REBOOT_PLC"),

            CommandType.REBOOT_OT_CONTROLLER => new(
                $"ACTION_BTN:OT_CTRL:REBOOT:{SanitizeToken(GetParam("controllerModuleId"), scope)}",
                ActionButtonKind.ONE_SHOT,
                $"OT_CTRL:{SanitizeToken(GetParam("controllerModuleId"), scope)}:REBOOT"),

            CommandType.RUN_CONTROLLER_DIAGNOSTIC => new(
                $"ACTION_BTN:OT_CTRL:DIAG:{SanitizeToken(GetParam("controllerModuleId"), scope)}",
                ActionButtonKind.ONE_SHOT,
                $"OT_CTRL:{SanitizeToken(GetParam("controllerModuleId"), scope)}:DIAG"),

            CommandType.FORCE_POLL_RTU => new(
                $"ACTION_BTN:OT_CTRL:POLL:{SanitizeToken(GetParam("controllerModuleId"), scope)}",
                ActionButtonKind.ONE_SHOT,
                $"OT_CTRL:{SanitizeToken(GetParam("controllerModuleId"), scope)}:POLL"),

            CommandType.RESET_IED_86_LOCKOUT => new(
                $"ACTION_BTN:OT_CTRL:RESET_86:{SanitizeToken(GetParam("controllerModuleId"), scope)}",
                ActionButtonKind.ONE_SHOT,
                $"OT_CTRL:{SanitizeToken(GetParam("controllerModuleId"), scope)}:RESET_86"),

            CommandType.SET_PIDS_ZONE_BYPASS => new(
                $"ACTION_BTN:OT_CTRL:PIDS_BYPASS:{SanitizeToken(GetParam("bypassed"), "TOGGLE")}",
                ActionButtonKind.STATEFUL,
                $"OT_CTRL:{SanitizeToken(GetParam("controllerModuleId"), scope)}:PIDS_BYPASS"),

            CommandType.SET_PACS_ACCESS_CONTROL => string.Equals(GetParam("action"), "RELOCK", StringComparison.OrdinalIgnoreCase)
                ? new(
                    "ACTION_BTN:OT_CTRL:PACS:RELOCK",
                    ActionButtonKind.ONE_SHOT,
                    $"OT_CTRL:{SanitizeToken(GetParam("controllerModuleId"), scope)}:PACS:RELOCK")
                : new(
                    $"ACTION_BTN:OT_CTRL:PACS_LOCKDOWN:{SanitizeToken(GetParam("locked"), "TOGGLE")}",
                    ActionButtonKind.STATEFUL,
                    $"OT_CTRL:{SanitizeToken(GetParam("controllerModuleId"), scope)}:PACS_LOCKDOWN"),

            CommandType.SET_OT_IDS_ISOLATION => new(
                $"ACTION_BTN:OT_CTRL:IDS_ISOLATE:{SanitizeToken(GetParam("isolated"), "TOGGLE")}",
                ActionButtonKind.STATEFUL,
                $"OT_CTRL:{SanitizeToken(GetParam("controllerModuleId"), scope)}:IDS_ISOLATE"),

            CommandType.COMMAND_YAW_UNTWIST => new(
                "ACTION_BTN:TURBINE:YAW_UNTWIST",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:YAW_UNTWIST"),

            CommandType.ORDER_TURBINE_RETROFIT => new(
                $"ACTION_BTN:TURBINE:RETROFIT:{SanitizeToken(GetParam("retrofitId"), "CUSTOM")}",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:RETROFIT:{SanitizeToken(GetParam("retrofitId"), "CUSTOM")}"),

            CommandType.ACTIVATE_FIRE_SUPPRESSION => new(
                "ACTION_BTN:TURBINE:FIRE_SUPPRESS",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:FIRE_SUPPRESS"),

            CommandType.RENAME_TURBINE => new(
                "ACTION_BTN:TURBINE:RENAME",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:RENAME"),

            // ---- Emergency Red & SYS ARM ----
            CommandType.EMERGENCY_STOP_TURBINE => new(
                "ACTION_BTN:TURBINE:UNIT_EMERGENCY",
                ActionButtonKind.EMERGENCY_RED,
                $"{scope}:EMERGENCY"),

            CommandType.ARM_TURBINE_EMERGENCY => new(
                "ACTION_BTN:TURBINE:UNIT_SYS_ARM",
                ActionButtonKind.SYS_ARM_RED,
                $"{scope}:EMERGENCY"),

            CommandType.PLANT_EMERGENCY_STOP => new(
                "ACTION_BTN:PLANT:EMERGENCY_STOP",
                ActionButtonKind.EMERGENCY_RED,
                "PLANT:EMERGENCY"),

            CommandType.RESET_PLANT_EMERGENCY => new(
                "ACTION_BTN:PLANT:SYS_ARM",
                ActionButtonKind.SYS_ARM_RED,
                "PLANT:EMERGENCY"),

            // ---- Plant, BESS, Switchyard & Grid ----
            CommandType.SET_PLANT_POSTURE => new(
                $"ACTION_BTN:PLANT:POSTURE:{SanitizeToken(GetParam("posture", "plantPosture"), "NORMAL_AUTO_DISPATCH")}",
                ActionButtonKind.STATEFUL,
                "PLANT:POSTURE"),

            CommandType.SET_BESS_PCS_MODE => new(
                $"ACTION_BTN:BESS:PCS_MODE:{SanitizeToken(GetParam("pcsMode", "mode"), "IDLE")}",
                ActionButtonKind.STATEFUL,
                "PLANT:BESS_PCS_MODE"),

            CommandType.SET_BESS_EMS_RULES => new(
                "ACTION_BTN:BESS:APPLY_EMS_RULES",
                ActionButtonKind.ONE_SHOT,
                "PLANT:BESS_EMS_RULES"),

            CommandType.SET_CURTAILMENT_MODE => ResolvePlantCurtailmentAction(payload),

            CommandType.ENFORCE_EXCLUSION_LOCKOUT => new(
                string.Equals(GetParam("active"), "true", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:PLANT:ICE_EXCLUSION:ENABLE"
                    : "ACTION_BTN:PLANT:ICE_EXCLUSION:DISABLE",
                ActionButtonKind.STATEFUL,
                "PLANT:ICE_EXCLUSION"),

            CommandType.SET_ECONOMIC_CURTAILMENT_RULE =>
                string.Equals(explicitTag, "ACTION_BTN:GRID:ECON_CURTAIL:APPLY", StringComparison.Ordinal)
                || string.Equals(GetParam("applyFloor"), "true", StringComparison.OrdinalIgnoreCase)
                    ? new(
                        "ACTION_BTN:GRID:ECON_CURTAIL:APPLY",
                        ActionButtonKind.ONE_SHOT,
                        "PLANT:ECON_CURTAIL_FLOOR")
                    : new(
                        $"ACTION_BTN:GRID:ECON_CURTAIL:{(string.Equals(GetParam("enabled"), "true", StringComparison.OrdinalIgnoreCase) ? "ENABLE" : "DISABLE")}",
                        ActionButtonKind.STATEFUL,
                        "PLANT:ECON_CURTAIL"),

            CommandType.SET_MANUAL_POI_CAP => new(
                string.IsNullOrWhiteSpace(GetParam("capMw", "manualPoiCapMw")) || string.Equals(GetParam("clear"), "true", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:GRID:POI_CAP:CLEAR"
                    : "ACTION_BTN:GRID:POI_CAP:SET",
                ActionButtonKind.ONE_SHOT,
                "PLANT:POI_CAP"),

            CommandType.SET_AUX_BLACK_START_SOURCE => new(
                $"ACTION_BTN:AUX:SOURCE:{SanitizeToken(GetParam("source", "auxSource"), "GRID_STATION_SERVICE")}",
                ActionButtonKind.STATEFUL,
                "PLANT:AUX_SOURCE"),

            CommandType.SET_AUX_UNIT_MODE => new(
                $"ACTION_BTN:AUX:UNIT_MODE:{SanitizeToken(GetParam("mode", "operatingMode"), "AUTO_STANDBY")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:UNIT_MODE"),

            CommandType.SET_ATS_TRANSFER_MODE => new(
                $"ACTION_BTN:AUX:ATS_MODE:{SanitizeToken(GetParam("mode", "transferMode"), "AUTO")}",
                ActionButtonKind.STATEFUL,
                "ATS-001:TRANSFER_MODE"),

            CommandType.START_SEQUENTIAL_RAMP_IN => new(
                "ACTION_BTN:PLANT:SEQUENTIAL_RAMP_IN",
                ActionButtonKind.ONE_SHOT,
                "PLANT:RAMP_IN"),

            CommandType.OPEN_ELECTRICAL_BREAKER or CommandType.ISOLATE_ELECTRICAL_ASSET => new(
                $"ACTION_BTN:SWITCHYARD:BREAKER:OPEN",
                ActionButtonKind.STATEFUL,
                $"{scope}:BREAKER"),

            CommandType.CLOSE_ELECTRICAL_BREAKER or CommandType.RESTORE_ELECTRICAL_ASSET => new(
                $"ACTION_BTN:SWITCHYARD:BREAKER:CLOSE",
                ActionButtonKind.STATEFUL,
                $"{scope}:BREAKER"),

            CommandType.ENGAGE_ELECTRICAL_LOTO => new(
                "ACTION_BTN:SWITCHYARD:LOTO:ON",
                ActionButtonKind.STATEFUL,
                $"{scope}:ELEC_LOTO"),

            CommandType.REMOVE_ELECTRICAL_LOTO => new(
                "ACTION_BTN:SWITCHYARD:LOTO:OFF",
                ActionButtonKind.STATEFUL,
                $"{scope}:ELEC_LOTO"),

            // ---- Sensors ----
            CommandType.REBOOT_SENSOR => new(
                "ACTION_BTN:SENSOR:REBOOT",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:SENSOR_REBOOT:{SanitizeToken(GetParam("sensorId"), scope)}"),

            // ---- Workforce, Work Orders, Construction & Dispatch (One-Shot) ----
            CommandType.HIRE_PLANT_CREW => new(
                "ACTION_BTN:CREW:HIRE",
                ActionButtonKind.ONE_SHOT,
                "PLANT:CREW_HIRE"),

            CommandType.POST_OPEN_POSITION => new(
                "ACTION_BTN:CREW:POST_POSITION",
                ActionButtonKind.ONE_SHOT,
                "PLANT:CREW_POST_POSITION"),

            CommandType.CANCEL_OPEN_POSITION => new(
                "ACTION_BTN:CREW:CANCEL_POSTING",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:CREW_CANCEL_POSTING"),

            CommandType.DISMISS_PLANT_CREW => new(
                "ACTION_BTN:CREW:DISMISS",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:CREW_DISMISS"),

            CommandType.ORDER_CREW_REST => new(
                "ACTION_BTN:CREW:ORDER_REST",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:CREW_REST"),

            CommandType.RENAME_PLANT_CREW => new(
                "ACTION_BTN:CREW:RENAME",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:CREW_RENAME"),

            CommandType.CREATE_WORK_ORDER => new(
                "ACTION_BTN:WORK_ORDER:CREATE",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:WO_CREATE:{SanitizeToken(GetParam("templateId", "workType"), "GENERAL")}"),

            CommandType.UPDATE_WORK_ORDER_PRIORITY => new(
                $"ACTION_BTN:WORK_ORDER:PRIORITY:{SanitizeToken(GetParam("priority"), "NORMAL")}",
                ActionButtonKind.STATEFUL,
                $"{scope}:WO_PRIORITY"),

            CommandType.EXPEDITE_WORK_ORDER => new(
                "ACTION_BTN:WORK_ORDER:EXPEDITE",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:WO_EXPEDITE"),

            CommandType.CANCEL_WORK_ORDER => new(
                "ACTION_BTN:WORK_ORDER:CANCEL",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:WO_CANCEL"),

            CommandType.BOOK_INSPECTION_SERVICE => new(
                "ACTION_BTN:INSPECTION:BOOK",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:INSPECTION_BOOK"),

            CommandType.DISPATCH_EMERGENCY_SERVICE => new(
                "ACTION_BTN:EMERGENCY:DISPATCH_911",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:DISPATCH_911"),

            CommandType.ORDER_NEW_TURBINE => new(
                "ACTION_BTN:EXPANSION:ORDER_TURBINE",
                ActionButtonKind.ONE_SHOT,
                "PLANT:ORDER_TURBINE"),

            CommandType.ORDER_TURBINE_REPOWER => new(
                "ACTION_BTN:EXPANSION:REPOWER_TURBINE",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:REPOWER"),

            CommandType.ORDER_TURBINE_BEARING_REPLACEMENT => new(
                $"ACTION_BTN:EXPANSION:BEARING_{SanitizeToken(GetParam("bearingKind"), "MAIN")}",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:BEARING_REPLACEMENT"),

            CommandType.ORDER_SUBSTATION_UPGRADE => new(
                "ACTION_BTN:EXPANSION:UPGRADE_SUBSTATION",
                ActionButtonKind.ONE_SHOT,
                "PLANT:UPGRADE_SUBSTATION"),

            CommandType.ORDER_NEW_BESS_RACK or CommandType.EXPAND_BESS_BLOCK => new(
                "ACTION_BTN:EXPANSION:ORDER_BESS",
                ActionButtonKind.ONE_SHOT,
                "PLANT:ORDER_BESS"),

            CommandType.ORDER_BESS_RACK_REPOWER => new(
                "ACTION_BTN:EXPANSION:REPOWER_BESS_RACK",
                ActionButtonKind.ONE_SHOT,
                "PLANT:REPOWER_BESS"),

            CommandType.ORDER_PLANT_UPGRADE => new(
                $"ACTION_BTN:EXPANSION:ORDER_UPGRADE:{SanitizeToken(GetParam("upgradeId"), "PLANT")}",
                ActionButtonKind.ONE_SHOT,
                $"PLANT:ORDER_UPGRADE:{SanitizeToken(GetParam("upgradeId"), "PLANT")}"),

            CommandType.ACKNOWLEDGE_ALARM => new(
                "ACTION_BTN:ALARMS:ACK",
                ActionButtonKind.ONE_SHOT,
                "PLANT:ALARMS_ACK"),

            CommandType.REACTIVATE_ALARM => new(
                "ACTION_BTN:ALARMS:REACTIVATE",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:ALARM_REACTIVATE"),

            CommandType.ADD_OPERATIONAL_LOG_NOTE => new(
                "ACTION_BTN:LOG:ADD_NOTE",
                ActionButtonKind.ONE_SHOT,
                "PLANT:ADD_LOG_NOTE"),

            _ => new(
                $"ACTION_BTN:CMD:{SanitizeToken(commandType.ToString())}",
                ActionButtonKind.ONE_SHOT,
                $"{scope}:{commandType}")
        };

        if (!string.IsNullOrWhiteSpace(explicitTag) && ActionButtonTagValidator.IsValid(explicitTag))
        {
            return resolved with { ActionBtnTag = explicitTag };
        }

        return resolved;
    }

    private static ActionButtonDescriptor ResolvePlantCurtailmentAction(IReadOnlyDictionary<string, string>? payload)
    {
        string? Get(string key) => payload is not null && payload.TryGetValue(key, out var val) ? val : null;
        if (Get("avianCurtailmentEnabled") is { } avian)
        {
            return new(
                string.Equals(avian, "true", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:PLANT:AVIAN_CURTAIL:ENABLE"
                    : "ACTION_BTN:PLANT:AVIAN_CURTAIL:DISABLE",
                ActionButtonKind.STATEFUL,
                "PLANT:AVIAN_CURTAIL");
        }
        if (Get("batCurtailmentEnabled") is { } bat)
        {
            return new(
                string.Equals(bat, "true", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:PLANT:BAT_CURTAIL:ENABLE"
                    : "ACTION_BTN:PLANT:BAT_CURTAIL:DISABLE",
                ActionButtonKind.STATEFUL,
                "PLANT:BAT_CURTAIL");
        }
        return new(
            "ACTION_BTN:PLANT:CURTAILMENT",
            ActionButtonKind.STATEFUL,
            "PLANT:CURTAILMENT");
    }

    private static ActionButtonDescriptor ResolveEnvOverrideAction(string scope, IReadOnlyDictionary<string, string>? payload)
    {
        string? Get(string key) => payload is not null && payload.TryGetValue(key, out var val) ? val : null;
        string? quiet = Get("lowNoiseEnabled") ?? Get("nightLowNoiseEnabled");
        if (quiet is not null)
        {
            return new(
                string.Equals(quiet, "true", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:TURBINE:ACOUSTIC:LOW_NOISE"
                    : "ACTION_BTN:TURBINE:ACOUSTIC:STANDARD",
                ActionButtonKind.STATEFUL,
                $"{scope}:ACOUSTIC");
        }
        return new(
            "ACTION_BTN:TURBINE:ACOUSTIC",
            ActionButtonKind.STATEFUL,
            $"{scope}:ACOUSTIC");
    }

    private static ActionButtonDescriptor ResolveFleetAutomationAction(IReadOnlyDictionary<string, string>? payload)
    {
        string? Get(string key) => payload is not null && payload.TryGetValue(key, out var val) ? val : null;
        string program = (Get("program") ?? string.Empty).Trim().ToUpperInvariant();

        return program switch
        {
            "WIND" when Get("enabled") is { } en => new(
                string.Equals(en, "true", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:FLEET:AUTO_WIND_EN"
                    : "ACTION_BTN:FLEET:AUTO_WIND_DIS",
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:WIND_EN"),
            "WIND" when Get("thresholdMps") is not null => new(
                "ACTION_BTN:FLEET:AUTO_WIND_SET",
                ActionButtonKind.ONE_SHOT,
                "PLANT:FLEET_AUTO:WIND_THR"),
            "WIND" when Get("hwrtAction") is { } ha => new(
                string.Equals(ha, "PARK", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:FLEET:AUTO_WIND_HWRT_PARK"
                    : "ACTION_BTN:FLEET:AUTO_WIND_HWRT",
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:WIND_HWRT"),
            "WIND" when Get("stdAction") is { } sa => new(
                sa.Trim().ToUpperInvariant() switch
                {
                    "DERATE_50" => "ACTION_BTN:FLEET:AUTO_WIND_STD50",
                    "PARK" => "ACTION_BTN:FLEET:AUTO_WIND_STD_PARK",
                    _ => "ACTION_BTN:FLEET:AUTO_WIND_STD70"
                },
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:WIND_STD"),
            "WIND" when Get("pitchAlgorithm") is not null => new(
                "ACTION_BTN:FLEET:AUTO_WIND_PITCH",
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:WIND_PITCH"),

            "SCHEDULE" when Get("enabled") is { } en => new(
                string.Equals(en, "true", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:FLEET:AUTO_SCHED_EN"
                    : "ACTION_BTN:FLEET:AUTO_SCHED_DIS",
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:SCHED_EN"),
            "SCHEDULE" when Get("acousticMode") is { } am => new(
                string.Equals(am, "STANDARD", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:FLEET:AUTO_SCHED_STD"
                    : "ACTION_BTN:FLEET:AUTO_SCHED_LOW",
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:SCHED_AC"),
            "SCHEDULE" when Get("powerLimitPct") is { } pp => new(
                NormalizePercentToken(pp) switch
                {
                    "0" => "ACTION_BTN:FLEET:AUTO_SCHED_PARK",
                    "70" => "ACTION_BTN:FLEET:AUTO_SCHED_70",
                    "85" => "ACTION_BTN:FLEET:AUTO_SCHED_85",
                    _ => "ACTION_BTN:FLEET:AUTO_SCHED_100"
                },
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:SCHED_PWR"),
            "SCHEDULE" when Get("startMinuteOfDay") is not null || Get("endMinuteOfDay") is not null => new(
                "ACTION_BTN:FLEET:AUTO_SCHED_WIN",
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:SCHED_WIN"),

            "DEFAULT" when string.Equals(Get("action"), "RUN_PROGRAM", StringComparison.OrdinalIgnoreCase) => new(
                "ACTION_BTN:FLEET:AUTO_RUN_PROGRAM",
                ActionButtonKind.ONE_SHOT,
                "PLANT:FLEET_AUTO:RUN_PROGRAM"),
            "DEFAULT" when Get("powerLimitPct") is { } pp => new(
                NormalizePercentToken(pp) switch
                {
                    "50" => "ACTION_BTN:FLEET:AUTO_DEF_50",
                    "70" => "ACTION_BTN:FLEET:AUTO_DEF_70",
                    "85" => "ACTION_BTN:FLEET:AUTO_DEF_85",
                    "105" => "ACTION_BTN:FLEET:AUTO_DEF_105",
                    _ => "ACTION_BTN:FLEET:AUTO_DEF_100"
                },
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:DEF_PWR"),
            "DEFAULT" when Get("runPosture") is { } rp => new(
                string.Equals(rp, "PARKED", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:FLEET:AUTO_DEF_PARK"
                    : "ACTION_BTN:FLEET:AUTO_DEF_RUN",
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:DEF_POSTURE"),
            "DEFAULT" when Get("highWindMode") is { } hw => new(
                string.Equals(hw, "HIGH_WIND_RIDE_THROUGH", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:FLEET:AUTO_DEF_HW_ON"
                    : "ACTION_BTN:FLEET:AUTO_DEF_HW_STD",
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:DEF_HW"),
            "DEFAULT" when Get("acousticMode") is { } am => new(
                string.Equals(am, "LOW_NOISE", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:FLEET:AUTO_DEF_AC_LOW"
                    : "ACTION_BTN:FLEET:AUTO_DEF_AC_STD",
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:DEF_AC"),
            "DEFAULT" when Get("pitchAlgorithm") is not null => new(
                "ACTION_BTN:FLEET:AUTO_DEF_PITCH",
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:DEF_PITCH"),

            "AUX_SYSTEMS" when Get("bladeHeaterMode") is { } bh => new(
                bh.Trim().ToUpperInvariant() switch
                {
                    "MANUAL_ON" => "ACTION_BTN:FLEET:AUTO_AUX_HEAT_ON",
                    "OFF" => "ACTION_BTN:FLEET:AUTO_AUX_HEAT_OFF",
                    _ => "ACTION_BTN:FLEET:AUTO_AUX_HEAT_AUTO"
                },
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:AUX_HEAT"),
            "AUX_SYSTEMS" when Get("hvacIntakeMode") is { } hi => new(
                string.Equals(hi, "SMOKE_RECIRC", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:FLEET:AUTO_AUX_HVAC_RECIRC"
                    : "ACTION_BTN:FLEET:AUTO_AUX_HVAC_FRESH",
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:AUX_HVAC"),
            "AUX_SYSTEMS" when Get("hvacCoolingMode") is { } hc => new(
                string.Equals(hc, "ECO_OFF", StringComparison.OrdinalIgnoreCase)
                    ? "ACTION_BTN:FLEET:AUTO_AUX_COOL_ECO"
                    : "ACTION_BTN:FLEET:AUTO_AUX_COOL_AUTO",
                ActionButtonKind.STATEFUL,
                "PLANT:FLEET_AUTO:AUX_COOL"),

            _ => new(
                $"ACTION_BTN:FLEET:AUTO_{(string.IsNullOrWhiteSpace(program) ? "UPDATE" : program)}",
                ActionButtonKind.STATEFUL,
                $"PLANT:FLEET_AUTO:{(string.IsNullOrWhiteSpace(program) ? "PROGRAMS" : program)}")
        };
    }

    private static string ResolveRotorIndexToken(string? mode, string? angleDeg)
    {
        bool isJog = string.Equals(mode, "JOG", StringComparison.OrdinalIgnoreCase);
        if (double.TryParse(angleDeg, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double deg))
        {
            int rounded = (int)Math.Round(Math.Abs(deg));
            return isJog ? $"JOG_{rounded}" : $"ABS_{rounded}";
        }
        return isJog ? "JOG_15" : "ABS_0";
    }

    private static string NormalizePercentToken(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw)) return "100";
        if (double.TryParse(raw, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double pct))
        {
            return ((int)Math.Round(pct)).ToString(System.Globalization.CultureInfo.InvariantCulture);
        }
        return "100";
    }
}
