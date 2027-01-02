using System.Text.Json.Serialization;
using WindPark.Contracts.Common;

namespace WindPark.Contracts.Domains;

/// <summary>
/// Bounded per-controller operational event / ANSI SOE trip / cyber-block log entry (BL-153).
/// </summary>
public sealed record OtControllerEventRecord(
    long Tick,
    string Code,
    string Category,
    string Summary,
    string? Detail = null);

/// <summary>
/// Persisted Tier-3 OT controller runtime state owned by each engine (zero cross-engine imports, BL-153).
/// Covers soft/hardware faults, reboot countdown, RTU polling/buffer health, PLC self-test summary,
/// IED ANSI 86 lockout, PIDS/PACS overrides, OT-IDS segment isolation, and a bounded event log.
/// </summary>
public sealed record OtControllerRuntimeState(
    string ControllerModuleId,
    bool SoftFaultActive = false,
    bool HardwareFaultActive = false,
    int RebootTicksRemaining = 0,
    bool RebootInducedSafeStop = false,
    double PollSuccessPct = 100.0,
    int BufferedFrameCount = 0,
    bool BufferStalled = false,
    long LastSelfTestTick = 0,
    string? LastSelfTestSummary = null,
    bool Ansi86LockoutLatched = false,
    bool Ansi86PermanentFault = false,
    string? Ansi86TripCode = null,
    string? Ansi86TripSummary = null,
    bool PidsZoneBypassed = false,
    bool PacsAccessLockdown = false,
    bool OtIdsSegmentIsolated = false,
    int OtIdsBlockedProbeCount = 0,
    IReadOnlyList<OtControllerEventRecord>? EventLog = null,
    bool CatastropheFaultActive = false)
{
    public const int DefaultMaxEventLogEntries = 16;

    [JsonIgnore]
    public bool HasActiveOverride =>
        PidsZoneBypassed || PacsAccessLockdown || OtIdsSegmentIsolated || Ansi86LockoutLatched;

    [JsonIgnore]
    public IReadOnlyList<OtControllerEventRecord> SafeEventLog =>
        EventLog ?? Array.Empty<OtControllerEventRecord>();

    public OtControllerRuntimeState WithAppendedEvent(
        OtControllerEventRecord entry,
        int maxEntries = DefaultMaxEventLogEntries)
    {
        int cap = Math.Max(1, maxEntries);
        var current = SafeEventLog;
        var next = new List<OtControllerEventRecord>(Math.Min(cap, current.Count + 1));
        int skip = Math.Max(0, current.Count + 1 - cap);
        for (int i = skip; i < current.Count; i++)
        {
            next.Add(current[i]);
        }
        next.Add(entry);
        return this with { EventLog = next };
    }
}

/// <summary>
/// Shared policy helpers for Tier-3 OT controller roles, IED mapping, and legacy-save backfill (BL-153).
/// </summary>
public static class OtControllerPolicy
{
    public const int DefaultRebootDurationTicks = 2;

    /// <summary>
    /// Returns true for control-critical controllers where a live reboot must warn and force
    /// a brief safe-stop/standby cycle on the host asset (PLCs, IEDs, and safety brake I/O).
    /// Telemetry-only RTUs, non-safety I/O modules, PIDS/PACS panels, and OT-IDS gateways reboot live.
    /// </summary>
    public static bool IsControlCritical(ControllerModuleDefinition def)
    {
        ArgumentNullException.ThrowIfNull(def);
        if (def.Kind is ControllerModuleKind.PLC or ControllerModuleKind.IED)
        {
            return true;
        }

        return def.Kind == ControllerModuleKind.IO_MODULE
            && (string.Equals(def.ComponentKey, "braking", StringComparison.OrdinalIgnoreCase)
                || def.ControllerModuleId.EndsWith("-IO-BRAK", StringComparison.OrdinalIgnoreCase));
    }

    public static string? ResolveIedModuleIdForAsset(string? assetId)
    {
        if (string.IsNullOrWhiteSpace(assetId)) return null;
        string upper = assetId.Trim().ToUpperInvariant();
        if (upper == "SUB-001") return PlantControllerIds.SubIedPoi;
        if (upper.StartsWith("FDR-", StringComparison.Ordinal)) return PlantControllerIds.FeederIed(upper);
        return null;
    }

    public static IReadOnlyList<OtControllerRuntimeState> EnsureStates(
        IReadOnlyList<OtControllerRuntimeState>? existing,
        IReadOnlyList<ControllerModuleDefinition> defs)
    {
        // Fast path: zero allocations when existing states already align 1:1 with defs (BL-201).
        if (existing is not null && existing.Count == defs.Count)
        {
            bool aligned = true;
            for (int i = 0; i < defs.Count; i++)
            {
                if (!string.Equals(existing[i].ControllerModuleId, defs[i].ControllerModuleId, StringComparison.OrdinalIgnoreCase))
                {
                    aligned = false;
                    break;
                }
            }
            if (aligned)
            {
                return existing;
            }
        }

        Dictionary<string, OtControllerRuntimeState>? byId = null;
        if (existing is { Count: > 0 })
        {
            byId = new Dictionary<string, OtControllerRuntimeState>(existing.Count, StringComparer.OrdinalIgnoreCase);
            foreach (var st in existing)
            {
                if (!string.IsNullOrWhiteSpace(st.ControllerModuleId))
                {
                    byId[st.ControllerModuleId] = st;
                }
            }
        }

        var result = new List<OtControllerRuntimeState>(defs.Count);
        foreach (var def in defs)
        {
            if (byId is not null && byId.TryGetValue(def.ControllerModuleId, out var match))
            {
                result.Add(match);
            }
            else
            {
                result.Add(new OtControllerRuntimeState(def.ControllerModuleId));
            }
        }

        return result;
    }

    public static OtControllerRuntimeState? FindState(
        IReadOnlyList<OtControllerRuntimeState>? states,
        string? controllerModuleId)
    {
        int idx = FindIndex(states, controllerModuleId);
        return idx >= 0 ? states![idx] : null;
    }

    public static int FindIndex(
        IReadOnlyList<OtControllerRuntimeState>? states,
        string? controllerModuleId)
    {
        if (states is null || states.Count == 0 || string.IsNullOrWhiteSpace(controllerModuleId))
        {
            return -1;
        }

        for (int i = 0; i < states.Count; i++)
        {
            if (string.Equals(states[i].ControllerModuleId, controllerModuleId, StringComparison.OrdinalIgnoreCase))
            {
                return i;
            }
        }

        return -1;
    }

    /// <summary>
    /// Advances active Tier-3 controller reboot countdowns across any owning engine, emitting canonical
    /// SYS-211 / SYS-110 SCADA events and deterministic REBOOT_OT_CONTROLLER receipts on completion.
    /// </summary>
    public static void AdvanceRebootCountdowns(
        List<OtControllerRuntimeState> states,
        IReadOnlyList<ControllerModuleDefinition> defs,
        long tick,
        EngineId sourceEngine,
        string eventIdPrefix,
        List<EventEnvelope> emitted,
        bool targetControllerIdOnEvent = false)
    {
        for (int i = 0; i < states.Count; i++)
        {
            var st = states[i];
            if (st.RebootTicksRemaining <= 0)
            {
                continue;
            }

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

                string targetEntityId = targetControllerIdOnEvent || i >= defs.Count
                    ? st.ControllerModuleId
                    : defs[i].HostEntityId;

                string rbEventId = $"{eventIdPrefix}-ctrl-rbdone-{st.ControllerModuleId}-t{tick}";
                var rbMeta = new Dictionary<string, string>
                {
                    [EventMetadataKeys.ControllerModuleId] = st.ControllerModuleId,
                    [EventMetadataKeys.SensorSource] = $"OT Controller Supervisor ({st.ControllerModuleId})"
                };
                emitted.Add(hwPersists
                    ? ScadaEventEmitter.SessionUi.EmitAltSysOtCtrlHwFaultPersists(
                        sourceEngine: sourceEngine,
                        eventId: rbEventId,
                        tick: tick,
                        targetEntityId: targetEntityId,
                        controllerModuleId: st.ControllerModuleId,
                        eventTypeOverride: EventTypes.OtControllerHwFaultPersists,
                        metadata: rbMeta)
                    : ScadaEventEmitter.SessionUi.EmitNtcSysOtCtrlRebootCompleted(
                        sourceEngine: sourceEngine,
                        eventId: rbEventId,
                        tick: tick,
                        targetEntityId: targetEntityId,
                        controllerModuleId: st.ControllerModuleId,
                        eventTypeOverride: EventTypes.OtControllerRebootCompleted,
                        metadata: rbMeta));

                var doneCmd = new CommandEnvelope(
                    $"rbdone-{st.ControllerModuleId}-t{tick}",
                    tick,
                    CommandIssuer.PLAYER_OPERATOR,
                    sourceEngine,
                    st.ControllerModuleId,
                    CommandType.REBOOT_OT_CONTROLLER,
                    new Dictionary<string, string> { [CommandPayloadKeys.ControllerModuleId] = st.ControllerModuleId });

                emitted.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    sourceEngine,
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
    }

    /// <summary>
    /// Applies completed Tier-3 controller inspect, test, service, or HV IED relay service work orders.
    /// Returns true if the event was a controller work-order completion (whether or not targetControllerModuleId belonged to <paramref name="states"/>).
    /// </summary>
    public static bool TryApplyControllerWorkOrderCompletion(
        EventEnvelope ev,
        long tick,
        List<OtControllerRuntimeState> states,
        IReadOnlyList<ControllerModuleDefinition> defs,
        bool allowIedRelayService,
        out string? fullyServicedControllerId)
    {
        fullyServicedControllerId = null;
        if (!string.Equals(ev.EventType, EventTypes.WorkOrderCompleted, StringComparison.Ordinal)
            || ev.Metadata is null
            || !ev.Metadata.TryGetValue(EventMetadataKeys.TemplateId, out string? tpl))
        {
            return false;
        }

        bool isInspect = string.Equals(tpl, "pw-ot-controller-inspect", StringComparison.OrdinalIgnoreCase);
        bool isTest = string.Equals(tpl, "pw-ot-controller-test", StringComparison.OrdinalIgnoreCase);
        bool isStdService = string.Equals(tpl, "pw-ot-controller-service", StringComparison.OrdinalIgnoreCase);
        bool isIedService = allowIedRelayService && string.Equals(tpl, "ec-hv-ied-relay-service", StringComparison.OrdinalIgnoreCase);

        if (!isInspect && !isTest && !isStdService && !isIedService)
        {
            return false;
        }

        if (!ev.Metadata.TryGetValue(EventMetadataKeys.TargetControllerModuleId, out string? targetCtrlId)
            || string.IsNullOrWhiteSpace(targetCtrlId))
        {
            return true;
        }

        int idx = FindIndex(states, targetCtrlId);
        if (idx < 0)
        {
            return true;
        }

        var def = idx < defs.Count ? defs[idx] : null;
        var st = states[idx];

        if (isInspect)
        {
            string status = st.HardwareFaultActive ? "hardware fault present"
                : (st.SoftFaultActive ? "soft fault active"
                : (st.Ansi86LockoutLatched ? $"ANSI 86 lockout latched ({st.Ansi86TripCode ?? "86"})"
                : (st.BufferStalled ? "buffer stall active" : "enclosure & LEDs nominal")));
            states[idx] = st.WithAppendedEvent(new OtControllerEventRecord(tick, "INSP-OK", "MAINTENANCE", $"Visual & cabinet inspection complete on {st.ControllerModuleId}: {status}."));
            return true;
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
                tick,
                "TEST-OK",
                "MAINTENANCE",
                hwPersists
                    ? $"Bench & loop test complete on {st.ControllerModuleId}. Hardware fault persists; service replacement required."
                    : $"Bench & loop test passed on {st.ControllerModuleId}. Soft faults and buffer stalls cleared."));
            return true;
        }

        if (allowIedRelayService && def is not null && (isIedService != (def.Kind == ControllerModuleKind.IED)))
        {
            return true;
        }

        var healed = st with
        {
            HardwareFaultActive = false,
            CatastropheFaultActive = false,
            SoftFaultActive = false,
            BufferStalled = false,
            RebootTicksRemaining = 0,
            RebootInducedSafeStop = false,
            BufferedFrameCount = 0,
            PollSuccessPct = 100.0
        };
        if (isIedService)
        {
            healed = healed with
            {
                Ansi86LockoutLatched = false,
                Ansi86PermanentFault = false,
                Ansi86TripCode = null,
                Ansi86TripSummary = null
            };
        }

        states[idx] = healed.WithAppendedEvent(new OtControllerEventRecord(
            tick,
            "SVC-OK",
            "MAINTENANCE",
            isIedService
                ? $"HV protective relay service & recommissioning completed on {st.ControllerModuleId}."
                : $"Field controller service completed on {st.ControllerModuleId}."));
        fullyServicedControllerId = st.ControllerModuleId;
        return true;
    }

    public static void EmitOfflineRejection(
        List<EventEnvelope> emitted,
        long tick,
        EngineId sourceEngine,
        string targetEntityId,
        CommandEnvelope cmd,
        string controllerModuleId,
        string reasonKey,
        string receiptReason)
    {
        emitted.Add(ScadaEventEmitter.SessionUi.EmitAltSysOtCtrlOfflineRejected(
            sourceEngine: sourceEngine,
            eventId: $"otc-offline-rej-{controllerModuleId}-{cmd.CommandType}-t{tick}",
            tick: tick,
            targetEntityId: targetEntityId,
            controllerModuleId: controllerModuleId,
            reasonKey: reasonKey,
            eventTypeOverride: EventTypes.OtControllerCommandRejected,
            metadata: new Dictionary<string, string>
            {
                [EventMetadataKeys.ControllerModuleId] = controllerModuleId,
                [EventMetadataKeys.SensorSource] = $"OT Controller Supervisor ({controllerModuleId})"
            }));
        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, sourceEngine, cmd, ActuatorProgressState.REJECTED, receiptReason));
    }

    public static void ExecutePlcDiagnostic(
        CommandEnvelope cmd,
        long tick,
        EngineId sourceEngine,
        string eventIdPrefix,
        ControllerModuleDefinition def,
        string targetEntityId,
        IReadOnlyList<SensorHealthRecord>? hostSensors,
        List<OtControllerRuntimeState> states,
        int idx,
        List<EventEnvelope> emitted)
    {
        var st = states[idx];
        if (def.Kind != ControllerModuleKind.PLC)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, sourceEngine, cmd, ActuatorProgressState.REJECTED, $"{def.ControllerModuleId}: Self-test applies only to PLC controllers."));
            return;
        }
        if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
        {
            EmitOfflineRejection(emitted, tick, sourceEngine, targetEntityId, cmd, def.ControllerModuleId, "ot_ctrl_offline.plc", $"{def.ControllerModuleId}: PLC offline or rebooting.");
            return;
        }

        int childCount = 0;
        int anomalies = 0;
        if (hostSensors is not null)
        {
            for (int i = 0; i < hostSensors.Count; i++)
            {
                var s = hostSensors[i];
                if (!string.Equals(s.ControllerModuleId, def.ControllerModuleId, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }
                childCount++;
                if (s.SoftGlitchActive || s.HardwareFaultActive || s.QualityFlag != SensorQualityFlag.GOOD || s.HealthPct < 60.0)
                {
                    anomalies++;
                }
            }
        }

        bool hasAnomaly = st.SoftFaultActive || anomalies > 0;
        string summary = hasAnomaly
            ? $"Self-test flagged {(st.SoftFaultActive ? "soft logic fault, " : string.Empty)}{anomalies} sensor anomaly(ies) on {def.ControllerModuleId}."
            : $"Self-test PASSED on {def.ControllerModuleId} ({childCount} channel(s) nominal).";
        states[idx] = (st with { LastSelfTestTick = tick, LastSelfTestSummary = summary })
            .WithAppendedEvent(new OtControllerEventRecord(tick, hasAnomaly ? "SELF-TEST-WARN" : "SELF-TEST-OK", "DIAGNOSTIC", summary));
        string diagEventId = $"{eventIdPrefix}-ctrl-diag-{def.ControllerModuleId}-t{tick}";
        var diagMeta = new Dictionary<string, string>
        {
            [EventMetadataKeys.ControllerModuleId] = def.ControllerModuleId,
            [EventMetadataKeys.SensorSource] = $"PLC Self-Test ({def.ControllerModuleId})"
        };
        emitted.Add(hasAnomaly
            ? ScadaEventEmitter.SessionUi.EmitAltSysOtPlcSelftestAnomaly(
                sourceEngine: sourceEngine,
                eventId: diagEventId,
                tick: tick,
                targetEntityId: targetEntityId,
                controllerModuleId: def.ControllerModuleId,
                anomalyCount: anomalies,
                softFaultPrefix: st.SoftFaultActive ? "soft logic fault, " : string.Empty,
                eventTypeOverride: EventTypes.OtControllerSelfTest,
                metadata: diagMeta)
            : ScadaEventEmitter.SessionUi.EmitNtcSysOtPlcSelftestPassed(
                sourceEngine: sourceEngine,
                eventId: diagEventId,
                tick: tick,
                targetEntityId: targetEntityId,
                controllerModuleId: def.ControllerModuleId,
                channelCount: childCount,
                eventTypeOverride: EventTypes.OtControllerSelfTest,
                metadata: diagMeta));
        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, sourceEngine, cmd, ActuatorProgressState.COMPLETED, summary));
    }

    public static void ExecuteForcePollRtu(
        CommandEnvelope cmd,
        long tick,
        EngineId sourceEngine,
        ControllerModuleDefinition def,
        string targetEntityId,
        List<OtControllerRuntimeState> states,
        int idx,
        List<EventEnvelope> emitted)
    {
        var st = states[idx];
        if (def.Kind != ControllerModuleKind.RTU)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, sourceEngine, cmd, ActuatorProgressState.REJECTED, $"{def.ControllerModuleId}: Force poll applies only to RTU controllers."));
            return;
        }
        if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
        {
            EmitOfflineRejection(emitted, tick, sourceEngine, targetEntityId, cmd, def.ControllerModuleId, "ot_ctrl_offline.rtu", $"{def.ControllerModuleId}: RTU offline or rebooting.");
            return;
        }

        states[idx] = (st with { BufferStalled = false, BufferedFrameCount = 0, PollSuccessPct = 100.0 })
            .WithAppendedEvent(new OtControllerEventRecord(tick, "POLL-OK", "RTU_POLL", "Force poll executed and telemetry buffer flushed."));
        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, sourceEngine, cmd, ActuatorProgressState.COMPLETED, $"{def.ControllerModuleId}: Poll complete; buffer flushed."));
    }

    public static void ExecuteSetOtIdsIsolation(
        CommandEnvelope cmd,
        long tick,
        EngineId sourceEngine,
        ControllerModuleDefinition def,
        string segmentLabel,
        string isolatedLogText,
        string isolatedAlarmText,
        List<OtControllerRuntimeState> states,
        int idx,
        List<EventEnvelope> emitted)
    {
        var st = states[idx];
        if (def.Kind != ControllerModuleKind.OT_SECURITY_GATEWAY)
        {
            emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, sourceEngine, cmd, ActuatorProgressState.REJECTED, $"{st.ControllerModuleId}: Not an OT-IDS gateway."));
            return;
        }
        if (st.HardwareFaultActive || st.RebootTicksRemaining > 0)
        {
            EmitOfflineRejection(emitted, tick, sourceEngine, def.HostEntityId, cmd, st.ControllerModuleId, "ot_ctrl_offline.ot_ids", $"{st.ControllerModuleId}: OT-IDS gateway offline or rebooting.");
            return;
        }

        bool isolated = cmd.Payload.TryGetValue(CommandPayloadKeys.Isolated, out var rawIso)
            ? string.Equals(rawIso, "true", StringComparison.OrdinalIgnoreCase)
            : !st.OtIdsSegmentIsolated;
        states[idx] = (st with { OtIdsSegmentIsolated = isolated })
            .WithAppendedEvent(new OtControllerEventRecord(
                tick,
                isolated ? "IDS-ISOLATE" : "IDS-RESTORE",
                "CYBER_ISOLATION",
                isolated ? isolatedLogText : $"{segmentLabel} OT segment restored online."));
        string idsEventId = $"ids-iso-{st.ControllerModuleId}-t{tick}";
        var idsMeta = new Dictionary<string, string>
        {
            [EventMetadataKeys.ControllerModuleId] = st.ControllerModuleId,
            [EventMetadataKeys.SensorSource] = $"OT-IDS Gateway ({st.ControllerModuleId})"
        };
        emitted.Add(isolated
            ? ScadaEventEmitter.SessionUi.EmitAltSysOtIdsSegmentIsolated(
                sourceEngine: sourceEngine,
                eventId: idsEventId,
                tick: tick,
                targetEntityId: def.HostEntityId,
                controllerModuleId: st.ControllerModuleId,
                isolationDetail: isolatedAlarmText,
                eventTypeOverride: EventTypes.OtIdsSegmentIsolated,
                metadata: idsMeta)
            : ScadaEventEmitter.SessionUi.EmitNtcSysOtIdsSegmentRestored(
                sourceEngine: sourceEngine,
                eventId: idsEventId,
                tick: tick,
                targetEntityId: def.HostEntityId,
                controllerModuleId: st.ControllerModuleId,
                segmentLabel: segmentLabel,
                eventTypeOverride: EventTypes.OtIdsSegmentRestored,
                metadata: idsMeta));
        emitted.Add(ActionButtonCatalog.CreateReceiptEvent(tick, sourceEngine, cmd, ActuatorProgressState.COMPLETED, isolated ? $"{st.ControllerModuleId}: Segment isolated." : $"{st.ControllerModuleId}: Segment restored."));
    }

    public static string? ResolveCommandControllerModuleId(CommandEnvelope cmd)
    {
        if (cmd.Payload.TryGetValue("controllerModuleId", out string? pid) && !string.IsNullOrWhiteSpace(pid))
        {
            return pid.Trim();
        }

        if (!string.IsNullOrWhiteSpace(cmd.TargetEntityId))
        {
            return cmd.TargetEntityId.Trim();
        }

        return null;
    }

    public static EventEnvelope CreateCommsLossAlarm(
        EngineId sourceEngine,
        string eventId,
        long tick,
        string targetEntityId,
        string controllerModuleId,
        string detailText,
        string? eventTypeOverride = null) =>
        ScadaEventEmitter.SessionUi.EmitAltSysOtCtrlCommsLoss(
            sourceEngine: sourceEngine,
            eventId: eventId,
            tick: tick,
            targetEntityId: targetEntityId,
            controllerModuleId: controllerModuleId,
            detailText: detailText,
            eventTypeOverride: eventTypeOverride ?? EventTypes.OtControllerCommsLoss,
            metadata: new Dictionary<string, string>
            {
                [EventMetadataKeys.ControllerModuleId] = controllerModuleId,
                [EventMetadataKeys.SensorSource] = $"OT Controller Supervisor ({controllerModuleId})"
            });

    public static EventEnvelope CreateHardwareFaultAlarm(
        EngineId sourceEngine,
        string eventId,
        long tick,
        string targetEntityId,
        string controllerModuleId,
        string detailText,
        string? eventTypeOverride = null) =>
        ScadaEventEmitter.SessionUi.EmitAltSysOtCtrlHwFailure(
            sourceEngine: sourceEngine,
            eventId: eventId,
            tick: tick,
            targetEntityId: targetEntityId,
            controllerModuleId: controllerModuleId,
            detailText: detailText,
            eventTypeOverride: eventTypeOverride ?? EventTypes.OtControllerHardwareFault,
            metadata: new Dictionary<string, string>
            {
                [EventMetadataKeys.ControllerModuleId] = controllerModuleId,
                [EventMetadataKeys.SensorSource] = $"OT Controller Supervisor ({controllerModuleId})"
            });

    public static EventEnvelope CreateBufferStallAlarm(
        EngineId sourceEngine,
        string eventId,
        long tick,
        string targetEntityId,
        string controllerModuleId,
        string detailText,
        string? eventTypeOverride = null,
        IReadOnlyDictionary<string, string>? metadataOverride = null) =>
        ScadaEventEmitter.SessionUi.EmitAltSysOtCtrlBufferStall(
            sourceEngine: sourceEngine,
            eventId: eventId,
            tick: tick,
            targetEntityId: targetEntityId,
            controllerModuleId: controllerModuleId,
            detailText: detailText,
            eventTypeOverride: eventTypeOverride ?? EventTypes.OtControllerBufferStall,
            metadata: metadataOverride ?? new Dictionary<string, string>
            {
                [EventMetadataKeys.ControllerModuleId] = controllerModuleId,
                [EventMetadataKeys.SensorSource] = $"OT Controller Supervisor ({controllerModuleId})"
            });

    public static EventEnvelope CreateDcBusBrownoutAlarm(
        EngineId sourceEngine,
        string eventId,
        long tick,
        string targetEntityId,
        string prefixId,
        string controllerModuleId,
        string detailText,
        IReadOnlyDictionary<string, string>? metadataOverride = null) =>
        ScadaEventEmitter.SessionUi.EmitAltSysOtCtrlDcBrownout(
            sourceEngine: sourceEngine,
            eventId: eventId,
            tick: tick,
            targetEntityId: targetEntityId,
            prefixId: prefixId,
            controllerModuleId: controllerModuleId,
            detailText: detailText,
            metadata: metadataOverride ?? new Dictionary<string, string>
            {
                [EventMetadataKeys.ControllerModuleId] = controllerModuleId,
                [EventMetadataKeys.SensorSource] = $"OT Controller Supervisor ({controllerModuleId})"
            });

    public static EventEnvelope CreateRebootSafeStopAlarm(
        EngineId sourceEngine,
        string eventId,
        long tick,
        string targetEntityId,
        string controllerModuleId,
        string detailText) =>
        ScadaEventEmitter.SessionUi.EmitAltSysOtCtrlRebootSafestop(
            sourceEngine: sourceEngine,
            eventId: eventId,
            tick: tick,
            targetEntityId: targetEntityId,
            controllerModuleId: controllerModuleId,
            detailText: detailText,
            eventTypeOverride: EventTypes.OtControllerRebootSafeStop,
            metadata: new Dictionary<string, string>
            {
                [EventMetadataKeys.ControllerModuleId] = controllerModuleId,
                [EventMetadataKeys.SensorSource] = $"OT Controller Supervisor ({controllerModuleId})"
            });

    public static EventEnvelope CreateSubsystemCommsLossAlarm(
        EngineId sourceEngine,
        string eventId,
        long tick,
        string targetEntityId,
        string moduleId,
        string faultSummary,
        IReadOnlyDictionary<string, string>? metadata = null) =>
        ScadaEventEmitter.SessionUi.EmitAltSysSubsystemCommsLoss(
            sourceEngine: sourceEngine,
            eventId: eventId,
            tick: tick,
            targetEntityId: targetEntityId,
            moduleId: moduleId,
            faultSummary: faultSummary,
            metadata: metadata);

    public static EventEnvelope CreateSubsystemWatchdogFaultAlarm(
        EngineId sourceEngine,
        string eventId,
        long tick,
        string targetEntityId,
        string moduleId,
        string faultSummary,
        IReadOnlyDictionary<string, string>? metadata = null) =>
        ScadaEventEmitter.SessionUi.EmitAltSysSubsystemWatchdogFault(
            sourceEngine: sourceEngine,
            eventId: eventId,
            tick: tick,
            targetEntityId: targetEntityId,
            moduleId: moduleId,
            faultSummary: faultSummary,
            metadata: metadata);

    public static bool IsControllerCommand(CommandType commandType) => commandType is
        CommandType.REBOOT_OT_CONTROLLER
        or CommandType.RUN_CONTROLLER_DIAGNOSTIC
        or CommandType.FORCE_POLL_RTU
        or CommandType.RESET_IED_86_LOCKOUT
        or CommandType.SET_PIDS_ZONE_BYPASS
        or CommandType.SET_PACS_ACCESS_CONTROL
        or CommandType.SET_OT_IDS_ISOLATION
        or CommandType.DEBUG_SET_CONTROLLER_STATE;

    public static SupervisionHealthState ResolveSupervisionOverride(
        OtControllerRuntimeState? state,
        SupervisionHealthState baseState)
    {
        if (state is null) return baseState;
        if (state.HardwareFaultActive) return SupervisionHealthState.WATCHDOG_FAULT;
        if (state.RebootTicksRemaining > 0) return SupervisionHealthState.ISOLATED_RESTARTING;
        if (state.OtIdsSegmentIsolated || state.SoftFaultActive) return SupervisionHealthState.COMMS_LOSS;
        if (state.BufferStalled && baseState == SupervisionHealthState.ONLINE) return SupervisionHealthState.DEGRADED;
        return baseState;
    }

    public static IReadOnlyList<OtControllerRuntimeState> NormalizeLegacyStates(
        IReadOnlyList<OtControllerRuntimeState>? states,
        out bool changed)
    {
        changed = false;
        if (states is null || states.Count == 0)
        {
            return states ?? Array.Empty<OtControllerRuntimeState>();
        }

        var next = new List<OtControllerRuntimeState>(states.Count);
        foreach (var st in states)
        {
            double clampedPoll = double.IsFinite(st.PollSuccessPct)
                ? Math.Clamp(st.PollSuccessPct, 0.0, 100.0)
                : 100.0;
            int clampedReboot = Math.Max(0, st.RebootTicksRemaining);
            int clampedFrames = Math.Max(0, st.BufferedFrameCount);
            int clampedBlocked = Math.Max(0, st.OtIdsBlockedProbeCount);
            long clampedTestTick = Math.Max(0L, st.LastSelfTestTick);
            if (Math.Abs(clampedPoll - st.PollSuccessPct) > 0.0001
                || clampedReboot != st.RebootTicksRemaining
                || clampedFrames != st.BufferedFrameCount
                || clampedBlocked != st.OtIdsBlockedProbeCount
                || clampedTestTick != st.LastSelfTestTick)
            {
                changed = true;
                next.Add(st with
                {
                    PollSuccessPct = clampedPoll,
                    RebootTicksRemaining = clampedReboot,
                    BufferedFrameCount = clampedFrames,
                    OtIdsBlockedProbeCount = clampedBlocked,
                    LastSelfTestTick = clampedTestTick
                });
            }
            else
            {
                next.Add(st);
            }
        }

        return next;
    }
}
