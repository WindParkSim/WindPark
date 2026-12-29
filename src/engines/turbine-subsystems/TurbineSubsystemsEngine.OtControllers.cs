using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    private static List<OtControllerRuntimeState> InitializeAndAdvanceTurbineControllers(
        TurbineUnitState current,
        long tick,
        List<EventEnvelope> events,
        out IReadOnlyList<ControllerModuleDefinition> ctrlDefs)
    {
        ctrlDefs = ControllerModuleCatalog.CreateTurbineModules(current.TurbineId, current.Archetype);
        var ctrlStates = OtControllerPolicy.EnsureStates(current.ControllerStates, ctrlDefs).ToList();

        for (int ci = 0; ci < ctrlStates.Count; ci++)
        {
            var st = ctrlStates[ci];
            if (st.RebootTicksRemaining <= 0) continue;

            int rem = st.RebootTicksRemaining - 1;
            if (rem <= 0)
            {
                bool hwPersists = st.HardwareFaultActive;
                st = (st with
                {
                    RebootTicksRemaining = 0,
                    SoftFaultActive = false,
                    BufferStalled = false,
                    BufferedFrameCount = 0,
                    RebootInducedSafeStop = false,
                    PollSuccessPct = hwPersists ? st.PollSuccessPct : 100.0
                }).WithAppendedEvent(new OtControllerEventRecord(
                    tick,
                    hwPersists ? "REBOOT-HW-PERSIST" : "REBOOT-OK",
                    "REBOOT",
                    hwPersists
                        ? $"{st.ControllerModuleId}: Reboot completed, but hardware fault persists. Field service required."
                        : $"{st.ControllerModuleId}: Controller reboot completed. Communications restored."));
                events.Add(new EventEnvelope(
                    EventId: $"tur-ctrl-rbdone-{st.ControllerModuleId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: current.TurbineId,
                    EventType: hwPersists ? "OT_CONTROLLER_HW_FAULT_PERSISTS" : "OT_CONTROLLER_REBOOT_COMPLETED",
                    Severity: hwPersists ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: hwPersists ? "SYS-211" : "SYS-110",
                    Summary: hwPersists
                        ? $"{st.ControllerModuleId}: Remote reboot completed, but hardware fault persists. Dispatch field controller service."
                        : $"{st.ControllerModuleId}: Remote reboot completed. Controller online.",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = $"OT Controller Supervisor ({st.ControllerModuleId})" }));
                var doneCmd = new CommandEnvelope(
                    $"rbdone-{st.ControllerModuleId}-t{tick}",
                    tick,
                    CommandIssuer.PLAYER_OPERATOR,
                    EngineId.TURBINE_SUBSYSTEMS,
                    st.ControllerModuleId,
                    CommandType.REBOOT_OT_CONTROLLER,
                    new Dictionary<string, string> { ["controllerModuleId"] = st.ControllerModuleId });
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    doneCmd,
                    hwPersists ? ActuatorProgressState.REJECTED : ActuatorProgressState.COMPLETED,
                    hwPersists
                        ? $"{st.ControllerModuleId}: Hardware fault persists."
                        : $"{st.ControllerModuleId}: Reboot complete."));
            }
            else
            {
                st = st with { RebootTicksRemaining = rem };
            }
            ctrlStates[ci] = st;
        }

        return ctrlStates;
    }

    private static bool TryHandleTurbineControllerServiceCompletion(
        ref TurbineUnitState current,
        EventEnvelope ev,
        long tick,
        List<OtControllerRuntimeState> ctrlStates)
    {
        if (ev.Metadata is null
            || !ev.Metadata.TryGetValue("templateId", out string? tpl)
            || !(string.Equals(tpl, "pw-ot-controller-inspect", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tpl, "pw-ot-controller-test", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tpl, "pw-ot-controller-service", StringComparison.OrdinalIgnoreCase)))
        {
            return false;
        }

        if (ev.Metadata.TryGetValue("targetControllerModuleId", out var tgtCtrl))
        {
            int ci = FindTurbineCtrlIndex(ctrlStates, tgtCtrl);
            if (ci >= 0)
            {
                var st = ctrlStates[ci];
                if (string.Equals(tpl, "pw-ot-controller-inspect", StringComparison.OrdinalIgnoreCase))
                {
                    string status = st.HardwareFaultActive ? "hardware fault present"
                        : (st.SoftFaultActive ? "soft fault active"
                        : (st.BufferStalled ? "buffer stall active" : "enclosure & LEDs nominal"));
                    ctrlStates[ci] = st.WithAppendedEvent(new OtControllerEventRecord(tick, "INSP-OK", "MAINTENANCE", $"Visual & cabinet inspection complete on {st.ControllerModuleId}: {status}."));
                }
                else if (string.Equals(tpl, "pw-ot-controller-test", StringComparison.OrdinalIgnoreCase))
                {
                    bool hwPersists = st.HardwareFaultActive;
                    ctrlStates[ci] = (st with
                    {
                        SoftFaultActive = false,
                        BufferStalled = false,
                        BufferedFrameCount = 0,
                        PollSuccessPct = hwPersists ? st.PollSuccessPct : 100.0
                    }).WithAppendedEvent(new OtControllerEventRecord(
                        tick,
                        "TEST-OK",
                        "MAINTENANCE",
                        hwPersists
                            ? $"Bench & loop test complete on {st.ControllerModuleId}. Hardware fault persists; service replacement required."
                            : $"Bench & loop test passed on {st.ControllerModuleId}. Soft faults and buffer stalls cleared."));
                }
                else
                {
                    ctrlStates[ci] = (st with
                    {
                        HardwareFaultActive = false,
                        SoftFaultActive = false,
                        BufferStalled = false,
                        RebootTicksRemaining = 0,
                        RebootInducedSafeStop = false,
                        BufferedFrameCount = 0,
                        PollSuccessPct = 100.0
                    }).WithAppendedEvent(new OtControllerEventRecord(tick, "SVC-OK", "MAINTENANCE", $"Field service completed on {st.ControllerModuleId}."));
                    if (st.ControllerModuleId.EndsWith("-PLC-CONV", StringComparison.OrdinalIgnoreCase))
                    {
                        current = current with { PlcHeartbeatOk = true };
                    }
                }
            }
        }

        return true;
    }

    private static bool TryHandleTurbineControllerCommand(
        ref TurbineUnitState current,
        CommandEnvelope cmd,
        long tick,
        IReadOnlyList<ControllerModuleDefinition> ctrlDefs,
        List<OtControllerRuntimeState> ctrlStates,
        List<EventEnvelope> events)
    {
        if (!OtControllerPolicy.IsControllerCommand(cmd.CommandType)) return false;

        string? ctrlId = OtControllerPolicy.ResolveCommandControllerModuleId(cmd);
        int ci = FindTurbineCtrlIndex(ctrlStates, ctrlId);
        if (ci < 0) return false;

        var def = ctrlDefs[ci];
        var st = ctrlStates[ci];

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
                    current = AbortInProgressTurbineActuators(current, tick, events, $"{current.TurbineId}: Control PLC reboot ({def.ControllerModuleId}) forced safe stop.");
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
                    events.Add(new EventEnvelope(
                        EventId: $"tur-ctrl-safestop-{def.ControllerModuleId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "OT_CONTROLLER_REBOOT_SAFE_STOP",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SYS-210",
                        Summary: $"{def.ControllerModuleId}: Live reboot of control-critical controller forced {current.TurbineId} into safe stop/standby.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"OT Controller Supervisor ({def.ControllerModuleId})" }));
                }
                ctrlStates[ci] = (st with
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
                if (def.Kind != ControllerModuleKind.PLC)
                {
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{def.ControllerModuleId}: Self-test applies only to PLC controllers."));
                    return true;
                }
                if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                {
                    EmitControllerOfflineRejection(events, tick, EngineId.TURBINE_SUBSYSTEMS, current.TurbineId, cmd, def.ControllerModuleId, $"{def.ControllerModuleId}: PLC offline or rebooting.");
                    return true;
                }
                var childSensors = (current.Sensors ?? Array.Empty<SensorHealthRecord>())
                    .Where(s => string.Equals(s.ControllerModuleId, def.ControllerModuleId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                int driftedCount = childSensors.Count(s => s.SoftGlitchActive || s.HardwareFaultActive || s.QualityFlag != SensorQualityFlag.GOOD || s.HealthPct < 60.0);
                bool hasAnomaly = st.SoftFaultActive || driftedCount > 0;
                string summary = hasAnomaly
                    ? $"Self-test flagged {(st.SoftFaultActive ? "soft logic fault, " : string.Empty)}{driftedCount} sensor anomaly(ies) on {def.ControllerModuleId}."
                    : $"Self-test PASSED on {def.ControllerModuleId} ({childSensors.Count} channel(s) nominal).";
                ctrlStates[ci] = (st with { LastSelfTestTick = tick, LastSelfTestSummary = summary })
                    .WithAppendedEvent(new OtControllerEventRecord(tick, hasAnomaly ? "SELF-TEST-WARN" : "SELF-TEST-OK", "DIAGNOSTIC", summary));
                events.Add(new EventEnvelope(
                    EventId: $"tur-ctrl-diag-{def.ControllerModuleId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: current.TurbineId,
                    EventType: "OT_CONTROLLER_SELF_TEST",
                    Severity: hasAnomaly ? AlarmSeverity.ADVISORY : AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: hasAnomaly ? "SYS-212" : "SYS-112",
                    Summary: summary,
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = $"PLC Self-Test ({def.ControllerModuleId})" }));
                events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED, summary));
                return true;

            case CommandType.FORCE_POLL_RTU:
                if (def.Kind != ControllerModuleKind.RTU)
                {
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{def.ControllerModuleId}: Force poll applies only to RTU controllers."));
                    return true;
                }
                if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                {
                    EmitControllerOfflineRejection(events, tick, EngineId.TURBINE_SUBSYSTEMS, current.TurbineId, cmd, def.ControllerModuleId, $"{def.ControllerModuleId}: RTU offline or rebooting.");
                    return true;
                }
                ctrlStates[ci] = (st with { BufferStalled = false, BufferedFrameCount = 0, PollSuccessPct = 100.0 })
                    .WithAppendedEvent(new OtControllerEventRecord(tick, "POLL-OK", "RTU_POLL", "Force poll executed and telemetry buffer flushed."));
                events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED, $"{def.ControllerModuleId}: Poll complete; buffer flushed."));
                return true;

            case CommandType.DEBUG_SET_CONTROLLER_STATE:
                if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS)
                {
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{def.ControllerModuleId}: Debug command requires DEBUG_TOOLS issuer."));
                    return true;
                }
                string dbgAction = cmd.Payload.TryGetValue("action", out var rawDbgAct) ? rawDbgAct.Trim().ToUpperInvariant() : string.Empty;
                bool isConvPlc = def.ControllerModuleId.EndsWith("-PLC-CONV", StringComparison.OrdinalIgnoreCase);
                switch (dbgAction)
                {
                    case "SOFT_FAULT":
                        ctrlStates[ci] = (st with { SoftFaultActive = true })
                            .WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-SOFT", "FAULT", $"[DEBUG] Soft fault injected on {def.ControllerModuleId}."));
                        if (isConvPlc) current = current with { PlcHeartbeatOk = false };
                        events.Add(CreateControllerChaosAlarm(tick, EngineId.TURBINE_SUBSYSTEMS, current.TurbineId, def.ControllerModuleId, "OT_CONTROLLER_COMMS_LOSS", "SYS-205", $"{def.ControllerModuleId}: Controller communications fault active (child telemetry blind)."));
                        return true;
                    case "HARDWARE_FAULT":
                        ctrlStates[ci] = (st with { HardwareFaultActive = true })
                            .WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-HW", "FAULT", $"[DEBUG] Hardware fault injected on {def.ControllerModuleId}."));
                        if (isConvPlc) current = current with { PlcHeartbeatOk = false };
                        events.Add(CreateControllerChaosAlarm(tick, EngineId.TURBINE_SUBSYSTEMS, current.TurbineId, def.ControllerModuleId, "OT_CONTROLLER_HARDWARE_FAULT", "SYS-410", $"{def.ControllerModuleId}: Hardware card failure detected. Field service required."));
                        return true;
                    case "BUFFER_STALL":
                        ctrlStates[ci] = (st with { BufferStalled = true, BufferedFrameCount = 16, PollSuccessPct = 38.0 })
                            .WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-STALL", "RTU_POLL", $"[DEBUG] Telemetry buffer stall injected on {def.ControllerModuleId}."));
                        events.Add(CreateControllerChaosAlarm(tick, EngineId.TURBINE_SUBSYSTEMS, current.TurbineId, def.ControllerModuleId, "OT_CONTROLLER_BUFFER_STALL", "SYS-214", $"{def.ControllerModuleId}: Telemetry polling buffer stalled."));
                        return true;
                    case "HEAL":
                        ctrlStates[ci] = (st with
                        {
                            SoftFaultActive = false,
                            HardwareFaultActive = false,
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
        List<OtControllerRuntimeState> ctrlStates,
        List<EventEnvelope> events)
    {
        if (TurbineLockoutPolicy.HasLoto(current.LockoutReasons))
        {
            return;
        }

        ev.Metadata!.TryGetValue("wrenchId", out string? wrenchId);
        ev.Metadata.TryGetValue("alarmCode", out string? wCode);
        ev.Metadata.TryGetValue("alarmText", out string? wText);
        ev.Metadata.TryGetValue("controllerModuleId", out string? metaCtrlId);
        bool remoteReset = ev.Metadata.TryGetValue("remoteResetClears", out var rr)
            && string.Equals(rr, "true", StringComparison.OrdinalIgnoreCase);

        if (string.Equals(wrenchId, "controller-hardware-card-failure", StringComparison.OrdinalIgnoreCase) || !remoteReset)
        {
            int hwIdx = FindTurbineCtrlIndex(ctrlStates, metaCtrlId);
            if (hwIdx < 0) hwIdx = FindTurbineCtrlIndex(ctrlStates, TurbineControllerIds.For(current.TurbineId).IoDrvt);
            if (hwIdx < 0) return;

            var st = ctrlStates[hwIdx];
            ctrlStates[hwIdx] = (st with { HardwareFaultActive = true })
                .WithAppendedEvent(new OtControllerEventRecord(tick, "HW-FAULT", "FAULT", wText ?? $"Permanent hardware card failure on {st.ControllerModuleId}. Field service required."));
            events.Add(CreateControllerChaosAlarm(
                tick,
                EngineId.TURBINE_SUBSYSTEMS,
                current.TurbineId,
                st.ControllerModuleId,
                "TURBINE_CONTROLLER_WRENCH_FAULT",
                string.IsNullOrWhiteSpace(wCode) ? "SYS-410" : wCode,
                $"{st.ControllerModuleId}: {wText ?? "Hardware card failure detected. Dispatch field controller service."}"));
            return;
        }

        if (string.Equals(wrenchId, "nacelle-io-module-comms-loss", StringComparison.OrdinalIgnoreCase))
        {
            int ioIdx = FindTurbineCtrlIndex(ctrlStates, TurbineControllerIds.For(current.TurbineId).IoNenv);
            if (ioIdx < 0) return;

            var st = ctrlStates[ioIdx];
            ctrlStates[ioIdx] = (st with { SoftFaultActive = true })
                .WithAppendedEvent(new OtControllerEventRecord(tick, "COMMS-DROP", "FAULT", wText ?? $"Nacelle environmental I/O comms loss on {st.ControllerModuleId}."));
            events.Add(CreateControllerChaosAlarm(
                tick,
                EngineId.TURBINE_SUBSYSTEMS,
                current.TurbineId,
                st.ControllerModuleId,
                "TURBINE_CONTROLLER_WRENCH_FAULT",
                string.IsNullOrWhiteSpace(wCode) ? "SYS-205" : wCode,
                $"{st.ControllerModuleId}: {wText ?? "Nacelle I/O module communications lost; child telemetry blind."}"));
            return;
        }

        current = current with { PlcHeartbeatOk = false };
        int convIdx = FindTurbineCtrlIndex(ctrlStates, TurbineControllerIds.For(current.TurbineId).PlcConv);
        if (convIdx >= 0)
        {
            var st = ctrlStates[convIdx];
            ctrlStates[convIdx] = (st with { SoftFaultActive = true })
                .WithAppendedEvent(new OtControllerEventRecord(tick, "WDT-HANG", "FAULT", wText ?? $"Watchdog freeze detected on {st.ControllerModuleId}."));
        }
        string convId = TurbineControllerIds.For(current.TurbineId).PlcConv;
        events.Add(CreateControllerChaosAlarm(
            tick,
            EngineId.TURBINE_SUBSYSTEMS,
            current.TurbineId,
            convId,
            "TURBINE_CONTROLLER_WRENCH_FAULT",
            string.IsNullOrWhiteSpace(wCode) ? "SYS-301" : wCode,
            $"{current.TurbineId}: {wText ?? "Controller heartbeat timeout detected."}"));
    }

    private static EventEnvelope CreateControllerChaosAlarm(
        long tick,
        EngineId engine,
        string targetEntityId,
        string controllerModuleId,
        string eventType,
        string alarmCode,
        string summary) =>
        new(
            EventId: $"otc-flt-{controllerModuleId}-{alarmCode}-t{tick}",
            Tick: tick,
            SourceEngine: engine,
            TargetEntityId: targetEntityId,
            EventType: eventType,
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: alarmCode,
            Summary: summary,
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = controllerModuleId,
                ["sensorSource"] = $"OT Controller Supervisor ({controllerModuleId})"
            });

    private static void EmitControllerOfflineRejection(
        List<EventEnvelope> events,
        long tick,
        EngineId engine,
        string targetEntityId,
        CommandEnvelope cmd,
        string controllerModuleId,
        string reason)
    {
        events.Add(new EventEnvelope(
            EventId: $"otc-offline-rej-{controllerModuleId}-{cmd.CommandType}-t{tick}",
            Tick: tick,
            SourceEngine: engine,
            TargetEntityId: targetEntityId,
            EventType: "OT_CONTROLLER_OFFLINE_COMMAND_REJECTED",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "SYS-213",
            Summary: reason,
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = controllerModuleId,
                ["sensorSource"] = $"OT Controller Supervisor ({controllerModuleId})"
            }));
        events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, engine, cmd, ActuatorProgressState.REJECTED, reason));
    }

    private static int FindTurbineCtrlIndex(IReadOnlyList<OtControllerRuntimeState> states, string? id)
    {
        if (string.IsNullOrWhiteSpace(id)) return -1;
        for (int ci = 0; ci < states.Count; ci++)
        {
            if (string.Equals(states[ci].ControllerModuleId, id, StringComparison.OrdinalIgnoreCase))
            {
                return ci;
            }
        }
        return -1;
    }
}
