using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    private static List<OtControllerRuntimeState> EnsureMutableControllerStates(
        ref IReadOnlyList<OtControllerRuntimeState> states)
    {
        if (states is List<OtControllerRuntimeState> mutable)
        {
            return mutable;
        }
        var copy = states.ToList();
        states = copy;
        return copy;
    }

    private static IReadOnlyList<OtControllerRuntimeState> InitializeAndAdvanceTurbineControllers(
        TurbineUnitState current,
        long tick,
        List<EventEnvelope> events,
        out IReadOnlyList<ControllerModuleDefinition> ctrlDefs)
    {
        ctrlDefs = ControllerModuleCatalog.CreateTurbineModules(current.TurbineId, current.Archetype);
        var ensured = OtControllerPolicy.EnsureStates(current.ControllerStates, ctrlDefs);
        bool anyRebooting = false;
        for (int i = 0; i < ensured.Count; i++)
        {
            if (ensured[i].RebootTicksRemaining > 0)
            {
                anyRebooting = true;
                break;
            }
        }
        if (!anyRebooting)
        {
            return ensured;
        }
        var mutable = ensured.ToList();
        OtControllerPolicy.AdvanceRebootCountdowns(
            mutable,
            ctrlDefs,
            tick,
            EngineId.TURBINE_SUBSYSTEMS,
            eventIdPrefix: "tur",
            events);
        return mutable;
    }

    private static bool TryHandleTurbineControllerServiceCompletion(
        ref TurbineUnitState current,
        EventEnvelope ev,
        long tick,
        ref IReadOnlyList<OtControllerRuntimeState> ctrlStates)
    {
        if (!string.Equals(ev.EventType, EventTypes.WorkOrderCompleted, StringComparison.Ordinal)
            || ev.Metadata is null
            || !ev.Metadata.TryGetValue(EventMetadataKeys.TemplateId, out string? tpl)
            || (!string.Equals(tpl, "pw-ot-controller-inspect", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(tpl, "pw-ot-controller-test", StringComparison.OrdinalIgnoreCase)
                && !string.Equals(tpl, "pw-ot-controller-service", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        var mutable = EnsureMutableControllerStates(ref ctrlStates);
        if (!OtControllerPolicy.TryApplyControllerWorkOrderCompletion(
                ev,
                tick,
                mutable,
                Array.Empty<ControllerModuleDefinition>(),
                allowIedRelayService: false,
                out string? servicedCtrlId))
        {
            return false;
        }

        if (servicedCtrlId is not null
            && servicedCtrlId.EndsWith("-PLC-CONV", StringComparison.OrdinalIgnoreCase))
        {
            current = current with { PlcHeartbeatOk = true };
        }

        return true;
    }

    private static bool TryHandleTurbineControllerCommand(
        ref TurbineUnitState current,
        CommandEnvelope cmd,
        long tick,
        IReadOnlyList<ControllerModuleDefinition> ctrlDefs,
        ref IReadOnlyList<OtControllerRuntimeState> ctrlStates,
        List<EventEnvelope> events)
    {
        if (!OtControllerPolicy.IsControllerCommand(cmd.CommandType)) return false;

        string? ctrlId = OtControllerPolicy.ResolveCommandControllerModuleId(cmd);
        int ci = OtControllerPolicy.FindIndex(ctrlStates, ctrlId);
        if (ci < 0) return false;

        var mutable = EnsureMutableControllerStates(ref ctrlStates);
        var def = ctrlDefs[ci];
        var st = mutable[ci];

        switch (cmd.CommandType)
        {
            case CommandType.REBOOT_OT_CONTROLLER:
                if (TurbineLockoutPolicy.HasLoto(current.LockoutReasons))
                {
                    EmitLotoBlockedAdvisory(events, current, tick);
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: LOTO active."));
                    return true;
                }
                if (current.HasLockout(TurbineLockoutReason.EmergencyStop) || TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(current.LockoutReasons))
                {
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Safety lockout active."));
                    return true;
                }
                if (st.RebootTicksRemaining > 0)
                {
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Reboot already in progress."));
                    return true;
                }
                bool isCritical = OtControllerPolicy.IsControlCritical(def);
                bool isLive = current.BreakerClosed
                    || current.SafeTelemetry.RotorRpm > 0.5
                    || current.OperationalState is TurbineOperationalState.NOMINAL
                        or TurbineOperationalState.POWER_MAX
                        or TurbineOperationalState.DERATED
                        or TurbineOperationalState.CURTAILMENT;
                bool inducedSafeStop = isCritical && isLive;
                if (inducedSafeStop)
                {
                    current = AbortInProgressTurbineActuators(current, tick, events, "plc_abort.ctrl_reboot", $"{current.TurbineId}: Control PLC reboot ({def.ControllerModuleId}) forced safe stop.");
                    if (def.ControllerModuleId.EndsWith("-PLC-CONV", StringComparison.OrdinalIgnoreCase))
                    {
                        current = current with
                        {
                            BreakerClosed = false,
                            PlcHeartbeatOk = false,
                            TransitionPhase = TurbineTransitionPhase.PLC_REBOOTING,
                            TransitionTicksRemaining = OtControllerPolicy.DefaultRebootDurationTicks
                        };
                    }
                    else
                    {
                        current = current with
                        {
                            BreakerClosed = false,
                            OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                            ActivePowerMw = 0.0,
                            Telemetry = current.SafeTelemetry with { PitchAngleDeg = Math.Max(current.SafeTelemetry.PitchAngleDeg, 85.0) }
                        };
                    }
                    events.Add(OtControllerPolicy.CreateRebootSafeStopAlarm(
                        sourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        eventId: $"tur-ctrl-safestop-{def.ControllerModuleId}-t{tick}",
                        tick: tick,
                        targetEntityId: current.TurbineId,
                        controllerModuleId: def.ControllerModuleId,
                        detailText: $"Live reboot of control-critical controller forced {current.TurbineId} into safe stop/standby."));
                }
                mutable[ci] = (st with
                {
                    RebootTicksRemaining = OtControllerPolicy.DefaultRebootDurationTicks,
                    RebootInducedSafeStop = inducedSafeStop
                }).WithAppendedEvent(new OtControllerEventRecord(
                    tick,
                    "REBOOT-START",
                    "REBOOT",
                    inducedSafeStop
                        ? $"Control-critical reboot forced safe stop ({OtControllerPolicy.DefaultRebootDurationTicks} min)."
                        : $"Live controller reboot initiated ({OtControllerPolicy.DefaultRebootDurationTicks} min)."));
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    cmd,
                    ActuatorProgressState.EXECUTING,
                    inducedSafeStop
                        ? $"{def.ControllerModuleId}: Rebooting (unit safe-stopped)."
                        : $"{def.ControllerModuleId}: Rebooting live.",
                    estimatedTicksRemaining: OtControllerPolicy.DefaultRebootDurationTicks));
                return true;

            case CommandType.RUN_CONTROLLER_DIAGNOSTIC:
                OtControllerPolicy.ExecutePlcDiagnostic(
                    cmd,
                    tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    eventIdPrefix: "tur",
                    def,
                    current.TurbineId,
                    current.Sensors,
                    mutable,
                    ci,
                    events);
                return true;

            case CommandType.FORCE_POLL_RTU:
                OtControllerPolicy.ExecuteForcePollRtu(
                    cmd,
                    tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    def,
                    current.TurbineId,
                    mutable,
                    ci,
                    events);
                return true;

            case CommandType.RESET_IED_86_LOCKOUT:
            case CommandType.SET_PIDS_ZONE_BYPASS:
            case CommandType.SET_PACS_ACCESS_CONTROL:
            case CommandType.SET_OT_IDS_ISOLATION:
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    cmd,
                    ActuatorProgressState.REJECTED,
                    $"{def.ControllerModuleId}: Command {cmd.CommandType} is not supported on turbine controller ({def.Kind})."));
                return true;

            case CommandType.DEBUG_SET_CONTROLLER_STATE:
                if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS)
                {
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{def.ControllerModuleId}: Debug command requires DEBUG_TOOLS issuer."));
                    return true;
                }
                string dbgAction = cmd.Payload.TryGetValue(CommandPayloadKeys.Action, out var rawDbgAct) ? rawDbgAct.Trim().ToUpperInvariant() : string.Empty;
                bool isConvPlc = def.ControllerModuleId.EndsWith("-PLC-CONV", StringComparison.OrdinalIgnoreCase);
                switch (dbgAction)
                {
                    case "SOFT_FAULT":
                        mutable[ci] = (st with { SoftFaultActive = true })
                            .WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-SOFT", "FAULT", $"[DEBUG] Soft fault injected on {def.ControllerModuleId}."));
                        if (isConvPlc) current = current with { PlcHeartbeatOk = false };
                        events.Add(OtControllerPolicy.CreateCommsLossAlarm(
                            EngineId.TURBINE_SUBSYSTEMS,
                            $"otc-flt-{def.ControllerModuleId}-SYS-205-t{tick}",
                            tick,
                            current.TurbineId,
                            def.ControllerModuleId,
                            "Controller communications fault active (child telemetry blind)."));
                        return true;
                    case "HARDWARE_FAULT":
                        mutable[ci] = (st with { HardwareFaultActive = true })
                            .WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-HW", "FAULT", $"[DEBUG] Hardware fault injected on {def.ControllerModuleId}."));
                        if (isConvPlc) current = current with { PlcHeartbeatOk = false };
                        events.Add(OtControllerPolicy.CreateHardwareFaultAlarm(
                            EngineId.TURBINE_SUBSYSTEMS,
                            $"otc-flt-{def.ControllerModuleId}-SYS-410-t{tick}",
                            tick,
                            current.TurbineId,
                            def.ControllerModuleId,
                            "Hardware card failure detected."));
                        return true;
                    case "BUFFER_STALL":
                        mutable[ci] = (st with { BufferStalled = true, BufferedFrameCount = 16, PollSuccessPct = 38.0 })
                            .WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-STALL", "RTU_POLL", $"[DEBUG] Telemetry buffer stall injected on {def.ControllerModuleId}."));
                        events.Add(OtControllerPolicy.CreateBufferStallAlarm(
                            EngineId.TURBINE_SUBSYSTEMS,
                            $"otc-flt-{def.ControllerModuleId}-SYS-214-t{tick}",
                            tick,
                            current.TurbineId,
                            def.ControllerModuleId,
                            "Telemetry polling buffer stalled."));
                        return true;
                    case "HEAL":
                        mutable[ci] = (st with
                        {
                            SoftFaultActive = false,
                            HardwareFaultActive = false,
                            CatastropheFaultActive = false,
                            BufferStalled = false,
                            BufferedFrameCount = 0,
                            PollSuccessPct = 100.0,
                            RebootTicksRemaining = 0,
                            RebootInducedSafeStop = false
                        }).WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-HEAL", "RECOVERY", $"[DEBUG] Controller restored to nominal state on {def.ControllerModuleId}."));
                        if (isConvPlc) current = current with { PlcHeartbeatOk = true };
                        return true;
                    default:
                        return true;
                }

            default:
                return false;
        }
    }

    private static void ApplyTurbineControllerWrench(
        ref TurbineUnitState current,
        EventEnvelope ev,
        long tick,
        ref IReadOnlyList<OtControllerRuntimeState> ctrlStatesRef,
        List<EventEnvelope> events)
    {
        if (TurbineLockoutPolicy.HasLoto(current.LockoutReasons))
        {
            return;
        }
        var ctrlStates = EnsureMutableControllerStates(ref ctrlStatesRef);

        ev.Metadata!.TryGetValue("wrenchId", out string? wrenchId);
        ev.Metadata.TryGetValue("alarmCode", out string? wCode);
        ev.Metadata.TryGetValue("alarmText", out string? wText);
        ev.Metadata.TryGetValue("controllerModuleId", out string? metaCtrlId);
        bool remoteReset = ev.Metadata.TryGetValue("remoteResetClears", out var rr)
            && string.Equals(rr, "true", StringComparison.OrdinalIgnoreCase);

        if (string.Equals(wrenchId, "controller-hardware-card-failure", StringComparison.OrdinalIgnoreCase) || !remoteReset)
        {
            int hwIdx = OtControllerPolicy.FindIndex(ctrlStates, metaCtrlId);
            if (hwIdx < 0) hwIdx = OtControllerPolicy.FindIndex(ctrlStates, TurbineControllerIds.For(current.TurbineId).IoDrvt);
            if (hwIdx < 0) return;

            var st = ctrlStates[hwIdx];
            ctrlStates[hwIdx] = (st with { HardwareFaultActive = true })
                .WithAppendedEvent(new OtControllerEventRecord(tick, "HW-FAULT", "FAULT", wText ?? $"Permanent hardware card failure on {st.ControllerModuleId}."));
            events.Add(OtControllerPolicy.CreateHardwareFaultAlarm(
                sourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                eventId: $"otc-flt-{st.ControllerModuleId}-{(string.IsNullOrWhiteSpace(wCode) ? "SYS-410" : wCode)}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                controllerModuleId: st.ControllerModuleId,
                detailText: string.IsNullOrWhiteSpace(wText) ? "Hardware card failure detected." : FormatWrenchAlarmText(wText, "Hardware card failure detected."),
                eventTypeOverride: "TURBINE_CONTROLLER_WRENCH_FAULT"));
            return;
        }

        if (string.Equals(wrenchId, "nacelle-io-module-comms-loss", StringComparison.OrdinalIgnoreCase))
        {
            int ioIdx = OtControllerPolicy.FindIndex(ctrlStates, TurbineControllerIds.For(current.TurbineId).IoNenv);
            if (ioIdx < 0) return;

            var st = ctrlStates[ioIdx];
            ctrlStates[ioIdx] = (st with { SoftFaultActive = true })
                .WithAppendedEvent(new OtControllerEventRecord(tick, "COMMS-DROP", "FAULT", wText ?? $"Nacelle environmental I/O comms loss on {st.ControllerModuleId}."));
            events.Add(OtControllerPolicy.CreateCommsLossAlarm(
                sourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                eventId: $"otc-flt-{st.ControllerModuleId}-{(string.IsNullOrWhiteSpace(wCode) ? "SYS-205" : wCode)}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                controllerModuleId: st.ControllerModuleId,
                detailText: string.IsNullOrWhiteSpace(wText) ? "Nacelle I/O module communications lost; child telemetry blind." : FormatWrenchAlarmText(wText, "Nacelle I/O module communications lost; child telemetry blind."),
                eventTypeOverride: "TURBINE_CONTROLLER_WRENCH_FAULT"));
            return;
        }

        current = current with { PlcHeartbeatOk = false };
        int convIdx = OtControllerPolicy.FindIndex(ctrlStates, TurbineControllerIds.For(current.TurbineId).PlcConv);
        if (convIdx >= 0)
        {
            var st = ctrlStates[convIdx];
            ctrlStates[convIdx] = (st with { SoftFaultActive = true })
                .WithAppendedEvent(new OtControllerEventRecord(tick, "WDT-HANG", "FAULT", wText ?? $"Watchdog freeze detected on {st.ControllerModuleId}."));
        }
        string convId = TurbineControllerIds.For(current.TurbineId).PlcConv;
        events.Add(ScadaEventEmitter.Turbine.EmitAltTurbPlcWatchdogTimeout(
            eventId: $"otc-flt-{convId}-{(string.IsNullOrWhiteSpace(wCode) ? "SYS-301" : wCode)}-t{tick}",
            tick: tick,
            targetEntityId: current.TurbineId,
            unitId: current.TurbineId,
            controllerModuleId: convId,
            metadata: new Dictionary<string, string>
            {
                [EventMetadataKeys.ControllerModuleId] = convId,
                [EventMetadataKeys.SensorSource] = $"OT Controller Supervisor ({convId})"
            }));
    }

    internal const string CatastrophicCommsEventCode = "CAT-COMMS";

    /// <summary>
    /// Drops affected nacelle Tier-3 OT controllers to COMMS_LOSS during a nacelle fire or catastrophic
    /// mechanical failure while leaving tower-base PLC-CONV online so SCADA still confirms MV breaker
    /// OPEN and 0.0 MW (BL-182).
    /// </summary>
    private static TurbineUnitState SyncCatastrophicNacelleControllers(
        TurbineUnitState current,
        long tick,
        List<SubsystemSupervisionRecord> childSupervision)
    {
        if (!current.NacelleFireActive && !current.CatastrophicFailure)
        {
            return current;
        }

        var ctrlIds = TurbineControllerIds.For(current.TurbineId);
        var ctrlDefs = ControllerModuleCatalog.CreateTurbineModules(current.TurbineId, current.Archetype);
        var ensured = OtControllerPolicy.EnsureStates(current.ControllerStates, ctrlDefs);
        List<OtControllerRuntimeState>? updated = null;

        string summary = current.NacelleFireActive
            ? "Nacelle fire severed field telemetry link (COMMS_LOSS)."
            : "Catastrophic mechanical failure severed nacelle controller link (COMMS_LOSS).";

        for (int i = 0; i < ensured.Count; i++)
        {
            var st = ensured[i];
            // Tower-base PLC-CONV MUST remain online so SCADA confirms MV breaker OPEN and 0.0 MW.
            if (string.Equals(st.ControllerModuleId, ctrlIds.PlcConv, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            // Yaw controller stays online unless fire damages nacelle harness/comms.
            if (!current.NacelleFireActive
                && string.Equals(st.ControllerModuleId, ctrlIds.PlcYawn, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            if (!st.HardwareFaultActive)
            {
                updated ??= ensured.ToList();
                updated[i] = (st with
                {
                    HardwareFaultActive = true,
                    CatastropheFaultActive = true
                })
                    .WithAppendedEvent(new OtControllerEventRecord(
                        tick,
                        CatastrophicCommsEventCode,
                        "CATASTROPHE",
                        summary));
            }

            string modId = st.ControllerModuleId;
            for (int di = 0; di < ctrlDefs.Count; di++)
            {
                if (string.Equals(ctrlDefs[di].ControllerModuleId, st.ControllerModuleId, StringComparison.OrdinalIgnoreCase))
                {
                    modId = ctrlDefs[di].SupervisionModuleId;
                    break;
                }
            }
            for (int si = 0; si < childSupervision.Count; si++)
            {
                if (string.Equals(childSupervision[si].ModuleId, modId, StringComparison.OrdinalIgnoreCase)
                    && childSupervision[si].HealthState != SupervisionHealthState.COMMS_LOSS)
                {
                    childSupervision[si] = childSupervision[si] with
                    {
                        HealthState = SupervisionHealthState.COMMS_LOSS,
                        ConsecutiveFaultCount = Math.Max(1, childSupervision[si].ConsecutiveFaultCount),
                        LastFaultSummary = summary
                    };
                }
            }
        }

        return updated is not null ? current with { ControllerStates = updated } : current;
    }

    /// <summary>
    /// Clears catastrophe-induced COMMS_LOSS hardware faults on nacelle Tier-3 controllers once
    /// corrective repair has cleared both <c>CatastrophicFailure</c> and <c>NacelleFireActive</c>.
    /// Preserves any independent non-catastrophe controller faults.
    /// </summary>
    internal static TurbineUnitState RestoreCatastropheFaultedNacelleControllers(
        TurbineUnitState current,
        long tick)
    {
        if (current.CatastrophicFailure || current.NacelleFireActive)
        {
            return current;
        }

        var existing = current.ControllerStates;
        if (existing is null || existing.Count == 0)
        {
            return current;
        }

        List<OtControllerRuntimeState>? updated = null;
        for (int i = 0; i < existing.Count; i++)
        {
            var st = existing[i];
            if (!st.HardwareFaultActive)
            {
                if (st.CatastropheFaultActive)
                {
                    updated ??= existing.ToList();
                    updated[i] = st with { CatastropheFaultActive = false };
                }
                continue;
            }

            bool isCatastropheFault = st.CatastropheFaultActive
                || IsLatestFaultOrRecoveryCatComms(st.SafeEventLog);
            if (!isCatastropheFault)
            {
                continue;
            }

            updated ??= existing.ToList();
            updated[i] = (st with
            {
                HardwareFaultActive = false,
                CatastropheFaultActive = false
            })
                .WithAppendedEvent(new OtControllerEventRecord(
                    tick,
                    "CAT-RESTORE",
                    "RECOVERY",
                    "Nacelle controller link restored following corrective overhaul."));
        }

        return updated is not null ? current with { ControllerStates = updated } : current;
    }

    private static bool IsLatestFaultOrRecoveryCatComms(IReadOnlyList<OtControllerEventRecord> log)
    {
        for (int i = log.Count - 1; i >= 0; i--)
        {
            var entry = log[i];
            bool isRelevant = entry.Category is "CATASTROPHE" or "FAULT" or "RECOVERY" or "MAINTENANCE"
                || string.Equals(entry.Code, CatastrophicCommsEventCode, StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry.Code, "CAT-RESTORE", StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry.Code, "DBG-HW", StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry.Code, "DBG-HEAL", StringComparison.OrdinalIgnoreCase)
                || string.Equals(entry.Code, "SVC-REPAIR", StringComparison.OrdinalIgnoreCase);
            if (isRelevant)
            {
                return string.Equals(entry.Code, CatastrophicCommsEventCode, StringComparison.OrdinalIgnoreCase);
            }
        }
        return false;
    }
}
