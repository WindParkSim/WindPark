using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.PlantBessGrid;

public sealed partial class PlantBessGridEngine
{
    private static List<OtControllerRuntimeState> InitializeAndAdvancePlantControllers(
        PlantBessGridState prev,
        EngineTickInput input,
        IReadOnlyList<BessRackTelemetry> workingRacks,
        IReadOnlyList<ElectricalAssetState> assets,
        bool isSubstationBuilt,
        bool isBessBuilt,
        bool isUpsBuilt,
        bool isAtsBuilt,
        bool isDieselBuilt,
        List<EventEnvelope> emitted,
        out IReadOnlyList<ControllerModuleDefinition> activePlantControllers)
    {
        var activeFeederIds = assets
            .Where(static a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase))
            .Select(static a => a.AssetId)
            .ToList();
        activePlantControllers = ControllerModuleCatalog.BuildPlantModules(
            workingRacks,
            isSubstationBuilt: isSubstationBuilt,
            isBessBuilt: isBessBuilt,
            isUpsBuilt: isUpsBuilt,
            isAtsBuilt: isAtsBuilt,
            isDieselBuilt: isDieselBuilt,
            activeFeederIds: activeFeederIds);

        var states = OtControllerPolicy.EnsureStates(prev.ControllerStates, activePlantControllers).ToList();

        // Advance active reboot countdowns.
        for (int i = 0; i < states.Count; i++)
        {
            var st = states[i];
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
                    input.Tick,
                    hwPersists ? "REBOOT-HW-PERSIST" : "REBOOT-OK",
                    "REBOOT",
                    hwPersists
                        ? $"{st.ControllerModuleId}: Reboot completed, but hardware fault persists. Field service required."
                        : $"{st.ControllerModuleId}: Controller reboot completed. Communications restored."));
                emitted.Add(new EventEnvelope(
                    EventId: $"plt-ctrl-rbdone-{st.ControllerModuleId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: activePlantControllers[i].HostEntityId,
                    EventType: hwPersists ? "OT_CONTROLLER_HW_FAULT_PERSISTS" : "OT_CONTROLLER_REBOOT_COMPLETED",
                    Severity: hwPersists ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: hwPersists ? "SYS-211" : "SYS-110",
                    Summary: hwPersists
                        ? $"{st.ControllerModuleId}: Remote reboot completed, but hardware fault persists. Dispatch field controller service."
                        : $"{st.ControllerModuleId}: Remote reboot completed. Controller online.",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = $"OT Controller Supervisor ({st.ControllerModuleId})" }));
                var doneCmd = new CommandEnvelope(
                    $"rbdone-{st.ControllerModuleId}-t{input.Tick}",
                    input.Tick,
                    CommandIssuer.PLAYER_OPERATOR,
                    EngineId.PLANT_BESS_GRID,
                    st.ControllerModuleId,
                    CommandType.REBOOT_OT_CONTROLLER,
                    new Dictionary<string, string> { ["controllerModuleId"] = st.ControllerModuleId });
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    input.Tick,
                    EngineId.PLANT_BESS_GRID,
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
            states[i] = st;
        }

        // Handle completed Tier-3 controller inspect, test & service work orders targeting plant/BESS/substation/feeder/OT-IDS modules.
        foreach (var ev in input.IncomingEvents.Where(e =>
            e.EventType == "WORK_ORDER_COMPLETED"
            && (e.Tick == input.Tick || e.Tick == input.Tick - 1)
            && e.Metadata is not null
            && e.Metadata.TryGetValue("templateId", out var tpl)
            && (string.Equals(tpl, "pw-ot-controller-inspect", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tpl, "pw-ot-controller-test", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tpl, "pw-ot-controller-service", StringComparison.OrdinalIgnoreCase)
                || string.Equals(tpl, "ec-hv-ied-relay-service", StringComparison.OrdinalIgnoreCase))
            && e.Metadata.TryGetValue("targetControllerModuleId", out var tgtCtrl)
            && !string.IsNullOrWhiteSpace(tgtCtrl)))
        {
            string tpl = ev.Metadata!["templateId"];
            bool isInspect = string.Equals(tpl, "pw-ot-controller-inspect", StringComparison.OrdinalIgnoreCase);
            bool isTest = string.Equals(tpl, "pw-ot-controller-test", StringComparison.OrdinalIgnoreCase);
            bool isIedService = string.Equals(tpl, "ec-hv-ied-relay-service", StringComparison.OrdinalIgnoreCase);
            string targetCtrlId = ev.Metadata["targetControllerModuleId"];
            int idx = FindPlantCtrlIndex(states, targetCtrlId);
            if (idx < 0) continue;

            var def = activePlantControllers[idx];
            var st = states[idx];
            if (isInspect)
            {
                string status = st.HardwareFaultActive ? "hardware fault present"
                    : (st.SoftFaultActive ? "soft fault active"
                    : (st.Ansi86LockoutLatched ? $"ANSI 86 lockout latched ({st.Ansi86TripCode ?? "86"})"
                    : (st.BufferStalled ? "buffer stall active" : "enclosure & LEDs nominal")));
                states[idx] = st.WithAppendedEvent(new OtControllerEventRecord(input.Tick, "INSP-OK", "MAINTENANCE", $"Visual & cabinet inspection complete on {st.ControllerModuleId}: {status}."));
                continue;
            }
            if (isTest)
            {
                bool hwPersists = st.HardwareFaultActive;
                states[idx] = (st with
                {
                    SoftFaultActive = false,
                    BufferStalled = false,
                    BufferedFrameCount = 0,
                    PollSuccessPct = hwPersists ? st.PollSuccessPct : 100.0
                }).WithAppendedEvent(new OtControllerEventRecord(
                    input.Tick,
                    "TEST-OK",
                    "MAINTENANCE",
                    hwPersists
                        ? $"Bench & loop test complete on {st.ControllerModuleId}. Hardware fault persists; service replacement required."
                        : $"Bench & loop test passed on {st.ControllerModuleId}. Soft faults and buffer stalls cleared."));
                continue;
            }

            if (isIedService != (def.Kind == ControllerModuleKind.IED)) continue;

            var next = st with
            {
                HardwareFaultActive = false,
                SoftFaultActive = false,
                BufferStalled = false,
                RebootTicksRemaining = 0,
                RebootInducedSafeStop = false,
                BufferedFrameCount = 0,
                PollSuccessPct = 100.0
            };
            if (isIedService)
            {
                next = next with
                {
                    Ansi86LockoutLatched = false,
                    Ansi86PermanentFault = false,
                    Ansi86TripCode = null,
                    Ansi86TripSummary = null
                };
            }
            states[idx] = next.WithAppendedEvent(new OtControllerEventRecord(
                input.Tick,
                "SVC-OK",
                "MAINTENANCE",
                isIedService
                    ? $"HV protective relay service & recommissioning completed on {st.ControllerModuleId}."
                    : $"Field controller service completed on {st.ControllerModuleId}."));
        }

        return states;
    }

    private static bool TryHandlePlantControllerCommand(
        CommandEnvelope cmd,
        long tick,
        List<OtControllerRuntimeState> states,
        IReadOnlyList<ControllerModuleDefinition> activePlantControllers,
        IReadOnlyList<ElectricalAssetState> assets,
        IReadOnlyList<SensorHealthRecord> prevPlantSensors,
        ref BessPcsMode bessMode,
        List<EventEnvelope> emitted)
    {
        if (!OtControllerPolicy.IsControllerCommand(cmd.CommandType)) return false;

        string? ctrlId = OtControllerPolicy.ResolveCommandControllerModuleId(cmd);
        int idx = FindPlantCtrlIndex(states, ctrlId);
        if (idx < 0) return false;

        var def = activePlantControllers[idx];
        var st = states[idx];

        switch (cmd.CommandType)
        {
            case CommandType.REBOOT_OT_CONTROLLER:
                if (st.RebootTicksRemaining > 0)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Reboot already in progress."));
                    return true;
                }
                bool isBessCtrl = string.Equals(def.ControllerModuleId, PlantControllerIds.BesPlcBms, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(def.ControllerModuleId, PlantControllerIds.BesPlcPcs, StringComparison.OrdinalIgnoreCase);
                bool inducedIdle = OtControllerPolicy.IsControlCritical(def)
                    && isBessCtrl
                    && bessMode is not (BessPcsMode.IDLE or BessPcsMode.FAULT_ISOLATED);
                if (inducedIdle)
                {
                    bessMode = BessPcsMode.IDLE;
                    emitted.Add(new EventEnvelope(
                        EventId: $"plt-ctrl-safestop-{st.ControllerModuleId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: def.HostEntityId,
                        EventType: "OT_CONTROLLER_REBOOT_SAFE_STOP",
                        Severity: AlarmSeverity.ADVISORY,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SYS-210",
                        Summary: $"{st.ControllerModuleId}: Live reboot of control-critical PLC forced BESS PCS to IDLE.",
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"OT Controller Supervisor ({st.ControllerModuleId})" }));
                }
                states[idx] = (st with
                {
                    RebootTicksRemaining = OtControllerPolicy.DefaultRebootDurationTicks,
                    RebootInducedSafeStop = inducedIdle
                }).WithAppendedEvent(new OtControllerEventRecord(
                    tick,
                    "REBOOT-START",
                    "REBOOT",
                    inducedIdle
                        ? $"Control-critical reboot forced BESS IDLE ({OtControllerPolicy.DefaultRebootDurationTicks} min)."
                        : $"Remote watchdog reset initiated ({OtControllerPolicy.DefaultRebootDurationTicks} min)."));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.EXECUTING,
                    inducedIdle
                        ? $"{st.ControllerModuleId}: Rebooting (BESS set IDLE)."
                        : $"{st.ControllerModuleId}: Rebooting controller.",
                    estimatedTicksRemaining: OtControllerPolicy.DefaultRebootDurationTicks));
                return true;

            case CommandType.RUN_CONTROLLER_DIAGNOSTIC:
                if (def.Kind != ControllerModuleKind.PLC)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Self-test applies only to PLC controllers."));
                    return true;
                }
                if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                {
                    EmitControllerOfflineRejection(emitted, tick, EngineId.PLANT_BESS_GRID, def.HostEntityId, cmd, st.ControllerModuleId, $"{st.ControllerModuleId}: PLC offline or rebooting.");
                    return true;
                }
                var childSensors = prevPlantSensors
                    .Where(s => string.Equals(s.ControllerModuleId, def.ControllerModuleId, StringComparison.OrdinalIgnoreCase))
                    .ToList();
                int anomalies = childSensors.Count(s => s.SoftGlitchActive || s.HardwareFaultActive || s.QualityFlag != SensorQualityFlag.GOOD || s.HealthPct < 60.0);
                bool hasAnomaly = st.SoftFaultActive || anomalies > 0;
                string summary = hasAnomaly
                    ? $"Self-test flagged {(st.SoftFaultActive ? "soft logic fault, " : string.Empty)}{anomalies} sensor anomaly(ies) on {def.ControllerModuleId}."
                    : $"Self-test PASSED on {def.ControllerModuleId} ({childSensors.Count} channel(s) nominal).";
                states[idx] = (st with { LastSelfTestTick = tick, LastSelfTestSummary = summary })
                    .WithAppendedEvent(new OtControllerEventRecord(tick, hasAnomaly ? "SELF-TEST-WARN" : "SELF-TEST-OK", "DIAGNOSTIC", summary));
                emitted.Add(new EventEnvelope(
                    EventId: $"plt-ctrl-diag-{def.ControllerModuleId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: def.HostEntityId,
                    EventType: "OT_CONTROLLER_SELF_TEST",
                    Severity: hasAnomaly ? AlarmSeverity.ADVISORY : AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: hasAnomaly ? "SYS-212" : "SYS-112",
                    Summary: summary,
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = $"PLC Self-Test ({def.ControllerModuleId})" }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, summary));
                return true;

            case CommandType.FORCE_POLL_RTU:
                if (def.Kind != ControllerModuleKind.RTU)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Force poll applies only to RTU controllers."));
                    return true;
                }
                if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                {
                    EmitControllerOfflineRejection(emitted, tick, EngineId.PLANT_BESS_GRID, def.HostEntityId, cmd, st.ControllerModuleId, $"{st.ControllerModuleId}: RTU offline or rebooting.");
                    return true;
                }
                states[idx] = (st with { BufferStalled = false, BufferedFrameCount = 0, PollSuccessPct = 100.0 })
                    .WithAppendedEvent(new OtControllerEventRecord(tick, "POLL-OK", "RTU_POLL", "Force poll executed and telemetry buffer flushed."));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, $"{st.ControllerModuleId}: Poll complete; buffer flushed."));
                return true;

            case CommandType.RESET_IED_86_LOCKOUT:
                if (def.Kind != ControllerModuleKind.IED)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: ANSI 86 reset applies only to IED protective relays."));
                    return true;
                }
                if (st.HardwareFaultActive || st.SoftFaultActive || st.RebootTicksRemaining > 0)
                {
                    EmitControllerOfflineRejection(emitted, tick, EngineId.PLANT_BESS_GRID, def.HostEntityId, cmd, st.ControllerModuleId, $"{st.ControllerModuleId}: IED offline or rebooting.");
                    return true;
                }
                if (!st.Ansi86LockoutLatched)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: ANSI 86 lockout is not latched."));
                    return true;
                }
                var hostAsset = assets.FirstOrDefault(a => string.Equals(a.AssetId, def.HostEntityId, StringComparison.OrdinalIgnoreCase));
                bool permanentActive = st.Ansi86PermanentFault || hostAsset?.Faulted == true || hostAsset?.FireActive == true || hostAsset?.EmergencyLockout == true;
                if (permanentActive)
                {
                    string reason = $"{st.ControllerModuleId}: ANSI 86 reset blocked. Permanent fault active on {def.HostEntityId}; field repair required first.";
                    emitted.Add(new EventEnvelope(
                        EventId: $"ied-86-blk-{st.ControllerModuleId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.PLANT_BESS_GRID,
                        TargetEntityId: def.HostEntityId,
                        EventType: "IED_86_RESET_BLOCKED",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "ELEC-209",
                        Summary: reason,
                        Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Protective Relay ({st.ControllerModuleId})" }));
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, reason));
                    return true;
                }
                states[idx] = (st with
                {
                    Ansi86LockoutLatched = false,
                    Ansi86PermanentFault = false,
                    Ansi86TripCode = null,
                    Ansi86TripSummary = null
                }).WithAppendedEvent(new OtControllerEventRecord(tick, "86-RESET", "ANSI_TRIP", $"ANSI 86 lockout reset on {st.ControllerModuleId}. Breaker close permitted."));
                emitted.Add(new EventEnvelope(
                    EventId: $"ied-86-rst-{st.ControllerModuleId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: def.HostEntityId,
                    EventType: "IED_86_LOCKOUT_RESET",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "ELEC-118",
                    Summary: $"{st.ControllerModuleId}: ANSI 86 lockout reset complete. {def.HostEntityId} breaker eligible to close.",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = $"Protective Relay ({st.ControllerModuleId})" }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, $"{st.ControllerModuleId}: ANSI 86 lockout reset."));
                return true;

            case CommandType.SET_OT_IDS_ISOLATION:
                if (def.Kind != ControllerModuleKind.OT_SECURITY_GATEWAY)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Not an OT-IDS gateway."));
                    return true;
                }
                if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
                {
                    EmitControllerOfflineRejection(emitted, tick, EngineId.PLANT_BESS_GRID, def.HostEntityId, cmd, st.ControllerModuleId, $"{st.ControllerModuleId}: OT-IDS gateway offline or rebooting.");
                    return true;
                }
                bool isolated = cmd.Payload.TryGetValue("isolated", out var rawIso)
                    ? string.Equals(rawIso, "true", StringComparison.OrdinalIgnoreCase)
                    : !st.OtIdsSegmentIsolated;
                states[idx] = (st with { OtIdsSegmentIsolated = isolated })
                    .WithAppendedEvent(new OtControllerEventRecord(
                        tick,
                        isolated ? "IDS-ISOLATE" : "IDS-RESTORE",
                        "CYBER_ISOLATION",
                        isolated ? "Substation/BESS OT segment isolated. Remote switching & OT-IDS feed blocked." : "Substation/BESS OT segment restored online."));
                emitted.Add(new EventEnvelope(
                    EventId: $"ids-iso-{st.ControllerModuleId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.PLANT_BESS_GRID,
                    TargetEntityId: def.HostEntityId,
                    EventType: isolated ? "OT_IDS_SEGMENT_ISOLATED" : "OT_IDS_SEGMENT_RESTORED",
                    Severity: isolated ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: isolated ? "CYB-215" : "CYB-115",
                    Summary: isolated
                        ? $"{st.ControllerModuleId}: Substation/BESS OT segment ISOLATED. Lateral probes and remote SCADA switching blocked."
                        : $"{st.ControllerModuleId}: Substation/BESS OT segment restored online.",
                    Metadata: new Dictionary<string, string> { ["sensorSource"] = $"OT-IDS Gateway ({st.ControllerModuleId})" }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, isolated ? $"{st.ControllerModuleId}: Segment isolated." : $"{st.ControllerModuleId}: Segment restored."));
                return true;

            case CommandType.DEBUG_SET_CONTROLLER_STATE:
                if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Debug command requires DEBUG_TOOLS issuer."));
                    return true;
                }
                string dbgAction = cmd.Payload.TryGetValue("action", out var rawDbgAct) ? rawDbgAct.Trim().ToUpperInvariant() : string.Empty;
                switch (dbgAction)
                {
                    case "SOFT_FAULT":
                        states[idx] = (st with { SoftFaultActive = true })
                            .WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-SOFT", "FAULT", $"[DEBUG] Soft fault injected on {st.ControllerModuleId}."));
                        if (string.Equals(st.ControllerModuleId, PlantControllerIds.BesPlcBms, StringComparison.OrdinalIgnoreCase) && bessMode != BessPcsMode.FAULT_ISOLATED)
                        {
                            bessMode = BessPcsMode.IDLE;
                        }
                        emitted.Add(CreatePlantCtrlAlarm(tick, def.HostEntityId, st.ControllerModuleId, "OT_CONTROLLER_COMMS_LOSS", "SYS-206", $"{st.ControllerModuleId}: Controller communications fault active (child telemetry blind)."));
                        return true;
                    case "HARDWARE_FAULT":
                        states[idx] = (st with { HardwareFaultActive = true })
                            .WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-HW", "FAULT", $"[DEBUG] Hardware fault injected on {st.ControllerModuleId}."));
                        emitted.Add(CreatePlantCtrlAlarm(tick, def.HostEntityId, st.ControllerModuleId, "OT_CONTROLLER_HARDWARE_FAULT", "SYS-410", $"{st.ControllerModuleId}: Hardware card failure detected. Field service required."));
                        return true;
                    case "BUFFER_STALL":
                        states[idx] = (st with { BufferStalled = true, BufferedFrameCount = 18, PollSuccessPct = 35.0 })
                            .WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-STALL", "RTU_POLL", $"[DEBUG] Telemetry buffer stall injected on {st.ControllerModuleId}."));
                        emitted.Add(CreatePlantCtrlAlarm(tick, def.HostEntityId, st.ControllerModuleId, "OT_CONTROLLER_BUFFER_STALL", "SYS-214", $"{st.ControllerModuleId}: Telemetry polling buffer stalled."));
                        return true;
                    case "ANSI86_TRANSIENT":
                    case "ANSI86_PERMANENT":
                        if (def.Kind != ControllerModuleKind.IED) return true;
                        bool perm = dbgAction == "ANSI86_PERMANENT";
                        string ansiCode = perm ? "87" : "50/51";
                        string tripMsg = perm
                            ? $"{def.HostEntityId} permanent fault protective trip (ANSI {ansiCode}). Field repair required before ANSI 86 reset."
                            : $"{def.HostEntityId} transient protective trip (ANSI {ansiCode}). Remote ANSI 86 reset available.";
                        if (assets is List<ElectricalAssetState> mutableAssets)
                        {
                            int ai = mutableAssets.FindIndex(a => string.Equals(a.AssetId, def.HostEntityId, StringComparison.OrdinalIgnoreCase));
                            if (ai >= 0) mutableAssets[ai] = mutableAssets[ai] with { BreakerClosed = false };
                        }
                        states[idx] = (st with
                        {
                            Ansi86LockoutLatched = true,
                            Ansi86PermanentFault = perm,
                            Ansi86TripCode = ansiCode,
                            Ansi86TripSummary = tripMsg
                        }).WithAppendedEvent(new OtControllerEventRecord(tick, $"ANSI-{ansiCode}", "ANSI_TRIP", $"[DEBUG] {tripMsg}"));
                        emitted.Add(CreatePlantCtrlAlarm(tick, def.HostEntityId, st.ControllerModuleId, "IED_86_TRIP", "FDR-301", $"{st.ControllerModuleId}: {tripMsg}"));
                        return true;
                    case "HEAL":
                        states[idx] = (st with
                        {
                            SoftFaultActive = false,
                            HardwareFaultActive = false,
                            BufferStalled = false,
                            BufferedFrameCount = 0,
                            PollSuccessPct = 100.0,
                            RebootTicksRemaining = 0,
                            RebootInducedSafeStop = false,
                            Ansi86LockoutLatched = false,
                            Ansi86PermanentFault = false,
                            Ansi86TripCode = null,
                            Ansi86TripSummary = null,
                            OtIdsSegmentIsolated = false
                        }).WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-HEAL", "RECOVERY", $"[DEBUG] Controller restored to nominal state on {st.ControllerModuleId}."));
                        return true;
                    default:
                        return true;
                }

            default:
                return false;
        }
    }

    private static void ApplyPlantControllerChaosEffects(
        long tick,
        IReadOnlyList<EventEnvelope> incomingEvents,
        List<OtControllerRuntimeState> states,
        List<ElectricalAssetState> assets,
        double bessCapacityMwh,
        int substationTier,
        ref BessPcsMode bessMode,
        List<EventEnvelope> emitted)
    {
        foreach (var ev in incomingEvents.Where(e =>
            e.Tick == tick
            && e.Metadata is not null
            && e.EventType is "INTERNAL_EVENT_EFFECT" or "INTERNAL_WRENCH_EFFECT"))
        {
            if (ev.EventType == "INTERNAL_EVENT_EFFECT"
                && ev.Metadata!.TryGetValue("eventId", out var eid)
                && string.Equals(eid, "ot-controller-dc-bus-brownout", StringComparison.OrdinalIgnoreCase)
                && substationTier >= 1)
            {
                int rtuIdx = FindPlantCtrlIndex(states, PlantControllerIds.SubRtuAux);
                if (rtuIdx >= 0)
                {
                    var rtuSt = states[rtuIdx];
                    states[rtuIdx] = (rtuSt with { BufferStalled = true, BufferedFrameCount = 24, PollSuccessPct = 28.0 })
                        .WithAppendedEvent(new OtControllerEventRecord(tick, "DC-SAG", "FAULT", "24V DC control cabinet brownout stalled auxiliary RTU telemetry buffer."));
                }

                string trippedSummary = $"SUB-001: OT control cabinet 24V DC brownout stalled {PlantControllerIds.SubRtuAux} telemetry buffer.";
                int fdrIdx = assets.FindIndex(a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase) && a.BreakerClosed && !a.LotoLocked && !a.Faulted && !a.FireActive);
                if (fdrIdx >= 0)
                {
                    var fdr = assets[fdrIdx];
                    assets[fdrIdx] = fdr with { BreakerClosed = false };
                    string iedId = PlantControllerIds.FeederIed(fdr.AssetId);
                    int iedIdx = FindPlantCtrlIndex(states, iedId);
                    if (iedIdx >= 0)
                    {
                        var iedSt = states[iedIdx];
                        string msg = $"{fdr.AssetId} transient undervoltage trip (ANSI 27) during 24V DC cabinet brownout. Remote ANSI 86 reset available.";
                        states[iedIdx] = (iedSt with
                        {
                            Ansi86LockoutLatched = true,
                            Ansi86PermanentFault = false,
                            Ansi86TripCode = "27",
                            Ansi86TripSummary = msg
                        }).WithAppendedEvent(new OtControllerEventRecord(tick, "ANSI-27", "ANSI_TRIP", msg));
                    }
                    trippedSummary = $"SUB-001: OT control cabinet 24V DC brownout stalled {PlantControllerIds.SubRtuAux} and tripped {iedId} (ANSI 27/86).";
                }
                emitted.Add(CreatePlantCtrlAlarm(tick, "SUB-001", PlantControllerIds.SubRtuAux, "OT_CONTROLLER_DC_BUS_BROWNOUT", "SYS-310", trippedSummary));
                continue;
            }

            if (ev.EventType != "INTERNAL_WRENCH_EFFECT") continue;
            if (!ev.Metadata!.TryGetValue("category", out var wCat)
                || !string.Equals(wCat, "OT_CONTROLLERS", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ev.Metadata.TryGetValue("wrenchId", out var wrenchId);
            if (string.Equals(wrenchId, "bess-bms-plc-heartbeat-jitter", StringComparison.OrdinalIgnoreCase) && bessCapacityMwh > 0.01)
            {
                int bmsIdx = FindPlantCtrlIndex(states, PlantControllerIds.BesPlcBms);
                if (bmsIdx >= 0)
                {
                    var st = states[bmsIdx];
                    states[bmsIdx] = (st with { SoftFaultActive = true })
                        .WithAppendedEvent(new OtControllerEventRecord(tick, "BMS-JITTER", "FAULT", "BMS master PLC heartbeat jitter forced PCS to safe IDLE."));
                }
                if (bessMode != BessPcsMode.FAULT_ISOLATED) bessMode = BessPcsMode.IDLE;
                emitted.Add(CreatePlantCtrlAlarm(tick, "BES-001", PlantControllerIds.BesPlcBms, "OT_CONTROLLER_COMMS_LOSS", "SYS-206", $"{PlantControllerIds.BesPlcBms}: BESS BMS PLC heartbeat timeout; PCS forced IDLE."));
            }
            else if (string.Equals(wrenchId, "substation-rtu-polling-timeout", StringComparison.OrdinalIgnoreCase) && substationTier >= 1)
            {
                int rtuIdx = FindPlantCtrlIndex(states, PlantControllerIds.SubRtuAux);
                if (rtuIdx >= 0)
                {
                    var st = states[rtuIdx];
                    states[rtuIdx] = (st with { BufferStalled = true, BufferedFrameCount = 18, PollSuccessPct = 35.0 })
                        .WithAppendedEvent(new OtControllerEventRecord(tick, "POLL-STALL", "RTU_POLL", "DNP3 polling timeout stalled substation auxiliary RTU buffer."));
                }
                emitted.Add(CreatePlantCtrlAlarm(tick, "SUB-001", PlantControllerIds.SubRtuAux, "OT_CONTROLLER_BUFFER_STALL", "SYS-207", $"{PlantControllerIds.SubRtuAux}: Substation auxiliary RTU polling timeout; buffer stalled."));
            }
            else if (string.Equals(wrenchId, "feeder-ied-relay-spurious-trip", StringComparison.OrdinalIgnoreCase))
            {
                int fdrIdx = assets.FindIndex(a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase) && a.BreakerClosed && !a.LotoLocked && !a.Faulted && !a.FireActive);
                if (fdrIdx < 0) fdrIdx = assets.FindIndex(a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase) && !a.LotoLocked);
                if (fdrIdx < 0) continue;

                var fdr = assets[fdrIdx];
                assets[fdrIdx] = fdr with { BreakerClosed = false };
                string iedId = PlantControllerIds.FeederIed(fdr.AssetId);
                int iedIdx = FindPlantCtrlIndex(states, iedId);
                string tripMsg = $"{fdr.AssetId} transient protective trip (ANSI 50/51). Remote ANSI 86 reset available before reclosing.";
                if (iedIdx >= 0)
                {
                    var st = states[iedIdx];
                    states[iedIdx] = (st with
                    {
                        Ansi86LockoutLatched = true,
                        Ansi86PermanentFault = false,
                        Ansi86TripCode = "50/51",
                        Ansi86TripSummary = tripMsg
                    }).WithAppendedEvent(new OtControllerEventRecord(tick, "ANSI-50/51", "ANSI_TRIP", tripMsg));
                }
                emitted.Add(CreatePlantCtrlAlarm(tick, fdr.AssetId, iedId, "IED_86_TRIP", "FDR-301", $"{iedId}: {tripMsg}"));
            }
        }
    }

    private static EventEnvelope CreatePlantCtrlAlarm(
        long tick,
        string targetEntityId,
        string controllerModuleId,
        string eventType,
        string alarmCode,
        string summary) =>
        new(
            EventId: $"otc-flt-{controllerModuleId}-{alarmCode}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.PLANT_BESS_GRID,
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

    private static void ReconcileIedAnsi86AfterTick(
        long tick,
        IReadOnlyList<ElectricalAssetState> prevAssets,
        IReadOnlyList<ElectricalAssetState> nextAssets,
        IReadOnlyCollection<string> operatorOpenedAssetIds,
        bool plantEmergencyActive,
        List<OtControllerRuntimeState> states)
    {
        for (int i = 0; i < nextAssets.Count; i++)
        {
            var nextA = nextAssets[i];
            string? iedId = OtControllerPolicy.ResolveIedModuleIdForAsset(nextA.AssetId);
            if (iedId is null) continue;
            int idx = FindPlantCtrlIndex(states, iedId);
            if (idx < 0) continue;

            var prevA = prevAssets.FirstOrDefault(a => string.Equals(a.AssetId, nextA.AssetId, StringComparison.OrdinalIgnoreCase));
            var st = states[idx];

            bool wasUnhealthy = prevA is not null && (prevA.Faulted || prevA.FireActive || prevA.EmergencyLockout);
            bool isUnhealthy = nextA.Faulted || nextA.FireActive || nextA.EmergencyLockout;

            // Physical repair cleared the underlying permanent fault -> allow breaker close cleanly without deadlock.
            if (wasUnhealthy && !isUnhealthy && st.Ansi86LockoutLatched)
            {
                states[idx] = (st with
                {
                    Ansi86LockoutLatched = false,
                    Ansi86PermanentFault = false,
                    Ansi86TripCode = null,
                    Ansi86TripSummary = null
                }).WithAppendedEvent(new OtControllerEventRecord(tick, "86-CLR-REPAIR", "ANSI_TRIP", $"Physical fault cleared on {nextA.AssetId}; ANSI 86 lockout reset."));
                continue;
            }

            // Detect new protective trip (breaker opened without operator open/isolate/emergency shutdown command).
            bool breakerOpened = prevA is { BreakerClosed: true } && !nextA.BreakerClosed;
            bool newlyFaulted = prevA is not null && !wasUnhealthy && isUnhealthy;
            bool operatorOpened = operatorOpenedAssetIds.Contains(nextA.AssetId) || plantEmergencyActive;

            if ((breakerOpened && !operatorOpened && !nextA.LotoLocked) || newlyFaulted)
            {
                string ansiCode = nextA.FireActive
                    ? "87"
                    : (nextA.AssetId == "SUB-001" ? (isUnhealthy ? "87/51" : "59/27") : "50/51");
                string tripSummary = isUnhealthy
                    ? $"{nextA.AssetId} protective trip (ANSI {ansiCode}): fault/fire lockout active."
                    : $"{nextA.AssetId} transient protective trip (ANSI {ansiCode}). Remote 86 reset available.";
                states[idx] = (st with
                {
                    Ansi86LockoutLatched = true,
                    Ansi86PermanentFault = isUnhealthy,
                    Ansi86TripCode = ansiCode,
                    Ansi86TripSummary = tripSummary
                }).WithAppendedEvent(new OtControllerEventRecord(tick, $"ANSI-{ansiCode}", "ANSI_TRIP", tripSummary));
            }
        }
    }

    private static void EmitControllerOfflineRejection(
        List<EventEnvelope> emitted,
        long tick,
        EngineId engine,
        string targetEntityId,
        CommandEnvelope cmd,
        string controllerModuleId,
        string reason)
    {
        emitted.Add(new EventEnvelope(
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
        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, engine, cmd, ActuatorProgressState.REJECTED, reason));
    }

    private static int FindPlantCtrlIndex(IReadOnlyList<OtControllerRuntimeState> states, string? ctrlId)
    {
        if (string.IsNullOrWhiteSpace(ctrlId)) return -1;
        for (int i = 0; i < states.Count; i++)
        {
            if (string.Equals(states[i].ControllerModuleId, ctrlId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }
        return -1;
    }
}
