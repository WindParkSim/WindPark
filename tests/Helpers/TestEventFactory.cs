namespace WindPark.Contracts.Common;

/// <summary>
/// Test-only factory constructing canonical BL-184 3-channel EventEnvelope fixtures
/// (or INTERNAL_BUS_ONLY bus envelopes) after removal of the Wave 1 strangler constructor from WindPark.Contracts.
/// </summary>
internal static class TestEventFactory
{
    public static EventEnvelope Create(
        string EventId,
        long Tick,
        EngineId SourceEngine,
        string? TargetEntityId,
        string EventType,
        AlarmSeverity Severity,
        EventVisibility Visibility,
        string? AlarmCode,
        string Summary,
        IReadOnlyDictionary<string, string>? Metadata = null)
    {
        if (Visibility != EventVisibility.PLAYER_SCADA)
        {
            return EventEnvelope.CreateInternal(
                eventId: EventId,
                tick: Tick,
                sourceEngine: SourceEngine,
                targetEntityId: TargetEntityId,
                eventType: EventType,
                metadata: Metadata,
                visibility: Visibility);
        }

        string code = (AlarmCode ?? string.Empty).Trim().ToUpperInvariant();
        string evType = (EventType ?? string.Empty).Trim();

        if (SourceEngine == EngineId.CHAOS_ENGINE)
        {
            // Negative firewall tests deliberately construct a synthetic CHAOS_ENGINE + PLAYER_SCADA envelope
            // to verify that ScadaSnapshotProjector and SensorAlertHistoryStore reject it at the firewall boundary.
            return new EventEnvelope(
                eventId: EventId,
                tick: Tick,
                sourceEngine: EngineId.CHAOS_ENGINE,
                targetEntityId: TargetEntityId,
                eventType: string.IsNullOrEmpty(evType) ? "CHAOS_SYNTHETIC_FIREWALL_TEST" : evType,
                visibility: EventVisibility.PLAYER_SCADA,
                channel: EventChannel.ALERT,
                messageId: ScadaEventEmitter.SessionUi.AltSysLegacyMigrated,
                args: System.Collections.Immutable.ImmutableArray.Create(MessageArg.String("rawText", Summary)),
                alert: new AlertFacet(string.IsNullOrEmpty(code) ? "CHAOS-999" : code, Severity, AlertOriginKind.NON_SENSOR_OPERATIONAL),
                metadata: Metadata);
        }

        EngineId safeEng = SourceEngine;

        if (string.Equals(code, "SCADA-100", StringComparison.OrdinalIgnoreCase))
        {
            return ScadaEventEmitter.SessionUi.EmitAltSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: EventId,
                tick: Tick,
                targetEntityId: TargetEntityId,
                rawText: Summary,
                severity: AlarmSeverity.INFO,
                alarmCodeOverride: "SCADA-100",
                eventTypeOverride: evType,
                metadata: Metadata);
        }

        if (code is "LOTO-200" or "LOTO-102" or "LOTO-103"
            || string.Equals(evType, "CREW_LOTO_REQUESTED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(evType, "WORK_ORDER_CREW_ENTERED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(evType, "WORK_ORDER_CREW_CLEAR", StringComparison.OrdinalIgnoreCase))
        {
            return ScadaEventEmitter.SessionUi.EmitMsgSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: EventId,
                tick: Tick,
                targetEntityId: TargetEntityId,
                rawText: Summary,
                urgency: code == "LOTO-200" ? MessageUrgency.PRIORITY : MessageUrgency.ROUTINE,
                senderIdOverride: ResolveSender(TargetEntityId, code, Metadata),
                referenceCodeOverride: string.IsNullOrEmpty(code) ? null : code,
                eventTypeOverride: evType,
                metadata: Metadata);
        }

        if (code is "LOTO-101" or "LOTO-104"
            || string.Equals(evType, "TURBINE_LOTO_ENGAGED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(evType, "TURBINE_LOTO_REMOVED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(evType, "ELECTRICAL_LOTO_ENGAGED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(evType, "ELECTRICAL_LOTO_REMOVED", StringComparison.OrdinalIgnoreCase))
        {
            return ScadaEventEmitter.SessionUi.EmitNtcSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: EventId,
                tick: Tick,
                targetEntityId: TargetEntityId,
                rawText: Summary,
                noticeTag: NoticeTag.PLANT_STATE,
                noticePriority: NoticePriority.OPERATIONAL,
                actorKind: NoticeActorKind.SCADA_SYSTEM,
                eventTypeOverride: evType,
                metadata: Metadata);
        }

        bool isLotoBlock = code.StartsWith("LOTO-", StringComparison.OrdinalIgnoreCase)
            || (Metadata is not null
                && Metadata.TryGetValue("isLoto", out string? lf)
                && string.Equals(lf, "true", StringComparison.OrdinalIgnoreCase));
        int dashIdx = code.IndexOf('-');
        string prefix = dashIdx > 0 ? code[..dashIdx] : code;

        if (isLotoBlock
            || Severity is AlarmSeverity.EMERGENCY or AlarmSeverity.CRITICAL or AlarmSeverity.WARNING or AlarmSeverity.ADVISORY
            || string.Equals(prefix, "EMERG", StringComparison.OrdinalIgnoreCase))
        {
            string? sensorId = Metadata is not null && Metadata.TryGetValue(EventMetadataKeys.SensorId, out string? sid) ? sid : null;
            string? ctrlId = Metadata is not null && Metadata.TryGetValue(EventMetadataKeys.ControllerModuleId, out string? cid) ? cid : null;
            return ScadaEventEmitter.SessionUi.EmitAltSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: EventId,
                tick: Tick,
                targetEntityId: TargetEntityId,
                rawText: Summary,
                severity: Severity,
                alarmCodeOverride: string.IsNullOrEmpty(code) ? "EVT-000" : code,
                isLotoOverride: isLotoBlock,
                sensorId: sensorId,
                controllerModuleId: ctrlId,
                eventTypeOverride: evType,
                metadata: Metadata);
        }

        if (prefix == "CONT")
        {
            return ScadaEventEmitter.SessionUi.EmitMsgSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: EventId,
                tick: Tick,
                targetEntityId: TargetEntityId,
                rawText: Summary,
                urgency: MessageUrgency.ROUTINE,
                senderIdOverride: "CONTRACTS",
                referenceCodeOverride: code,
                eventTypeOverride: evType,
                metadata: Metadata);
        }

        bool isExplicitMsgMeta = Metadata is not null
            && ((Metadata.TryGetValue("route", out string? r) && string.Equals(r, "message", StringComparison.OrdinalIgnoreCase))
                || (Metadata.TryGetValue("eventClass", out string? ec) && string.Equals(ec, "message", StringComparison.OrdinalIgnoreCase)));
        if (code is "AUX-105" or "BLD-105" or "CMS-100" or "YAW-105" or "SEC-104" or "SEC-105" or "INSP-106" or "LOG-101" or "LOG-102" or "LOG-104" or "MAINT-103" or "OPS-105"
            || isExplicitMsgMeta
            || prefix is "CREW" or "DISP" or "INSP" or "COM" or "EMS" or "SAFE" or "FIRE")
        {
            return ScadaEventEmitter.SessionUi.EmitMsgSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: EventId,
                tick: Tick,
                targetEntityId: TargetEntityId,
                rawText: Summary,
                urgency: MessageUrgency.ROUTINE,
                senderIdOverride: ResolveSender(TargetEntityId, code, Metadata),
                referenceCodeOverride: string.IsNullOrEmpty(code) ? null : code,
                eventTypeOverride: evType,
                metadata: Metadata);
        }

        bool isCommissioning = prefix is "EXP" or "UPGRD" or "RETROFIT"
            || evType is "TURBINE_COMMISSIONED" or "TURBINE_REPOWERED" or "BESS_RACK_COMMISSIONED" or "SUBSTATION_UPGRADED" or "PLANT_UPGRADE_COMMISSIONED";
        return ScadaEventEmitter.SessionUi.EmitNtcSysLegacyMigrated(
            sourceEngine: safeEng,
            eventId: EventId,
            tick: Tick,
            targetEntityId: TargetEntityId,
            rawText: Summary,
            noticeTag: isCommissioning ? NoticeTag.CONSTRUCTION : (prefix == "WO" || evType.StartsWith("WORK_ORDER", StringComparison.Ordinal) ? NoticeTag.WORK_ORDER : NoticeTag.PLANT_STATE),
            noticePriority: isCommissioning ? NoticePriority.MILESTONE_NOTE : NoticePriority.OPERATIONAL,
            actorKind: safeEng == EngineId.WORK_FLEET_EMERGENCY ? NoticeActorKind.DISPATCH_SYSTEM : NoticeActorKind.SCADA_SYSTEM,
            eventTypeOverride: evType,
            metadata: Metadata);
    }

    private static string ResolveSender(string? targetEntityId, string code, IReadOnlyDictionary<string, string>? metadata)
    {
        if (metadata is not null)
        {
            string[] keys = ["unitCode", "crewCallsign", "assignedUnit", "sender", "responderUnit"];
            for (int i = 0; i < keys.Length; i++)
            {
                if (metadata.TryGetValue(keys[i], out string? val) && !string.IsNullOrWhiteSpace(val))
                {
                    return val.Trim().ToUpperInvariant();
                }
            }
        }

        int dash = code.IndexOf('-');
        string prefix = dash > 0 ? code[..dash] : code;
        string target = (targetEntityId ?? string.Empty).Trim().ToUpperInvariant();
        return prefix switch
        {
            "EMS" => "EMS (911)",
            "FIRE" => "FIRE (911)",
            "SEC" when code is "SEC-104" or "SEC-105" => "SECURITY TEAM",
            "SEC" => "POLICE (911)",
            "LOTO" => "FIELD CREW",
            "CREW" when target.StartsWith("PLT-", StringComparison.Ordinal) || target.StartsWith("EXT-", StringComparison.Ordinal) => target,
            "CREW" => "SITE HR",
            "LOG" => "LOGISTICS",
            "CONT" => "CONTRACTS",
            _ => !string.IsNullOrWhiteSpace(target) && target is not "PLANT-WIDE" and not "PLANT_WIDE" ? target : "FIELD OPS"
        };
    }
}
