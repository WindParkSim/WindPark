using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    public static bool IsFleetAutomationUnitBlocked(TurbineUnitState unit) =>
        TurbineLockoutPolicy.HasLoto(unit.LockoutReasons)
        || TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(unit.LockoutReasons)
        || TurbineLockoutPolicy.HasHardwareFaultLockout(unit.LockoutReasons)
        || (unit.LockoutReasons & TurbineLockoutPolicy.SoftResettableTripMask) != 0
        || unit.BearingOverridableTripActive
        || !unit.PlcHeartbeatOk
        || unit.OperationalState == TurbineOperationalState.FAULT_TRIP
        || unit.OperationalState == TurbineOperationalState.LOTO_MAINTENANCE
        || unit.TransitionPhase is TurbineTransitionPhase.ENGAGING_LOTO or TurbineTransitionPhase.REMOVING_LOTO;

    private static FleetAutomationState ApplyFleetAutomationCommands(
        FleetAutomationState fleetAuto,
        IReadOnlyList<CommandEnvelope> commands,
        List<TurbineUnitState> workingTurbines,
        WeatherSiteState weather,
        long tick,
        List<EventEnvelope> events)
    {
        var nextAuto = fleetAuto;
        int day = Math.Max(1, weather.DayNumber);
        int min = Math.Clamp(weather.MinuteOfDay, 0, 1439);

        for (int ci = 0; ci < commands.Count; ci++)
        {
            var cmd = commands[ci];
            if (cmd.CommandType == CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS)
            {
                nextAuto = ApplyUpdateFleetAutomationPrograms(nextAuto, cmd, weather, day, min, tick, events);
            }
            else if (cmd.CommandType == CommandType.SET_TURBINE_REMOTE_CONTROL)
            {
                nextAuto = ApplySetTurbineRemoteControl(nextAuto, cmd, workingTurbines, day, min, tick, events);
            }
        }

        return nextAuto;
    }

    private static FleetAutomationState ApplyUpdateFleetAutomationPrograms(
        FleetAutomationState state,
        CommandEnvelope cmd,
        WeatherSiteState weather,
        int day,
        int min,
        long tick,
        List<EventEnvelope> events)
    {
        string programRaw = cmd.Payload.TryGetValue("program", out var pr) ? pr.Trim().ToUpperInvariant() : string.Empty;
        var next = state;

        switch (programRaw)
        {
            case "WIND":
            {
                var w = next.Wind;
                var orig = w;
                if (cmd.Payload.TryGetValue("enabled", out var en) && bool.TryParse(en, out bool enabled))
                {
                    w = w with { Enabled = enabled };
                }
                if (cmd.Payload.TryGetValue("thresholdMps", out var th)
                    && double.TryParse(th, NumberStyles.Float, CultureInfo.InvariantCulture, out double threshold))
                {
                    w = w with { ThresholdMps = Math.Round(Math.Clamp(threshold, 10.0, 35.0), 1) };
                }
                if (cmd.Payload.TryGetValue("hwrtAction", out var ha) && Enum.TryParse<FleetWindHwrtAction>(ha, true, out var hwrtAct))
                {
                    w = w with { HwrtAction = hwrtAct };
                }
                if (cmd.Payload.TryGetValue("stdAction", out var sa) && Enum.TryParse<FleetWindStdAction>(sa, true, out var stdAct))
                {
                    w = w with { StdAction = stdAct };
                }
                if (cmd.Payload.TryGetValue("pitchAlgorithm", out var pa) && Enum.TryParse<PitchFeatherAlgorithm>(pa, true, out var pitchAlgo))
                {
                    w = w with { PitchAlgorithm = pitchAlgo };
                }

                if (w != orig)
                {
                    next = next with { Wind = w, BumplessSuppressWindUntilClear = false };
                    if (w.Enabled != orig.Enabled)
                    {
                        next = next.AppendHistory(day, min, FleetAutomationHistoryCategory.EDITS,
                            w.Enabled ? "Program Enabled" : "Program Disabled",
                            "Wind",
                            w.Enabled ? $"Wind enabled (threshold >= {w.ThresholdMps:F1} m/s)" : "Wind disabled by operator");
                    }
                    else
                    {
                        next = next.AppendHistory(day, min, FleetAutomationHistoryCategory.EDITS,
                            "Settings Changed",
                            "Wind",
                            $"Wind >= {w.ThresholdMps:F1} m/s | HWRT: {w.HwrtAction} | Std: {w.StdAction}");
                    }
                }
                break;
            }

            case "SCHEDULE":
            {
                var s = next.Schedule;
                var orig = s;
                FleetAcousticMode? requestedAcoustic = null;
                if (cmd.Payload.TryGetValue("enabled", out var en) && bool.TryParse(en, out bool enabled))
                {
                    s = s with { Enabled = enabled };
                }
                if (cmd.Payload.TryGetValue("startMinuteOfDay", out var sm)
                    && int.TryParse(sm, NumberStyles.Integer, CultureInfo.InvariantCulture, out int startMin))
                {
                    s = s with { StartMinuteOfDay = ((startMin % 1440) + 1440) % 1440 };
                }
                if (cmd.Payload.TryGetValue("endMinuteOfDay", out var em)
                    && int.TryParse(em, NumberStyles.Integer, CultureInfo.InvariantCulture, out int endMin))
                {
                    s = s with { EndMinuteOfDay = ((endMin % 1440) + 1440) % 1440 };
                }
                if (cmd.Payload.TryGetValue("acousticMode", out var am) && Enum.TryParse<FleetAcousticMode>(am, true, out var acMode))
                {
                    requestedAcoustic = acMode;
                }
                if (cmd.Payload.TryGetValue("powerLimitPct", out var pp)
                    && int.TryParse(pp, NumberStyles.Integer, CultureInfo.InvariantCulture, out int powerPct))
                {
                    s = s with { PowerLimitPct = Math.Clamp(powerPct, 0, 115) };
                }

                bool stagedScheduleAcoustic = false;
                if (requestedAcoustic.HasValue)
                {
                    bool windActiveOrTriggering = next.Wind.Enabled
                        && !next.BumplessSuppressWindUntilClear
                        && (next.WindProgramLatched || weather.FreeStreamWindSpeedMps >= next.Wind.ThresholdMps);
                    bool scheduleLive = !next.ManualOverrideHold
                        && s.Enabled
                        && !next.BumplessSuppressScheduleUntilClear
                        && !windActiveOrTriggering
                        && FleetAutomationState.IsMinuteInWindow(min, s.StartMinuteOfDay, s.EndMinuteOfDay);

                    if (scheduleLive && requestedAcoustic.Value != s.AcousticMode)
                    {
                        next = next with
                        {
                            TargetScheduleAcousticMode = requestedAcoustic.Value,
                            ScheduleAcousticTransitionTicks = FleetAutomationState.AcousticTransitionTicks
                        };
                        stagedScheduleAcoustic = true;
                    }
                    else
                    {
                        s = s with { AcousticMode = requestedAcoustic.Value };
                        next = next with
                        {
                            TargetScheduleAcousticMode = null,
                            ScheduleAcousticTransitionTicks = 0
                        };
                    }
                }

                if (s != orig)
                {
                    next = next with { Schedule = s, BumplessSuppressScheduleUntilClear = false };
                    if (s.Enabled != orig.Enabled)
                    {
                        next = next.AppendHistory(day, min, FleetAutomationHistoryCategory.EDITS,
                            s.Enabled ? "Program Enabled" : "Program Disabled",
                            "Schedule",
                            s.Enabled
                                ? $"Schedule enabled ({FleetAutomationState.FormatMinuteOfDay(s.StartMinuteOfDay)} to {FleetAutomationState.FormatMinuteOfDay(s.EndMinuteOfDay)})"
                                : "Schedule disabled by operator");
                    }
                    else
                    {
                        string pwr = s.PowerLimitPct == 0 ? "Parked" : $"{s.PowerLimitPct}%";
                        next = next.AppendHistory(day, min, FleetAutomationHistoryCategory.EDITS,
                            "Settings Changed",
                            "Schedule",
                            $"{FleetAutomationState.FormatMinuteOfDay(s.StartMinuteOfDay)} to {FleetAutomationState.FormatMinuteOfDay(s.EndMinuteOfDay)} | {pwr} | {s.AcousticMode}");
                    }
                }
                else if (stagedScheduleAcoustic)
                {
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.EXECUTING,
                        $"Transitioning Schedule acoustic mode to {requestedAcoustic!.Value}...",
                        estimatedTicksRemaining: FleetAutomationState.AcousticTransitionTicks - 1));
                    return next;
                }
                break;
            }

            case "DEFAULT":
            {
                if (cmd.Payload.TryGetValue("action", out var act)
                    && string.Equals(act, "RUN_PROGRAM", StringComparison.OrdinalIgnoreCase))
                {
                    bool suppressWind = next.Wind.Enabled && weather.FreeStreamWindSpeedMps >= next.Wind.ThresholdMps;
                    bool suppressSchedule = next.Schedule.Enabled
                        && FleetAutomationState.IsMinuteInWindow(min, next.Schedule.StartMinuteOfDay, next.Schedule.EndMinuteOfDay);
                    next = next with
                    {
                        ManualOverrideHold = false,
                        ActiveProgram = FleetAutomationProgramId.DEFAULT,
                        WindProgramLatched = false,
                        WindDwellRemainingMin = 0,
                        BumplessSuppressWindUntilClear = suppressWind,
                        BumplessSuppressScheduleUntilClear = suppressSchedule
                    };
                    string resumeDetail = next.DefaultProgram.RunPosture == FleetDefaultRunPosture.PARKED
                        ? "Override / Hold cleared (bumpless: fleet remains Parked until Spin-Up / Run)."
                        : ((suppressWind || suppressSchedule)
                            ? "Override / Hold cleared (bumpless: holding current settings until next Wind or Schedule transition)."
                            : "Override / Hold cleared (bumpless). Automated program priority active.");
                    next = next.AppendHistory(day, min, FleetAutomationHistoryCategory.TRIGGERS,
                        "Program Resumed",
                        "Fleet",
                        resumeDetail);
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED,
                        resumeDetail));
                    return next;
                }

                var d = next.DefaultProgram;
                var orig = d;
                FleetAcousticMode? requestedAcoustic = null;
                if (cmd.Payload.TryGetValue("runPosture", out var rp) && Enum.TryParse<FleetDefaultRunPosture>(rp, true, out var posture))
                {
                    d = d with { RunPosture = posture };
                }
                if (cmd.Payload.TryGetValue("powerLimitPct", out var pp)
                    && int.TryParse(pp, NumberStyles.Integer, CultureInfo.InvariantCulture, out int powerPct))
                {
                    d = d with { PowerLimitPct = Math.Clamp(powerPct, 50, 115) };
                }
                if (cmd.Payload.TryGetValue("pitchAlgorithm", out var pa) && Enum.TryParse<PitchFeatherAlgorithm>(pa, true, out var pitchAlgo))
                {
                    d = d with { PitchAlgorithm = pitchAlgo };
                }
                if (cmd.Payload.TryGetValue("highWindMode", out var hw) && Enum.TryParse<HighWindOperationMode>(hw, true, out var hwMode))
                {
                    d = d with { HighWindMode = hwMode };
                }
                if (cmd.Payload.TryGetValue("acousticMode", out var am) && Enum.TryParse<FleetAcousticMode>(am, true, out var acMode))
                {
                    requestedAcoustic = acMode;
                }

                bool stagedDefaultAcoustic = false;
                FleetAcousticMode? nextTargetDefaultAcoustic = next.TargetDefaultAcousticMode;
                int nextDefaultAcousticTicks = next.DefaultAcousticTransitionTicks;
                if (requestedAcoustic.HasValue)
                {
                    if (requestedAcoustic.Value != d.AcousticMode)
                    {
                        nextTargetDefaultAcoustic = requestedAcoustic.Value;
                        nextDefaultAcousticTicks = FleetAutomationState.AcousticTransitionTicks;
                        stagedDefaultAcoustic = true;
                    }
                    else
                    {
                        nextTargetDefaultAcoustic = null;
                        nextDefaultAcousticTicks = 0;
                    }
                }

                bool triggerHold = (d.RunPosture == FleetDefaultRunPosture.PARKED && orig.RunPosture != FleetDefaultRunPosture.PARKED)
                    || next.ActiveProgram != FleetAutomationProgramId.DEFAULT;
                bool hasMutation = d != orig || stagedDefaultAcoustic;
                if (hasMutation || (triggerHold && !next.ManualOverrideHold))
                {
                    bool nextHold = next.ManualOverrideHold || triggerHold;
                    next = next with
                    {
                        DefaultProgram = d,
                        ManualOverrideHold = nextHold,
                        ActiveProgram = nextHold ? FleetAutomationProgramId.DEFAULT : next.ActiveProgram,
                        WindProgramLatched = nextHold ? false : next.WindProgramLatched,
                        WindDwellRemainingMin = nextHold ? 0 : next.WindDwellRemainingMin,
                        BumplessSuppressWindUntilClear = nextHold ? false : next.BumplessSuppressWindUntilClear,
                        BumplessSuppressScheduleUntilClear = nextHold ? false : next.BumplessSuppressScheduleUntilClear,
                        TargetDefaultAcousticMode = nextTargetDefaultAcoustic,
                        DefaultAcousticTransitionTicks = nextDefaultAcousticTicks
                    };
                    if (d != orig || (nextHold && !state.ManualOverrideHold))
                    {
                        string summary = d.RunPosture == FleetDefaultRunPosture.PARKED && orig.RunPosture != FleetDefaultRunPosture.PARKED
                            ? "Default set to Spin-Down / Park (holding until RUN PROGRAM)."
                            : (d.RunPosture == FleetDefaultRunPosture.PARKED
                                ? $"Default pre-staged while Parked: {d.PowerLimitPct}% | {d.PitchAlgorithm} | {d.HighWindMode}"
                                : (nextHold
                                    ? $"Default override active: {d.PowerLimitPct}% | {d.PitchAlgorithm} | {d.HighWindMode} (holding until RUN PROGRAM)."
                                    : $"Default: {d.PowerLimitPct}% | {d.PitchAlgorithm} | {d.HighWindMode}"));
                        next = next.AppendHistory(day, min,
                            nextHold ? FleetAutomationHistoryCategory.TRIGGERS : FleetAutomationHistoryCategory.EDITS,
                            nextHold ? "Override / Hold" : "Settings Changed",
                            "Default",
                            summary);
                    }
                }
                else if (requestedAcoustic.HasValue)
                {
                    next = next with
                    {
                        TargetDefaultAcousticMode = nextTargetDefaultAcoustic,
                        DefaultAcousticTransitionTicks = nextDefaultAcousticTicks
                    };
                }

                if (stagedDefaultAcoustic && d == orig)
                {
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(
                        tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.EXECUTING,
                        $"Transitioning Default acoustic mode to {requestedAcoustic!.Value}...",
                        estimatedTicksRemaining: FleetAutomationState.AcousticTransitionTicks - 1));
                    return next;
                }
                break;
            }

            case "AUX_SYSTEMS":
            {
                var aux = next.SafeAuxSystems;
                var orig = aux;
                if (cmd.Payload.TryGetValue("bladeHeaterMode", out var bhRaw)
                    && Enum.TryParse<BladeHeaterMode>(bhRaw, true, out var parsedBh))
                {
                    aux = aux with { BladeHeaterMode = parsedBh };
                }
                if (cmd.Payload.TryGetValue("hvacIntakeMode", out var hiRaw)
                    && Enum.TryParse<HvacRecirculationMode>(hiRaw, true, out var parsedHi))
                {
                    aux = aux with { HvacIntakeMode = parsedHi };
                }
                if (cmd.Payload.TryGetValue("hvacCoolingMode", out var hcRaw)
                    && Enum.TryParse<HvacCoolingMode>(hcRaw, true, out var parsedHc))
                {
                    aux = aux with { HvacCoolingMode = parsedHc };
                }

                if (aux != orig)
                {
                    next = next with { AuxSystems = aux };
                    var parts = new List<string>(3);
                    if (aux.BladeHeaterMode != orig.BladeHeaterMode) parts.Add($"Blade Heaters: {aux.BladeHeaterMode}");
                    if (aux.HvacIntakeMode != orig.HvacIntakeMode) parts.Add($"Intake Damper: {aux.HvacIntakeMode}");
                    if (aux.HvacCoolingMode != orig.HvacCoolingMode) parts.Add($"Active Chiller: {aux.HvacCoolingMode}");
                    next = next.AppendHistory(day, min, FleetAutomationHistoryCategory.EDITS,
                        "Settings Changed",
                        "Aux Systems",
                        string.Join(" | ", parts));
                }
                break;
            }

            default:
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED,
                    $"Unknown fleet automation program '{programRaw}'."));
                return state;
        }

        events.Add(ActionButtonCatalog.CreateReceiptEvent(
            tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED,
            $"Fleet automation {programRaw} updated."));
        return next;
    }

    private static FleetAutomationState ApplySetTurbineRemoteControl(
        FleetAutomationState state,
        CommandEnvelope cmd,
        List<TurbineUnitState> workingTurbines,
        int day,
        int min,
        long tick,
        List<EventEnvelope> events)
    {
        bool returnAll = cmd.Payload.TryGetValue("returnAllEligible", out var ra)
            && string.Equals(ra, "true", StringComparison.OrdinalIgnoreCase);
        if (returnAll)
        {
            int returned = 0;
            for (int i = 0; i < workingTurbines.Count; i++)
            {
                var u = workingTurbines[i];
                if (!u.RemoteFleetControl && !IsFleetAutomationUnitBlocked(u))
                {
                    workingTurbines[i] = u with { RemoteFleetControl = true };
                    returned++;
                }
            }

            if (returned > 0)
            {
                state = state.AppendHistory(day, min, FleetAutomationHistoryCategory.UNITS,
                    "Unit Control Mode",
                    "Fleet",
                    $"Returned {returned} eligible unit{(returned == 1 ? string.Empty : "s")} to Remote / Fleet.");
            }

            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED,
                returned > 0
                    ? $"Returned {returned} eligible unit{(returned == 1 ? string.Empty : "s")} to Remote / Fleet."
                    : "No eligible Local units to return."));
            return state;
        }

        if (string.IsNullOrWhiteSpace(cmd.TargetEntityId))
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED,
                "TargetEntityId is required for SET_TURBINE_REMOTE_CONTROL."));
            return state;
        }

        int idx = workingTurbines.FindIndex(u => string.Equals(u.TurbineId, cmd.TargetEntityId, StringComparison.OrdinalIgnoreCase));
        if (idx < 0)
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED,
                $"Turbine '{cmd.TargetEntityId}' not found."));
            return state;
        }

        bool enableRemote = cmd.Payload.TryGetValue("enabled", out var enRaw)
            && bool.TryParse(enRaw, out bool parsed)
            && parsed;
        var unit = workingTurbines[idx];

        if (IsFleetAutomationUnitBlocked(unit))
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED,
                $"{unit.TurbineId}: Cannot change Remote Control while unit is non-commandable."));
            return state;
        }

        if (unit.RemoteFleetControl != enableRemote)
        {
            // Bumpless transfer when switching Remote / Fleet -> Local:
            // Preserve current active DerateCapPct, PitchAlgorithm, HighWindOperationMode,
            // EnvironmentalOverrides, and ParkedByOperator so nothing jumps unexpectedly.
            workingTurbines[idx] = unit with { RemoteFleetControl = enableRemote };
            string details = enableRemote
                ? $"Switched Local -> Remote / Fleet ({FleetAutomationState.FormatProgramDisplayName(state.ActiveProgram)})."
                : $"Switched Remote / Fleet -> Local (bumpless: {unit.DerateCapPct:F0}%, {unit.PitchAlgorithm}).";
            state = state.AppendHistory(day, min, FleetAutomationHistoryCategory.UNITS,
                "Unit Control Mode",
                unit.TurbineId,
                details);
        }

        events.Add(ActionButtonCatalog.CreateReceiptEvent(
            tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED,
            $"{unit.TurbineId}: Remote Control set to {(enableRemote ? "Remote / Fleet" : "Local")}."));
        return state;
    }

    private static FleetAutomationState EvaluateFleetAutomationActiveProgram(
        FleetAutomationState state,
        WeatherSiteState weather,
        int stepMinutes,
        int applyingUnitCount,
        long tick,
        List<EventEnvelope> events)
    {
        var next = state;
        int day = Math.Max(1, weather.DayNumber);
        int min = Math.Clamp(weather.MinuteOfDay, 0, 1439);

        // Step 2-tick fleet acoustic transitions BEFORE ManualOverrideHold early-return so
        // Default overrides and in-flight Schedule switches always complete and emit COMPLETED receipts.
        if (next.TargetDefaultAcousticMode.HasValue && next.DefaultAcousticTransitionTicks > 0)
        {
            int rem = next.DefaultAcousticTransitionTicks - 1;
            if (rem <= 0)
            {
                var committed = next.TargetDefaultAcousticMode.Value;
                string label = committed == FleetAcousticMode.LOW_NOISE ? "Low-Noise" : "Standard";
                next = next with
                {
                    DefaultProgram = next.DefaultProgram with { AcousticMode = committed },
                    TargetDefaultAcousticMode = null,
                    DefaultAcousticTransitionTicks = 0
                };
                next = next.AppendHistory(day, min, FleetAutomationHistoryCategory.EDITS,
                    "Settings Changed",
                    "Default",
                    $"Acoustic mode set to {label}.");
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    actionBtnTag: committed == FleetAcousticMode.LOW_NOISE
                        ? "ACTION_BTN:FLEET:AUTO_DEF_AC_LOW"
                        : "ACTION_BTN:FLEET:AUTO_DEF_AC_STD",
                    commandType: CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
                    kind: ActionButtonKind.STATEFUL,
                    targetEntityId: null,
                    mutexGroupKey: "PLANT:FLEET_AUTO:DEF_AC",
                    progressState: ActuatorProgressState.COMPLETED,
                    statusMessage: $"Fleet Default acoustic mode set to {label}."));
            }
            else
            {
                next = next with { DefaultAcousticTransitionTicks = rem };
            }
        }

        if (next.TargetScheduleAcousticMode.HasValue && next.ScheduleAcousticTransitionTicks > 0)
        {
            int rem = next.ScheduleAcousticTransitionTicks - 1;
            if (rem <= 0)
            {
                var committed = next.TargetScheduleAcousticMode.Value;
                string label = committed == FleetAcousticMode.LOW_NOISE ? "Low-Noise" : "Standard";
                next = next with
                {
                    Schedule = next.Schedule with { AcousticMode = committed },
                    TargetScheduleAcousticMode = null,
                    ScheduleAcousticTransitionTicks = 0
                };
                next = next.AppendHistory(day, min, FleetAutomationHistoryCategory.EDITS,
                    "Settings Changed",
                    "Schedule",
                    $"Acoustic mode set to {label}.");
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    actionBtnTag: committed == FleetAcousticMode.LOW_NOISE
                        ? "ACTION_BTN:FLEET:AUTO_SCHED_LOW"
                        : "ACTION_BTN:FLEET:AUTO_SCHED_STD",
                    commandType: CommandType.UPDATE_FLEET_AUTOMATION_PROGRAMS,
                    kind: ActionButtonKind.STATEFUL,
                    targetEntityId: null,
                    mutexGroupKey: "PLANT:FLEET_AUTO:SCHED_AC",
                    progressState: ActuatorProgressState.COMPLETED,
                    statusMessage: $"Fleet Schedule acoustic mode set to {label}."));
            }
            else
            {
                next = next with { ScheduleAcousticTransitionTicks = rem };
            }
        }

        if (next.ManualOverrideHold)
        {
            return next with
            {
                ActiveProgram = FleetAutomationProgramId.DEFAULT,
                WindProgramLatched = false,
                WindDwellRemainingMin = 0,
                BumplessSuppressWindUntilClear = false,
                BumplessSuppressScheduleUntilClear = false
            };
        }

        bool windLatched = next.WindProgramLatched;
        int dwellRem = next.WindDwellRemainingMin;
        bool suppressWind = next.BumplessSuppressWindUntilClear;
        bool suppressSchedule = next.BumplessSuppressScheduleUntilClear;

        if (!next.Wind.Enabled)
        {
            windLatched = false;
            dwellRem = 0;
            suppressWind = false;
        }
        else if (suppressWind)
        {
            double releaseThreshold = next.Wind.ThresholdMps - FleetAutomationState.WindReleaseDeadbandMps;
            if (weather.FreeStreamWindSpeedMps <= releaseThreshold)
            {
                suppressWind = false;
            }
            windLatched = false;
            dwellRem = 0;
        }
        else if (weather.FreeStreamWindSpeedMps >= next.Wind.ThresholdMps)
        {
            windLatched = true;
            dwellRem = FleetAutomationState.WindReleaseDwellMin;
        }
        else if (windLatched)
        {
            double releaseThreshold = next.Wind.ThresholdMps - FleetAutomationState.WindReleaseDeadbandMps;
            if (weather.FreeStreamWindSpeedMps <= releaseThreshold)
            {
                dwellRem = Math.Max(0, dwellRem - Math.Max(1, stepMinutes));
                if (dwellRem == 0)
                {
                    windLatched = false;
                }
            }
            else
            {
                dwellRem = FleetAutomationState.WindReleaseDwellMin;
            }
        }

        bool inScheduleWindow = next.Schedule.Enabled
            && FleetAutomationState.IsMinuteInWindow(min, next.Schedule.StartMinuteOfDay, next.Schedule.EndMinuteOfDay);
        if (!inScheduleWindow)
        {
            suppressSchedule = false;
        }
        bool scheduleActive = inScheduleWindow && !suppressSchedule;

        var nextProgram = windLatched
            ? FleetAutomationProgramId.WIND
            : (scheduleActive ? FleetAutomationProgramId.SCHEDULE : FleetAutomationProgramId.DEFAULT);

        if (nextProgram != next.ActiveProgram)
        {
            string progName = FleetAutomationState.FormatProgramDisplayName(nextProgram);
            string detail = nextProgram switch
            {
                FleetAutomationProgramId.WIND =>
                    $"Wind {weather.FreeStreamWindSpeedMps:F1} m/s >= {next.Wind.ThresholdMps:F1} m/s ({applyingUnitCount} units applying).",
                FleetAutomationProgramId.SCHEDULE =>
                    $"Window {FleetAutomationState.FormatMinuteOfDay(next.Schedule.StartMinuteOfDay)} to {FleetAutomationState.FormatMinuteOfDay(next.Schedule.EndMinuteOfDay)} active ({applyingUnitCount} units applying).",
                _ =>
                    $"Fallback to Default ({(next.DefaultProgram.RunPosture == FleetDefaultRunPosture.PARKED ? "Parked" : $"{next.DefaultProgram.PowerLimitPct}%")}, {applyingUnitCount} units applying)."
            };
            next = next.AppendHistory(day, min, FleetAutomationHistoryCategory.TRIGGERS,
                "Program Activated",
                progName,
                detail);
        }

        return next with
        {
            ActiveProgram = nextProgram,
            WindProgramLatched = windLatched,
            WindDwellRemainingMin = dwellRem,
            BumplessSuppressWindUntilClear = suppressWind,
            BumplessSuppressScheduleUntilClear = suppressSchedule
        };
    }

    private static TurbineUnitState ReconcileTurbineWithFleetAutomation(
        TurbineUnitState unit,
        FleetAutomationState fleetAuto,
        TurbineModelCapabilities caps,
        WeatherSiteState weather,
        PlantBessGridState plantState,
        bool plantEmergencyActive,
        IReadOnlyDictionary<string, TurbineModelPreset>? turbineModels)
    {
        if (!unit.RemoteFleetControl
            || plantEmergencyActive
            || IsFleetAutomationUnitBlocked(unit)
            || TurbineLockoutPolicy.IsInActiveTransition(unit))
        {
            return unit;
        }

        double flexMin = caps.FlexibleRatingMinPct;
        double flexMax = caps.FlexibleRatingMaxBoostPct;

        bool desiredPark;
        double desiredPowerPct;
        PitchFeatherAlgorithm desiredPitch;
        HighWindOperationMode desiredHwrt;
        bool desiredLowNoise;

        switch (fleetAuto.ActiveProgram)
        {
            case FleetAutomationProgramId.WIND:
                desiredPitch = fleetAuto.Wind.PitchAlgorithm;
                if (caps.HighWindRideThroughSupported)
                {
                    if (fleetAuto.Wind.HwrtAction == FleetWindHwrtAction.PARK)
                    {
                        desiredPark = true;
                        desiredPowerPct = unit.DerateCapPct;
                        desiredHwrt = HighWindOperationMode.STANDARD_CUTOUT;
                    }
                    else
                    {
                        desiredPark = false;
                        desiredPowerPct = Math.Clamp(85.0, flexMin, flexMax);
                        desiredHwrt = HighWindOperationMode.HIGH_WIND_RIDE_THROUGH;
                    }
                }
                else
                {
                    desiredHwrt = HighWindOperationMode.STANDARD_CUTOUT;
                    if (fleetAuto.Wind.StdAction == FleetWindStdAction.PARK)
                    {
                        desiredPark = true;
                        desiredPowerPct = unit.DerateCapPct;
                    }
                    else
                    {
                        desiredPark = false;
                        double targetPct = fleetAuto.Wind.StdAction == FleetWindStdAction.DERATE_50 ? 50.0 : 70.0;
                        desiredPowerPct = Math.Clamp(targetPct, flexMin, flexMax);
                    }
                }
                desiredLowNoise = fleetAuto.DefaultProgram.AcousticMode == FleetAcousticMode.LOW_NOISE;
                break;

            case FleetAutomationProgramId.SCHEDULE:
                desiredPitch = fleetAuto.DefaultProgram.PitchAlgorithm;
                desiredHwrt = caps.HighWindRideThroughSupported
                    ? fleetAuto.DefaultProgram.HighWindMode
                    : HighWindOperationMode.STANDARD_CUTOUT;
                if (fleetAuto.Schedule.PowerLimitPct <= 0)
                {
                    desiredPark = true;
                    desiredPowerPct = unit.DerateCapPct;
                }
                else
                {
                    desiredPark = false;
                    desiredPowerPct = Math.Clamp(fleetAuto.Schedule.PowerLimitPct, flexMin, flexMax);
                }
                desiredLowNoise = fleetAuto.Schedule.AcousticMode == FleetAcousticMode.LOW_NOISE;
                break;

            default:
                desiredPitch = fleetAuto.DefaultProgram.PitchAlgorithm;
                desiredHwrt = caps.HighWindRideThroughSupported
                    ? fleetAuto.DefaultProgram.HighWindMode
                    : HighWindOperationMode.STANDARD_CUTOUT;
                desiredPark = fleetAuto.DefaultProgram.RunPosture == FleetDefaultRunPosture.PARKED;
                desiredPowerPct = Math.Clamp(fleetAuto.DefaultProgram.PowerLimitPct, flexMin, flexMax);
                desiredLowNoise = fleetAuto.DefaultProgram.AcousticMode == FleetAcousticMode.LOW_NOISE;
                break;
        }

        var next = unit;
        var prevEnv = next.SafeEnvironmentalOverrides;
        if (prevEnv.LowNoiseEnabled != desiredLowNoise)
        {
            next = next with
            {
                EnvironmentalOverrides = new TurbineEnvironmentalOverrides(LowNoiseEnabled: desiredLowNoise)
            };
        }

        var aux = fleetAuto.SafeAuxSystems;
        if (caps.HasBladeHeaterSystem && !next.BladeHeaterFaulted && next.BladeHeaterMode != aux.BladeHeaterMode)
        {
            next = next with { BladeHeaterMode = aux.BladeHeaterMode };
        }
        if (caps.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT && !next.HvacDamperJammed && next.HvacRecirculationMode != aux.HvacIntakeMode)
        {
            next = next with { HvacRecirculationMode = aux.HvacIntakeMode };
        }
        if (caps.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER && !next.HvacCoolingFaulted && next.HvacCoolingMode != aux.HvacCoolingMode)
        {
            next = next with { HvacCoolingMode = aux.HvacCoolingMode };
        }

        if (next.PitchAlgorithm != desiredPitch && next.TargetPitchAlgorithm != desiredPitch)
        {
            next = next with
            {
                TargetPitchAlgorithm = desiredPitch,
                PitchAlgorithmTransitionTicks = 2
            };
        }

        if (next.HighWindOperationMode != desiredHwrt)
        {
            next = next with { HighWindOperationMode = desiredHwrt };
        }

        bool allowDerateUpdate = !desiredPark || fleetAuto.ActiveProgram == FleetAutomationProgramId.DEFAULT;
        if (allowDerateUpdate)
        {
            bool preserveBoostBackoff = desiredPowerPct > 100.0 && next.BoostAutoBackoffActive;
            bool alreadyAtTarget = Math.Abs(next.DerateCapPct - desiredPowerPct) <= 0.25 && !next.TargetDerateCapPct.HasValue;
            bool alreadyRampingToTarget = next.TargetDerateCapPct.HasValue && Math.Abs(next.TargetDerateCapPct.Value - desiredPowerPct) <= 0.25;
            if (!preserveBoostBackoff && !alreadyAtTarget && !alreadyRampingToTarget)
            {
                next = next with
                {
                    TargetDerateCapPct = desiredPowerPct,
                    BoostAutoBackoffActive = desiredPowerPct <= 100.0 ? false : next.BoostAutoBackoffActive
                };
            }
        }

        if (desiredPark && !next.ParkedByOperator && !TurbineLockoutPolicy.IsSpinningDown(next.TransitionPhase))
        {
            double localWindMps = weather.TurbineWindSamples.TryGetValue(next.TurbineId, out var ws)
                ? ws.EffectiveWindSpeedMps
                : weather.FreeStreamWindSpeedMps;
            var (nominalDown, _) = ResolveNominalInertiaTicks(next, turbineModels);
            var (pitchTicks, _) = ComputeSpinDownStageTicks(next, localWindMps, nominalDown, isEmergencyBraking: false);
            next = next with
            {
                TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH,
                TransitionTicksRemaining = pitchTicks,
                TransitionTotalTicks = pitchTicks,
                SpinDownEmergencyBraking = false
            };
        }
        else if (!desiredPark
            && next.ParkedByOperator
            && fleetAuto.DefaultProgram.RunPosture != FleetDefaultRunPosture.PARKED
            && !next.ManualFeatherOverride
            && !next.EffectiveRotorLockPinEngaged
            && !next.HighWindCutOutLatched
            && TurbineLockoutPolicy.GetBlockingRestartLockouts(next.LockoutReasons) == TurbineLockoutReason.None
            && IsTurbineFeederEnergized(next, plantState, out _))
        {
            next = next with
            {
                ParkedByOperator = false,
                TransitionPhase = TurbineTransitionPhase.STARTING_YAW_ALIGNMENT,
                TransitionTicksRemaining = 1,
                TransitionTotalTicks = 1
            };
        }

        return next;
    }
}
