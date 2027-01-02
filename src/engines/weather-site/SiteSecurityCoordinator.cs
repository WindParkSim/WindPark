using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WeatherSite;

/// <summary>
/// Deterministic physical security (PIDS, PACS, Surveillance Radar, Buried Seismic, Biometric, Glass Break)
/// and Admin SCADA OT-IDS coordinator owned by <see cref="WeatherSiteEngine"/> (BL-024).
/// Communicates with peer engines exclusively via canonical state snapshots and typed Event Bus messages.
/// </summary>
internal static class SiteSecurityCoordinator
{
    private static readonly string[] AllSiteSecuritySensorIds =
    [
        WeatherSensorIds.Fnc1Pids,
        WeatherSensorIds.Fnc1Radar,
        WeatherSensorIds.Fnc1Seismic,
        WeatherSensorIds.Fnc2Pids,
        WeatherSensorIds.Fnc2Radar,
        WeatherSensorIds.Fnc2Seismic,
        WeatherSensorIds.Gat1Pacs,
        WeatherSensorIds.Gat2Pacs,
        WeatherSensorIds.Adm1Pacs,
        WeatherSensorIds.Adm1Biom,
        WeatherSensorIds.Adm1Glass,
        WeatherSensorIds.Adm1OtIds
    ];

    public static SiteSecurityState EvaluateTick(
        WeatherSiteState prevWeather,
        EngineTickInput input,
        IReadOnlyDictionary<string, SensorHealthRecord> sensorHealthById,
        double nextGustMps,
        int nextMinuteOfDay,
        List<EventEnvelope> emitted,
        IReadOnlyList<OtControllerRuntimeState>? controllerStates = null,
        IReadOnlySet<string>? relockedPacsHosts = null) =>
        EvaluateTick(
            prevWeather,
            input,
            sensorHealthById,
            nextGustMps,
            nextMinuteOfDay,
            emitted,
            out _,
            controllerStates,
            relockedPacsHosts);

    public static SiteSecurityState EvaluateTick(
        WeatherSiteState prevWeather,
        EngineTickInput input,
        IReadOnlyDictionary<string, SensorHealthRecord> sensorHealthById,
        double nextGustMps,
        int nextMinuteOfDay,
        List<EventEnvelope> emitted,
        out int admIdsBlockedProbesThisTick,
        IReadOnlyList<OtControllerRuntimeState>? controllerStates = null,
        IReadOnlySet<string>? relockedPacsHosts = null)
    {
        admIdsBlockedProbesThisTick = 0;
        var prevSec = prevWeather.SafeSiteSecurity;
        bool isOffshore = prevWeather.SiteAccessMode == SiteAccessMode.OFFSHORE;
        var rng = input.Rng.DeriveSubstream("site-security");
        bool fnc1Bypassed = OtControllerPolicy.FindState(controllerStates, WeatherControllerIds.Fnc1PidsPnl)?.PidsZoneBypassed == true;
        bool fnc2Bypassed = OtControllerPolicy.FindState(controllerStates, WeatherControllerIds.Fnc2PidsPnl)?.PidsZoneBypassed == true;
        bool gat1Lockdown = OtControllerPolicy.FindState(controllerStates, WeatherControllerIds.Gat1PacsPnl)?.PacsAccessLockdown == true;
        bool admIdsIsolated = OtControllerPolicy.FindState(controllerStates, WeatherControllerIds.Adm1IdsGw)?.OtIdsSegmentIsolated == true;

        var zoneStatuses = new Dictionary<string, SecuritySensorStatus>(StringComparer.OrdinalIgnoreCase);
        foreach (string sid in AllSiteSecuritySensorIds)
        {
            if (isOffshore && IsOnshorePerimeterSensor(sid))
            {
                zoneStatuses[sid] = SecuritySensorStatus.BYPASSED;
                continue;
            }

            if ((fnc1Bypassed && sid.StartsWith("FNC-001-", StringComparison.OrdinalIgnoreCase))
                || (fnc2Bypassed && sid.StartsWith("FNC-002-", StringComparison.OrdinalIgnoreCase)))
            {
                zoneStatuses[sid] = SecuritySensorStatus.BYPASSED;
                continue;
            }

            if (admIdsIsolated && string.Equals(sid, WeatherSensorIds.Adm1OtIds, StringComparison.OrdinalIgnoreCase))
            {
                zoneStatuses[sid] = SecuritySensorStatus.COMMS_LOSS;
                continue;
            }

            if (sensorHealthById.TryGetValue(sid, out var hr) && (hr.HardwareFaultActive || hr.SoftGlitchActive || hr.RebootTicksRemaining > 0))
            {
                zoneStatuses[sid] = SecuritySensorStatus.COMMS_LOSS;
                continue;
            }

            if (prevSec.ZoneStatuses is not null
                && prevSec.ZoneStatuses.TryGetValue(sid, out var prevStatus)
                && prevStatus == SecuritySensorStatus.DOOR_HELD_OPEN)
            {
                zoneStatuses[sid] = SecuritySensorStatus.DOOR_HELD_OPEN;
                continue;
            }

            zoneStatuses[sid] = sid.EndsWith("-OT-IDS", StringComparison.OrdinalIgnoreCase)
                ? SecuritySensorStatus.SECURE
                : SecuritySensorStatus.ARMED;
        }

        if (relockedPacsHosts is not null)
        {
            if (relockedPacsHosts.Contains("GAT-001") && zoneStatuses.TryGetValue(WeatherSensorIds.Gat1Pacs, out var gs1) && gs1 == SecuritySensorStatus.DOOR_HELD_OPEN)
                zoneStatuses[WeatherSensorIds.Gat1Pacs] = SecuritySensorStatus.ARMED;
            if (relockedPacsHosts.Contains("GAT-002") && zoneStatuses.TryGetValue(WeatherSensorIds.Gat2Pacs, out var gs2) && gs2 == SecuritySensorStatus.DOOR_HELD_OPEN)
                zoneStatuses[WeatherSensorIds.Gat2Pacs] = SecuritySensorStatus.ARMED;
            if (relockedPacsHosts.Contains("ADM-001") && zoneStatuses.TryGetValue(WeatherSensorIds.Adm1Pacs, out var as_) && as_ == SecuritySensorStatus.DOOR_HELD_OPEN)
                zoneStatuses[WeatherSensorIds.Adm1Pacs] = SecuritySensorStatus.ARMED;
        }

        var incidents = prevSec.ActiveIncidents.ToList();
        int nuisanceTicks = Math.Max(0, prevSec.ActiveNuisanceTicksRemaining - 1);
        string? nuisanceSensorId = nuisanceTicks > 0 ? prevSec.ActiveNuisanceSensorId : null;
        int totalResolved = prevSec.TotalIntrusionsResolved;
        int totalForensics = prevSec.TotalForensicRecoveries;

        string defaultTurbineTarget = input.ReadOnlyWorld.TurbineFleet.Turbines.FirstOrDefault()?.TurbineId ?? "SUB-001";

        // Active non-recallable Security Sentry posts (plant or EXT-05 contractor) deter ALL intruders at their guarded locations!
        var activeSentryLocations = (input.ReadOnlyWorld.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>())
            .Where(static o => o.Status == WorkOrderStatus.IN_PROGRESS
                && CrewExperiencePolicy.IsSecuritySentryTemplate(o.TemplateId))
            .Select(static o => o.TargetEntityId)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        // 0. Handle armed intruder encounters reported by field security workers -> immediate Facility Security Lockdown!
        foreach (var ev in input.IncomingEvents.Where(static e =>
            e.EventType == "INTERNAL_WORKER_ARMED_INTRUDER"))
        {
            string zone = ev.TargetEntityId ?? "plant-site";
            bool alreadyLockedDown = incidents.Any(i => i.Unresolved && i.ShelterInPlaceActive);
            if (!alreadyLockedDown)
            {
                incidents.Add(new ActiveSecurityIncident(
                    IncidentId: $"sec-lockdown-{zone}-t{input.Tick}",
                    ZoneId: zone,
                    TargetEntityId: zone,
                    Stage: SecurityIncidentStage.ACTIVE_EMERGENCY,
                    StartedAtTick: input.Tick,
                    ElapsedTicks: 0,
                    Unresolved: true,
                    ResolvedOutcome: SecurityIncidentOutcome.ARMED_ASSAULT,
                    ShelterInPlaceActive: true,
                    ForensicEvidencePending: true));
            }
        }

        // 1. Handle DEBUG_SECURITY_OVERRIDE commands (-debug-ui playtesting & deterministic tests)
        foreach (var cmd in input.Commands.Where(static c => c.CommandType == CommandType.DEBUG_SECURITY_OVERRIDE))
        {
            if (!cmd.Payload.TryGetValue("action", out string? rawAction) || string.IsNullOrWhiteSpace(rawAction))
            {
                continue;
            }

            string action = rawAction.Trim().ToUpperInvariant();
            string zoneId = cmd.Payload.TryGetValue("zoneId", out var z) && !string.IsNullOrWhiteSpace(z) ? z.Trim() : "FNC-001";
            string targetId = cmd.Payload.TryGetValue("targetEntityId", out var tgt) && !string.IsNullOrWhiteSpace(tgt) ? tgt.Trim() : defaultTurbineTarget;

            switch (action)
            {
                case "INJECT_NUISANCE":
                    if (!isOffshore)
                    {
                        string sensId = zoneId.Equals("FNC-002", StringComparison.OrdinalIgnoreCase) ? WeatherSensorIds.Fnc2Pids : WeatherSensorIds.Fnc1Pids;
                        bool zoneBypassed = sensId == WeatherSensorIds.Fnc2Pids ? fnc2Bypassed : fnc1Bypassed;
                        if (zoneBypassed) break;
                        bool isEast = sensId == WeatherSensorIds.Fnc2Pids;
                        string host = isEast ? "FNC-002" : "FNC-001";
                        nuisanceTicks = 6;
                        nuisanceSensorId = sensId;
                        emitted.Add(isEast
                            ? ScadaEventEmitter.WeatherSite.EmitAltWxSecPidsVibrationEast(
                                $"sec-{sensId}-sec-202-t{input.Tick}", input.Tick, host, host, sensId,
                                metadata: SecuritySensorMeta(sensId))
                            : ScadaEventEmitter.WeatherSite.EmitAltWxSecPidsVibrationWest(
                                $"sec-{sensId}-sec-201-t{input.Tick}", input.Tick, host, host, sensId,
                                metadata: SecuritySensorMeta(sensId)));
                    }
                    break;

                case "TRIGGER_INTRUSION":
                    {
                        SecurityIncidentOutcome forcedOutcome = SecurityIncidentOutcome.NONE;
                        if (cmd.Payload.TryGetValue("forcedOutcome", out var rawOut)
                            && Enum.TryParse<SecurityIncidentOutcome>(rawOut, ignoreCase: true, out var parsedOut))
                        {
                            forcedOutcome = parsedOut;
                        }
                        StartIncident(incidents, zoneId, targetId, SecurityIncidentStage.PROBE, input.Tick,
                            emitted, sensorHealthById, isOffshore, rng, forcedOutcome: forcedOutcome,
                            fnc1Bypassed: fnc1Bypassed, fnc2Bypassed: fnc2Bypassed, admIdsIsolated: admIdsIsolated,
                            admIdsBlockedCounter: ref admIdsBlockedProbesThisTick);
                    }
                    break;

                case "TRIGGER_TUNNELING":
                    StartIncident(incidents, zoneId is "FNC-002" ? "FNC-002" : "FNC-001", targetId,
                        SecurityIncidentStage.PROBE, input.Tick, emitted, sensorHealthById, isOffshore, rng,
                        tunnelingAttempt: true, fnc1Bypassed: fnc1Bypassed, fnc2Bypassed: fnc2Bypassed,
                        admIdsIsolated: admIdsIsolated, admIdsBlockedCounter: ref admIdsBlockedProbesThisTick);
                    break;

                case "TRIGGER_CYBER_LATERAL":
                    StartIncident(incidents, "ADM-001", targetId, SecurityIncidentStage.TRESPASS, input.Tick,
                        emitted, sensorHealthById, isOffshore, rng, cyberLateralAttempt: true,
                        fnc1Bypassed: fnc1Bypassed, fnc2Bypassed: fnc2Bypassed, admIdsIsolated: admIdsIsolated,
                        admIdsBlockedCounter: ref admIdsBlockedProbesThisTick);
                    break;

                case "TRIGGER_PROTEST":
                    if (!isOffshore)
                    {
                        incidents.Add(new ActiveSecurityIncident(
                            IncidentId: $"sec-protest-t{input.Tick}",
                            ZoneId: "GAT-001",
                            TargetEntityId: "GAT-001",
                            Stage: SecurityIncidentStage.PROTEST,
                            StartedAtTick: input.Tick,
                            ElapsedTicks: 0,
                            Unresolved: true));
                        emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecGateProtestPacs(
                            $"sec-{WeatherSensorIds.Gat1Pacs}-sec-203-t{input.Tick}",
                            input.Tick,
                            "GAT-001",
                            sensorId: WeatherSensorIds.Gat1Pacs,
                            metadata: SecuritySensorMeta(WeatherSensorIds.Gat1Pacs)));
                    }
                    break;

                case "TRIGGER_ADMIN_BREACH":
                    HandleAdminHqIntrusionAttempt(incidents, input.Tick, sensorHealthById, rng, emitted);
                    break;

                case "TRIGGER_ARMED_ASSAULT":
                    {
                        var assault = new ActiveSecurityIncident(
                            IncidentId: $"sec-assault-t{input.Tick}",
                            ZoneId: zoneId,
                            TargetEntityId: targetId,
                            Stage: SecurityIncidentStage.ACTIVE_EMERGENCY,
                            StartedAtTick: input.Tick,
                            ElapsedTicks: 0,
                            Unresolved: true,
                            ResolvedOutcome: SecurityIncidentOutcome.ARMED_ASSAULT,
                            ShelterInPlaceActive: true,
                            ForensicEvidencePending: true);
                        incidents.Add(assault);
                        emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecArmedAssaultLockdown(
                            $"sec-op-sec-902-t{input.Tick}-{emitted.Count}",
                            input.Tick,
                            zoneId,
                            zoneId,
                            metadata: SecurityOpMeta()));
                    }
                    break;

                case "CLEAR_ALL":
                    incidents.Clear();
                    nuisanceTicks = 0;
                    nuisanceSensorId = null;
                    emitted.Add(EventEnvelope.CreateInternal(
                        eventId: $"sec-cleared-dbg-t{input.Tick}",
                        tick: input.Tick,
                        sourceEngine: EngineId.WEATHER_SITE,
                        targetEntityId: "plant-site",
                        eventType: "POLICE_SECURITY_CLEARED"));
                    break;
            }
        }

        // 2. Handle INTERNAL_SECURITY_INCIDENT_TRIGGER emitted by ChaosEngine (INTERNAL_BUS_ONLY)
        foreach (var ev in input.IncomingEvents.Where(static e =>
            e.EventType == "INTERNAL_SECURITY_INCIDENT_TRIGGER"))
        {
            string eventId = ev.Metadata is not null && ev.Metadata.TryGetValue("eventId", out var eid) ? eid : string.Empty;
            string zoneId = ev.Metadata is not null && ev.Metadata.TryGetValue("zoneId", out var z) ? z : "FNC-001";
            string targetId = ev.Metadata is not null && ev.Metadata.TryGetValue("targetEntityId", out var t) ? t : defaultTurbineTarget;
            string trigSrc = ev.Metadata is not null && ev.Metadata.TryGetValue("triggerSource", out var s) ? s : "ARSON_TRESPASS";

            bool isProtestEvent = string.Equals(eventId, "community-protest-escalation", StringComparison.OrdinalIgnoreCase)
                || (string.Equals(trigSrc, "LOW_PUBLIC_SENTIMENT", StringComparison.OrdinalIgnoreCase) && zoneId == "GAT-001");
            bool isSailboatEvent = string.Equals(eventId, "wayward-sailboat-exclusion-breach", StringComparison.OrdinalIgnoreCase);

            // Allow onshore O&M port gate protests (GAT-001) and offshore sailboat exclusion breaches (SUB-001) on OFFSHORE maps!
            if (isOffshore && !isProtestEvent && !isSailboatEvent && zoneId is "FNC-001" or "FNC-002" or "GAT-001" or "GAT-002")
            {
                continue;
            }

            // Active sentry deters incoming intruders at guarded zone/target and guarantees sighting!
            if (!isSailboatEvent && (activeSentryLocations.Contains(zoneId) || activeSentryLocations.Contains(targetId)))
            {
                string guarded = activeSentryLocations.Contains(zoneId) ? zoneId : targetId;
                emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecSentryDeterred(
                    $"sec-op-sec-210-t{input.Tick}-{emitted.Count}",
                    input.Tick,
                    guarded,
                    guarded,
                    metadata: SecurityOpMeta()));
                continue;
            }

            if (string.Equals(eventId, "wayward-hunter-false-alarm", StringComparison.OrdinalIgnoreCase))
            {
                if (!incidents.Any(i => i.Unresolved && i.IncidentId.StartsWith("sec-hunter-", StringComparison.OrdinalIgnoreCase)))
                {
                    incidents.Add(new ActiveSecurityIncident(
                        IncidentId: $"sec-hunter-t{input.Tick}",
                        ZoneId: "FNC-002",
                        TargetEntityId: "FNC-002",
                        Stage: SecurityIncidentStage.TRESPASS,
                        StartedAtTick: input.Tick,
                        ElapsedTicks: 0,
                        Unresolved: true,
                        ShelterInPlaceActive: true));
                    zoneStatuses[WeatherSensorIds.Fnc2Pids] = SecuritySensorStatus.MOTION_ALERT;
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecHunterPidsBreach(
                        $"sec-{WeatherSensorIds.Fnc2Pids}-sec-202-t{input.Tick}",
                        input.Tick,
                        "FNC-002",
                        sensorId: WeatherSensorIds.Fnc2Pids,
                        metadata: SecuritySensorMeta(WeatherSensorIds.Fnc2Pids)));
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitMsgWxSecCrewArmedSighting(
                        $"sec-op-sec-210-t{input.Tick}-{emitted.Count}",
                        input.Tick,
                        "FNC-002",
                        metadata: SecurityOpMeta()));
                }
            }
            else if (string.Equals(eventId, "lost-mountain-hiker", StringComparison.OrdinalIgnoreCase))
            {
                if (!incidents.Any(i => i.Unresolved && i.IncidentId.StartsWith("sec-hiker-", StringComparison.OrdinalIgnoreCase)))
                {
                    incidents.Add(new ActiveSecurityIncident(
                        IncidentId: $"sec-hiker-t{input.Tick}",
                        ZoneId: "FNC-001",
                        TargetEntityId: targetId,
                        Stage: SecurityIncidentStage.TRESPASS,
                        StartedAtTick: input.Tick,
                        ElapsedTicks: 0,
                        Unresolved: true,
                        RequiresEms: true));
                    zoneStatuses[WeatherSensorIds.Fnc1Pids] = SecuritySensorStatus.MOTION_ALERT;
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecHikerPidsBreach(
                        $"sec-{WeatherSensorIds.Fnc1Pids}-sec-201-t{input.Tick}",
                        input.Tick,
                        "FNC-001",
                        sensorId: WeatherSensorIds.Fnc1Pids,
                        metadata: SecuritySensorMeta(WeatherSensorIds.Fnc1Pids)));
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitMsgWxSarHikerAdvisory(
                        $"sec-op-sar-201-t{input.Tick}-{emitted.Count}",
                        input.Tick,
                        "FNC-001",
                        metadata: SecurityOpMeta()));
                }
            }
            else if (isSailboatEvent)
            {
                if (!incidents.Any(i => i.Unresolved && i.IncidentId.StartsWith("sec-sailboat-", StringComparison.OrdinalIgnoreCase)))
                {
                    incidents.Add(new ActiveSecurityIncident(
                        IncidentId: $"sec-sailboat-t{input.Tick}",
                        ZoneId: "SUB-001",
                        TargetEntityId: targetId,
                        Stage: SecurityIncidentStage.TRESPASS,
                        StartedAtTick: input.Tick,
                        ElapsedTicks: 0,
                        Unresolved: true));
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSailboatExclusionBreach(
                        $"sec-op-mar-205-t{input.Tick}-{emitted.Count}",
                        input.Tick,
                        targetId,
                        targetId,
                        metadata: SecurityOpMeta()));
                }
            }
            else if (string.Equals(eventId, "urban-explorer-trespass", StringComparison.OrdinalIgnoreCase))
            {
                if (!incidents.Any(i => i.Unresolved && i.IncidentId.StartsWith("sec-urbex-", StringComparison.OrdinalIgnoreCase)))
                {
                    incidents.Add(new ActiveSecurityIncident(
                        IncidentId: $"sec-urbex-t{input.Tick}",
                        ZoneId: zoneId,
                        TargetEntityId: targetId,
                        Stage: SecurityIncidentStage.TRESPASS,
                        StartedAtTick: input.Tick,
                        ElapsedTicks: 0,
                        Unresolved: true));
                    bool isEastZone = zoneId == "FNC-002";
                    string pidsSensor = isEastZone ? WeatherSensorIds.Fnc2Pids : WeatherSensorIds.Fnc1Pids;
                    zoneStatuses[pidsSensor] = SecuritySensorStatus.MOTION_ALERT;
                    emitted.Add(isEastZone
                        ? ScadaEventEmitter.WeatherSite.EmitAltWxSecUrbexPidsEast(
                            $"sec-{pidsSensor}-sec-202-t{input.Tick}", input.Tick, zoneId, zoneId, targetId,
                            sensorId: pidsSensor, metadata: SecuritySensorMeta(pidsSensor))
                        : ScadaEventEmitter.WeatherSite.EmitAltWxSecUrbexPidsWest(
                            $"sec-{pidsSensor}-sec-201-t{input.Tick}", input.Tick, zoneId, zoneId, targetId,
                            sensorId: pidsSensor, metadata: SecuritySensorMeta(pidsSensor)));
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecUrbexSighting(
                        $"sec-op-sec-210-t{input.Tick}-{emitted.Count}",
                        input.Tick,
                        targetId,
                        targetId,
                        metadata: SecurityOpMeta()));
                }
            }
            else if (isProtestEvent)
            {
                if (!incidents.Any(i => i.Unresolved && i.Stage == SecurityIncidentStage.PROTEST))
                {
                    incidents.Add(new ActiveSecurityIncident(
                        IncidentId: $"sec-protest-t{input.Tick}",
                        ZoneId: "GAT-001",
                        TargetEntityId: "GAT-001",
                        Stage: SecurityIncidentStage.PROTEST,
                        StartedAtTick: input.Tick,
                        ElapsedTicks: 0,
                        Unresolved: true));
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecGateProtestField(
                        $"sec-op-sec-210-t{input.Tick}-{emitted.Count}",
                        input.Tick,
                        "GAT-001",
                        gateLabelKey: isOffshore ? "wx_gate.offshore_port" : "wx_gate.onshore_south",
                        metadata: SecurityOpMeta()));
                }
            }
            else if (string.Equals(eventId, "ot-network-lateral-probe", StringComparison.OrdinalIgnoreCase))
            {
                StartIncident(incidents, "ADM-001", targetId, SecurityIncidentStage.TRESPASS, input.Tick,
                    emitted, sensorHealthById, isOffshore, rng, cyberLateralAttempt: true,
                    fnc1Bypassed: fnc1Bypassed, fnc2Bypassed: fnc2Bypassed, admIdsIsolated: admIdsIsolated,
                    admIdsBlockedCounter: ref admIdsBlockedProbesThisTick);
            }
            else if (string.Equals(eventId, "copper-theft-collector-raid", StringComparison.OrdinalIgnoreCase))
            {
                StartIncident(incidents, zoneId, targetId, SecurityIncidentStage.PROBE, input.Tick,
                    emitted, sensorHealthById, isOffshore, rng, forcedOutcome: SecurityIncidentOutcome.THEFT,
                    fnc1Bypassed: fnc1Bypassed, fnc2Bypassed: fnc2Bypassed, admIdsIsolated: admIdsIsolated,
                    admIdsBlockedCounter: ref admIdsBlockedProbesThisTick);
            }
            else if (zoneId == "ADM-001")
            {
                HandleAdminHqIntrusionAttempt(incidents, input.Tick, sensorHealthById, rng, emitted);
            }
            else
            {
                bool tunneling = (zoneId is "FNC-001" or "FNC-002") && rng.NextUnitDouble() < 0.22;
                bool cyber = rng.NextUnitDouble() < 0.14;
                StartIncident(incidents, zoneId, targetId, SecurityIncidentStage.PROBE, input.Tick,
                    emitted, sensorHealthById, isOffshore, rng, tunnelingAttempt: tunneling, cyberLateralAttempt: cyber,
                    fnc1Bypassed: fnc1Bypassed, fnc2Bypassed: fnc2Bypassed, admIdsIsolated: admIdsIsolated,
                    admIdsBlockedCounter: ref admIdsBlockedProbesThisTick);
            }
        }

        // 2B. Handle INTERNAL_WRENCH_EFFECT security nuisances & access anomalies.
        foreach (var ev in input.IncomingEvents.Where(static e =>
            e.EventType == "INTERNAL_WRENCH_EFFECT"
            && e.Metadata is not null
            && e.Metadata.TryGetValue("category", out var cat)
            && (string.Equals(cat, "SECURITY_ACCESS", StringComparison.OrdinalIgnoreCase)
                || string.Equals(cat, "SECURITY_ACCESS_NUISANCES", StringComparison.OrdinalIgnoreCase))))
        {
            ev.Metadata!.TryGetValue("wrenchId", out string? swId);
            if (string.Equals(swId, "fatigued-crew-door-held-open", StringComparison.OrdinalIgnoreCase))
            {
                zoneStatuses[WeatherSensorIds.Adm1Pacs] = SecuritySensorStatus.DOOR_HELD_OPEN;
                emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecAdmDoorHeldOpen(
                    $"sec-{WeatherSensorIds.Adm1Pacs}-sec-205-t{input.Tick}",
                    input.Tick,
                    "ADM-001",
                    sensorId: WeatherSensorIds.Adm1Pacs,
                    metadata: SecuritySensorMeta(WeatherSensorIds.Adm1Pacs)));
            }
            else if (string.Equals(swId, "unauthorized-drone-flyover", StringComparison.OrdinalIgnoreCase))
            {
                if (!isOffshore)
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecDroneFlyover(
                        $"sec-op-drn-204-t{input.Tick}-{emitted.Count}",
                        input.Tick,
                        "FNC-001",
                        metadata: SecurityOpMeta()));
                }
            }
            else if (string.Equals(swId, "windblown-debris-radar-clutter", StringComparison.OrdinalIgnoreCase))
            {
                if (!isOffshore && !fnc2Bypassed)
                {
                    nuisanceTicks = 25;
                    nuisanceSensorId = WeatherSensorIds.Fnc2Radar;
                    zoneStatuses[WeatherSensorIds.Fnc2Radar] = SecuritySensorStatus.MOTION_ALERT;
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecRadarClutterEast(
                        $"sec-{WeatherSensorIds.Fnc2Radar}-sec-202-t{input.Tick}",
                        input.Tick,
                        "FNC-002",
                        WeatherSensorIds.Fnc2Radar,
                        metadata: SecuritySensorMeta(WeatherSensorIds.Fnc2Radar)));
                }
            }
            else if (!isOffshore && (nuisanceTicks <= 0 || string.Equals(swId, "wildlife-fence-pids-false-trigger", StringComparison.OrdinalIgnoreCase)))
            {
                string nZone = string.Equals(swId, "wildlife-fence-pids-false-trigger", StringComparison.OrdinalIgnoreCase)
                    ? "FNC-001"
                    : (rng.NextUnitDouble() < 0.5 ? "FNC-001" : "FNC-002");
                bool isEastNuis = nZone == "FNC-002";
                bool zoneBypassed = isEastNuis ? fnc2Bypassed : fnc1Bypassed;
                if (!zoneBypassed)
                {
                    string nSensor = isEastNuis ? WeatherSensorIds.Fnc2Pids : WeatherSensorIds.Fnc1Pids;
                    nuisanceTicks = 25;
                    nuisanceSensorId = nSensor;
                    zoneStatuses[nSensor] = SecuritySensorStatus.MOTION_ALERT;
                    emitted.Add(isEastNuis
                        ? ScadaEventEmitter.WeatherSite.EmitAltWxSecPidsVibrationEast(
                            $"sec-{nSensor}-sec-202-t{input.Tick}", input.Tick, nZone, nZone, nSensor,
                            eventTypeOverride: "PERIMETER_NUISANCE_ALERT", metadata: SecuritySensorMeta(nSensor))
                        : ScadaEventEmitter.WeatherSite.EmitAltWxSecPidsVibrationWest(
                            $"sec-{nSensor}-sec-201-t{input.Tick}", input.Tick, nZone, nZone, nSensor,
                            eventTypeOverride: "PERIMETER_NUISANCE_ALERT", metadata: SecuritySensorMeta(nSensor)));
                }
            }
        }

        // 3. Handle authorized crew PACS access at site gates & Admin HQ
        foreach (var ev in input.IncomingEvents.Where(static e =>
            e.EventType == "CREW_PACS_ACCESS"))
        {
            string? target = ev.TargetEntityId;
            if (string.IsNullOrWhiteSpace(target)) continue;
            bool doorHeldOpen = ev.Metadata is not null
                && ev.Metadata.TryGetValue("doorHeldOpen", out var ho)
                && string.Equals(ho, "true", StringComparison.OrdinalIgnoreCase);

            if (target.Equals("GAT-001", StringComparison.OrdinalIgnoreCase) && !isOffshore)
            {
                zoneStatuses[WeatherSensorIds.Gat1Pacs] = doorHeldOpen ? SecuritySensorStatus.DOOR_HELD_OPEN : SecuritySensorStatus.ACCESS_GRANTED;
                if (doorHeldOpen)
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecSouthGateHeldOpen(
                        $"sec-{WeatherSensorIds.Gat1Pacs}-sec-203-t{input.Tick}",
                        input.Tick,
                        "GAT-001",
                        sensorId: WeatherSensorIds.Gat1Pacs,
                        metadata: SecuritySensorMeta(WeatherSensorIds.Gat1Pacs)));
                }
            }
            else if (target.Equals("GAT-002", StringComparison.OrdinalIgnoreCase) && !isOffshore)
            {
                zoneStatuses[WeatherSensorIds.Gat2Pacs] = doorHeldOpen ? SecuritySensorStatus.DOOR_HELD_OPEN : SecuritySensorStatus.ACCESS_GRANTED;
                if (doorHeldOpen)
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecNorthGateHeldOpen(
                        $"sec-{WeatherSensorIds.Gat2Pacs}-sec-204-t{input.Tick}",
                        input.Tick,
                        "GAT-002",
                        sensorId: WeatherSensorIds.Gat2Pacs,
                        metadata: SecuritySensorMeta(WeatherSensorIds.Gat2Pacs)));
                }
            }
            else if (target.Equals("ADM-001", StringComparison.OrdinalIgnoreCase))
            {
                zoneStatuses[WeatherSensorIds.Adm1Pacs] = doorHeldOpen ? SecuritySensorStatus.DOOR_HELD_OPEN : SecuritySensorStatus.ACCESS_GRANTED;
                if (doorHeldOpen)
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecAdmDoorHeldOpen(
                        $"sec-{WeatherSensorIds.Adm1Pacs}-sec-205-t{input.Tick}",
                        input.Tick,
                        "ADM-001",
                        sensorId: WeatherSensorIds.Adm1Pacs,
                        metadata: SecuritySensorMeta(WeatherSensorIds.Adm1Pacs)));
                }
            }
        }

        // 4. Handle Emergency Services resolution (POLICE_SQUAD, POLICE_K9, POLICE_INVESTIGATIVE, EMS, FIRE)
        foreach (var ev in input.IncomingEvents.Where(static e =>
            e.EventType == "EMERGENCY_RESCUE_COMPLETED"
            && e.Metadata is not null))
        {
            ev.Metadata!.TryGetValue("emergencyAgency", out var agency);
            ev.Metadata!.TryGetValue("emergencyRole", out var role);

            if (string.Equals(agency, nameof(EmergencyAgencyType.POLICE), StringComparison.OrdinalIgnoreCase))
            {
                bool isInvestigative = string.Equals(role, nameof(EmergencyUnitRole.POLICE_INVESTIGATIVE), StringComparison.OrdinalIgnoreCase);
                bool isK9 = string.Equals(role, nameof(EmergencyUnitRole.POLICE_K9), StringComparison.OrdinalIgnoreCase);

                if (isInvestigative)
                {
                    double totalRecovered = 0.0;
                    for (int i = 0; i < incidents.Count; i++)
                    {
                        var inc = incidents[i];
                        if (inc.ForensicEvidencePending)
                        {
                            double recovery = Math.Round(inc.EstimatedLossUsd * 0.50, 2);
                            totalRecovered += recovery;
                            incidents[i] = inc with { ForensicEvidencePending = false };
                            totalForensics++;
                        }
                    }

                    if (totalRecovered > 0.0)
                    {
                        emitted.Add(EventEnvelope.CreateInternal(
                            eventId: $"sec-forensic-rec-t{input.Tick}",
                            tick: input.Tick,
                            sourceEngine: EngineId.WEATHER_SITE,
                            targetEntityId: ev.TargetEntityId ?? "plant-site",
                            eventType: "SECURITY_FORENSIC_RECOVERY",
                            metadata: new Dictionary<string, string>
                            {
                                ["recoveryUsd"] = totalRecovered.ToString(CultureInfo.InvariantCulture)
                            }));
                    }

                    string polTarget = ev.TargetEntityId ?? "PLANT-SITE";
                    emitted.Add(totalRecovered > 0.0
                        ? ScadaEventEmitter.WeatherSite.EmitMsgWxPoliceForensicCredit(
                            $"sec-op-pol-201-t{input.Tick}-{emitted.Count}", input.Tick, polTarget, polTarget, totalRecovered,
                            metadata: SecurityOpMeta())
                        : ScadaEventEmitter.WeatherSite.EmitMsgWxPoliceForensicDocumented(
                            $"sec-op-pol-201-t{input.Tick}-{emitted.Count}", input.Tick, polTarget, polTarget,
                            metadata: SecurityOpMeta()));
                }
                else
                {
                    bool clearedAny = false;
                    bool clearedHunter = false;
                    bool clearedSailboat = false;
                    for (int i = 0; i < incidents.Count; i++)
                    {
                        var inc = incidents[i];
                        if (!inc.Unresolved) continue;
                        if (inc.RequiresEms || inc.RequiresFire)
                        {
                            // Police secures perimeter while EMS/Fire finish life-safety work.
                            incidents[i] = inc with { ShelterInPlaceActive = false };
                            clearedAny = true;
                            continue;
                        }

                        if (inc.IncidentId.StartsWith("sec-hunter-", StringComparison.OrdinalIgnoreCase)) clearedHunter = true;
                        if (inc.IncidentId.StartsWith("sec-sailboat-", StringComparison.OrdinalIgnoreCase)) clearedSailboat = true;

                        incidents[i] = inc with
                        {
                            Stage = SecurityIncidentStage.RESOLVED,
                            Unresolved = false,
                            ShelterInPlaceActive = false
                        };
                        totalResolved++;
                        clearedAny = true;
                    }

                    // Also emit POLICE_SECURITY_CLEARED when Police sweeps lingering tamper/door-forced/intrusion lockouts
                    // left behind by already-resolved incidents (e.g., ARSON, THEFT, VANDALISM, SABOTAGE_SUBTERFUGE).
                    if (!clearedAny)
                    {
                        var subTelNow = input.ReadOnlyWorld.PlantBessGrid.SafeSubstationTelemetry;
                        bool anyLingeringPlantTamper = subTelNow.SubstationSecurityStatus is SecuritySensorStatus.TAMPER or SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.DOOR_HELD_OPEN
                            || subTelNow.BessSecurityStatus is SecuritySensorStatus.TAMPER or SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.DOOR_HELD_OPEN
                            || subTelNow.SubstationThermalCamStatus is SecuritySensorStatus.TAMPER or SecuritySensorStatus.DOOR_FORCED
                            || subTelNow.BessThermalCamStatus is SecuritySensorStatus.TAMPER or SecuritySensorStatus.DOOR_FORCED
                            || subTelNow.SubstationOtIdsStatus is SecuritySensorStatus.TAMPER or SecuritySensorStatus.MOTION_ALERT
                            || subTelNow.BessOtIdsStatus is SecuritySensorStatus.TAMPER or SecuritySensorStatus.MOTION_ALERT;
                        bool anyLingeringTurbineLockout = input.ReadOnlyWorld.TurbineFleet.Turbines.Any(static t =>
                            t.SecurityIntrusionLockout
                            || t.SafeSecurityPacs.IntrusionLockoutActive
                            || t.SafeSecurityPacs.SecurityStatus is SecuritySensorStatus.TAMPER or SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.DOOR_HELD_OPEN);
                        if (anyLingeringPlantTamper || anyLingeringTurbineLockout)
                        {
                            clearedAny = true;
                        }
                    }

                    if (clearedAny)
                    {
                        string resTarget = ev.TargetEntityId ?? "PLANT-SITE";
                        string resEvId = $"sec-op-pol-res-t{input.Tick}-{emitted.Count}";
                        EventEnvelope resEv = clearedSailboat
                            ? ScadaEventEmitter.WeatherSite.EmitMsgWxUscgSailboatCleared(resEvId, input.Tick, resTarget, resTarget, metadata: SecurityOpMeta())
                            : (clearedHunter
                                ? ScadaEventEmitter.WeatherSite.EmitMsgWxPoliceHunterCleared(resEvId, input.Tick, resTarget, resTarget, metadata: SecurityOpMeta())
                                : (isK9
                                    ? ScadaEventEmitter.WeatherSite.EmitMsgWxPoliceK9Cleared(resEvId, input.Tick, resTarget, resTarget, metadata: SecurityOpMeta())
                                    : ScadaEventEmitter.WeatherSite.EmitMsgWxPoliceSquadCleared(resEvId, input.Tick, resTarget, resTarget, metadata: SecurityOpMeta())));
                        emitted.Add(resEv);

                        if (clearedHunter)
                        {
                            emitted.Add(EventEnvelope.CreateInternal(
                                eventId: $"sent-hunter-t{input.Tick}",
                                tick: input.Tick,
                                sourceEngine: EngineId.WEATHER_SITE,
                                targetEntityId: "plant-site",
                                eventType: "INTERNAL_PUBLIC_SENTIMENT_DELTA",
                                metadata: new Dictionary<string, string> { ["delta"] = "2.0" }));
                        }

                        emitted.Add(EventEnvelope.CreateInternal(
                            eventId: $"pol-clr-bus-t{input.Tick}",
                            tick: input.Tick,
                            sourceEngine: EngineId.WEATHER_SITE,
                            targetEntityId: ev.TargetEntityId ?? "plant-site",
                            eventType: "POLICE_SECURITY_CLEARED"));
                    }
                }
            }
            else if (string.Equals(agency, nameof(EmergencyAgencyType.EMS), StringComparison.OrdinalIgnoreCase)
                || string.Equals(agency, nameof(EmergencyAgencyType.SAR), StringComparison.OrdinalIgnoreCase))
            {
                for (int i = 0; i < incidents.Count; i++)
                {
                    bool isHiker = incidents[i].IncidentId.StartsWith("sec-hiker-", StringComparison.OrdinalIgnoreCase);
                    bool isSailboat = incidents[i].IncidentId.StartsWith("sec-sailboat-", StringComparison.OrdinalIgnoreCase);
                    if (incidents[i].Unresolved && (incidents[i].RequiresEms || isHiker || isSailboat))
                    {
                        bool stillNeedsFire = incidents[i].RequiresFire;
                        incidents[i] = incidents[i] with
                        {
                            RequiresEms = false,
                            Unresolved = stillNeedsFire,
                            Stage = stillNeedsFire ? incidents[i].Stage : SecurityIncidentStage.RESOLVED
                        };
                        if (!stillNeedsFire)
                        {
                            totalResolved++;
                            if (isHiker)
                            {
                                emitted.Add(ScadaEventEmitter.WeatherSite.EmitMsgWxSarHikerRescued(
                                    $"sec-op-sar-102-t{input.Tick}-{emitted.Count}",
                                    input.Tick,
                                    incidents[i].TargetEntityId ?? "FNC-001",
                                    metadata: SecurityOpMeta()));
                                emitted.Add(EventEnvelope.CreateInternal(
                                    eventId: $"sent-hiker-t{input.Tick}",
                                    tick: input.Tick,
                                    sourceEngine: EngineId.WEATHER_SITE,
                                    targetEntityId: "plant-site",
                                    eventType: "INTERNAL_PUBLIC_SENTIMENT_DELTA",
                                    metadata: new Dictionary<string, string> { ["delta"] = "10.0" }));
                            }
                            emitted.Add(EventEnvelope.CreateInternal(
                                eventId: $"ems-sec-clr-t{input.Tick}",
                                tick: input.Tick,
                                sourceEngine: EngineId.WEATHER_SITE,
                                targetEntityId: incidents[i].TargetEntityId ?? incidents[i].ZoneId,
                                eventType: "POLICE_SECURITY_CLEARED"));
                        }
                    }
                }
            }
            else if (string.Equals(agency, nameof(EmergencyAgencyType.FIRE), StringComparison.OrdinalIgnoreCase))
            {
                for (int i = 0; i < incidents.Count; i++)
                {
                    if (incidents[i].Unresolved && incidents[i].RequiresFire)
                    {
                        bool stillNeedsEms = incidents[i].RequiresEms;
                        incidents[i] = incidents[i] with
                        {
                            RequiresFire = false,
                            Unresolved = stillNeedsEms,
                            Stage = stillNeedsEms ? incidents[i].Stage : SecurityIncidentStage.RESOLVED
                        };
                        if (!stillNeedsEms)
                        {
                            totalResolved++;
                        }
                    }
                }
            }
        }

        // 5. Advance unresolved real security incidents through PROBE -> TRESPASS -> 9-Outcome Escalation
        for (int i = 0; i < incidents.Count; i++)
        {
            var inc = incidents[i];
            if (!inc.Unresolved) continue;

            // Active Sentry deters non-emergency intruders at the guarded location (preventing sabotage/vandalism escalation!)
            bool sentryGuarding = activeSentryLocations.Contains(inc.ZoneId)
                || (!string.IsNullOrWhiteSpace(inc.TargetEntityId) && activeSentryLocations.Contains(inc.TargetEntityId!));
            if (sentryGuarding && inc.Stage is SecurityIncidentStage.PROBE or SecurityIncidentStage.TRESPASS or SecurityIncidentStage.PROTEST)
            {
                if (inc.ResolvedOutcome == SecurityIncidentOutcome.ARMED_ASSAULT)
                {
                    incidents[i] = inc with
                    {
                        Stage = SecurityIncidentStage.ACTIVE_EMERGENCY,
                        ShelterInPlaceActive = true,
                        ElapsedTicks = inc.ElapsedTicks + 1
                    };
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecArmedAssaultLockdown(
                        $"sec-op-sec-902-t{input.Tick}-{emitted.Count}",
                        input.Tick,
                        inc.ZoneId,
                        inc.ZoneId,
                        metadata: SecurityOpMeta()));
                    continue;
                }

                incidents[i] = inc with
                {
                    Stage = SecurityIncidentStage.RESOLVED,
                    Unresolved = false,
                    ResolvedOutcome = SecurityIncidentOutcome.SIMPLE_TRESPASS,
                    ElapsedTicks = inc.ElapsedTicks + 1
                };
                totalResolved++;
                emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecSentryDeterred(
                    $"sec-op-sec-210-t{input.Tick}-{emitted.Count}",
                    input.Tick,
                    inc.ZoneId,
                    inc.ZoneId,
                    metadata: SecurityOpMeta()));
                continue;
            }

            int elapsed = inc.ElapsedTicks + 1;
            var stage = inc.Stage;

            // Custom regional non-violent / marine / protest incident progressions:
            if (inc.IncidentId.StartsWith("sec-hunter-", StringComparison.OrdinalIgnoreCase))
            {
                if (elapsed >= 90)
                {
                    incidents[i] = inc with { Stage = SecurityIncidentStage.RESOLVED, Unresolved = false, ShelterInPlaceActive = false, ElapsedTicks = elapsed };
                    totalResolved++;
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitNtcWxHunterDeparted(
                        $"sec-op-sec-102-t{input.Tick}-{emitted.Count}",
                        input.Tick,
                        "FNC-002",
                        metadata: SecurityOpMeta()));
                }
                else
                {
                    incidents[i] = inc with { ElapsedTicks = elapsed };
                }
                continue;
            }
            if (inc.IncidentId.StartsWith("sec-hiker-", StringComparison.OrdinalIgnoreCase))
            {
                if (elapsed == 40)
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxHikerExposureEmergency(
                        $"sec-op-ems-305-t{input.Tick}-{emitted.Count}",
                        input.Tick,
                        inc.TargetEntityId ?? "FNC-001",
                        locationLabel: inc.TargetEntityId ?? "West Trailhead",
                        metadata: SecurityOpMeta()));
                    emitted.Add(EventEnvelope.CreateInternal(
                        eventId: $"sent-hiker-neg-t{input.Tick}",
                        tick: input.Tick,
                        sourceEngine: EngineId.WEATHER_SITE,
                        targetEntityId: "plant-site",
                        eventType: "INTERNAL_PUBLIC_SENTIMENT_DELTA",
                        metadata: new Dictionary<string, string> { ["delta"] = "-12.0" }));
                }
                incidents[i] = inc with { ElapsedTicks = elapsed };
                continue;
            }
            if (inc.IncidentId.StartsWith("sec-sailboat-", StringComparison.OrdinalIgnoreCase))
            {
                if (elapsed == 35)
                {
                    string boatTarget = inc.TargetEntityId ?? "SUB-001";
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSailboatEscalation(
                        $"sec-op-mar-302-t{input.Tick}-{emitted.Count}",
                        input.Tick,
                        boatTarget,
                        boatTarget,
                        metadata: SecurityOpMeta()));
                }
                incidents[i] = inc with { ElapsedTicks = elapsed };
                continue;
            }
            if (stage == SecurityIncidentStage.PROTEST)
            {
                int protestEscalateTick = gat1Lockdown ? 20 : 12;
                if (elapsed == protestEscalateTick)
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxProtestGateBlockade(
                        $"sec-op-ops-301-t{input.Tick}-{emitted.Count}",
                        input.Tick,
                        "GAT-001",
                        metadata: SecurityOpMeta()));
                    if (!isOffshore && !incidents.Any(x => x.Unresolved && x.Stage == SecurityIncidentStage.PROBE))
                    {
                        StartIncident(incidents, "FNC-001", defaultTurbineTarget, SecurityIncidentStage.PROBE, input.Tick,
                            emitted, sensorHealthById, isOffshore, rng,
                            fnc1Bypassed: fnc1Bypassed, fnc2Bypassed: fnc2Bypassed, admIdsIsolated: admIdsIsolated,
                            admIdsBlockedCounter: ref admIdsBlockedProbesThisTick);
                    }
                }
                else if (elapsed == 24)
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxProtestRegulatoryFine(
                        eventId: $"protest-fine-t{input.Tick}",
                        tick: input.Tick,
                        targetEntityId: "GAT-001",
                        fineUsd: 12000.0,
                        metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = "County Regulatory & Community Operations Notice",
                            ["costUsd"] = "12000"
                        }));
                }
                incidents[i] = inc with { ElapsedTicks = elapsed };
                continue;
            }

            // Stage transition: PROBE -> TRESPASS at tick 8
            if (stage == SecurityIncidentStage.PROBE && elapsed >= 8)
            {
                stage = SecurityIncidentStage.TRESPASS;
                EmitEscalationBreachAlarm(inc, input.Tick, sensorHealthById, isOffshore, emitted);
            }
            // Stage transition: TRESPASS -> SABOTAGE_RISK / 9-Outcome Resolution at tick 24 if Police did not intervene
            else if (stage == SecurityIncidentStage.TRESPASS && elapsed >= 24)
            {
                inc = ResolveUnaddressedIntrusionOutcome(inc, input.Tick, sensorHealthById, rng, emitted);
                incidents[i] = inc with { ElapsedTicks = elapsed };
                continue;
            }

            incidents[i] = inc with { ElapsedTicks = elapsed, Stage = stage };
        }

        // 6. Natural low-frequency benign perimeter PIDS nuisance WARNINGs (wind-rattled fence or nocturnal wildlife)
        bool anyUnresolvedIncident = incidents.Any(static i => i.Unresolved);
        double hourOfDay = nextMinuteOfDay / 60.0;
        bool isNocturnal = hourOfDay >= 21.0 || hourOfDay < 5.0;
        bool isGusty = nextGustMps >= 13.0;
        if (!isOffshore && !anyUnresolvedIncident && nuisanceTicks == 0 && input.Tick > 90 && (isGusty || isNocturnal))
        {
            double dailyNuisanceRate = isGusty ? 0.35 : 0.18;
            double perTickProb = dailyNuisanceRate * (Math.Max(1, input.SimulatedMinutesPerTick) / 1440.0);
            if (rng.NextUnitDouble() < perTickProb)
            {
                bool east = rng.NextUnitDouble() >= 0.5;
                if ((east && fnc2Bypassed) || (!east && fnc1Bypassed))
                {
                    // Bypassed zone suppresses nuisance alarm.
                }
                else
                {
                    string sid = east ? WeatherSensorIds.Fnc2Pids : WeatherSensorIds.Fnc1Pids;
                    if (IsSensorOnline(sensorHealthById, sid))
                    {
                        string host = east ? "FNC-002" : "FNC-001";
                        nuisanceTicks = 6;
                        nuisanceSensorId = sid;
                        emitted.Add(east
                            ? ScadaEventEmitter.WeatherSite.EmitAltWxSecPidsVibrationEast(
                                $"sec-{sid}-sec-202-t{input.Tick}", input.Tick, host, host, sid,
                                metadata: SecuritySensorMeta(sid))
                            : ScadaEventEmitter.WeatherSite.EmitAltWxSecPidsVibrationWest(
                                $"sec-{sid}-sec-201-t{input.Tick}", input.Tick, host, host, sid,
                                metadata: SecuritySensorMeta(sid)));
                    }
                }
            }
        }

        // 7. Project live statuses onto zoneStatuses map
        if (nuisanceTicks > 0 && !string.IsNullOrWhiteSpace(nuisanceSensorId)
            && zoneStatuses.TryGetValue(nuisanceSensorId, out var currentNuisanceState)
            && currentNuisanceState is SecuritySensorStatus.ARMED or SecuritySensorStatus.SECURE)
        {
            zoneStatuses[nuisanceSensorId] = SecuritySensorStatus.MOTION_ALERT;
        }

        foreach (var inc in incidents.Where(static i => i.Unresolved))
        {
            ApplyIncidentToZoneStatuses(inc, zoneStatuses);
        }

        // Keep incident history bounded (preserve ALL unresolved + pending forensics unconditionally; cap only resolved history)
        if (incidents.Count > 16)
        {
            var activeIncidents = incidents.Where(static i => i.Unresolved || i.ForensicEvidencePending).ToList();
            var resolvedIncidents = incidents
                .Where(static i => !i.Unresolved && !i.ForensicEvidencePending)
                .OrderByDescending(static i => i.StartedAtTick)
                .Take(12);
            incidents = activeIncidents.Concat(resolvedIncidents).ToList();
        }

        bool shelterInPlace = incidents.Any(static i => i.Unresolved && i.ShelterInPlaceActive);

        return new SiteSecurityState(
            ZoneStatuses: zoneStatuses,
            ActiveIncidents: incidents,
            ShelterInPlaceActive: shelterInPlace,
            ActiveNuisanceTicksRemaining: nuisanceTicks,
            ActiveNuisanceSensorId: nuisanceSensorId,
            TotalIntrusionsResolved: totalResolved,
            TotalForensicRecoveries: totalForensics);
    }

    private static void StartIncident(
        List<ActiveSecurityIncident> incidents,
        string zoneId,
        string targetId,
        SecurityIncidentStage initialStage,
        long tick,
        List<EventEnvelope> emitted,
        IReadOnlyDictionary<string, SensorHealthRecord> sensorHealthById,
        bool isOffshore,
        ISeededRng rng,
        ref int admIdsBlockedCounter,
        bool tunnelingAttempt = false,
        bool cyberLateralAttempt = false,
        SecurityIncidentOutcome forcedOutcome = SecurityIncidentOutcome.NONE,
        bool fnc1Bypassed = false,
        bool fnc2Bypassed = false,
        bool admIdsIsolated = false)
    {
        if (isOffshore && zoneId is "FNC-001" or "FNC-002" or "GAT-001" or "GAT-002")
        {
            return;
        }

        if (cyberLateralAttempt && admIdsIsolated)
        {
            admIdsBlockedCounter++;
            return;
        }

        var incident = new ActiveSecurityIncident(
            IncidentId: $"sec-inc-{zoneId}-t{tick}",
            ZoneId: zoneId,
            TargetEntityId: targetId,
            Stage: initialStage,
            StartedAtTick: tick,
            ElapsedTicks: 0,
            Unresolved: true,
            ResolvedOutcome: forcedOutcome,
            CyberLateralAttempt: cyberLateralAttempt,
            TunnelingAttempt: tunnelingAttempt);
        incidents.Add(incident);

        if (cyberLateralAttempt)
        {
            if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Adm1OtIds))
            {
                emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxOtLateralScan(
                    $"sec-{WeatherSensorIds.Adm1OtIds}-cyb-201-t{tick}",
                    tick,
                    "ADM-001",
                    sensorId: WeatherSensorIds.Adm1OtIds,
                    metadata: SecuritySensorMeta(WeatherSensorIds.Adm1OtIds)));
            }
            emitted.Add(EventEnvelope.CreateInternal(
                eventId: $"int-sec-cyber-t{tick}",
                tick: tick,
                sourceEngine: EngineId.WEATHER_SITE,
                targetEntityId: "SUB-001",
                eventType: "INTERNAL_SECURITY_TARGET_IMPACT",
                metadata: new Dictionary<string, string>
                {
                    ["impactKind"] = "CYBER_LATERAL_SCAN",
                    ["zoneId"] = zoneId
                }));
            return;
        }

        // Terrain vs. foot-traffic detection probability calculation:
        // South/North gates & Admin HQ have high foot traffic (~90% baseline detection).
        // West/East fences are obscured by terrain (~40% PIDS alone, +32% Radar, +24% Seismic = ~96% combined).
        if (zoneId is "FNC-001" or "FNC-002")
        {
            bool isEastFence = zoneId == "FNC-002";
            bool bypassed = (zoneId == "FNC-001" && fnc1Bypassed) || (isEastFence && fnc2Bypassed);
            if (bypassed)
            {
                // Zone bypassed: intruder crosses perimeter undetected until interior/equipment sensors trigger.
                return;
            }
            string pidsId = isEastFence ? WeatherSensorIds.Fnc2Pids : WeatherSensorIds.Fnc1Pids;
            string radarId = isEastFence ? WeatherSensorIds.Fnc2Radar : WeatherSensorIds.Fnc1Radar;
            string seisId = isEastFence ? WeatherSensorIds.Fnc2Seismic : WeatherSensorIds.Fnc1Seismic;
            bool pidsOk = IsSensorOnline(sensorHealthById, pidsId);
            bool radarOk = IsSensorOnline(sensorHealthById, radarId);
            bool seismicOk = IsSensorOnline(sensorHealthById, seisId);

            if (tunnelingAttempt)
            {
                if (seismicOk)
                {
                    emitted.Add(isEastFence
                        ? ScadaEventEmitter.WeatherSite.EmitAltWxSeismicTunnelEast(
                            $"sec-{seisId}-sec-216-t{tick}", tick, zoneId, sensorId: seisId, metadata: SecuritySensorMeta(seisId))
                        : ScadaEventEmitter.WeatherSite.EmitAltWxSeismicTunnelWest(
                            $"sec-{seisId}-sec-215-t{tick}", tick, zoneId, sensorId: seisId, metadata: SecuritySensorMeta(seisId)));
                }
                return;
            }

            if (radarOk)
            {
                emitted.Add(isEastFence
                    ? ScadaEventEmitter.WeatherSite.EmitAltWxRadarTrackEast(
                        $"sec-{radarId}-sec-214-t{tick}", tick, zoneId, sensorId: radarId, metadata: SecuritySensorMeta(radarId))
                    : ScadaEventEmitter.WeatherSite.EmitAltWxRadarTrackWest(
                        $"sec-{radarId}-sec-213-t{tick}", tick, zoneId, sensorId: radarId, metadata: SecuritySensorMeta(radarId)));
            }
            if (pidsOk && rng.NextUnitDouble() < (radarOk ? 0.90 : 0.45))
            {
                emitted.Add(isEastFence
                    ? ScadaEventEmitter.WeatherSite.EmitAltWxPidsContactEast(
                        $"sec-{pidsId}-sec-202-t{tick}", tick, zoneId, sensorId: pidsId, metadata: SecuritySensorMeta(pidsId))
                    : ScadaEventEmitter.WeatherSite.EmitAltWxPidsContactWest(
                        $"sec-{pidsId}-sec-201-t{tick}", tick, zoneId, sensorId: pidsId, metadata: SecuritySensorMeta(pidsId)));
            }
        }
        else if (zoneId is "GAT-001" or "GAT-002")
        {
            bool isNorthGate = zoneId == "GAT-002";
            string sid = isNorthGate ? WeatherSensorIds.Gat2Pacs : WeatherSensorIds.Gat1Pacs;
            if (IsSensorOnline(sensorHealthById, sid))
            {
                emitted.Add(isNorthGate
                    ? ScadaEventEmitter.WeatherSite.EmitAltWxGatePacsAnomalyNorth(
                        $"sec-{sid}-sec-204-t{tick}", tick, zoneId, sensorId: sid, metadata: SecuritySensorMeta(sid))
                    : ScadaEventEmitter.WeatherSite.EmitAltWxGatePacsAnomalySouth(
                        $"sec-{sid}-sec-203-t{tick}", tick, zoneId, sensorId: sid, metadata: SecuritySensorMeta(sid)));
            }
        }
    }

    private static void HandleAdminHqIntrusionAttempt(
        List<ActiveSecurityIncident> incidents,
        long tick,
        IReadOnlyDictionary<string, SensorHealthRecord> sensorHealthById,
        ISeededRng rng,
        List<EventEnvelope> emitted)
    {
        bool biometricOnline = IsSensorOnline(sensorHealthById, WeatherSensorIds.Adm1Biom);
        bool glassOnline = IsSensorOnline(sensorHealthById, WeatherSensorIds.Adm1Glass);
        bool pacsOnline = IsSensorOnline(sensorHealthById, WeatherSensorIds.Adm1Pacs);

        if (biometricOnline && rng.NextUnitDouble() < 0.94)
        {
            // Biometric access reader makes unauthorized door entry extremely challenging (~94% blocked)!
            emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxAdmBiometricRejected(
                $"sec-{WeatherSensorIds.Adm1Biom}-sec-217-t{tick}",
                tick,
                "ADM-001",
                sensorId: WeatherSensorIds.Adm1Biom,
                metadata: SecuritySensorMeta(WeatherSensorIds.Adm1Biom)));

            // Small chance intruder escalates to smashing a window instead (caught by acoustic glass-break array)
            if (rng.NextUnitDouble() < 0.35)
            {
                incidents.Add(new ActiveSecurityIncident(
                    IncidentId: $"sec-admin-glass-t{tick}",
                    ZoneId: "ADM-001",
                    TargetEntityId: "ADM-001",
                    Stage: SecurityIncidentStage.TRESPASS,
                    StartedAtTick: tick,
                    ElapsedTicks: 6,
                    Unresolved: true));
                if (glassOnline)
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxAdmGlassBreak(
                        $"sec-{WeatherSensorIds.Adm1Glass}-sec-418-t{tick}",
                        tick,
                        "ADM-001",
                        sensorId: WeatherSensorIds.Adm1Glass,
                        metadata: SecuritySensorMeta(WeatherSensorIds.Adm1Glass)));
                }
            }
            return;
        }

        // Biometric sensor offline/faulted (or rare bypass) — door forced!
        incidents.Add(new ActiveSecurityIncident(
            IncidentId: $"sec-admin-breach-t{tick}",
            ZoneId: "ADM-001",
            TargetEntityId: "ADM-001",
            Stage: SecurityIncidentStage.TRESPASS,
            StartedAtTick: tick,
            ElapsedTicks: 6,
            Unresolved: true));

        if (pacsOnline)
        {
            emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxAdmDoorForced(
                $"sec-{WeatherSensorIds.Adm1Pacs}-sec-405-t{tick}",
                tick,
                "ADM-001",
                detailKey: biometricOnline ? "wx_adm_door.forced" : "wx_adm_door.breached_biom_offline",
                sensorId: WeatherSensorIds.Adm1Pacs,
                metadata: SecuritySensorMeta(WeatherSensorIds.Adm1Pacs)));
        }
    }

    private static void EmitEscalationBreachAlarm(
        ActiveSecurityIncident inc,
        long tick,
        IReadOnlyDictionary<string, SensorHealthRecord> sensorHealthById,
        bool isOffshore,
        List<EventEnvelope> emitted)
    {
        if (isOffshore && inc.ZoneId is "FNC-001" or "FNC-002" or "GAT-001" or "GAT-002")
        {
            return;
        }

        if (inc.TunnelingAttempt)
        {
            bool eastTunnel = inc.ZoneId == "FNC-002";
            string sid = eastTunnel ? WeatherSensorIds.Fnc2Seismic : WeatherSensorIds.Fnc1Seismic;
            if (IsSensorOnline(sensorHealthById, sid))
            {
                emitted.Add(eastTunnel
                    ? ScadaEventEmitter.WeatherSite.EmitAltWxTunnelBreachEast(
                        $"sec-{sid}-sec-416-t{tick}", tick, inc.ZoneId, sensorId: sid, metadata: SecuritySensorMeta(sid))
                    : ScadaEventEmitter.WeatherSite.EmitAltWxTunnelBreachWest(
                        $"sec-{sid}-sec-415-t{tick}", tick, inc.ZoneId, sensorId: sid, metadata: SecuritySensorMeta(sid)));
            }
            return;
        }

        switch (inc.ZoneId.ToUpperInvariant())
        {
            case "FNC-001":
                if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Fnc1Pids))
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxFenceBreachWest(
                        $"sec-{WeatherSensorIds.Fnc1Pids}-sec-401-t{tick}", tick, "FNC-001",
                        sensorId: WeatherSensorIds.Fnc1Pids, metadata: SecuritySensorMeta(WeatherSensorIds.Fnc1Pids)));
                }
                else if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Fnc1Radar))
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxRadarBreachWest(
                        $"sec-{WeatherSensorIds.Fnc1Radar}-sec-413-t{tick}", tick, "FNC-001",
                        sensorId: WeatherSensorIds.Fnc1Radar, metadata: SecuritySensorMeta(WeatherSensorIds.Fnc1Radar)));
                }
                break;

            case "FNC-002":
                if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Fnc2Pids))
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxFenceBreachEast(
                        $"sec-{WeatherSensorIds.Fnc2Pids}-sec-402-t{tick}", tick, "FNC-002",
                        sensorId: WeatherSensorIds.Fnc2Pids, metadata: SecuritySensorMeta(WeatherSensorIds.Fnc2Pids)));
                }
                else if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Fnc2Radar))
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxRadarBreachEast(
                        $"sec-{WeatherSensorIds.Fnc2Radar}-sec-414-t{tick}", tick, "FNC-002",
                        sensorId: WeatherSensorIds.Fnc2Radar, metadata: SecuritySensorMeta(WeatherSensorIds.Fnc2Radar)));
                }
                break;

            case "GAT-001":
                if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Gat1Pacs))
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxGateForcedSouth(
                        $"sec-{WeatherSensorIds.Gat1Pacs}-sec-403-t{tick}", tick, "GAT-001",
                        sensorId: WeatherSensorIds.Gat1Pacs, metadata: SecuritySensorMeta(WeatherSensorIds.Gat1Pacs)));
                }
                break;

            case "GAT-002":
                if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Gat2Pacs))
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxGateForcedNorth(
                        $"sec-{WeatherSensorIds.Gat2Pacs}-sec-404-t{tick}", tick, "GAT-002",
                        sensorId: WeatherSensorIds.Gat2Pacs, metadata: SecuritySensorMeta(WeatherSensorIds.Gat2Pacs)));
                }
                break;

            case "ADM-001":
                if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Adm1Pacs))
                {
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxAdmDoorForced(
                        $"sec-{WeatherSensorIds.Adm1Pacs}-sec-405-t{tick}", tick, "ADM-001",
                        detailKey: "wx_adm_door.forced_interior",
                        sensorId: WeatherSensorIds.Adm1Pacs, metadata: SecuritySensorMeta(WeatherSensorIds.Adm1Pacs)));
                }
                break;
        }
    }

    private static ActiveSecurityIncident ResolveUnaddressedIntrusionOutcome(
        ActiveSecurityIncident inc,
        long tick,
        IReadOnlyDictionary<string, SensorHealthRecord> sensorHealthById,
        ISeededRng rng,
        List<EventEnvelope> emitted)
    {
        SecurityIncidentOutcome outcome = inc.ResolvedOutcome != SecurityIncidentOutcome.NONE
            ? inc.ResolvedOutcome
            : (inc.CyberLateralAttempt ? SecurityIncidentOutcome.SABOTAGE_SUBTERFUGE : RollWeightedOutcome(rng.NextUnitDouble()));

        string targetId = inc.TargetEntityId ?? inc.ZoneId;

        switch (outcome)
        {
            case SecurityIncidentOutcome.SIMPLE_TRESPASS:
                emitted.Add(ScadaEventEmitter.WeatherSite.EmitNtcWxSimpleTrespassCleared(
                    $"sec-op-sec-103-t{tick}-{emitted.Count}", tick, inc.ZoneId, inc.ZoneId, metadata: SecurityOpMeta()));
                return inc with
                {
                    Stage = SecurityIncidentStage.RESOLVED,
                    Unresolved = false,
                    ResolvedOutcome = outcome
                };

            case SecurityIncidentOutcome.PUBLIC_SENTIMENT_LEAK:
                emitted.Add(EventEnvelope.CreateInternal(
                    eventId: $"sec-sent-leak-t{tick}",
                    tick: tick,
                    sourceEngine: EngineId.WEATHER_SITE,
                    targetEntityId: inc.ZoneId,
                    eventType: "INTERNAL_PUBLIC_SENTIMENT_DELTA",
                    metadata: new Dictionary<string, string> { ["delta"] = "-22.0" }));
                emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSentimentLeakImpact(
                    $"sec-op-sec-309-t{tick}-{emitted.Count}", tick, inc.ZoneId, inc.ZoneId, metadata: SecurityOpMeta()));
                return inc with
                {
                    Stage = SecurityIncidentStage.RESOLVED,
                    Unresolved = false,
                    ResolvedOutcome = outcome,
                    ForensicEvidencePending = true
                };

            case SecurityIncidentOutcome.DEFACEMENT_GRAFFITI:
                {
                    const double cleanupUsd = 2_500.0;
                    emitted.Add(EventEnvelope.CreateInternal(
                        eventId: $"sec-graf-sent-t{tick}",
                        tick: tick,
                        sourceEngine: EngineId.WEATHER_SITE,
                        targetEntityId: targetId,
                        eventType: "INTERNAL_PUBLIC_SENTIMENT_DELTA",
                        metadata: new Dictionary<string, string> { ["delta"] = "-5.0" }));
                    EmitFinancialLoss(emitted, tick, targetId, cleanupUsd, "DEFACEMENT_GRAFFITI");
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxDefacementGraffiti(
                        $"sec-op-sec-309-t{tick}-{emitted.Count}", tick, targetId, targetId, cleanupUsd, metadata: SecurityOpMeta()));
                    return inc with
                    {
                        Stage = SecurityIncidentStage.RESOLVED,
                        Unresolved = false,
                        ResolvedOutcome = outcome,
                        ForensicEvidencePending = true,
                        EstimatedLossUsd = cleanupUsd
                    };
                }

            case SecurityIncidentOutcome.THEFT:
                {
                    double lossUsd = Math.Round(10_000.0 + (rng.NextUnitDouble() * 9_000.0), 0);
                    EmitFinancialLoss(emitted, tick, targetId, lossUsd, "THEFT");
                    EmitTargetImpact(emitted, tick, targetId, "THEFT_TRIP", inc.ZoneId);
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxTheftLoss(
                        $"sec-op-sec-429-t{tick}-{emitted.Count}", tick, targetId, targetId, lossUsd, metadata: SecurityOpMeta()));
                    return inc with
                    {
                        Stage = SecurityIncidentStage.RESOLVED,
                        Unresolved = false,
                        ResolvedOutcome = outcome,
                        ForensicEvidencePending = true,
                        EstimatedLossUsd = lossUsd
                    };
                }

            case SecurityIncidentOutcome.VANDALISM:
                {
                    double lossUsd = Math.Round(12_000.0 + (rng.NextUnitDouble() * 13_000.0), 0);
                    EmitFinancialLoss(emitted, tick, targetId, lossUsd, "VANDALISM");
                    EmitTargetImpact(emitted, tick, targetId, "VANDALISM_TRIP", inc.ZoneId);
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxVandalismDamage(
                        $"sec-op-sec-429-t{tick}-{emitted.Count}", tick, targetId, targetId, lossUsd, metadata: SecurityOpMeta()));
                    return inc with
                    {
                        Stage = SecurityIncidentStage.RESOLVED,
                        Unresolved = false,
                        ResolvedOutcome = outcome,
                        ForensicEvidencePending = true,
                        EstimatedLossUsd = lossUsd
                    };
                }

            case SecurityIncidentOutcome.SABOTAGE_SUBTERFUGE:
                {
                    double lossUsd = Math.Round(14_000.0 + (rng.NextUnitDouble() * 10_000.0), 0);
                    EmitFinancialLoss(emitted, tick, targetId, lossUsd, "SABOTAGE_SUBTERFUGE");
                    EmitTargetImpact(emitted, tick, targetId, "SABOTAGE_SUBTERFUGE", inc.ZoneId);
                    if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Adm1OtIds))
                    {
                        emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxOtCyberSabotage(
                            $"sec-{WeatherSensorIds.Adm1OtIds}-cyb-401-t{tick}", tick, "ADM-001", targetId,
                            sensorId: WeatherSensorIds.Adm1OtIds, metadata: SecuritySensorMeta(WeatherSensorIds.Adm1OtIds)));
                    }
                    return inc with
                    {
                        Stage = SecurityIncidentStage.RESOLVED,
                        Unresolved = false,
                        ResolvedOutcome = outcome,
                        ForensicEvidencePending = true,
                        EstimatedLossUsd = lossUsd
                    };
                }

            case SecurityIncidentOutcome.INTRUDER_INJURY:
                EmitTargetImpact(emitted, tick, targetId, "SAFETY_LOCKOUT", inc.ZoneId);
                emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxIntruderInjuryEmergency(
                    $"sec-op-sec-901-t{tick}-{emitted.Count}", tick, targetId, targetId, metadata: SecurityOpMeta()));
                return inc with
                {
                    Stage = SecurityIncidentStage.ACTIVE_EMERGENCY,
                    Unresolved = true,
                    ResolvedOutcome = outcome,
                    RequiresEms = true,
                    ForensicEvidencePending = true
                };

            case SecurityIncidentOutcome.ARSON:
                {
                    double lossUsd = 22_000.0;
                    EmitFinancialLoss(emitted, tick, targetId, lossUsd, "ARSON");
                    EmitTargetImpact(emitted, tick, targetId, "ARSON_FIRE", inc.ZoneId);
                    emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxArsonFireEmergency(
                        $"sec-op-sec-901-t{tick}-{emitted.Count}", tick, targetId, targetId, metadata: SecurityOpMeta()));
                    return inc with
                    {
                        Stage = SecurityIncidentStage.ACTIVE_EMERGENCY,
                        Unresolved = true,
                        ResolvedOutcome = outcome,
                        RequiresFire = true,
                        ForensicEvidencePending = true,
                        EstimatedLossUsd = lossUsd
                    };
                }

            case SecurityIncidentOutcome.ARMED_ASSAULT:
            default:
                emitted.Add(ScadaEventEmitter.WeatherSite.EmitAltWxSecArmedAssaultLockdown(
                    $"sec-op-sec-902-t{tick}-{emitted.Count}", tick, inc.ZoneId, inc.ZoneId, metadata: SecurityOpMeta()));
                return inc with
                {
                    Stage = SecurityIncidentStage.ACTIVE_EMERGENCY,
                    Unresolved = true,
                    ResolvedOutcome = SecurityIncidentOutcome.ARMED_ASSAULT,
                    ShelterInPlaceActive = true,
                    ForensicEvidencePending = true
                };
        }
    }

    public static SecurityIncidentOutcome RollWeightedOutcome(double roll01) => roll01 switch
    {
        < 0.38 => SecurityIncidentOutcome.SIMPLE_TRESPASS,
        < 0.54 => SecurityIncidentOutcome.PUBLIC_SENTIMENT_LEAK,
        < 0.67 => SecurityIncidentOutcome.DEFACEMENT_GRAFFITI,
        < 0.79 => SecurityIncidentOutcome.THEFT,
        < 0.89 => SecurityIncidentOutcome.VANDALISM,
        < 0.95 => SecurityIncidentOutcome.SABOTAGE_SUBTERFUGE,
        < 0.98 => SecurityIncidentOutcome.INTRUDER_INJURY,
        < 0.995 => SecurityIncidentOutcome.ARSON,
        _ => SecurityIncidentOutcome.ARMED_ASSAULT
    };

    private static void ApplyIncidentToZoneStatuses(
        ActiveSecurityIncident inc,
        Dictionary<string, SecuritySensorStatus> zoneStatuses)
    {
        SecuritySensorStatus elevated = inc.Stage switch
        {
            SecurityIncidentStage.PROBE or SecurityIncidentStage.PROTEST => SecuritySensorStatus.MOTION_ALERT,
            SecurityIncidentStage.TRESPASS or SecurityIncidentStage.SABOTAGE_RISK or SecurityIncidentStage.ACTIVE_EMERGENCY
                => inc.ZoneId is "GAT-001" or "GAT-002" or "ADM-001"
                    ? SecuritySensorStatus.DOOR_FORCED
                    : SecuritySensorStatus.TAMPER,
            _ => SecuritySensorStatus.ARMED
        };

        if (inc.CyberLateralAttempt)
        {
            SetIfOnline(zoneStatuses, WeatherSensorIds.Adm1OtIds,
                inc.Stage == SecurityIncidentStage.PROBE ? SecuritySensorStatus.MOTION_ALERT : SecuritySensorStatus.TAMPER);
            return;
        }

        switch (inc.ZoneId.ToUpperInvariant())
        {
            case "FNC-001":
                if (inc.TunnelingAttempt)
                {
                    SetIfOnline(zoneStatuses, WeatherSensorIds.Fnc1Seismic, elevated);
                }
                else
                {
                    SetIfOnline(zoneStatuses, WeatherSensorIds.Fnc1Pids, elevated);
                    SetIfOnline(zoneStatuses, WeatherSensorIds.Fnc1Radar, elevated);
                }
                break;

            case "FNC-002":
                if (inc.TunnelingAttempt)
                {
                    SetIfOnline(zoneStatuses, WeatherSensorIds.Fnc2Seismic, elevated);
                }
                else
                {
                    SetIfOnline(zoneStatuses, WeatherSensorIds.Fnc2Pids, elevated);
                    SetIfOnline(zoneStatuses, WeatherSensorIds.Fnc2Radar, elevated);
                }
                break;

            case "GAT-001":
                SetIfOnline(zoneStatuses, WeatherSensorIds.Gat1Pacs, elevated);
                break;

            case "GAT-002":
                SetIfOnline(zoneStatuses, WeatherSensorIds.Gat2Pacs, elevated);
                break;

            case "ADM-001":
                SetIfOnline(zoneStatuses, WeatherSensorIds.Adm1Pacs, elevated);
                if (inc.IncidentId.Contains("glass", StringComparison.OrdinalIgnoreCase))
                {
                    SetIfOnline(zoneStatuses, WeatherSensorIds.Adm1Glass, SecuritySensorStatus.TAMPER);
                }
                break;
        }
    }

    private static void SetIfOnline(
        Dictionary<string, SecuritySensorStatus> map,
        string sensorId,
        SecuritySensorStatus status)
    {
        if (map.TryGetValue(sensorId, out var cur) && cur is not (SecuritySensorStatus.COMMS_LOSS or SecuritySensorStatus.BYPASSED))
        {
            map[sensorId] = status;
        }
    }

    private static bool IsOnshorePerimeterSensor(string sensorId) =>
        sensorId.StartsWith("FNC-", StringComparison.OrdinalIgnoreCase)
        || sensorId.StartsWith("GAT-", StringComparison.OrdinalIgnoreCase);

    private static bool IsSensorOnline(IReadOnlyDictionary<string, SensorHealthRecord> map, string sensorId) =>
        !map.TryGetValue(sensorId, out var hr) || hr.IsOnline;

    private static Dictionary<string, string> SecuritySensorMeta(string sensorId) =>
        new()
        {
            ["sensorSource"] = $"Site Security PIDS/PACS ({sensorId})",
            ["sensorId"] = sensorId
        };

    private static Dictionary<string, string> SecurityOpMeta() =>
        new()
        {
            ["sensorSource"] = "Site Security Operations & Emergency Dispatch"
        };

    private static void EmitFinancialLoss(List<EventEnvelope> emitted, long tick, string targetId, double lossUsd, string cause)
    {
        emitted.Add(EventEnvelope.CreateInternal(
            eventId: $"sec-loss-{cause.ToLowerInvariant()}-t{tick}",
            tick: tick,
            sourceEngine: EngineId.WEATHER_SITE,
            targetEntityId: targetId,
            eventType: "SECURITY_FINANCIAL_LOSS",
            metadata: new Dictionary<string, string>
            {
                ["costUsd"] = lossUsd.ToString(CultureInfo.InvariantCulture),
                ["cause"] = cause
            }));
    }

    private static void EmitTargetImpact(List<EventEnvelope> emitted, long tick, string targetId, string impactKind, string zoneId)
    {
        emitted.Add(EventEnvelope.CreateInternal(
            eventId: $"sec-impact-{impactKind.ToLowerInvariant()}-t{tick}",
            tick: tick,
            sourceEngine: EngineId.WEATHER_SITE,
            targetEntityId: targetId,
            eventType: "INTERNAL_SECURITY_TARGET_IMPACT",
            metadata: new Dictionary<string, string>
            {
                ["impactKind"] = impactKind,
                ["zoneId"] = zoneId
            }));
    }
}
