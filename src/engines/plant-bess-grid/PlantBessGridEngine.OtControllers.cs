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
        OtControllerPolicy.AdvanceRebootCountdowns(
            states,
            activePlantControllers,
            input.Tick,
            EngineId.PLANT_BESS_GRID,
            eventIdPrefix: "plt",
            emitted);

        // Handle completed Tier-3 controller inspect, test & service work orders targeting plant/BESS/substation/feeder/OT-IDS modules.
        for (int i = 0; i < input.IncomingEvents.Count; i++)
        {
            OtControllerPolicy.TryApplyControllerWorkOrderCompletion(
                input.IncomingEvents[i],
                input.Tick,
                states,
                activePlantControllers,
                allowIedRelayService: true,
                out _);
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
        int idx = OtControllerPolicy.FindIndex(states, ctrlId);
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
                    emitted.Add(OtControllerPolicy.CreateRebootSafeStopAlarm(
                        EngineId.PLANT_BESS_GRID,
                        $"plt-ctrl-safestop-{st.ControllerModuleId}-t{tick}",
                        tick,
                        def.HostEntityId,
                        st.ControllerModuleId,
                        "Live reboot of control-critical PLC forced BESS PCS to IDLE."));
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
                OtControllerPolicy.ExecutePlcDiagnostic(
                    cmd,
                    tick,
                    EngineId.PLANT_BESS_GRID,
                    eventIdPrefix: "plt",
                    def,
                    def.HostEntityId,
                    prevPlantSensors,
                    states,
                    idx,
                    emitted);
                return true;

            case CommandType.FORCE_POLL_RTU:
                OtControllerPolicy.ExecuteForcePollRtu(
                    cmd,
                    tick,
                    EngineId.PLANT_BESS_GRID,
                    def,
                    def.HostEntityId,
                    states,
                    idx,
                    emitted);
                return true;

            case CommandType.RESET_IED_86_LOCKOUT:
                if (def.Kind != ControllerModuleKind.IED)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: ANSI 86 reset applies only to IED protective relays."));
                    return true;
                }
                if (st.HardwareFaultActive || st.SoftFaultActive || st.RebootTicksRemaining > 0)
                {
                    OtControllerPolicy.EmitOfflineRejection(emitted, tick, EngineId.PLANT_BESS_GRID, def.HostEntityId, cmd, st.ControllerModuleId, "ot_ctrl_offline.ied", $"{st.ControllerModuleId}: IED offline or rebooting.");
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
                    string reason = $"{st.ControllerModuleId}: ANSI 86 reset blocked. Permanent fault active on {def.HostEntityId}; field repair required.";
                    emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantIed86ResetBlocked(
                        eventId: $"ied-86-blk-{st.ControllerModuleId}-t{tick}",
                        tick: tick,
                        targetEntityId: def.HostEntityId,
                        controllerModuleId: st.ControllerModuleId,
                        hostEntityId: def.HostEntityId,
                        metadata: new Dictionary<string, string> { [EventMetadataKeys.SensorSource] = $"Protective Relay ({st.ControllerModuleId})" }));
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
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitNtcPlantIed86LockoutReset(
                    eventId: $"ied-86-rst-{st.ControllerModuleId}-t{tick}",
                    tick: tick,
                    targetEntityId: def.HostEntityId,
                    controllerModuleId: st.ControllerModuleId,
                    hostEntityId: def.HostEntityId,
                    metadata: new Dictionary<string, string> { [EventMetadataKeys.SensorSource] = $"Protective Relay ({st.ControllerModuleId})" }));
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.COMPLETED, $"{st.ControllerModuleId}: ANSI 86 lockout reset."));
                return true;

            case CommandType.SET_OT_IDS_ISOLATION:
                OtControllerPolicy.ExecuteSetOtIdsIsolation(
                    cmd,
                    tick,
                    EngineId.PLANT_BESS_GRID,
                    def,
                    segmentLabel: "Substation/BESS",
                    isolatedLogText: "Substation/BESS OT segment isolated. Remote switching & OT-IDS feed blocked.",
                    isolatedAlarmText: "Substation/BESS OT segment ISOLATED. Lateral probes and remote SCADA switching blocked.",
                    states,
                    idx,
                    emitted);
                return true;

            case CommandType.SET_PIDS_ZONE_BYPASS:
            case CommandType.SET_PACS_ACCESS_CONTROL:
                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.PLANT_BESS_GRID,
                    cmd,
                    ActuatorProgressState.REJECTED,
                    $"{st.ControllerModuleId}: Command {cmd.CommandType} applies only to perimeter PIDS/PACS security panels."));
                return true;

            case CommandType.DEBUG_SET_CONTROLLER_STATE:
                if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS)
                {
                    emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.PLANT_BESS_GRID, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Debug command requires DEBUG_TOOLS issuer."));
                    return true;
                }
                string dbgAction = cmd.Payload.TryGetValue(CommandPayloadKeys.Action, out var rawDbgAct) ? rawDbgAct.Trim().ToUpperInvariant() : string.Empty;
                switch (dbgAction)
                {
                    case "SOFT_FAULT":
                        states[idx] = (st with { SoftFaultActive = true })
                            .WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-SOFT", "FAULT", $"[DEBUG] Soft fault injected on {st.ControllerModuleId}."));
                        if (string.Equals(st.ControllerModuleId, PlantControllerIds.BesPlcBms, StringComparison.OrdinalIgnoreCase) && bessMode != BessPcsMode.FAULT_ISOLATED)
                        {
                            bessMode = BessPcsMode.IDLE;
                        }
                        emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantOtCtrlCommsFault(
                            eventId: $"otc-flt-{st.ControllerModuleId}-SYS-206-t{tick}",
                            tick: tick,
                            targetEntityId: def.HostEntityId,
                            controllerModuleId: st.ControllerModuleId,
                            detailKey: "plant_otc.comms_fault",
                            metadata: CreatePlantCtrlMeta(st.ControllerModuleId)));
                        return true;
                    case "HARDWARE_FAULT":
                        states[idx] = (st with { HardwareFaultActive = true })
                            .WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-HW", "FAULT", $"[DEBUG] Hardware fault injected on {st.ControllerModuleId}."));
                        emitted.Add(OtControllerPolicy.CreateHardwareFaultAlarm(
                            EngineId.PLANT_BESS_GRID,
                            $"otc-flt-{st.ControllerModuleId}-SYS-410-t{tick}",
                            tick,
                            def.HostEntityId,
                            st.ControllerModuleId,
                            "Hardware card failure detected. Field service required."));
                        return true;
                    case "BUFFER_STALL":
                        states[idx] = (st with { BufferStalled = true, BufferedFrameCount = 18, PollSuccessPct = 35.0 })
                            .WithAppendedEvent(new OtControllerEventRecord(tick, "DBG-STALL", "RTU_POLL", $"[DEBUG] Telemetry buffer stall injected on {st.ControllerModuleId}."));
                        emitted.Add(OtControllerPolicy.CreateBufferStallAlarm(
                            EngineId.PLANT_BESS_GRID,
                            $"otc-flt-{st.ControllerModuleId}-SYS-214-t{tick}",
                            tick,
                            def.HostEntityId,
                            st.ControllerModuleId,
                            "Telemetry polling buffer stalled."));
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
                        emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantIed86Trip(
                            eventId: $"otc-flt-{st.ControllerModuleId}-FDR-301-t{tick}",
                            tick: tick,
                            targetEntityId: def.HostEntityId,
                            controllerModuleId: st.ControllerModuleId,
                            hostEntityId: def.HostEntityId,
                            ansiCode: ansiCode,
                            tripKindKey: perm ? "plant_ansi_trip.permanent" : "plant_ansi_trip.transient",
                            followupKey: perm ? "plant_ansi_followup.field_repair" : "plant_ansi_followup.remote_reset",
                            metadata: CreatePlantCtrlMeta(st.ControllerModuleId)));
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
        foreach (var ev in incomingEvents.Where(static e =>
            e.Metadata is not null
            && e.EventType is EventTypes.InternalEventEffect or EventTypes.InternalWrenchEffect))
        {
            if (ev.EventType == EventTypes.InternalEventEffect
                && ev.Metadata!.TryGetValue("eventId", out var eid)
                && string.Equals(eid, "ot-controller-dc-bus-brownout", StringComparison.OrdinalIgnoreCase)
                && substationTier >= 1)
            {
                int rtuIdx = OtControllerPolicy.FindIndex(states, PlantControllerIds.SubRtuAux);
                if (rtuIdx >= 0)
                {
                    var rtuSt = states[rtuIdx];
                    states[rtuIdx] = (rtuSt with { BufferStalled = true, BufferedFrameCount = 24, PollSuccessPct = 28.0 })
                        .WithAppendedEvent(new OtControllerEventRecord(tick, "DC-SAG", "FAULT", "24V DC control cabinet brownout stalled auxiliary RTU telemetry buffer."));
                }

                string trippedDetail = $"OT control cabinet 24V DC brownout stalled {PlantControllerIds.SubRtuAux} telemetry buffer.";
                int fdrIdx = assets.FindIndex(a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase) && a.BreakerClosed && !a.LotoLocked && !a.Faulted && !a.FireActive);
                if (fdrIdx >= 0)
                {
                    var fdr = assets[fdrIdx];
                    assets[fdrIdx] = fdr with { BreakerClosed = false };
                    string iedId = PlantControllerIds.FeederIed(fdr.AssetId);
                    int iedIdx = OtControllerPolicy.FindIndex(states, iedId);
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
                    trippedDetail = $"OT control cabinet 24V DC brownout stalled {PlantControllerIds.SubRtuAux} and tripped {iedId} (ANSI 27/86).";
                }
                emitted.Add(OtControllerPolicy.CreateDcBusBrownoutAlarm(
                    EngineId.PLANT_BESS_GRID,
                    $"otc-flt-{PlantControllerIds.SubRtuAux}-SYS-310-t{tick}",
                    tick,
                    "SUB-001",
                    "SUB-001",
                    PlantControllerIds.SubRtuAux,
                    trippedDetail));
                continue;
            }

            if (ev.EventType != EventTypes.InternalWrenchEffect) continue;
            if (!ev.Metadata!.TryGetValue("category", out var wCat)
                || !string.Equals(wCat, "OT_CONTROLLERS", StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            ev.Metadata.TryGetValue("wrenchId", out var wrenchId);
            if (string.Equals(wrenchId, "bess-bms-plc-heartbeat-jitter", StringComparison.OrdinalIgnoreCase) && bessCapacityMwh > 0.01)
            {
                int bmsIdx = OtControllerPolicy.FindIndex(states, PlantControllerIds.BesPlcBms);
                if (bmsIdx >= 0)
                {
                    var st = states[bmsIdx];
                    states[bmsIdx] = (st with { SoftFaultActive = true })
                        .WithAppendedEvent(new OtControllerEventRecord(tick, "BMS-JITTER", "FAULT", "BMS master PLC heartbeat jitter forced PCS to safe IDLE."));
                }
                if (bessMode != BessPcsMode.FAULT_ISOLATED) bessMode = BessPcsMode.IDLE;
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantOtCtrlCommsFault(
                    eventId: $"otc-flt-{PlantControllerIds.BesPlcBms}-SYS-206-t{tick}",
                    tick: tick,
                    targetEntityId: "BES-001",
                    controllerModuleId: PlantControllerIds.BesPlcBms,
                    detailKey: "plant_otc.bms_heartbeat",
                    metadata: CreatePlantCtrlMeta(PlantControllerIds.BesPlcBms)));
            }
            else if (string.Equals(wrenchId, "substation-rtu-polling-timeout", StringComparison.OrdinalIgnoreCase) && substationTier >= 1)
            {
                int rtuIdx = OtControllerPolicy.FindIndex(states, PlantControllerIds.SubRtuAux);
                if (rtuIdx >= 0)
                {
                    var st = states[rtuIdx];
                    states[rtuIdx] = (st with { BufferStalled = true, BufferedFrameCount = 18, PollSuccessPct = 35.0 })
                        .WithAppendedEvent(new OtControllerEventRecord(tick, "POLL-STALL", "RTU_POLL", "DNP3 polling timeout stalled substation auxiliary RTU buffer."));
                }
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantSubRtuPollingTimeout(
                    eventId: $"otc-flt-{PlantControllerIds.SubRtuAux}-SYS-207-t{tick}",
                    tick: tick,
                    targetEntityId: "SUB-001",
                    controllerModuleId: PlantControllerIds.SubRtuAux,
                    metadata: CreatePlantCtrlMeta(PlantControllerIds.SubRtuAux)));
            }
            else if (string.Equals(wrenchId, "feeder-ied-relay-spurious-trip", StringComparison.OrdinalIgnoreCase))
            {
                int fdrIdx = assets.FindIndex(a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase) && a.BreakerClosed && !a.LotoLocked && !a.Faulted && !a.FireActive);
                if (fdrIdx < 0) fdrIdx = assets.FindIndex(a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase) && !a.LotoLocked);
                if (fdrIdx < 0) continue;

                var fdr = assets[fdrIdx];
                assets[fdrIdx] = fdr with { BreakerClosed = false };
                string iedId = PlantControllerIds.FeederIed(fdr.AssetId);
                int iedIdx = OtControllerPolicy.FindIndex(states, iedId);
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
                emitted.Add(ScadaEventEmitter.PlantBessGrid.EmitAltPlantIed86Trip(
                    eventId: $"otc-flt-{iedId}-FDR-301-t{tick}",
                    tick: tick,
                    targetEntityId: fdr.AssetId,
                    controllerModuleId: iedId,
                    hostEntityId: fdr.AssetId,
                    ansiCode: "50/51",
                    tripKindKey: "plant_ansi_trip.transient",
                    followupKey: "plant_ansi_followup.remote_reclose",
                    metadata: CreatePlantCtrlMeta(iedId)));
            }
        }
    }

    private static Dictionary<string, string> CreatePlantCtrlMeta(string controllerModuleId) =>
        new()
        {
            [EventMetadataKeys.ControllerModuleId] = controllerModuleId,
            [EventMetadataKeys.SensorSource] = $"OT Controller Supervisor ({controllerModuleId})"
        };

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
            int idx = OtControllerPolicy.FindIndex(states, iedId);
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
}
