using System.Globalization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.WorkFleetEmergency;

public sealed partial class WorkFleetEmergencyEngine
{
    private static bool HasQualifyingEmergency(
        WorkOrderRecord wo,
        SimulationWorldState world,
        TurbineUnitState? targetTurbine,
        ElectricalAssetState? targetElec,
        List<WorkOrderRecord> orders)
    {
        bool anyTurbineFire = targetTurbine?.NacelleFireActive == true
            || (targetTurbine is null && world.TurbineFleet.Turbines.Any(static t => t.NacelleFireActive));
        bool anyElecFire = targetElec?.FireActive == true
            || (targetElec is null && (world.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>()).Any(static a => a.FireActive));
        bool anyCatastrophic = targetTurbine?.CatastrophicFailure == true || targetElec?.Faulted == true;
        bool activeRescueNeeded = world.WorkEmergency.InjuredCrewCount > 0
            || orders.Any(o =>
                o.WorkOrderId != wo.WorkOrderId
                && o.WorkType == WorkOrderType.EMERGENCY_RESCUE_RESPONSE
                && o.Status == WorkOrderStatus.IN_PROGRESS
                && string.Equals(o.TargetEntityId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase));
        bool activeWildfire = world.WeatherSite.ActiveWildfireFront;
        bool extremeFlood = world.WeatherSite.PrecipitationMmph >= 18.0
            && wo.TargetEntityId is "CLV-001" or "ROD-001" or "GAT-001";

        var siteSec = world.WeatherSite.SafeSiteSecurity;
        var subTel = world.PlantBessGrid.SafeSubstationTelemetry;
        bool anyUnresolvedSecurity = siteSec.ShelterInPlaceActive
            || siteSec.ActiveIncidents.Any(static i => i.Unresolved);
        bool anyPendingForensics = siteSec.ActiveIncidents.Any(static i => i.ForensicEvidencePending);
        bool anySecurityRequiresEms = siteSec.ActiveIncidents.Any(static i => i.Unresolved && i.RequiresEms);
        bool anySecurityRequiresFire = siteSec.ActiveIncidents.Any(static i => i.Unresolved && i.RequiresFire);
        bool anyForcedOrTamperPacs = world.TurbineFleet.Turbines.Any(static t =>
                t.SafeSecurityPacs.SecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER)
            || subTel.SubstationSecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER
            || subTel.BessSecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER
            || subTel.SubstationThermalCamStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER
            || subTel.BessThermalCamStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER
            || subTel.SubstationOtIdsStatus is SecuritySensorStatus.MOTION_ALERT or SecuritySensorStatus.TAMPER
            || subTel.BessOtIdsStatus is SecuritySensorStatus.MOTION_ALERT or SecuritySensorStatus.TAMPER;

        // Note: benign single-zone wind/wildlife perimeter nuisances (ActiveNuisanceTicksRemaining > 0 with NO real incident)
        // intentionally do NOT qualify for Police dispatch — preserving municipal false-dispatch stakes!
        bool policeQualifies = anyTurbineFire
            || anyElecFire
            || activeRescueNeeded
            || anyUnresolvedSecurity
            || anyForcedOrTamperPacs
            || (wo.EmergencyRole == EmergencyUnitRole.POLICE_INVESTIGATIVE && anyPendingForensics);

        bool bessOffGasActive = world.PlantBessGrid.BessOffGasDetected
            && (targetElec is null || string.Equals(targetElec.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));

        return wo.EmergencyAgency switch
        {
            EmergencyAgencyType.FIRE => anyTurbineFire || anyElecFire || bessOffGasActive || activeWildfire || anySecurityRequiresFire || (targetTurbine?.SafeTelemetry.SmokeDetected == true),
            EmergencyAgencyType.EMS => anyTurbineFire || anyElecFire || anyCatastrophic || activeRescueNeeded || anySecurityRequiresEms,
            EmergencyAgencyType.SAR => anyTurbineFire || anyCatastrophic || activeWildfire || activeRescueNeeded || extremeFlood || anySecurityRequiresEms,
            EmergencyAgencyType.POLICE => policeQualifies,
            _ => true
        };
    }

    private static void EmitAuthorizedCrewPacsAndObservations(
        WorkOrderRecord wo,
        long tick,
        WeatherSiteState weather,
        List<EventEnvelope> emitted,
        bool isExit,
        double crewFatiguePct,
        double fatigueRoll01)
    {
        bool fatiguedDoorHeldOpen = isExit && crewFatiguePct <= 35.0 && fatigueRoll01 < 0.28;
        string crewName = wo.AssignedCrewName ?? "Plant Field Crew";

        emitted.Add(new EventEnvelope(
            EventId: $"crew-pacs-{(isExit ? "exit" : "entry")}-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: "CREW_PACS_ACCESS",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: $"{crewName} PACS {(isExit ? "exit" : "entry")} at {wo.TargetEntityId}.",
            Metadata: new Dictionary<string, string>
            {
                ["phase"] = isExit ? "EXIT" : "ENTRY",
                ["doorHeldOpen"] = fatiguedDoorHeldOpen ? "true" : "false",
                ["crewName"] = crewName
            }));

        // Non-Sensor Operational Event: Authorized crew badge/gate access log (never silenciable)
        emitted.Add(new EventEnvelope(
            EventId: $"sec-crew-{(isExit ? "out" : "in")}-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: isExit ? "AUTHORIZED_CREW_PACS_EXIT" : "AUTHORIZED_CREW_PACS_ENTRY",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: isExit ? "SEC-102" : "SEC-101",
            Summary: isExit
                ? $"[{wo.TargetEntityId}] Authorized PACS badge exit logged for {crewName} ({wo.WorkOrderId})."
                : $"[{wo.TargetEntityId}] Authorized PACS badge access granted for {crewName} ({wo.WorkOrderId}).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Site PACS Access Audit Log (Authorized Crew)"
            }));

        // Qualitative Non-Sensor Operational Event: Field Personnel Security Observation (SEC-210)
        if (!isExit && !IsSecurityDispatchTemplate(wo.TemplateId) && !IsWeatherBureauForecastTemplate(wo.TemplateId))
        {
            var siteSec = weather.SafeSiteSecurity;
            var matchingInc = siteSec.ActiveIncidents.FirstOrDefault(i =>
                (i.Unresolved || i.ForensicEvidencePending)
                && (string.Equals(i.ZoneId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase)
                    || string.Equals(i.TargetEntityId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase)));
            if (matchingInc is not null)
            {
                string detail = matchingInc.TunnelingAttempt
                    ? "disturbed soil and excavation beneath the perimeter fence footing"
                    : (matchingInc.Stage == SecurityIncidentStage.PROTEST
                        ? "unauthorized demonstrators gathered along the entry roadway"
                        : "fresh wire-cutter marks, pry tooling scratches, and boot prints heading into the array");
                emitted.Add(new EventEnvelope(
                    EventId: $"sec-obs-{wo.WorkOrderId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: wo.TargetEntityId,
                    EventType: "FIELD_PERSONNEL_SECURITY_OBSERVATION",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SEC-210",
                    Summary: $"{wo.TargetEntityId}: Field crew security report ({crewName}): observed {detail}.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Field Crew Visual Observation ({crewName})"
                    }));
            }
        }
    }

    private static bool IsSecurityDispatchTemplate(string? templateId) =>
        CrewExperiencePolicy.IsAnySecurityDispatchTemplate(templateId);

    private static bool IsWeatherBureauForecastTemplate(string? templateId) =>
        string.Equals(templateId, "pw-nws-weather-forecast-briefing", StringComparison.OrdinalIgnoreCase);

    private static bool IsNonRecallableSecurityOrder(string? templateId) =>
        CrewExperiencePolicy.IsSecuritySentryTemplate(templateId);

    private static void ExecuteSecurityDispatchCompletion(
        WorkOrderRecord wo,
        SimulationWorldState world,
        EngineTickInput input,
        List<EventEnvelope> emitted)
    {
        string crewName = wo.AssignedCrewName ?? "Plant Field Crew";
        string loc = wo.TargetEntityId;
        var siteSec = world.WeatherSite.SafeSiteSecurity;
        var subTel = world.PlantBessGrid.SafeSubstationTelemetry;
        var targetTurbine = world.TurbineFleet.Turbines.FirstOrDefault(t => string.Equals(t.TurbineId, loc, StringComparison.OrdinalIgnoreCase));

        var matchingInc = siteSec.ActiveIncidents.FirstOrDefault(i =>
            (i.Unresolved || i.ForensicEvidencePending)
            && (string.Equals(i.ZoneId, loc, StringComparison.OrdinalIgnoreCase)
                || string.Equals(i.TargetEntityId, loc, StringComparison.OrdinalIgnoreCase)));

        bool physicalTamperDetected = (targetTurbine is not null
                && targetTurbine.SafeSecurityPacs.SecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER or SecuritySensorStatus.DOOR_HELD_OPEN)
            || (string.Equals(loc, "SUB-001", StringComparison.OrdinalIgnoreCase)
                && (subTel.SubstationSecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER or SecuritySensorStatus.DOOR_HELD_OPEN
                    || subTel.SubstationOtIdsStatus is SecuritySensorStatus.MOTION_ALERT or SecuritySensorStatus.TAMPER))
            || (string.Equals(loc, "BES-001", StringComparison.OrdinalIgnoreCase)
                && (subTel.BessSecurityStatus is SecuritySensorStatus.DOOR_FORCED or SecuritySensorStatus.TAMPER or SecuritySensorStatus.DOOR_HELD_OPEN
                    || subTel.BessOtIdsStatus is SecuritySensorStatus.MOTION_ALERT or SecuritySensorStatus.TAMPER));

        // Rule 4: Armed intruder encounter -> immediate CRITICAL SCADA alarm + Facility Security Lockdown until Police clear!
        bool armedEncounter = matchingInc is not null
            && matchingInc.Unresolved
            && (matchingInc.ResolvedOutcome == SecurityIncidentOutcome.ARMED_ASSAULT
                || matchingInc.ShelterInPlaceActive
                || (matchingInc.ResolvedOutcome == SecurityIncidentOutcome.NONE
                    && input.Rng.DeriveSubstream($"sec-armed-{wo.WorkOrderId}").NextUnitDouble() < 0.08));

        if (armedEncounter)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"sec-worker-armed-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: loc,
                EventType: "SECURITY_ARMED_INTRUDER_LOCKDOWN",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SEC-902",
                Summary: $"{loc}: Facility Security Lockdown activated. {crewName} identified armed intruder at {loc}.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Field Crew Emergency Security Report ({crewName})",
                    ["workOrderId"] = wo.WorkOrderId
                }));

            emitted.Add(new EventEnvelope(
                EventId: $"int-armed-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: loc,
                EventType: "INTERNAL_WORKER_ARMED_INTRUDER",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: $"Worker encountered armed intruder at {loc}."));
            return;
        }

        // Job 1: Patrol / Survey Location
        if (CrewExperiencePolicy.IsSecurityPatrolTemplate(wo.TemplateId))
        {
            if (matchingInc is not null || physicalTamperDetected)
            {
                string detail = matchingInc is not null
                    ? (matchingInc.Unresolved
                        ? $"Confirmed intruder activity ({matchingInc.Stage}) and tampered barrier/controls at {loc}."
                        : $"Signs of recent tampering/damage ({matchingInc.ResolvedOutcome}); fences/locks disturbed.")
                    : $"Unlatched or tampered physical enclosure/door contacts at {loc}.";

                emitted.Add(new EventEnvelope(
                    EventId: $"sec-patrol-find-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: loc,
                    EventType: "FIELD_PERSONNEL_SECURITY_OBSERVATION",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SEC-210",
                    Summary: $"{loc}: Security patrol report ({crewName}): {detail}",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Security Patrol & Tamper Survey ({crewName})",
                        ["workOrderId"] = wo.WorkOrderId
                    }));
            }
            else
            {
                emitted.Add(new EventEnvelope(
                    EventId: $"sec-patrol-clear-{wo.WorkOrderId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                    TargetEntityId: loc,
                    EventType: "SECURITY_PATROL_ALL_CLEAR",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SEC-104",
                    Summary: $"{loc}: Security patrol all clear ({crewName}). Zero signs of intruders or tampering.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Security Patrol & Tamper Survey ({crewName})",
                        ["workOrderId"] = wo.WorkOrderId
                    }));
            }
            return;
        }

        // Job 2: Maintain Location Sentry (3 Hours — Non-Recallable)
        if (CrewExperiencePolicy.IsSecuritySentryTemplate(wo.TemplateId))
        {
            bool isExtSecurity = CrewExperiencePolicy.IsSecurityContractor(wo.AssignedCrewId)
                || string.Equals(wo.TemplateId, "ec-security-sentry", StringComparison.OrdinalIgnoreCase);
            string cooldownClause = isExtSecurity
                ? "Contractor entering 30-minute shift turnaround."
                : "Crew entering 90-minute recovery.";
            emitted.Add(new EventEnvelope(
                EventId: $"sec-sentry-done-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: loc,
                EventType: "SECURITY_SENTRY_COMPLETED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "SEC-104",
                Summary: $"{loc}: 3-hour security sentry complete ({crewName}). {cooldownClause}",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Site Security Sentry Watch ({crewName})",
                    ["workOrderId"] = wo.WorkOrderId
                }));
            return;
        }

        // Job 3: Security Sensor Test & Physical Inspection
        if (CrewExperiencePolicy.IsSecurityTestInspectionTemplate(wo.TemplateId))
        {
            bool isOffshore = world.WeatherSite.SiteAccessMode == SiteAccessMode.OFFSHORE;
            var hostSecuritySensors = new List<SensorHealthRecord>();

            if (world.WeatherSite.SensorHealth is not null)
            {
                hostSecuritySensors.AddRange(world.WeatherSite.SensorHealth.Where(s =>
                    string.Equals(s.Category, "Security", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(s.HostEntityId, loc, StringComparison.OrdinalIgnoreCase)));
            }
            if (world.PlantBessGrid.SensorHealth is not null)
            {
                hostSecuritySensors.AddRange(world.PlantBessGrid.SensorHealth.Where(s =>
                    string.Equals(s.Category, "Security", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(s.HostEntityId, loc, StringComparison.OrdinalIgnoreCase)));
            }
            if (targetTurbine?.Sensors is not null)
            {
                hostSecuritySensors.AddRange(targetTurbine.Sensors.Where(s =>
                    string.Equals(s.Category, "Security", StringComparison.OrdinalIgnoreCase)
                    && string.Equals(s.HostEntityId, loc, StringComparison.OrdinalIgnoreCase)));
            }

            int testedPass = 0;
            var failedSensors = new List<string>();
            int bypassedCount = 0;

            foreach (var sensor in hostSecuritySensors)
            {
                bool bypassedOffshore = isOffshore
                    && (sensor.SensorId.StartsWith("FNC-", StringComparison.OrdinalIgnoreCase)
                        || sensor.SensorId.StartsWith("GAT-", StringComparison.OrdinalIgnoreCase));
                if (bypassedOffshore)
                {
                    bypassedCount++;
                    continue;
                }

                bool faulted = sensor.HardwareFaultActive || sensor.SoftGlitchActive || sensor.RebootTicksRemaining > 0 || sensor.HealthPct <= 0.0;
                if (faulted)
                {
                    failedSensors.Add(sensor.SensorId);
                    continue;
                }

                // Purposefully trigger the real OEM SCADA alarm for each functioning security sensor in the group!
                var oemAlerts = SensorOemAlertCatalog.GetPredefinedAlertsForSensor(sensor.SensorId);
                var primaryOem = oemAlerts.FirstOrDefault();
                if (primaryOem is not null)
                {
                    emitted.Add(new EventEnvelope(
                        EventId: $"sec-test-{sensor.SensorId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                        TargetEntityId: loc,
                        EventType: "SECURITY_SENSOR_LIVE_TEST_TRIGGERED",
                        Severity: primaryOem.Severity,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: primaryOem.AlarmCode,
                        Summary: $"{loc}: [TEST] Live security sensor test triggered {sensor.DisplayName} ({sensor.SensorId}). Verified SCADA alarm {primaryOem.AlarmCode}.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = $"Security Test & Inspection ({crewName})",
                            ["sensorId"] = sensor.SensorId,
                            ["isSecurityTest"] = "true",
                            ["workOrderId"] = wo.WorkOrderId
                        }));
                    testedPass++;
                }
            }

            bool anyIssue = failedSensors.Count > 0 || physicalTamperDetected || matchingInc is not null;
            string sensorClause = hostSecuritySensors.Count == 0
                ? "No electronic security sensors installed at this location; physical locks, doors, and perimeter hardware inspected."
                : (failedSensors.Count > 0
                    ? $"Tested {testedPass} sensor(s) OK. Failed/unresponsive: {string.Join(", ", failedSensors)}."
                    : $"All {testedPass} installed security sensor(s) triggered live [TEST] SCADA alarms and verified functional{(bypassedCount > 0 ? $" ({bypassedCount} offshore-bypassed)" : string.Empty)}.");
            string physicalClause = (physicalTamperDetected || matchingInc is not null)
                ? " Physical inspection found signs of tampering, damage, or intruder activity."
                : " Physical locks, doors, hatches, controls, and fences intact.";

            emitted.Add(new EventEnvelope(
                EventId: $"sec-test-rpt-{wo.WorkOrderId}-t{input.Tick}",
                Tick: input.Tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: loc,
                EventType: "SECURITY_TEST_INSPECTION_REPORT",
                Severity: anyIssue ? AlarmSeverity.WARNING : AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: anyIssue ? "SEC-210" : "SEC-105",
                Summary: $"{loc}: Security test and inspection report ({crewName}): {sensorClause}{physicalClause}",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Security Test & Inspection Report ({crewName})",
                    ["workOrderId"] = wo.WorkOrderId,
                    ["testedPassCount"] = testedPass.ToString(CultureInfo.InvariantCulture),
                    ["failedSensorCount"] = failedSensors.Count.ToString(CultureInfo.InvariantCulture)
                }));
        }
    }

    private static void HandleFalseEmergencyDispatch(
        WorkOrderRecord wo,
        long tick,
        int currentDay,
        List<int> falseDispatchDays,
        List<EventEnvelope> emitted,
        ref AuthorityFineNotice? pendingFine)
    {
        falseDispatchDays.RemoveAll(d => d < currentDay - FalseDispatchRollingWindowDays);
        falseDispatchDays.Add(currentDay);
        int offenseCount = falseDispatchDays.Count;
        string agencyLabel = wo.AssignedCrewName ?? wo.EmergencyAgency.ToString();

        if (offenseCount == 1)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"auth-warn-{wo.WorkOrderId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: wo.TargetEntityId,
                EventType: "AUTHORITY_FALSE_DISPATCH_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "AUTH-201",
                Summary: $"{wo.TargetEntityId}: Local authorities warning: {agencyLabel} found no qualifying emergency. First unfounded dispatch carries $0 fee; repeat unfounded dispatches within 30 days incur municipal fines.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "County Emergency Dispatch & Municipal Authorities",
                    ["offenseCount30d"] = "1"
                }));
            return;
        }

        double fineUsd = 25_000.0 * (offenseCount - 1);
        string msg =
            $"Local authorities have levied a serious municipal fine of ${fineUsd:N0} against WindPark Operations.\n\n" +
            $"Your unfounded emergency dispatch of {agencyLabel} to '{wo.TargetEntityId}' (offense #{offenseCount} within 30 days) diverted public emergency resources with no qualifying emergency present.\n\n" +
            $"The ${fineUsd:N0} penalty has been deducted immediately from plant operating funds. Further false dispatches will incur escalating fines.";

        pendingFine = new AuthorityFineNotice(
            NoticeId: $"fine-{tick}-{offenseCount}",
            Tick: tick,
            DayNumber: currentDay,
            AgencyName: agencyLabel,
            DispatchedLocationId: wo.TargetEntityId,
            OffenseNumberIn30Days: offenseCount,
            FineAmountUsd: fineUsd,
            Message: msg);

        emitted.Add(new EventEnvelope(
            EventId: $"auth-fine-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: "AUTHORITY_FALSE_DISPATCH_FINE",
            Severity: AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "AUTH-401",
            Summary: $"{wo.TargetEntityId}: Municipal fine levied (${fineUsd:N0}). Unfounded dispatch of {agencyLabel} (offense #{offenseCount} in 30 days).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "County Municipal Emergency Authority",
                ["costUsd"] = fineUsd.ToString(CultureInfo.InvariantCulture),
                ["offenseCount30d"] = offenseCount.ToString(CultureInfo.InvariantCulture),
                ["workOrderId"] = wo.WorkOrderId,
                ["crewId"] = wo.AssignedCrewId ?? string.Empty
            }));
    }

    private static void HandleOshaProceduralLotoViolation(
        WorkOrderRecord wo,
        long tick,
        int currentDay,
        List<int> oshaViolationDays,
        List<EventEnvelope> emitted,
        ref AuthorityFineNotice? pendingFine)
    {
        oshaViolationDays.RemoveAll(d => d < currentDay - FalseDispatchRollingWindowDays);
        oshaViolationDays.Add(currentDay);
        int offenseCount = oshaViolationDays.Count;
        double fineUsd = DispatchPricingPolicy.ComputeOshaProceduralFineUsd(offenseCount);
        string crewLabel = wo.AssignedCrewName ?? "Field Maintenance Crew";

        string msg =
            $"OSHA Field Safety Compliance has issued a procedural LOTO citation of ${fineUsd:N0} against WindPark Operations (offense #{offenseCount} within 30 days).\n\n" +
            $"Lockout/Tagout at '{wo.TargetEntityId}' was removed while {crewLabel} had exited the work zone but was still demobilizing tools and personnel on the pad ({wo.WorkOrderId}).\n\n" +
            $"No crew injury and no equipment damage occurred, and the completed repair remains intact. Wait until the work order shows RETURNING (En Route to Maintenance Bay) before removing LOTO. Repeat procedural violations within 30 days escalate up to $50,000.";

        pendingFine = new AuthorityFineNotice(
            NoticeId: $"osha-loto-{tick}-{offenseCount}",
            Tick: tick,
            DayNumber: currentDay,
            AgencyName: "OSHA Field Safety Compliance",
            DispatchedLocationId: wo.TargetEntityId,
            OffenseNumberIn30Days: offenseCount,
            FineAmountUsd: fineUsd,
            Message: msg);

        emitted.Add(new EventEnvelope(
            EventId: $"osha-loto-proc-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: wo.TargetEntityId,
            EventType: "OSHA_LOTO_PROCEDURAL_VIOLATION",
            Severity: AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "LOTO-401",
            Summary: $"{wo.TargetEntityId}: OSHA procedural LOTO violation (${fineUsd:N0}, offense #{offenseCount} in 30d). LOTO removed during crew demobilization (no injury, no equipment damage).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "OSHA Field Safety Compliance Audit",
                ["workOrderId"] = wo.WorkOrderId,
                ["costUsd"] = fineUsd.ToString(CultureInfo.InvariantCulture),
                ["offenseCount30d"] = offenseCount.ToString(CultureInfo.InvariantCulture),
                ["injuryOccurred"] = "false",
                ["equipmentDamaged"] = "false"
            }));
    }

    private static ElectricalAssetState? ResolveElectricalAssetForTarget(
        IReadOnlyList<ElectricalAssetState> electricalAssets,
        string? targetId)
    {
        if (string.IsNullOrWhiteSpace(targetId)) return null;
        string normalized = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(targetId);
        return electricalAssets.FirstOrDefault(a => string.Equals(a.AssetId, normalized, StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsLocationLotoReady(
        WorkOrderRecord wo,
        TurbineUnitState? targetTurbine,
        ElectricalAssetState? targetElec,
        PlantBessGridState? plantBessGrid = null)
    {
        if (!wo.RequiresLoto || wo.LotoScope == LotoScope.NONE)
        {
            return true;
        }

        if (wo.LotoScope == LotoScope.ELECTRICAL_ASSET)
        {
            bool lotoOk = targetElec is not null && targetElec.LotoLocked && !targetElec.BreakerClosed;
            if (!lotoOk) return false;

            if (plantBessGrid is not null && ElectricalAssetTargetNormalizer.IsBessPowerTarget(wo.TargetEntityId))
            {
                var besAux = plantBessGrid.ElectricalAssets?.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-AUX", StringComparison.OrdinalIgnoreCase));
                if (besAux is not null && (!besAux.LotoLocked || besAux.BreakerClosed))
                {
                    return false;
                }
            }

            if (plantBessGrid is not null && string.Equals(wo.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
            {
                var bes001 = plantBessGrid.ElectricalAssets?.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
                bool isFireLocked = plantBessGrid.BessFireDamageActive
                    || bes001?.Faulted == true
                    || bes001?.EmergencyLockout == true;
                if (isFireLocked)
                {
                    // Fire-damaged or fault-locked BESS cannot discharge to 45% SoC; allow overhaul under Electrical LOTO.
                    return true;
                }

                var racks = plantBessGrid.SafeSubstationTelemetry.SafeRacks;
                if (wo.TargetEntityId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase))
                {
                    var rack = racks.FirstOrDefault(r => string.Equals(r.RackId, wo.TargetEntityId, StringComparison.OrdinalIgnoreCase));
                    return rack is null || rack.RackSocPct <= BessRackTelemetry.ConstructionMaxSocPct + 0.01;
                }
                return racks.All(static r => r.RackSocPct <= BessRackTelemetry.ConstructionMaxSocPct + 0.01);
            }

            return true;
        }

        return targetTurbine is not null && IsTurbineReadyForLotoCrew(targetTurbine);
    }

    private static void EmitCrewLotoRequestWarning(
        List<EventEnvelope> emitted,
        long tick,
        string workOrderId,
        string targetId,
        WorkOrderType workType,
        WorkOrderSubsystem subsystem,
        LotoScope scope)
    {
        string scopeLabel = scope == LotoScope.ELECTRICAL_ASSET
            ? "Electrical LOTO isolation"
            : "turbine Park & LOTO isolation";

        emitted.Add(new EventEnvelope(
            EventId: $"loto-req-{workOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: targetId,
            EventType: "CREW_LOTO_REQUESTED",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "LOTO-200",
            Summary: $"{targetId}: Crew holding for isolation ({workType}, {subsystem}). Awaiting {scopeLabel} clearance.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"Field Maintenance Crew Radio Request ({workOrderId})",
                ["workOrderId"] = workOrderId,
                ["targetSubsystem"] = subsystem.ToString(),
                ["lotoScope"] = scope.ToString()
            }));
    }

    private sealed record LotoBreachScenario(
        string AlarmCode,
        string SensorSource,
        string Summary,
        double FineUsd,
        double RescueCostUsd,
        bool CauseFire = false,
        bool CatastrophicFailure = false,
        bool SealDestroyed = false,
        bool GroundFault = false,
        bool LpsDestroyed = false,
        bool HarnessRescue = false);

    private static LotoBreachScenario BuildLotoBreachScenario(WorkOrderRecord wo)
    {
        if (wo.LotoScope == LotoScope.ELECTRICAL_ASSET)
        {
            if (string.Equals(wo.TargetEntityId, "BES-001", StringComparison.OrdinalIgnoreCase)
                || wo.TargetSubsystem == WorkOrderSubsystem.BESS_PCS)
            {
                return new(
                    AlarmCode: "FIRE-904",
                    SensorSource: "BESS Rack Thermal Runaway & Fire Alarm (BES-001)",
                    Summary: $"{wo.TargetEntityId}: Electrical LOTO breach at BESS yard. Re-energizing 1500 V DC racks during maintenance caused lithium thermal-runaway fire and technician injury. Fire and EMS dispatched. OSHA fine: $130,000. Rescue: $30,000.",
                    FineUsd: 130_000.0,
                    RescueCostUsd: 30_000.0,
                    CauseFire: true,
                    CatastrophicFailure: true);
            }

            if (string.Equals(wo.TargetEntityId, "SUB-001", StringComparison.OrdinalIgnoreCase))
            {
                return new(
                    AlarmCode: "EMS-910",
                    SensorSource: "138 kV Main Substation Arc-Flash Relay (SUB-001)",
                    Summary: $"{wo.TargetEntityId}: Electrical LOTO breach at 138 kV switchyard. Closing disconnect during HV busbar work caused arc-flash blast, electrocution injury, and transformer fire. Fire and EMS dispatched. OSHA fine: $150,000. Rescue: $32,000.",
                    FineUsd: 150_000.0,
                    RescueCostUsd: 32_000.0,
                    CauseFire: true,
                    CatastrophicFailure: true);
            }

            return new(
                AlarmCode: "EMS-911",
                SensorSource: $"34.5 kV Collector Feeder Protection Relay ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: Electrical LOTO breach on 34.5 kV feeder. Energizing MV line during splice work caused electrocution injury and feeder fault. EMS and Fire dispatched. OSHA fine: $125,000. Rescue: $26,000.",
                FineUsd: 125_000.0,
                RescueCostUsd: 26_000.0,
                CatastrophicFailure: true,
                GroundFault: true);
        }

        return wo.TargetSubsystem switch
        {
            WorkOrderSubsystem.DRIVETRAIN_GEARBOX => new(
                AlarmCode: "FIRE-903",
                SensorSource: $"Nacelle Fire & EMS Emergency Beacon ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during gearbox service. Lubricant ignited with oil sump open; nacelle fire active and technician injured. Fire and High-Angle EMS dispatched. OSHA fine: $95,000. Rescue: $24,000.",
                FineUsd: 95_000.0,
                RescueCostUsd: 24_000.0,
                CauseFire: true,
                CatastrophicFailure: true,
                HarnessRescue: true),

            WorkOrderSubsystem.CONVERTER_ELECTRICAL => new(
                AlarmCode: "EMS-903",
                SensorSource: $"Switchgear Arc-Flash Relay & EMS Dispatch ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during electrical work. Re-energizing switchgear with panels open caused arc-flash explosion, technician injury, and converter fire. EMS and Fire dispatched. OSHA fine: $120,000. Rescue: $28,000.",
                FineUsd: 120_000.0,
                RescueCostUsd: 28_000.0,
                CauseFire: true,
                CatastrophicFailure: true,
                GroundFault: true),

            WorkOrderSubsystem.ROTOR_BLADES_PITCH => new(
                AlarmCode: "EMS-902",
                SensorSource: $"Hub Emergency Stop Pull-Cord & Rescue Command ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during rotor/pitch work. Pitch hydraulics and rotor unlocked while technician occupied hub; crush injury and actuator rupture. High-Angle Rescue and EMS dispatched. OSHA fine: $110,000. Rescue: $26,000.",
                FineUsd: 110_000.0,
                RescueCostUsd: 26_000.0,
                CatastrophicFailure: true,
                HarnessRescue: true),

            WorkOrderSubsystem.BRAKING_SPEED => new(
                AlarmCode: "EMS-904",
                SensorSource: $"Nacelle Trauma Alert & EMS Dispatch ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during brake service. High-speed shaft rotated with guards removed; technician trauma and shattered brake disc. EMS and Technical Rescue dispatched. OSHA fine: $105,000. Rescue: $22,000.",
                FineUsd: 105_000.0,
                RescueCostUsd: 22_000.0,
                CatastrophicFailure: true,
                HarnessRescue: true),

            WorkOrderSubsystem.GENERATOR_STATOR => new(
                AlarmCode: "EMS-906",
                SensorSource: $"Generator Thermal/Arc Sensor & EMS Dispatch ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during generator work. Generator energized with stator hatches open; winding flashover ignited fire and injured technician. Fire and EMS dispatched. OSHA fine: $100,000. Rescue: $25,000.",
                FineUsd: 100_000.0,
                RescueCostUsd: 25_000.0,
                CauseFire: true,
                CatastrophicFailure: true),

            WorkOrderSubsystem.NACELLE_HOUSING_SEAL => new(
                AlarmCode: "EMS-907",
                SensorSource: $"Crew Man-Down Radio & High-Angle Rescue ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during nacelle roof sealing. Unexpected yaw/rotor motion left technician suspended on fall-arrest harness; roof hatch damaged. High-Angle Rope Rescue dispatched. OSHA fine: $75,000. Rescue: $20,000.",
                FineUsd: 75_000.0,
                RescueCostUsd: 20_000.0,
                SealDestroyed: true,
                HarnessRescue: true),

            WorkOrderSubsystem.CMS_ANCILLARY => new(
                AlarmCode: "EMS-908",
                SensorSource: $"Tower-Base Crew Emergency Call & EMS ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during grounds/CMS work. Rotor sweep struck crew beneath tower; technician injured and CMS/LPS sensors damaged. EMS dispatched. OSHA fine: $65,000. Rescue: $16,000.",
                FineUsd: 65_000.0,
                RescueCostUsd: 16_000.0,
                LpsDestroyed: true),

            _ => new(
                AlarmCode: "EMS-905",
                SensorSource: $"Nacelle Yaw-Deck Emergency Radio & Rescue ({wo.TargetEntityId})",
                Summary: $"{wo.TargetEntityId}: LOTO breach during nacelle/yaw work. Yaw drive engaged while crew occupied yaw ring; technician pinned and yaw pinion sheared. High-Angle Rescue and EMS dispatched. OSHA fine: $85,000. Rescue: $22,000.",
                FineUsd: 85_000.0,
                RescueCostUsd: 22_000.0,
                CatastrophicFailure: true,
                HarnessRescue: true)
        };
    }

    public static bool IsClearWeatherForRoutineInspection(WeatherSiteState weather) =>
        weather.PrecipitationMmph < 1.0 && weather.FreeStreamWindSpeedMps < 14.0;

    public static bool IsTurbineSafelyParked(TurbineUnitState turbine) =>
        turbine.TransitionPhase == TurbineTransitionPhase.NONE
        && (turbine.ParkedByOperator
            || turbine.LotoLocked
            || turbine.OperationalState is TurbineOperationalState.PITCH_TO_FEATHER or TurbineOperationalState.LOTO_MAINTENANCE);

    public static bool IsTurbineReadyForLotoCrew(TurbineUnitState turbine) =>
        turbine.LotoLocked
        && turbine.TransitionPhase == TurbineTransitionPhase.NONE
        && !turbine.BreakerClosed;

    public static bool HasOtherWarningOrCriticalSystemAlert(
        SimulationWorldState world,
        IReadOnlyList<EventEnvelope> incomingEvents)
    {
        if (world.WeatherSite.PrecipitationMmph >= 5.0 || world.WeatherSite.FreeStreamWindSpeedMps >= 14.0)
        {
            return true;
        }

        if (world.PlantBessGrid.PlantPosture is PlantPosture.EMERGENCY_PLANT_TRIP or PlantPosture.STORM_HIGH_WIND_SAFE_MODE)
        {
            return true;
        }

        foreach (var t in world.TurbineFleet.Turbines)
        {
            if (t.GroundFaultAlarm
                || t.CatastrophicFailure
                || t.NacelleFireActive
                || !t.PlcHeartbeatOk
                || t.NacelleMoistureAlert
                || t.OperationalState == TurbineOperationalState.FAULT_TRIP
                || t.SafeTelemetry.GearboxOilLevelPct <= 30.0)
            {
                return true;
            }
        }

        return incomingEvents.Any(static e =>
            e.Visibility == EventVisibility.PLAYER_SCADA
            && e.SourceEngine != EngineId.CHAOS_ENGINE
            && e.Severity >= AlarmSeverity.WARNING
            && !string.Equals(e.AlarmCode, "MAINT-205", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(e.AlarmCode, "LOTO-200", StringComparison.OrdinalIgnoreCase));
    }

    private enum SafetyInspectionAccessKind
    {
        OPEN_FIELD,
        PACS_BADGE_GATE,
        PACS_ENTRY_CODE
    }

    private sealed record SafetyInspectionZoneDef(
        string ZoneKey,
        string DisplayLabel,
        string LocationEntityId,
        int BaseTravelMin,
        SafetyInspectionAccessKind AccessKind);

    private static readonly SafetyInspectionZoneDef[] OnshoreSafetyInspectionZones =
    [
        new("MAIN_GATE", "Main Access Gate", "GAT-001", 3, SafetyInspectionAccessKind.PACS_BADGE_GATE),
        new("ADMIN_BUILDING", "Administrative Building", "ADM-001", 3, SafetyInspectionAccessKind.PACS_ENTRY_CODE),
        new("CENTRAL_SWITCHYARD", "Central Switchyard", "SUB-001", 4, SafetyInspectionAccessKind.PACS_BADGE_GATE),
        new("BESS_YARD", "BESS Yard", "BES-001", 3, SafetyInspectionAccessKind.PACS_BADGE_GATE),
        new("COLLECTOR_FEEDERS", "Collector Feeders", "FEEDERS", 5, SafetyInspectionAccessKind.OPEN_FIELD),
        new("WIND_TURBINE_FIELD", "Wind Turbine Field", "TURBINE-FIELD", 6, SafetyInspectionAccessKind.OPEN_FIELD),
        new("AUXILIARY_GATE", "Auxiliary Access Gate", "GAT-002", 5, SafetyInspectionAccessKind.PACS_BADGE_GATE)
    ];

    private static readonly SafetyInspectionZoneDef[] OffshoreSafetyInspectionZones =
    [
        new("MAIN_GATE", "Main Marine Pier & Access", "GAT-001", 3, SafetyInspectionAccessKind.PACS_BADGE_GATE),
        new("ADMIN_BUILDING", "Onshore Admin & Marine Control", "ADM-001", 3, SafetyInspectionAccessKind.PACS_ENTRY_CODE),
        new("BESS_YARD", "Onshore BESS & Cable Landing", "BES-001", 4, SafetyInspectionAccessKind.PACS_BADGE_GATE),
        new("AUXILIARY_GATE", "Auxiliary Helideck & Staging", "GAT-002", 4, SafetyInspectionAccessKind.PACS_BADGE_GATE),
        new("CENTRAL_SWITCHYARD", "Offshore Substation Platform", "SUB-001", 15, SafetyInspectionAccessKind.PACS_BADGE_GATE),
        new("COLLECTOR_FEEDERS", "Subsea Collector Feeders", "FEEDERS", 8, SafetyInspectionAccessKind.OPEN_FIELD),
        new("WIND_TURBINE_FIELD", "Offshore Wind Turbine Field", "TURBINE-FIELD", 10, SafetyInspectionAccessKind.OPEN_FIELD)
    ];

    private static bool IsPlantEmergencySafetyInspection(WorkOrderRecord wo) =>
        string.Equals(wo.TemplateId, "pw-plant-emergency-safety-inspection", StringComparison.OrdinalIgnoreCase);

    private static SafetyInspectionZoneDef[] GetSafetyInspectionZones(SiteAccessMode accessMode) =>
        accessMode == SiteAccessMode.OFFSHORE ? OffshoreSafetyInspectionZones : OnshoreSafetyInspectionZones;

    private static void EmitSafetyInspectionZonePacsEntry(
        WorkOrderRecord wo,
        SafetyInspectionZoneDef zone,
        long tick,
        List<EventEnvelope> emitted)
    {
        if (zone.AccessKind == SafetyInspectionAccessKind.OPEN_FIELD)
        {
            return;
        }

        string crewName = wo.AssignedCrewName ?? "Plant Field Crew";
        bool isEntryCode = zone.AccessKind == SafetyInspectionAccessKind.PACS_ENTRY_CODE;

        // Internal bus signal updates live PACS sensor status (ACCESS_GRANTED) across site/substation/BESS without cross-engine imports.
        emitted.Add(new EventEnvelope(
            EventId: $"crew-pacs-entry-{wo.WorkOrderId}-{zone.ZoneKey}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: zone.LocationEntityId,
            EventType: "CREW_PACS_ACCESS",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: $"{crewName} PACS entry at {zone.LocationEntityId} ({zone.DisplayLabel}).",
            Metadata: new Dictionary<string, string>
            {
                ["phase"] = "ENTRY",
                ["doorHeldOpen"] = "false",
                ["crewName"] = crewName,
                ["zoneKey"] = zone.ZoneKey
            }));

        // Non-Sensor Operational Event: Authorized crew per-location PACS arrival log (never silenciable).
        emitted.Add(new EventEnvelope(
            EventId: $"sec-crew-in-{wo.WorkOrderId}-{zone.ZoneKey}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: zone.LocationEntityId,
            EventType: "AUTHORIZED_CREW_PACS_ENTRY",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "SEC-101",
            Summary: isEntryCode
                ? $"[{zone.LocationEntityId}] Authorized PACS entry code accepted for {crewName} at {zone.DisplayLabel} ({wo.WorkOrderId})."
                : $"[{zone.LocationEntityId}] Authorized PACS badge access granted for {crewName} at {zone.DisplayLabel} ({wo.WorkOrderId}).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "Site PACS Access Audit Log (Authorized Crew)",
                ["workOrderId"] = wo.WorkOrderId,
                ["zoneKey"] = zone.ZoneKey,
                ["zoneLabel"] = zone.DisplayLabel,
                ["accessMethod"] = isEntryCode ? "ENTRY_CODE" : "BADGE"
            }));
    }

    private static void AdvancePlantSafetyInspectionOrder(
        List<WorkOrderRecord> orders,
        int orderIndex,
        List<CrewUnitState> roster,
        SimulationWorldState world,
        WeatherSiteState weather,
        long tick,
        int stepMinutes,
        bool debugForceCompleteAll,
        ISeededRng rng,
        List<EventEnvelope> emitted)
    {
        var wo = orders[orderIndex];
        var zones = GetSafetyInspectionZones(weather.SiteAccessMode);
        string crewName = wo.AssignedCrewName ?? "Plant Field Crew";

        // Initialize zone 0 if not yet set (e.g., direct IN_PROGRESS entry from save/test).
        if (string.IsNullOrWhiteSpace(wo.SafetyInspectionZoneLabel))
        {
            var z0 = zones[0];
            int initTravel = Math.Max(1, (int)Math.Round(z0.BaseTravelMin * Math.Clamp(weather.RoadTransitMultiplier, 0.75, 2.5)));
            wo = wo with
            {
                SafetyInspectionZoneIndex = 0,
                SafetyInspectionInTransit = true,
                SafetyInspectionZoneLabel = z0.DisplayLabel,
                SafetyInspectionZoneTicksRemaining = initTravel,
                StatusReasonCode = WorkOrderStatusReason.SAFETY_INSPECTION_TRAVELING,
                StatusReasonMetric = $"{z0.DisplayLabel} (1/{zones.Length})"
            };
            orders[orderIndex] = wo;
            UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Safety Inspection En Route: {z0.DisplayLabel} (1/{zones.Length})", z0.LocationEntityId);
            return;
        }

        int zIdx = Math.Clamp(wo.SafetyInspectionZoneIndex, 0, zones.Length - 1);
        var zone = zones[zIdx];
        int rem = debugForceCompleteAll ? 0 : Math.Max(0, wo.SafetyInspectionZoneTicksRemaining - stepMinutes);

        if (wo.SafetyInspectionInTransit)
        {
            if (rem > 0)
            {
                orders[orderIndex] = wo with
                {
                    SafetyInspectionZoneTicksRemaining = rem,
                    SafetyInspectionZoneLabel = zone.DisplayLabel,
                    RemainingWorkTicks = Math.Max(1, ((zones.Length - 1 - zIdx) * 11) + rem + 7),
                    StatusReasonCode = WorkOrderStatusReason.SAFETY_INSPECTION_TRAVELING,
                    StatusReasonMetric = $"{zone.DisplayLabel} ({zIdx + 1}/{zones.Length})"
                };
                return;
            }

            // Arrived at zone — check for active 911 services or major safety events immediately!
            if (HasActiveSafetyHazardOr911InZone(zone.ZoneKey, world, orders, out string? arrivalHazard))
            {
                FailSafetyInspectionAtZone(orders, orderIndex, roster, weather, tick, zone, arrivalHazard!, emitted);
                return;
            }

            // Emit location-accurate PACS arrival event for gated zones (zero PACS event for open field/vessel patrol zones).
            EmitSafetyInspectionZonePacsEntry(wo, zone, tick, emitted);

            var zoneRng = rng.DeriveSubstream($"safety-insp-{wo.WorkOrderId}-z{zIdx}");
            int inspectMin = debugForceCompleteAll ? 1 : Math.Clamp(5 + (int)(zoneRng.NextUnitDouble() * 6.0), 5, 10);
            orders[orderIndex] = wo with
            {
                SafetyInspectionInTransit = false,
                SafetyInspectionZoneLabel = zone.DisplayLabel,
                SafetyInspectionZoneTicksRemaining = inspectMin,
                RemainingWorkTicks = Math.Max(1, ((zones.Length - 1 - zIdx) * 11) + inspectMin),
                StatusReasonCode = WorkOrderStatusReason.SAFETY_INSPECTION_INSPECTING,
                StatusReasonMetric = $"{zone.DisplayLabel} ({zIdx + 1}/{zones.Length})"
            };
            UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Safety Inspection: {zone.DisplayLabel} ({zIdx + 1}/{zones.Length})", zone.LocationEntityId);
            return;
        }

        // Actively inspecting this zone — verify no active 911 services or major safety events!
        if (HasActiveSafetyHazardOr911InZone(zone.ZoneKey, world, orders, out string? activeHazard))
        {
            FailSafetyInspectionAtZone(orders, orderIndex, roster, weather, tick, zone, activeHazard!, emitted);
            return;
        }

        if (rem > 0)
        {
            orders[orderIndex] = wo with
            {
                SafetyInspectionZoneTicksRemaining = rem,
                SafetyInspectionZoneLabel = zone.DisplayLabel,
                RemainingWorkTicks = Math.Max(1, ((zones.Length - 1 - zIdx) * 11) + rem),
                StatusReasonCode = WorkOrderStatusReason.SAFETY_INSPECTION_INSPECTING,
                StatusReasonMetric = $"{zone.DisplayLabel} ({zIdx + 1}/{zones.Length})"
            };
            return;
        }

        // Current zone passed visual safety inspection!
        // For gated zones, emit internal PACS EXIT and a single combined "Exited & Verified Secure" report (2 INFO alarms per gated zone).
        // For open-field / offshore patrol zones, emit a single patrol-clear report with no PACS event.
        if (zone.AccessKind != SafetyInspectionAccessKind.OPEN_FIELD)
        {
            emitted.Add(new EventEnvelope(
                EventId: $"crew-pacs-exit-{wo.WorkOrderId}-{zone.ZoneKey}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: zone.LocationEntityId,
                EventType: "CREW_PACS_ACCESS",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: $"{crewName} PACS exit at {zone.LocationEntityId} ({zone.DisplayLabel}).",
                Metadata: new Dictionary<string, string>
                {
                    ["phase"] = "EXIT",
                    ["doorHeldOpen"] = "false",
                    ["crewName"] = crewName,
                    ["zoneKey"] = zone.ZoneKey
                }));
        }

        bool isOffshore = weather.SiteAccessMode == SiteAccessMode.OFFSHORE;
        string zoneClearSummary = zone.AccessKind switch
        {
            SafetyInspectionAccessKind.PACS_ENTRY_CODE =>
                $"{zone.LocationEntityId}: {crewName} exited {zone.DisplayLabel} (PACS secured) and verified area clear ({zIdx + 1}/{zones.Length}).",
            SafetyInspectionAccessKind.PACS_BADGE_GATE =>
                $"{zone.LocationEntityId}: {crewName} exited {zone.DisplayLabel} via PACS and verified area secure ({zIdx + 1}/{zones.Length}).",
            _ => isOffshore
                ? $"{zone.LocationEntityId}: {crewName} completed vessel patrol sweep of {zone.DisplayLabel} and verified area clear ({zIdx + 1}/{zones.Length})."
                : $"{zone.LocationEntityId}: {crewName} completed open drive-through patrol of {zone.DisplayLabel} and verified area clear ({zIdx + 1}/{zones.Length})."
        };

        var zoneClearMeta = new Dictionary<string, string>
        {
            ["sensorSource"] = "On-Site Plant Field Crew Safety Inspection",
            ["workOrderId"] = wo.WorkOrderId,
            ["zoneKey"] = zone.ZoneKey,
            ["zoneLabel"] = zone.DisplayLabel
        };
        if (zone.AccessKind != SafetyInspectionAccessKind.OPEN_FIELD)
        {
            zoneClearMeta["pacsExitLogged"] = "true";
        }

        emitted.Add(new EventEnvelope(
            EventId: $"safe-insp-z{zIdx + 1}-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: zone.LocationEntityId,
            EventType: "PLANT_SAFETY_INSPECTION_ZONE_CLEAR",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: $"SAFE-10{zIdx + 1}",
            Summary: zoneClearSummary,
            Metadata: zoneClearMeta));

        if (zIdx + 1 < zones.Length)
        {
            var nextZone = zones[zIdx + 1];
            int nextTravel = debugForceCompleteAll
                ? 1
                : Math.Max(1, (int)Math.Round(nextZone.BaseTravelMin * Math.Clamp(weather.RoadTransitMultiplier, 0.75, 2.5)));
            orders[orderIndex] = wo with
            {
                SafetyInspectionZoneIndex = zIdx + 1,
                SafetyInspectionInTransit = true,
                SafetyInspectionZoneLabel = nextZone.DisplayLabel,
                SafetyInspectionZoneTicksRemaining = nextTravel,
                RemainingWorkTicks = Math.Max(1, ((zones.Length - 2 - zIdx) * 11) + nextTravel + 7),
                StatusReasonCode = WorkOrderStatusReason.SAFETY_INSPECTION_TRAVELING,
                StatusReasonMetric = $"{nextZone.DisplayLabel} ({zIdx + 2}/{zones.Length})"
            };
            UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Safety Inspection En Route: {nextZone.DisplayLabel} ({zIdx + 2}/{zones.Length})", nextZone.LocationEntityId);
            return;
        }

        // All 7 zones passed cleanly! Unlock Plant Emergency SYS ARM immediately while crew returns to BAY-001.
        int baseBayReturnMin = isOffshore ? 12 : 6;
        int returnToBayTicks = debugForceCompleteAll
            ? 0
            : Math.Clamp((int)Math.Round(baseBayReturnMin * Math.Clamp(weather.RoadTransitMultiplier, 0.75, 2.0)), 4, 24);

        if (returnToBayTicks > 0)
        {
            orders[orderIndex] = wo with
            {
                Status = WorkOrderStatus.RETURNING,
                RemainingWorkTicks = 0,
                RemainingDemobTicks = 0,
                RemainingReturnTicks = returnToBayTicks,
                SafetyInspectionZoneTicksRemaining = 0,
                SafetyInspectionInTransit = false,
                StatusReasonCode = WorkOrderStatusReason.NONE,
                StatusReasonMetric = "BAY-001"
            };
            UpdateCrewTaskSummary(roster, wo.AssignedCrewId, "Inspection Complete -> Returning to Maintenance Bay (BAY-001)", "BAY-001");
        }
        else
        {
            orders[orderIndex] = wo with
            {
                Status = WorkOrderStatus.COMPLETED,
                RemainingWorkTicks = 0,
                RemainingDemobTicks = 0,
                RemainingReturnTicks = 0,
                SafetyInspectionZoneTicksRemaining = 0,
                SafetyInspectionInTransit = false,
                StatusReasonCode = WorkOrderStatusReason.NONE,
                StatusReasonMetric = null
            };
            ReleaseAssignedCrew(roster, wo, completedWork: true, tick, emitted);
        }

        emitted.Add(new EventEnvelope(
            EventId: $"safe-insp-pass-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "PLANT",
            EventType: "PLANT_SAFETY_INSPECTION_PASSED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "SAFE-100",
            Summary: "PLANT: Plant-wide safety inspection passed across all 7 areas. Crew returning to BAY-001. SYS ARM required.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "On-Site Plant Field Crew Safety Inspection",
                ["workOrderId"] = wo.WorkOrderId
            }));

        emitted.Add(new EventEnvelope(
            EventId: $"int-safe-insp-pass-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "PLANT",
            EventType: "INTERNAL_PLANT_SAFETY_INSPECTION_PASSED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Internal bus broadcast: 7-area plant-wide safety inspection passed."));
    }

    private static void FailSafetyInspectionAtZone(
        List<WorkOrderRecord> orders,
        int orderIndex,
        List<CrewUnitState> roster,
        WeatherSiteState weather,
        long tick,
        SafetyInspectionZoneDef zone,
        string hazardReason,
        List<EventEnvelope> emitted)
    {
        var wo = orders[orderIndex];
        int retTicks = Math.Clamp((int)Math.Round(5 * Math.Clamp(weather.RoadTransitMultiplier, 0.75, 2.0)), 4, 10);
        orders[orderIndex] = wo with
        {
            Status = WorkOrderStatus.RETURNING,
            RemainingWorkTicks = 0,
            RemainingDemobTicks = 0,
            RemainingReturnTicks = retTicks,
            SafetyInspectionZoneTicksRemaining = 0,
            SafetyInspectionInTransit = false,
            SafetyInspectionZoneLabel = zone.DisplayLabel,
            StatusReasonCode = WorkOrderStatusReason.FAILED_SAFETY_INSPECTION_HAZARD,
            StatusReasonMetric = zone.DisplayLabel
        };
        UpdateCrewTaskSummary(roster, wo.AssignedCrewId, $"Inspection Failed ({zone.DisplayLabel}) -> Returning to Bay");

        emitted.Add(new EventEnvelope(
            EventId: $"safe-insp-fail-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "PLANT",
            EventType: "PLANT_SAFETY_INSPECTION_FAILED",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "SAFE-301",
            Summary: $"PLANT: Plant-wide safety inspection failed at {zone.DisplayLabel} ({hazardReason}). Resolve active hazard or 911 response and restart safety inspection.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = "On-Site Plant Field Crew Safety Inspection",
                ["workOrderId"] = wo.WorkOrderId,
                ["zoneKey"] = zone.ZoneKey,
                ["zoneLabel"] = zone.DisplayLabel,
                ["hazardReason"] = hazardReason
            }));
    }

    private static bool HasActiveSafetyHazardOr911InZone(
        string zoneKey,
        SimulationWorldState world,
        IReadOnlyList<WorkOrderRecord> orders,
        out string? reason)
    {
        var active911 = orders.Where(static o =>
            o.ResourceType == DispatchResourceType.EMERGENCY_SERVICES
            && o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)).ToList();

        var security = world.WeatherSite.SafeSiteSecurity;
        var unresolvedIncidents = security.ActiveIncidents.Where(static inc => inc.Unresolved).ToList();
        var elecAssets = world.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();

        static bool TargetMatches(string? targetId, params string[] prefixes)
        {
            if (string.IsNullOrWhiteSpace(targetId)) return false;
            foreach (var p in prefixes)
            {
                if (targetId.Contains(p, StringComparison.OrdinalIgnoreCase)) return true;
            }
            return false;
        }

        switch (zoneKey)
        {
            case "MAIN_GATE":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "GAT-001", "FNC-001", "FNC-002", "GATE-MAIN", "MAIN-GATE", "PERIM", "PIER", "SITE-GATE", "PLANT")))
                {
                    reason = "active 911 emergency response in Main Access area";
                    return true;
                }
                if (security.ShelterInPlaceActive || unresolvedIncidents.Any(i => TargetMatches(i.ZoneId, "GAT-001", "FNC-", "MAIN", "GATE", "PERIM") || i.ShelterInPlaceActive))
                {
                    reason = "active perimeter security incident or lockdown";
                    return true;
                }
                break;

            case "ADMIN_BUILDING":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "ADM-001", "BAY-001", "ADMIN", "OPS", "CTRL", "OFFICE")))
                {
                    reason = "active 911 emergency response at Administrative Building";
                    return true;
                }
                if (security.ShelterInPlaceActive || unresolvedIncidents.Any(i => TargetMatches(i.ZoneId, "ADM-001", "BAY-001", "ADMIN", "OPS", "CTRL")))
                {
                    reason = "active security incident at Administrative Building";
                    return true;
                }
                break;

            case "CENTRAL_SWITCHYARD":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "SUB-")))
                {
                    reason = "active 911 emergency response at Central Switchyard";
                    return true;
                }
                // Step 8 gates strictly on active life-safety hazards; contained post-trip lockouts remain isolated until post-SYS-ARM repairs.
                if (elecAssets.Any(a => a.AssetId.StartsWith("SUB-", StringComparison.OrdinalIgnoreCase) && a.FireActive))
                {
                    reason = "active fire at Central Switchyard";
                    return true;
                }
                if (unresolvedIncidents.Any(i => TargetMatches(i.ZoneId, "SUB", "SWITCH") || TargetMatches(i.TargetEntityId, "SUB-")))
                {
                    reason = "active security incident at Central Switchyard";
                    return true;
                }
                break;

            case "BESS_YARD":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "BES-")))
                {
                    reason = "active 911 emergency response at BESS Yard";
                    return true;
                }
                if (world.PlantBessGrid.BessOffGasDetected
                    || elecAssets.Any(a => a.AssetId.StartsWith("BES-", StringComparison.OrdinalIgnoreCase) && a.FireActive))
                {
                    reason = "active BESS fire or off-gas hazard";
                    return true;
                }
                if (unresolvedIncidents.Any(i => TargetMatches(i.ZoneId, "BES") || TargetMatches(i.TargetEntityId, "BES-")))
                {
                    reason = "active security incident at BESS Yard";
                    return true;
                }
                break;

            case "COLLECTOR_FEEDERS":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "FDR-")))
                {
                    reason = "active 911 emergency response on Collector Feeders";
                    return true;
                }
                if (elecAssets.Any(a => a.AssetId.StartsWith("FDR-", StringComparison.OrdinalIgnoreCase) && a.FireActive))
                {
                    reason = "active collector feeder fire";
                    return true;
                }
                break;

            case "WIND_TURBINE_FIELD":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "TUR-", "FLEET")))
                {
                    reason = "active 911 emergency response in Wind Turbine Field";
                    return true;
                }
                if (world.TurbineFleet.Turbines.Any(static t => t.NacelleFireActive))
                {
                    reason = "active turbine nacelle fire";
                    return true;
                }
                if (unresolvedIncidents.Any(i => TargetMatches(i.TargetEntityId, "TUR-")))
                {
                    reason = "active security incident in Wind Turbine Field";
                    return true;
                }
                break;

            case "AUXILIARY_GATE":
                if (active911.Any(o => TargetMatches(o.TargetEntityId, "GAT-002", "GATE-AUX", "HELIDECK", "REAR")))
                {
                    reason = "active 911 emergency response at Auxiliary Access Gate";
                    return true;
                }
                if (unresolvedIncidents.Any(i => TargetMatches(i.ZoneId, "GAT-002", "GATE-AUX", "HELIDECK", "REAR")))
                {
                    reason = "active security incident at Auxiliary Access Gate";
                    return true;
                }
                break;
        }

        reason = null;
        return false;
    }

    private static bool IsFireSceneActiveForTarget(IReadOnlyList<WorkOrderRecord> orders, string targetEntityId)
    {
        if (string.IsNullOrWhiteSpace(targetEntityId))
        {
            return false;
        }

        string normTarget = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(targetEntityId);
        for (int i = 0; i < orders.Count; i++)
        {
            var o = orders[i];
            if (o.EmergencyAgency != EmergencyAgencyType.FIRE)
            {
                continue;
            }
            if (o.Status is not (WorkOrderStatus.IN_PROGRESS or WorkOrderStatus.DEMOBILIZING))
            {
                continue;
            }
            string normFireTarget = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(o.TargetEntityId);
            if (string.Equals(normFireTarget, normTarget, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }
        return false;
    }

    private sealed record ProposedFollowUpSpec(
        string TemplateId,
        string TargetEntityId,
        string Reason,
        string? TargetSensorId = null);

    private void ExecutePerAssetPostIncidentSurvey(
        List<WorkOrderRecord> orders,
        int inspectionOrderIndex,
        SimulationWorldState world,
        WeatherSiteState weather,
        long tick,
        ref int orderIndex,
        List<EventEnvelope> emitted)
    {
        var wo = orders[inspectionOrderIndex];
        string rawTarget = wo.TargetEntityId;
        var findings = new List<string>();
        var proposed = new List<ProposedFollowUpSpec>();
        int softGlitchCount = 0;
        string clearTargetId = rawTarget;

        bool isBessTarget = ElectricalAssetTargetNormalizer.IsBessPowerTarget(rawTarget);
        var targetTurbine = world.TurbineFleet.Turbines
            .FirstOrDefault(t => string.Equals(t.TurbineId, rawTarget, StringComparison.OrdinalIgnoreCase));

        if (isBessTarget)
        {
            clearTargetId = "BES-001";
            var plant = world.PlantBessGrid;
            var bessAsset = plant.ElectricalAssets?.FirstOrDefault(static a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase));
            var racks = plant.SafeSubstationTelemetry.SafeRacks;
            var destroyedRack = racks.FirstOrDefault(static r => r.IsEolIsolated && r.CellHealthPct <= 0.0);
            var bessSensors = (plant.SensorHealth ?? Array.Empty<SensorHealthRecord>())
                .Where(static s => string.Equals(s.HostEntityId, "BES-001", StringComparison.OrdinalIgnoreCase)
                    || s.HostEntityId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase))
                .ToList();
            var hwFaultSensors = bessSensors.Where(static s => s.HardwareFaultActive).ToList();
            softGlitchCount = bessSensors.Count(static s => s.SoftGlitchActive && !s.HardwareFaultActive);

            bool hasFireDamage = plant.BessFireDamageActive || bessAsset?.FireActive == true || destroyedRack is not null;
            bool hasPreFireFault = !hasFireDamage && (plant.BessHvacFaulted || plant.BessThermalLockoutActive || plant.BessOffGasDetected || bessAsset?.Faulted == true);

            if (hasFireDamage)
            {
                string rackTarget = destroyedRack?.RackId ?? "BES-001";
                findings.Add(destroyedRack is not null
                    ? $"Severe fire damage on {destroyedRack.RackId} (0% cell health, EOL isolated) and enclosure safety systems."
                    : "Severe post-fire enclosure and cell damage on BES-001.");
                if (hwFaultSensors.Count > 0)
                {
                    findings.Add($"{hwFaultSensors.Count} hardware-faulted BESS sensor(s): {string.Join(", ", hwFaultSensors.Take(4).Select(static s => s.SensorId))}.");
                }
                proposed.Add(new ProposedFollowUpSpec(
                    "ec-bess-rack-cell-refresh",
                    rackTarget,
                    "Post-fire major overhaul required to replace damaged LFP modules, clear thermal lockout, and restore enclosure sensors."));
            }
            else if (hasPreFireFault)
            {
                var preFireParts = new List<string>();
                if (plant.BessHvacFaulted) preFireParts.Add("HVAC chiller fault");
                if (plant.BessThermalLockoutActive) preFireParts.Add("thermal lockout");
                if (plant.BessOffGasDetected) preFireParts.Add("off-gas alert");
                if (bessAsset?.Faulted == true) preFireParts.Add("breaker/enclosure fault");
                findings.Add($"Pre-fire equipment fault on BES-001: {string.Join(", ", preFireParts)}.");
                proposed.Add(new ProposedFollowUpSpec(
                    "ec-bess-oem-service",
                    "BES-001",
                    "Routine OEM service to restore HVAC chiller, thermal management, and clear pre-fire lockout."));

                foreach (var sens in hwFaultSensors.Take(4))
                {
                    findings.Add($"Hardware sensor fault: {sens.SensorId}.");
                    proposed.Add(new ProposedFollowUpSpec("pw-sensor-service", sens.HostEntityId, $"Replace failed sensor {sens.SensorId}.", sens.SensorId));
                }
            }
            else if (hwFaultSensors.Count > 0)
            {
                foreach (var sens in hwFaultSensors.Take(4))
                {
                    findings.Add($"Hardware sensor fault: {sens.SensorId}.");
                    proposed.Add(new ProposedFollowUpSpec("pw-sensor-service", sens.HostEntityId, $"Replace failed sensor {sens.SensorId}.", sens.SensorId));
                }
            }
        }
        else if (targetTurbine is not null)
        {
            clearTargetId = targetTurbine.TurbineId;
            var turSensors = targetTurbine.Sensors ?? Array.Empty<SensorHealthRecord>();
            var hwFaultSensors = turSensors.Where(static s => s.HardwareFaultActive).ToList();
            softGlitchCount = turSensors.Count(static s => s.SoftGlitchActive && !s.HardwareFaultActive);

            if (targetTurbine.CatastrophicFailure)
            {
                findings.Add($"Catastrophic drivetrain/major component failure on {targetTurbine.TurbineId}.");
                proposed.Add(new ProposedFollowUpSpec("ec-major-drivetrain-overhaul", targetTurbine.TurbineId, "Major component overhaul required."));
            }
            if (targetTurbine.GroundFaultAlarm)
            {
                findings.Add($"Electrical ground fault alarm latched on {targetTurbine.TurbineId}.");
                proposed.Add(new ProposedFollowUpSpec("pw-converter-electrical-repair", targetTurbine.TurbineId, "Converter/electrical ground fault repair."));
            }
            if (targetTurbine.YawMotorFailed)
            {
                findings.Add($"Yaw motor failure on {targetTurbine.TurbineId}.");
                proposed.Add(new ProposedFollowUpSpec("pw-yaw-motor-replacement", targetTurbine.TurbineId, "Yaw drive motor replacement."));
            }
            if (targetTurbine.EmergencyStopLockout && !targetTurbine.EmergencyRepairCompleted && !targetTurbine.CatastrophicFailure && !targetTurbine.GroundFaultAlarm && !targetTurbine.YawMotorFailed)
            {
                findings.Add($"Post-emergency mechanical/brake inspection lockout on {targetTurbine.TurbineId}.");
                proposed.Add(new ProposedFollowUpSpec("pw-brake-service", targetTurbine.TurbineId, "Emergency brake and safety system service."));
            }
            foreach (var sens in hwFaultSensors.Take(4))
            {
                findings.Add($"Hardware sensor fault: {sens.SensorId}.");
                proposed.Add(new ProposedFollowUpSpec("pw-sensor-service", targetTurbine.TurbineId, $"Replace failed sensor {sens.SensorId}.", sens.SensorId));
            }
        }
        else
        {
            string normElecId = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(rawTarget);
            clearTargetId = normElecId;
            var plant = world.PlantBessGrid;
            var elecAsset = plant.ElectricalAssets?.FirstOrDefault(a => string.Equals(a.AssetId, normElecId, StringComparison.OrdinalIgnoreCase));
            var assetSensors = (plant.SensorHealth ?? Array.Empty<SensorHealthRecord>())
                .Where(s => string.Equals(s.HostEntityId, normElecId, StringComparison.OrdinalIgnoreCase))
                .ToList();
            var hwFaultSensors = assetSensors.Where(static s => s.HardwareFaultActive).ToList();
            softGlitchCount = assetSensors.Count(static s => s.SoftGlitchActive && !s.HardwareFaultActive);

            bool assetDamaged = elecAsset?.Faulted == true || elecAsset?.FireActive == true;
            if (string.Equals(normElecId, "GEN-001", StringComparison.OrdinalIgnoreCase) && (assetDamaged || plant.DieselFailedToStartLocked))
            {
                findings.Add($"Backup diesel generator fault/lockout on {normElecId}.");
                proposed.Add(new ProposedFollowUpSpec("pw-diesel-gen-service", normElecId, "Service backup diesel generator and clear lockout."));
            }
            else if (string.Equals(normElecId, "UPS-001", StringComparison.OrdinalIgnoreCase) && assetDamaged)
            {
                findings.Add($"Station UPS fault on {normElecId}.");
                proposed.Add(new ProposedFollowUpSpec("pw-ups-battery-service", normElecId, "Service station emergency UPS bank."));
            }
            else if (assetDamaged || (string.Equals(normElecId, "SUB-001", StringComparison.OrdinalIgnoreCase) && plant.SafeSubstationTelemetry.MainXfmrThermalDerateActive))
            {
                findings.Add($"High-voltage electrical fault or thermal derate on {normElecId}.");
                proposed.Add(new ProposedFollowUpSpec("ec-hv-electrical-contractor", normElecId, $"High-voltage contractor service on {normElecId}."));
            }

            foreach (var sens in hwFaultSensors.Take(4))
            {
                findings.Add($"Hardware sensor fault: {sens.SensorId}.");
                proposed.Add(new ProposedFollowUpSpec("pw-sensor-service", normElecId, $"Replace failed sensor {sens.SensorId}.", sens.SensorId));
            }
        }

        if (findings.Count == 0 && proposed.Count == 0)
        {
            string glitchNote = softGlitchCount > 0
                ? $" Cleared {softGlitchCount} soft sensor comms glitch(es)."
                : " All checked sensors online.";
            string cleanSummary = $"{clearTargetId}: Post-incident inspection complete. Zero physical equipment damage found.{glitchNote} Unit cleared for normal return-to-service.";
            orders[inspectionOrderIndex] = orders[inspectionOrderIndex] with
            {
                InspectionReportSummary = cleanSummary
            };
            emitted.Add(new EventEnvelope(
                EventId: $"int-pi-clr-{wo.WorkOrderId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: clearTargetId,
                EventType: "INTERNAL_POST_INCIDENT_INSPECTION_CLEAR",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: cleanSummary,
                Metadata: new Dictionary<string, string>
                {
                    ["workOrderId"] = wo.WorkOrderId
                }));
            emitted.Add(new EventEnvelope(
                EventId: $"insp-106-{wo.WorkOrderId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: clearTargetId,
                EventType: "POST_INCIDENT_INSPECTION_REPORT",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "INSP-106",
                Summary: cleanSummary,
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Post-Incident Safety Survey ({wo.WorkOrderId})",
                    ["workOrderId"] = wo.WorkOrderId
                }));
            return;
        }

        var existingLinks = (wo.LinkedChildWorkOrderIds ?? Array.Empty<string>()).ToList();
        var createdChildIds = new List<string>();
        var upgMods = ComputeWorkforceUpgradeModifiers(world.PlantBessGrid, weather);
        var racksForPricing = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        string reportSummary = $"{clearTargetId}: Post-incident inspection found damage. {string.Join(" ", findings)}";

        foreach (var spec in proposed)
        {
            string normSpecTarget = ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(spec.TargetEntityId);
            bool duplicate = orders.Any(o =>
                o.Status is not (WorkOrderStatus.COMPLETED or WorkOrderStatus.CANCELLED or WorkOrderStatus.ABORTED_FAILED)
                && string.Equals(o.TemplateId, spec.TemplateId, StringComparison.OrdinalIgnoreCase)
                && string.Equals(ElectricalAssetTargetNormalizer.NormalizeToElectricalAssetId(o.TargetEntityId), normSpecTarget, StringComparison.OrdinalIgnoreCase)
                && string.Equals(o.TargetSensorId ?? string.Empty, spec.TargetSensorId ?? string.Empty, StringComparison.OrdinalIgnoreCase));
            if (duplicate)
            {
                continue;
            }

            var tpl = DispatchCatalog.FindTemplate(spec.TemplateId, _catalog);
            if (tpl is null)
            {
                continue;
            }

            double estCost;
            if (string.Equals(spec.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase))
            {
                var matchedRack = racksForPricing.FirstOrDefault(r => string.Equals(r.RackId, spec.TargetEntityId, StringComparison.OrdinalIgnoreCase))
                    ?? racksForPricing.OrderBy(static r => r.CellHealthPct).FirstOrDefault();
                double initialRackCapex = matchedRack is not null && matchedRack.InitialCapexUsd > 0.0
                    ? matchedRack.InitialCapexUsd
                    : (_activeMap?.SafeBessExpansionSlots.FirstOrDefault() is { } firstSlot
                        ? ExpansionPricingPolicy.ComputeBessRackCapexUsd(firstSlot, _activeMap)
                        : 240_000.0);
                estCost = ExpansionPricingPolicy.ComputeBessRackCellRefreshCostUsd(initialRackCapex, tpl.BaseCostUsd);
            }
            else
            {
                estCost = DispatchPricingPolicy.ComputeEstimatedCostUsd(tpl, DispatchPriority.NORMAL, DispatchPricingPolicy.MinScheduledLeadDays);
            }
            if (estCost > 0.0 && tpl.ResourceType != DispatchResourceType.EMERGENCY_SERVICES)
            {
                estCost = Math.Round(estCost * upgMods.MaintenanceCostScale, 2);
            }

            var (typeCode, roleCode) = ResolveWorkOrderCodes(tpl, tpl.MappedWorkType, tpl.MappedSubsystem, tpl.EmergencyAgency, tpl.EmergencyRole);
            string childId = GenerateWorkOrderId(typeCode, roleCode, spec.TargetEntityId, orders, ref orderIndex);
            string title = string.IsNullOrWhiteSpace(spec.TargetSensorId)
                ? tpl.DisplayName
                : $"{tpl.DisplayName} [{spec.TargetSensorId}]";
            LotoScope childLotoScope = !tpl.RequiresLoto
                ? LotoScope.NONE
                : (spec.TargetEntityId.StartsWith("TUR-", StringComparison.OrdinalIgnoreCase) ? LotoScope.TURBINE : LotoScope.ELECTRICAL_ASSET);

            var childOrder = new WorkOrderRecord(
                WorkOrderId: childId,
                TargetEntityId: spec.TargetEntityId,
                TargetSubsystem: tpl.MappedSubsystem,
                WorkType: tpl.MappedWorkType,
                SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                Status: WorkOrderStatus.PENDING_APPROVAL,
                RequiresLoto: tpl.RequiresLoto,
                RemainingWorkTicks: tpl.WorkDurationTicks,
                EstimatedCostUsd: estCost,
                ResourceType: tpl.ResourceType,
                Priority: DispatchPriority.NORMAL,
                EmergencyAgency: tpl.EmergencyAgency,
                EmergencyRole: tpl.EmergencyRole,
                TemplateId: tpl.TemplateId,
                DisplayTitle: title,
                AssignedCrewId: null,
                AssignedCrewName: null,
                ScheduledArrivalTick: null,
                RemainingTravelTicks: 0,
                TwoHourHeadsUpSent: false,
                LotoRequestRaised: false,
                OperatorNotes: spec.Reason,
                LotoScope: childLotoScope,
                TargetSensorId: spec.TargetSensorId,
                ScheduledLeadDays: DispatchPricingPolicy.MinScheduledLeadDays,
                BaseCostUsd: tpl.BaseCostUsd,
                RequiresHeavyCrane: false,
                TargetTier: string.IsNullOrWhiteSpace(spec.TargetSensorId) ? DispatchTargetTier.ASSET_LOCATION : DispatchTargetTier.SENSOR,
                ResponderGroup: tpl.EffectiveResponderGroup,
                JobActionType: tpl.EffectiveJobActionType,
                ParentWorkOrderId: wo.WorkOrderId,
                RequiresVehicleExit: tpl.RequiresVehicleExit,
                StagingDelayMultiplier: tpl.EffectiveStagingDelayMultiplier,
                StatusReasonCode: WorkOrderStatusReason.PENDING_OPERATOR_APPROVAL,
                InspectionReportSummary: reportSummary,
                PhaseIndex: string.Equals(tpl.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase) ? 1 : null,
                PhaseTotalCount: string.Equals(tpl.TemplateId, "ec-bess-rack-cell-refresh", StringComparison.OrdinalIgnoreCase) ? 2 : null);

            RegisterWorkOrder(
                orders,
                emitted,
                tick,
                childOrder,
                sourceLabel: $"Post-Incident Safety Survey ({wo.WorkOrderId})",
                detailSuffix: " Queued pending operator approval.",
                extraMetadata: new Dictionary<string, string>
                {
                    ["parentWorkOrderId"] = wo.WorkOrderId,
                    ["templateId"] = tpl.TemplateId
                });
            createdChildIds.Add(childId);
            if (!existingLinks.Contains(childId, StringComparer.OrdinalIgnoreCase))
            {
                existingLinks.Add(childId);
            }

            emitted.Add(new EventEnvelope(
                EventId: $"wo-pend-{childId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
                TargetEntityId: spec.TargetEntityId,
                EventType: "WORK_ORDER_PENDING_APPROVAL",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "WO-205",
                Summary: $"{spec.TargetEntityId}: Follow-up repair order {childId} ({title}, est. ${estCost:N0}) queued. Pending operator approval.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Post-Incident Safety Survey ({wo.WorkOrderId})",
                    ["workOrderId"] = childId,
                    ["parentWorkOrderId"] = wo.WorkOrderId,
                    ["templateId"] = tpl.TemplateId
                }));
        }

        string finalSummary = createdChildIds.Count > 0
            ? $"{reportSummary} Queued {createdChildIds.Count} follow-up order(s) pending operator approval: {string.Join(", ", createdChildIds)}."
            : $"{reportSummary} Matching follow-up repair order(s) already active.";

        orders[inspectionOrderIndex] = orders[inspectionOrderIndex] with
        {
            InspectionReportSummary = finalSummary,
            LinkedChildWorkOrderIds = existingLinks.Count > 0 ? existingLinks : null
        };

        emitted.Add(new EventEnvelope(
            EventId: $"insp-206-{wo.WorkOrderId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: clearTargetId,
            EventType: "POST_INCIDENT_INSPECTION_REPORT",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "INSP-206",
            Summary: finalSummary,
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"Post-Incident Safety Survey ({wo.WorkOrderId})",
                ["workOrderId"] = wo.WorkOrderId
            }));
    }
}
