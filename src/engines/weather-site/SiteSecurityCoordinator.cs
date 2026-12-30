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

        // Active non-recallable Security Sentry posts deter ALL intruders at their guarded locations!
        var activeSentryLocations = (input.ReadOnlyWorld.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>())
            .Where(static o => o.Status == WorkOrderStatus.IN_PROGRESS
                && string.Equals(o.TemplateId, "pw-security-sentry", StringComparison.OrdinalIgnoreCase))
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
                        string code = sensId == WeatherSensorIds.Fnc2Pids ? "SEC-202" : "SEC-201";
                        string host = sensId == WeatherSensorIds.Fnc2Pids ? "FNC-002" : "FNC-001";
                        nuisanceTicks = 6;
                        nuisanceSensorId = sensId;
                        EmitSensorSecurityEvent(emitted, input.Tick, host, sensId, code, AlarmSeverity.WARNING,
                            "PERIMETER_PIDS_NUISANCE",
                            $"{host}: Perimeter fence PIDS vibration detected ({sensId}).");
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
                        EmitSensorSecurityEvent(emitted, input.Tick, "GAT-001", WeatherSensorIds.Gat1Pacs, "SEC-203", AlarmSeverity.WARNING,
                            "GATE_PROTEST_DETECTED",
                            "GAT-001: South Entry Gate PACS and checkpoint alert. Demonstrators gathered at highway gate. Site vehicle ingress obstructed.");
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
                        EmitOperationalSecurityEvent(emitted, input.Tick, zoneId, "SEC-902", AlarmSeverity.EMERGENCY,
                            "SECURITY_ARMED_ASSAULT_LOCKDOWN",
                            $"{zoneId}: Facility Security Lockdown activated. Armed intruder reported. All field crews ordered to shelter-in-place.");
                    }
                    break;

                case "CLEAR_ALL":
                    incidents.Clear();
                    nuisanceTicks = 0;
                    nuisanceSensorId = null;
                    emitted.Add(new EventEnvelope(
                        EventId: $"sec-cleared-dbg-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "plant-site",
                        EventType: "POLICE_SECURITY_CLEARED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                        AlarmCode: null,
                        Summary: "All active security incidents cleared (Debug Override)."));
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
                EmitOperationalSecurityEvent(emitted, input.Tick, guarded, "SEC-210", AlarmSeverity.WARNING,
                    "SENTRY_INTRUDER_DETERRED",
                    $"{guarded}: Active sentry sighted unauthorized individual(s) approaching {guarded}. Trespasser retreated.");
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
                    EmitSensorSecurityEvent(emitted, input.Tick, "FNC-002", WeatherSensorIds.Fnc2Pids, "SEC-201", AlarmSeverity.WARNING,
                        "PERIMETER_PIDS_BREACH",
                        "FNC-002: East Timber Perimeter PIDS and Radar detected individual moving along forested property line.");
                    EmitOperationalSecurityEvent(emitted, input.Tick, "FNC-002", "SEC-210", AlarmSeverity.CRITICAL,
                        "STAFF_ARMED_SIGHTING_REPORT",
                        "FNC-002: Field crew sighted individual in camouflage carrying rifle near East Timber Fence. Outdoor crews retreating to ADM-001.");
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
                    EmitSensorSecurityEvent(emitted, input.Tick, "FNC-001", WeatherSensorIds.Fnc1Pids, "SEC-201", AlarmSeverity.WARNING,
                        "PERIMETER_PIDS_BREACH",
                        "FNC-001: West Trailhead Perimeter PIDS detected slow, erratic movement crossing fence line.");
                    EmitOperationalSecurityEvent(emitted, input.Tick, "FNC-001", "SAR-201", AlarmSeverity.WARNING,
                        "COUNTY_SAR_HIKER_ADVISORY",
                        "FNC-001: County SAR bulletin: overdue hiker reported near Front Range West Trailhead in cold/low-visibility weather.");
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
                    EmitOperationalSecurityEvent(emitted, input.Tick, targetId, "MAR-205", AlarmSeverity.WARNING,
                        "OFFSHORE_SAILBOAT_EXCLUSION_BREACH",
                        $"{targetId}: Offshore Marine Radar/AIS alert: recreational sailboat inside 500 m turbine safety exclusion zone.");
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
                    string pidsSensor = zoneId == "FNC-002" ? WeatherSensorIds.Fnc2Pids : WeatherSensorIds.Fnc1Pids;
                    zoneStatuses[pidsSensor] = SecuritySensorStatus.MOTION_ALERT;
                    EmitSensorSecurityEvent(emitted, input.Tick, zoneId, pidsSensor, "SEC-201", AlarmSeverity.WARNING,
                        "PERIMETER_PIDS_BREACH",
                        $"{zoneId}: Perimeter PIDS and Surveillance Radar detected unauthorized foot trespasser approaching {targetId}.");
                    EmitOperationalSecurityEvent(emitted, input.Tick, targetId, "SEC-210", AlarmSeverity.WARNING,
                        "URBAN_EXPLORER_SIGHTING",
                        $"{targetId}: Field observation: unauthorized individual with camera/tripod sighted near {targetId} tower pad.");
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
                    string gateLabel = isOffshore ? "Onshore O&M Port Terminal Gate" : "South Entry Gate";
                    EmitOperationalSecurityEvent(emitted, input.Tick, "GAT-001", "SEC-210", AlarmSeverity.WARNING,
                        "GATE_PROTEST_DETECTED",
                        $"GAT-001: Field report: organized demonstrators gathered outside {gateLabel}. Contractor staging slowed.");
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
                EmitSensorSecurityEvent(emitted, input.Tick, "ADM-001", WeatherSensorIds.Adm1Pacs, "SEC-205", AlarmSeverity.WARNING,
                    "PACS_DOOR_HELD_OPEN",
                    "ADM-001: Admin HQ exterior door left propped / held open after shift transit.");
            }
            else if (string.Equals(swId, "unauthorized-drone-flyover", StringComparison.OrdinalIgnoreCase))
            {
                if (!isOffshore)
                {
                    EmitOperationalSecurityEvent(emitted, input.Tick, "FNC-001", "SEC-204", AlarmSeverity.WARNING,
                        "UNAUTHORIZED_DRONE_FLYOVER",
                        "FNC-001: Unauthorized drone flyover detected near rotor plane.");
                }
            }
            else if (string.Equals(swId, "windblown-debris-radar-clutter", StringComparison.OrdinalIgnoreCase))
            {
                if (!isOffshore && !fnc2Bypassed)
                {
                    nuisanceTicks = 25;
                    nuisanceSensorId = WeatherSensorIds.Fnc2Radar;
                    zoneStatuses[WeatherSensorIds.Fnc2Radar] = SecuritySensorStatus.MOTION_ALERT;
                    EmitSensorSecurityEvent(emitted, input.Tick, "FNC-002", WeatherSensorIds.Fnc2Radar, "SEC-202", AlarmSeverity.WARNING,
                        "PERIMETER_RADAR_CLUTTER",
                        $"FNC-002: Perimeter surveillance radar clutter detected (windblown debris, {WeatherSensorIds.Fnc2Radar}).");
                }
            }
            else if (!isOffshore && (nuisanceTicks <= 0 || string.Equals(swId, "wildlife-fence-pids-false-trigger", StringComparison.OrdinalIgnoreCase)))
            {
                string nZone = string.Equals(swId, "wildlife-fence-pids-false-trigger", StringComparison.OrdinalIgnoreCase)
                    ? "FNC-001"
                    : (rng.NextUnitDouble() < 0.5 ? "FNC-001" : "FNC-002");
                bool zoneBypassed = nZone == "FNC-002" ? fnc2Bypassed : fnc1Bypassed;
                if (!zoneBypassed)
                {
                    string nSensor = nZone == "FNC-002" ? WeatherSensorIds.Fnc2Pids : WeatherSensorIds.Fnc1Pids;
                    string nCode = nZone == "FNC-002" ? "SEC-202" : "SEC-201";
                    nuisanceTicks = 25;
                    nuisanceSensorId = nSensor;
                    zoneStatuses[nSensor] = SecuritySensorStatus.MOTION_ALERT;
                    EmitSensorSecurityEvent(emitted, input.Tick, nZone, nSensor, nCode, AlarmSeverity.WARNING,
                        "PERIMETER_NUISANCE_ALERT",
                        $"{nZone}: Perimeter fence PIDS vibration detected ({nSensor}).");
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
                    EmitSensorSecurityEvent(emitted, input.Tick, "GAT-001", WeatherSensorIds.Gat1Pacs, "SEC-203", AlarmSeverity.WARNING,
                        "PACS_DOOR_HELD_OPEN",
                        "GAT-001: South Entry Gate left unlatched / held open following fatigued crew transit.");
                }
            }
            else if (target.Equals("GAT-002", StringComparison.OrdinalIgnoreCase) && !isOffshore)
            {
                zoneStatuses[WeatherSensorIds.Gat2Pacs] = doorHeldOpen ? SecuritySensorStatus.DOOR_HELD_OPEN : SecuritySensorStatus.ACCESS_GRANTED;
                if (doorHeldOpen)
                {
                    EmitSensorSecurityEvent(emitted, input.Tick, "GAT-002", WeatherSensorIds.Gat2Pacs, "SEC-204", AlarmSeverity.WARNING,
                        "PACS_DOOR_HELD_OPEN",
                        "GAT-002: North Service Gate left unlatched / held open following fatigued crew transit.");
                }
            }
            else if (target.Equals("ADM-001", StringComparison.OrdinalIgnoreCase))
            {
                zoneStatuses[WeatherSensorIds.Adm1Pacs] = doorHeldOpen ? SecuritySensorStatus.DOOR_HELD_OPEN : SecuritySensorStatus.ACCESS_GRANTED;
                if (doorHeldOpen)
                {
                    EmitSensorSecurityEvent(emitted, input.Tick, "ADM-001", WeatherSensorIds.Adm1Pacs, "SEC-205", AlarmSeverity.WARNING,
                        "PACS_DOOR_HELD_OPEN",
                        "ADM-001: Admin HQ exterior door left propped / held open after shift transit.");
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
                        emitted.Add(new EventEnvelope(
                            EventId: $"sec-forensic-rec-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WEATHER_SITE,
                            TargetEntityId: ev.TargetEntityId ?? "plant-site",
                            EventType: "SECURITY_FORENSIC_RECOVERY",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                            AlarmCode: null,
                            Summary: $"Forensic recovery credit (${totalRecovered:N0}).",
                            Metadata: new Dictionary<string, string>
                            {
                                ["recoveryUsd"] = totalRecovered.ToString(CultureInfo.InvariantCulture)
                            }));
                    }

                    EmitOperationalSecurityEvent(emitted, input.Tick, ev.TargetEntityId ?? "plant-site", "POL-201", AlarmSeverity.ADVISORY,
                        "POLICE_FORENSIC_REPORT",
                        totalRecovered > 0.0
                            ? $"{ev.TargetEntityId ?? "SITE"}: Police Investigative Unit completed site forensics (tool marks, PACS/OT-IDS logs). Recovery credit applied (+${totalRecovered:N0})."
                            : $"{ev.TargetEntityId ?? "PLANT-SITE"}: Police Investigative Unit documented scene evidence and lateral tamper clues for incident ledger.");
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
                        string roleCode = clearedSailboat ? "USCG-102" : (clearedHunter || isK9 ? "POL-102" : "POL-101");
                        string roleText = clearedHunter
                            ? "Police All-Clear: Individual confirmed to be a licensed local deer hunter who strayed across unmarked timber line; escorted peacefully back to public state forest. Precautionary shelter-in-place lifted."
                            : (clearedSailboat
                                ? "US Coast Guard Patrol made safe contact with wayward sailboat and escorted vessel clear of the 500m offshore turbine exclusion zone."
                                : (isK9
                                    ? "Police K9 Unit tracked and apprehended fleeing intruder(s) across obscured field terrain. Perimeter secure."
                                    : "Police Squad cleared active security incident, dispersed unauthorized personnel, and lifted site security lockdown."));
                        EmitOperationalSecurityEvent(emitted, input.Tick, ev.TargetEntityId ?? "plant-site", roleCode, AlarmSeverity.INFO,
                            "POLICE_INCIDENT_RESOLVED",
                            $"{ev.TargetEntityId ?? "PLANT-SITE"}: {roleText}");

                        if (clearedHunter)
                        {
                            emitted.Add(new EventEnvelope(
                                EventId: $"sent-hunter-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WEATHER_SITE,
                                TargetEntityId: "plant-site",
                                EventType: "INTERNAL_PUBLIC_SENTIMENT_DELTA",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                AlarmCode: null,
                                Summary: "Courteous hunter de-escalation goodwill (+2).",
                                Metadata: new Dictionary<string, string> { ["delta"] = "2.0" }));
                        }

                        emitted.Add(new EventEnvelope(
                            EventId: $"pol-clr-bus-t{input.Tick}",
                            Tick: input.Tick,
                            SourceEngine: EngineId.WEATHER_SITE,
                            TargetEntityId: ev.TargetEntityId ?? "plant-site",
                            EventType: "POLICE_SECURITY_CLEARED",
                            Severity: AlarmSeverity.INFO,
                            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                            AlarmCode: null,
                            Summary: "Police cleared security incident across site."));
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
                                EmitOperationalSecurityEvent(emitted, input.Tick, incidents[i].TargetEntityId ?? "FNC-001", "SAR-102", AlarmSeverity.INFO,
                                    "LOST_HIKER_RESCUED",
                                    "FNC-001: County SAR / EMS rescued lost Front Range hiker. Scene cleared.");
                                emitted.Add(new EventEnvelope(
                                    EventId: $"sent-hiker-t{input.Tick}",
                                    Tick: input.Tick,
                                    SourceEngine: EngineId.WEATHER_SITE,
                                    TargetEntityId: "plant-site",
                                    EventType: "INTERNAL_PUBLIC_SENTIMENT_DELTA",
                                    Severity: AlarmSeverity.INFO,
                                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                    AlarmCode: null,
                                    Summary: "Lost hiker rescue community goodwill (+10).",
                                    Metadata: new Dictionary<string, string> { ["delta"] = "10.0" }));
                            }
                            emitted.Add(new EventEnvelope(
                                EventId: $"ems-sec-clr-t{input.Tick}",
                                Tick: input.Tick,
                                SourceEngine: EngineId.WEATHER_SITE,
                                TargetEntityId: incidents[i].TargetEntityId ?? incidents[i].ZoneId,
                                EventType: "POLICE_SECURITY_CLEARED",
                                Severity: AlarmSeverity.INFO,
                                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                                AlarmCode: null,
                                Summary: "EMS/SAR completed rescue and lifted security lockout."));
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
                    EmitOperationalSecurityEvent(emitted, input.Tick, inc.ZoneId, "SEC-902", AlarmSeverity.EMERGENCY,
                        "SECURITY_ARMED_ASSAULT_LOCKDOWN",
                        "Facility security lockdown active: armed individual reported on site. Field crews sheltering in place.");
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
                EmitOperationalSecurityEvent(emitted, input.Tick, inc.ZoneId, "SEC-210", AlarmSeverity.WARNING,
                    "SENTRY_INTRUDER_DETERRED",
                    $"{inc.ZoneId}: ACTIVE SENTRY SIGHTING. Guarding crew spotted and deterred intruder at {inc.ZoneId} before damage occurred. Perimeter cleared.");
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
                    EmitOperationalSecurityEvent(emitted, input.Tick, "FNC-002", "SEC-102", AlarmSeverity.INFO,
                        "HUNTER_DEPARTED_PERIMETER",
                        "FNC-002: Perimeter sweep confirmed individual returned to public forest land. Precautionary shelter-in-place lifted.");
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
                    EmitOperationalSecurityEvent(emitted, input.Tick, inc.TargetEntityId ?? "FNC-001", "EMS-305", AlarmSeverity.CRITICAL,
                        "LOST_HIKER_EXPOSURE_EMERGENCY",
                        $"FNC-001: Lost mountain hiker in hypothermic distress near {inc.TargetEntityId ?? "West Trailhead"}.");
                    emitted.Add(new EventEnvelope(
                        EventId: $"sent-hiker-neg-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "plant-site",
                        EventType: "INTERNAL_PUBLIC_SENTIMENT_DELTA",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                        AlarmCode: null,
                        Summary: "Delayed hiker rescue sentiment penalty (-12).",
                        Metadata: new Dictionary<string, string> { ["delta"] = "-12.0" }));
                }
                incidents[i] = inc with { ElapsedTicks = elapsed };
                continue;
            }
            if (inc.IncidentId.StartsWith("sec-sailboat-", StringComparison.OrdinalIgnoreCase))
            {
                if (elapsed == 35)
                {
                    EmitOperationalSecurityEvent(emitted, input.Tick, inc.TargetEntityId ?? "SUB-001", "MAR-302", AlarmSeverity.WARNING,
                        "SAILBOAT_EXCLUSION_ESCALATION",
                        $"{inc.TargetEntityId ?? "SUB-001"}: Wayward sailboat remains inside offshore turbine array near subsea collector cable.");
                }
                incidents[i] = inc with { ElapsedTicks = elapsed };
                continue;
            }
            if (stage == SecurityIncidentStage.PROTEST)
            {
                int protestEscalateTick = gat1Lockdown ? 20 : 12;
                if (elapsed == protestEscalateTick)
                {
                    EmitOperationalSecurityEvent(emitted, input.Tick, "GAT-001", "OPS-301", AlarmSeverity.WARNING,
                        "PROTEST_GATE_BLOCKADE",
                        "GAT-001: Protest Phase 2: demonstrators escalated to driveway blockade. Contractor access disrupted, perimeter fence probing detected.");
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
                    emitted.Add(new EventEnvelope(
                        EventId: $"protest-fine-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: "GAT-001",
                        EventType: "PROTEST_REGULATORY_FINE",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "OPS-401",
                        Summary: "GAT-001: Protest Phase 3: unresolved community blockade triggered county compliance fine ($12,000).",
                        Metadata: new Dictionary<string, string>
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
                        string code = east ? "SEC-202" : "SEC-201";
                        nuisanceTicks = 6;
                        nuisanceSensorId = sid;
                        EmitSensorSecurityEvent(emitted, input.Tick, host, sid, code, AlarmSeverity.WARNING,
                            "PERIMETER_PIDS_NUISANCE",
                            $"{host}: Perimeter fence PIDS vibration detected ({sid}).");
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
                EmitSensorSecurityEvent(emitted, tick, "ADM-001", WeatherSensorIds.Adm1OtIds, "CYB-201", AlarmSeverity.WARNING,
                    "OT_LATERAL_NETWORK_SCAN",
                    "ADM-001: Admin SCADA Core OT-IDS detected anomalous lateral Modbus/IEC-61850 scan from onsite field OT segment.");
            }
            emitted.Add(new EventEnvelope(
                EventId: $"int-sec-cyber-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WEATHER_SITE,
                TargetEntityId: "SUB-001",
                EventType: "INTERNAL_SECURITY_TARGET_IMPACT",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: "Lateral OT cybersecurity probe targeting substation & BESS VLANs.",
                Metadata: new Dictionary<string, string>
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
            bool bypassed = (zoneId == "FNC-001" && fnc1Bypassed) || (zoneId == "FNC-002" && fnc2Bypassed);
            if (bypassed)
            {
                // Zone bypassed: intruder crosses perimeter undetected until interior/equipment sensors trigger.
                return;
            }
            string prefix = zoneId;
            bool pidsOk = IsSensorOnline(sensorHealthById, $"{prefix}-pids");
            bool radarOk = IsSensorOnline(sensorHealthById, $"{prefix}-radar");
            bool seismicOk = IsSensorOnline(sensorHealthById, $"{prefix}-seismic");

            if (tunnelingAttempt)
            {
                if (seismicOk)
                {
                    string code = prefix == "FNC-001" ? "SEC-215" : "SEC-216";
                    EmitSensorSecurityEvent(emitted, tick, zoneId, $"{prefix}-seismic", code, AlarmSeverity.WARNING,
                        "PERIMETER_SEISMIC_TUNNELING_ALERT",
                        $"{zoneId}: Buried seismic geophone array detected rhythmic digging/tunneling vibrations beneath perimeter fence.");
                }
                return;
            }

            if (radarOk)
            {
                string code = prefix == "FNC-001" ? "SEC-213" : "SEC-214";
                EmitSensorSecurityEvent(emitted, tick, zoneId, $"{prefix}-radar", code, AlarmSeverity.WARNING,
                    "PERIMETER_RADAR_TRACK",
                    $"{zoneId}: Perimeter surveillance radar acquired moving human-sized track approaching obscured terrain boundary.");
            }
            if (pidsOk && rng.NextUnitDouble() < (radarOk ? 0.90 : 0.45))
            {
                string code = prefix == "FNC-001" ? "SEC-201" : "SEC-202";
                EmitSensorSecurityEvent(emitted, tick, zoneId, $"{prefix}-pids", code, AlarmSeverity.WARNING,
                    "PERIMETER_PIDS_MOTION",
                    $"{zoneId}: Perimeter fiber-optic PIDS detected sustained fence contact along {zoneId}.");
            }
        }
        else if (zoneId is "GAT-001" or "GAT-002")
        {
            string sid = $"{zoneId}-pacs";
            string code = zoneId == "GAT-001" ? "SEC-203" : "SEC-204";
            if (IsSensorOnline(sensorHealthById, sid))
            {
                EmitSensorSecurityEvent(emitted, tick, zoneId, sid, code, AlarmSeverity.WARNING,
                    "GATE_PACS_ANOMALY",
                    $"{zoneId}: High-traffic boundary gate PACS reported invalid badge / forced-latch probe.");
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
            EmitSensorSecurityEvent(emitted, tick, "ADM-001", WeatherSensorIds.Adm1Biom, "SEC-217", AlarmSeverity.WARNING,
                "ADMIN_BIOMETRIC_REJECTED",
                "ADM-001: Biometric access reader rejected unauthorized entry attempt. Door remained locked.");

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
                    EmitSensorSecurityEvent(emitted, tick, "ADM-001", WeatherSensorIds.Adm1Glass, "SEC-418", AlarmSeverity.CRITICAL,
                        "ADMIN_GLASS_BREAK_BREACH",
                        "ADM-001: Acoustic glass-break array triggered. Exterior window breach detected.");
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
            EmitSensorSecurityEvent(emitted, tick, "ADM-001", WeatherSensorIds.Adm1Pacs, "SEC-405", AlarmSeverity.CRITICAL,
                "ADMIN_DOOR_FORCED",
                biometricOnline
                    ? "ADM-001: Admin HQ exterior door forced open."
                    : "ADM-001: Admin HQ door breached while biometric access reader offline.");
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
            string sid = inc.ZoneId == "FNC-002" ? WeatherSensorIds.Fnc2Seismic : WeatherSensorIds.Fnc1Seismic;
            string code = inc.ZoneId == "FNC-002" ? "SEC-416" : "SEC-415";
            if (IsSensorOnline(sensorHealthById, sid))
            {
                EmitSensorSecurityEvent(emitted, tick, inc.ZoneId, sid, code, AlarmSeverity.CRITICAL,
                    "PERIMETER_TUNNELING_BREACH",
                    $"{inc.ZoneId}: Buried seismic array confirmed sub-grade tunneling breach under {inc.ZoneId}. Intruder inside perimeter.");
            }
            return;
        }

        switch (inc.ZoneId.ToUpperInvariant())
        {
            case "FNC-001":
                if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Fnc1Pids))
                {
                    EmitSensorSecurityEvent(emitted, tick, "FNC-001", WeatherSensorIds.Fnc1Pids, "SEC-401", AlarmSeverity.CRITICAL,
                        "PERIMETER_FENCE_BREACH",
                        "FNC-001: West Perimeter Fence PIDS cut/physical breach detected.");
                }
                else if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Fnc1Radar))
                {
                    EmitSensorSecurityEvent(emitted, tick, "FNC-001", WeatherSensorIds.Fnc1Radar, "SEC-413", AlarmSeverity.CRITICAL,
                        "PERIMETER_RADAR_BREACH",
                        "FNC-001: West Perimeter Radar tracked intruder crossing interior boundary.");
                }
                break;

            case "FNC-002":
                if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Fnc2Pids))
                {
                    EmitSensorSecurityEvent(emitted, tick, "FNC-002", WeatherSensorIds.Fnc2Pids, "SEC-402", AlarmSeverity.CRITICAL,
                        "PERIMETER_FENCE_BREACH",
                        "FNC-002: East Perimeter Fence PIDS cut/physical breach detected.");
                }
                else if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Fnc2Radar))
                {
                    EmitSensorSecurityEvent(emitted, tick, "FNC-002", WeatherSensorIds.Fnc2Radar, "SEC-414", AlarmSeverity.CRITICAL,
                        "PERIMETER_RADAR_BREACH",
                        "FNC-002: East Perimeter Radar tracked intruder crossing interior boundary.");
                }
                break;

            case "GAT-001":
                if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Gat1Pacs))
                {
                    EmitSensorSecurityEvent(emitted, tick, "GAT-001", WeatherSensorIds.Gat1Pacs, "SEC-403", AlarmSeverity.CRITICAL,
                        "GATE_FORCED_BREACH",
                        "GAT-001: South Entry Gate forced open. Unauthorized entry detected.");
                }
                break;

            case "GAT-002":
                if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Gat2Pacs))
                {
                    EmitSensorSecurityEvent(emitted, tick, "GAT-002", WeatherSensorIds.Gat2Pacs, "SEC-404", AlarmSeverity.CRITICAL,
                        "GATE_FORCED_BREACH",
                        "GAT-002: North Service Gate forced open. Unauthorized entry near Feeder B.");
                }
                break;

            case "ADM-001":
                if (IsSensorOnline(sensorHealthById, WeatherSensorIds.Adm1Pacs))
                {
                    EmitSensorSecurityEvent(emitted, tick, "ADM-001", WeatherSensorIds.Adm1Pacs, "SEC-405", AlarmSeverity.CRITICAL,
                        "ADMIN_DOOR_FORCED",
                        "ADM-001: Admin HQ forced entry / interior motion detected.");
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
                EmitOperationalSecurityEvent(emitted, tick, inc.ZoneId, "SEC-103", AlarmSeverity.INFO,
                    "SECURITY_SIMPLE_TRESPASS_CLEARED",
                    $"{inc.ZoneId}: Trespasser departed site without equipment damage. Perimeter sensors returned to ARMED.");
                return inc with
                {
                    Stage = SecurityIncidentStage.RESOLVED,
                    Unresolved = false,
                    ResolvedOutcome = outcome
                };

            case SecurityIncidentOutcome.PUBLIC_SENTIMENT_LEAK:
                emitted.Add(new EventEnvelope(
                    EventId: $"sec-sent-leak-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WEATHER_SITE,
                    TargetEntityId: inc.ZoneId,
                    EventType: "INTERNAL_PUBLIC_SENTIMENT_DELTA",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                    AlarmCode: null,
                    Summary: "Intruder published avian/bat strike footage online (-22 public sentiment).",
                    Metadata: new Dictionary<string, string> { ["delta"] = "-22.0" }));
                EmitOperationalSecurityEvent(emitted, tick, inc.ZoneId, "SEC-309", AlarmSeverity.WARNING,
                    "SECURITY_PUBLIC_SENTIMENT_IMPACT",
                    "Unintercepted trespasser photographed avian/bat strikes and published media online.");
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
                    emitted.Add(new EventEnvelope(
                        EventId: $"sec-graf-sent-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.WEATHER_SITE,
                        TargetEntityId: targetId,
                        EventType: "INTERNAL_PUBLIC_SENTIMENT_DELTA",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                        AlarmCode: null,
                        Summary: "Graffiti defacement (-5 public sentiment).",
                        Metadata: new Dictionary<string, string> { ["delta"] = "-5.0" }));
                    EmitFinancialLoss(emitted, tick, targetId, cleanupUsd, "DEFACEMENT_GRAFFITI");
                    EmitOperationalSecurityEvent(emitted, tick, targetId, "SEC-309", AlarmSeverity.WARNING,
                        "SECURITY_DEFACEMENT_GRAFFITI",
                        $"Unaddressed trespass resulted in graffiti defacement (${cleanupUsd:N0} remediation cost).");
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
                    EmitOperationalSecurityEvent(emitted, tick, targetId, "SEC-429", AlarmSeverity.CRITICAL,
                        "SECURITY_THEFT_LOSS",
                        $"Copper and equipment theft (${lossUsd:N0} loss). Grounding/feeder cabling cut.");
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
                    EmitOperationalSecurityEvent(emitted, tick, targetId, "SEC-429", AlarmSeverity.CRITICAL,
                        "SECURITY_VANDALISM_DAMAGE",
                        $"Vandalism damage (${lossUsd:N0} loss). Control enclosure damaged; breaker automatically opened to isolate unit.");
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
                        EmitSensorSecurityEvent(emitted, tick, "ADM-001", WeatherSensorIds.Adm1OtIds, "CYB-401", AlarmSeverity.CRITICAL,
                            "OT_CYBER_SABOTAGE_INTRUSION",
                            $"{targetId}: OT-IDS detected unauthorized lateral OT sabotage command from field device targeting {targetId}.");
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
                EmitOperationalSecurityEvent(emitted, tick, targetId, "SEC-901", AlarmSeverity.EMERGENCY,
                    "SECURITY_INTRUDER_INJURY_EMERGENCY",
                    $"{targetId}: Life-safety emergency: trespasser fall/electrocution injury on {targetId}. Asset locked out.");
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
                    EmitOperationalSecurityEvent(emitted, tick, targetId, "SEC-901", AlarmSeverity.EMERGENCY,
                        "SECURITY_ARSON_EMERGENCY",
                        $"{targetId}: Arson fire detected at {targetId}.");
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
                EmitOperationalSecurityEvent(emitted, tick, inc.ZoneId, "SEC-902", AlarmSeverity.EMERGENCY,
                    "SECURITY_ARMED_ASSAULT_LOCKDOWN",
                    $"{inc.ZoneId}: Armed intruder on site. Facility shelter-in-place order active for all field crews.");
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
        !map.TryGetValue(sensorId, out var hr)
        || (!hr.HardwareFaultActive && !hr.SoftGlitchActive && hr.RebootTicksRemaining == 0);

    private static void EmitSensorSecurityEvent(
        List<EventEnvelope> emitted,
        long tick,
        string hostEntityId,
        string sensorId,
        string alarmCode,
        AlarmSeverity severity,
        string eventType,
        string summary)
    {
        emitted.Add(new EventEnvelope(
            EventId: $"sec-{sensorId}-{alarmCode.ToLowerInvariant()}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WEATHER_SITE,
            TargetEntityId: hostEntityId,
            EventType: eventType,
            Severity: severity,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: alarmCode,
            Summary: summary,
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"Site Security PIDS/PACS ({sensorId})",
                ["sensorId"] = sensorId
            }));
    }

    private static void EmitOperationalSecurityEvent(
        List<EventEnvelope> emitted,
        long tick,
        string targetEntityId,
        string alarmCode,
        AlarmSeverity severity,
        string eventType,
        string summary)
    {
        emitted.Add(new EventEnvelope(
            EventId: $"sec-op-{alarmCode.ToLowerInvariant()}-t{tick}-{emitted.Count}",
            Tick: tick,
            SourceEngine: EngineId.WEATHER_SITE,
            TargetEntityId: targetEntityId,
            EventType: eventType,
            Severity: severity,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: alarmCode,
            Summary: summary,
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Site Security Operations & Emergency Dispatch"
            }));
    }

    private static void EmitFinancialLoss(List<EventEnvelope> emitted, long tick, string targetId, double lossUsd, string cause)
    {
        emitted.Add(new EventEnvelope(
            EventId: $"sec-loss-{cause.ToLowerInvariant()}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WEATHER_SITE,
            TargetEntityId: targetId,
            EventType: "SECURITY_FINANCIAL_LOSS",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: $"Security incident financial loss (${lossUsd:N0}) from {cause}.",
            Metadata: new Dictionary<string, string>
            {
                ["costUsd"] = lossUsd.ToString(CultureInfo.InvariantCulture),
                ["cause"] = cause
            }));
    }

    private static void EmitTargetImpact(List<EventEnvelope> emitted, long tick, string targetId, string impactKind, string zoneId)
    {
        emitted.Add(new EventEnvelope(
            EventId: $"sec-impact-{impactKind.ToLowerInvariant()}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WEATHER_SITE,
            TargetEntityId: targetId,
            EventType: "INTERNAL_SECURITY_TARGET_IMPACT",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: $"Security impact ({impactKind}) on {targetId}.",
            Metadata: new Dictionary<string, string>
            {
                ["impactKind"] = impactKind,
                ["zoneId"] = zoneId
            }));
    }
}
