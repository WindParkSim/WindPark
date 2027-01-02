using WindPark.Contracts.Common;
using WindPark.Contracts.Presets;

namespace WindPark.Contracts.Domains;

public static partial class SensorCatalog
{
    public static IReadOnlyList<SensorHealthRecord> CreateDefaultWeatherSensors(int startDay = 1) =>
        WeatherAndSecuritySensorDescriptors.CreateDefaultHealthRecords(startDay);

    /// <summary>
    /// Ensures all canonical site weather sensors exist without overwriting existing persisted health records
    /// (preserving forward-compatibility when loading older save slots).
    /// </summary>
    public static List<SensorHealthRecord> EnsureAllWeatherSensors(IReadOnlyList<SensorHealthRecord>? existing, int startDay = 1) =>
        EnsureSensorsMerged(existing, CreateDefaultWeatherSensors(startDay));

    public static IReadOnlyList<SensorHealthRecord> CreateDefaultPlantSensors(int startDay = 1) =>
        PlantAndBessSensorDescriptors.CreateDefaultPlantHealthRecords(startDay);

    public static IReadOnlyList<SensorHealthRecord> CreateBessRackSensors(string rackId, int startDay = 1) =>
        PlantAndBessSensorDescriptors.CreateBessRackHealthRecords(rackId, startDay);

    /// <summary>
    /// Ensures all canonical plant/BESS/substation sensors (plus 12 single-value sensors per commissioned BESS rack)
    /// exist without overwriting existing persisted health records.
    /// </summary>
    public static SensorHealthRecord CreatePoiDynamicLineRatingSensor(int startDay = 1) =>
        PlantAndBessSensorDescriptors.CreatePoiDlrHealthRecord(startDay);

    public static List<SensorHealthRecord> EnsureAllPlantSensors(
        IReadOnlyList<SensorHealthRecord>? existing,
        int startDay = 1,
        IReadOnlyList<BessRackTelemetry>? racks = null,
        bool includePoiDlr = false)
    {
        var activeRacks = racks ?? PlantBessSubstationTelemetry.DefaultRacks;
        var defaults = new List<SensorHealthRecord>(CreateDefaultPlantSensors(startDay));
        if (includePoiDlr)
        {
            defaults.Add(CreatePoiDynamicLineRatingSensor(startDay));
        }
        foreach (var r in activeRacks)
        {
            defaults.AddRange(CreateBessRackSensors(r.RackId, startDay));
        }
        return EnsureSensorsMerged(existing, defaults);
    }

    private static readonly Dictionary<string, string> LegacySensorIdAliases = new(StringComparer.OrdinalIgnoreCase)
    {
        ["SUB-001-AUX-DSL"] = "GEN-001-AUX-DSL",
        ["SUB-001-DSL-TEMP"] = "GEN-001-DSL-TEMP",
        ["SUB-001-DSL-OILP"] = "GEN-001-DSL-OILP",
        ["SUB-001-DSL-RUN"] = "GEN-001-DSL-RUN",
        ["SUB-001-DSL-HRS"] = "GEN-001-DSL-HRS"
    };

    private static List<SensorHealthRecord> EnsureSensorsMergedFast(
        IReadOnlyList<SensorHealthRecord> existing,
        IReadOnlyList<SensorHealthRecord> defaults,
        Dictionary<string, SensorHealthRecord> defaultsById,
        int startDay)
    {
        var result = new List<SensorHealthRecord>(Math.Max(existing.Count, defaults.Count));
        var seen = new HashSet<string>(Math.Max(existing.Count, defaults.Count), StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < existing.Count; i++)
        {
            var rec = existing[i];
            string canonicalId = LegacySensorIdAliases.TryGetValue(rec.SensorId, out string? mapped) ? mapped : rec.SensorId;
            if (!seen.Add(canonicalId))
            {
                continue;
            }
            if (defaultsById.TryGetValue(canonicalId, out var def))
            {
                if (string.Equals(rec.SensorId, def.SensorId, StringComparison.Ordinal)
                    && string.Equals(rec.HostEntityId, def.HostEntityId, StringComparison.Ordinal)
                    && string.Equals(rec.ComponentKey, def.ComponentKey, StringComparison.Ordinal)
                    && string.Equals(rec.ControllerModuleId, def.ControllerModuleId, StringComparison.Ordinal)
                    && rec.WarningThreshold == def.WarningThreshold
                    && rec.CriticalThreshold == def.CriticalThreshold
                    && rec.ThresholdIsLowerBound == def.ThresholdIsLowerBound)
                {
                    result.Add(rec);
                }
                else
                {
                    result.Add(rec with
                    {
                        SensorId = def.SensorId,
                        HostEntityId = def.HostEntityId,
                        ComponentKey = def.ComponentKey,
                        ControllerModuleId = def.ControllerModuleId,
                        WarningThreshold = def.WarningThreshold,
                        CriticalThreshold = def.CriticalThreshold,
                        ThresholdIsLowerBound = def.ThresholdIsLowerBound
                    });
                }
            }
            else
            {
                result.Add(rec);
            }
        }

        for (int i = 0; i < defaults.Count; i++)
        {
            var def = defaults[i];
            if (seen.Add(def.SensorId))
            {
                result.Add(def.LastServicedDay == startDay ? def : def with { LastServicedDay = startDay });
            }
        }

        return result;
    }

    private static List<SensorHealthRecord> EnsureSensorsMerged(
        IReadOnlyList<SensorHealthRecord>? existing,
        IReadOnlyList<SensorHealthRecord> defaults)
    {
        if (existing is null || existing.Count == 0)
        {
            return defaults.ToList();
        }

        var defaultsById = defaults.ToDictionary(static d => d.SensorId, StringComparer.OrdinalIgnoreCase);
        var result = new List<SensorHealthRecord>(Math.Max(existing.Count, defaults.Count));
        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);

        foreach (var rec in existing)
        {
            string canonicalId = LegacySensorIdAliases.TryGetValue(rec.SensorId, out string? mapped) ? mapped : rec.SensorId;
            if (!seen.Add(canonicalId))
            {
                continue;
            }
            if (defaultsById.TryGetValue(canonicalId, out var def))
            {
                // Always reconcile canonical 4-tier linkage (SensorId, HostEntityId, ComponentKey, ControllerModuleId)
                // so legacy saves seamlessly migrate re-homed sensors (e.g., GEN-001 diesel sensors in BL-115/BL-116).
                result.Add(rec with
                {
                    SensorId = def.SensorId,
                    HostEntityId = def.HostEntityId,
                    ComponentKey = def.ComponentKey,
                    ControllerModuleId = def.ControllerModuleId,
                    WarningThreshold = def.WarningThreshold,
                    CriticalThreshold = def.CriticalThreshold,
                    ThresholdIsLowerBound = def.ThresholdIsLowerBound
                });
            }
            else
            {
                result.Add(rec);
            }
        }

        foreach (var def in defaults)
        {
            if (seen.Add(def.SensorId))
            {
                result.Add(def);
            }
        }
        return result;
    }

    /// <summary>
    /// Extracts completed single-sensor work orders from incoming events, resolving both action type
    /// (<c>INSPECTED</c>, <c>TESTED</c>, or <c>SERVICED</c>) and servicing team provenance
    /// (<c>PLANT_CREW</c> vs <c>CONTRACTOR</c>).
    /// </summary>
    public static (
        HashSet<string> RebootSensorIds,
        Dictionary<string, (SensorServiceAction Action, SensorServiceType TeamType)> CompletedSensorWork,
        Dictionary<string, string> DebugSensorActions)
        ExtractSensorTickActions(
            IReadOnlyList<CommandEnvelope> commands,
            IReadOnlyList<EventEnvelope> incomingEvents)
    {
        var rebootIds = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var debugActions = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < commands.Count; i++)
        {
            var cmd = commands[i];
            if (cmd.CommandType == CommandType.REBOOT_SENSOR)
            {
                string? sid = cmd.Payload.TryGetValue(CommandPayloadKeys.SensorId, out var pid) && !string.IsNullOrWhiteSpace(pid)
                    ? pid.Trim()
                    : (!string.IsNullOrWhiteSpace(cmd.TargetEntityId) ? cmd.TargetEntityId.Trim() : null);
                if (!string.IsNullOrWhiteSpace(sid))
                {
                    rebootIds.Add(sid);
                }
            }
            else if (cmd.CommandType == CommandType.DEBUG_SET_SENSOR_STATE
                && cmd.Payload.TryGetValue(CommandPayloadKeys.SensorId, out var dbgSid)
                && !string.IsNullOrWhiteSpace(dbgSid)
                && cmd.Payload.TryGetValue(CommandPayloadKeys.Action, out var dbgAct)
                && !string.IsNullOrWhiteSpace(dbgAct))
            {
                // Last-write-wins assignment avoids duplicate-key ArgumentException when two debug commands target one sensor on the same tick.
                debugActions[dbgSid.Trim()] = dbgAct.Trim().ToUpperInvariant();
            }
        }

        return (rebootIds, ExtractSensorWorkCompletions(incomingEvents), debugActions);
    }

    public static Dictionary<string, (SensorServiceAction Action, SensorServiceType TeamType)> ExtractSensorWorkCompletions(
        IReadOnlyList<EventEnvelope> incomingEvents)
    {
        var map = new Dictionary<string, (SensorServiceAction Action, SensorServiceType TeamType)>(StringComparer.OrdinalIgnoreCase);
        for (int i = 0; i < incomingEvents.Count; i++)
        {
            var e = incomingEvents[i];
            if (e.EventType != "WORK_ORDER_COMPLETED"
                || e.Metadata is null
                || !e.Metadata.TryGetValue("targetSensorId", out var sensorId)
                || string.IsNullOrWhiteSpace(sensorId))
            {
                continue;
            }

            SensorServiceAction action = SensorServiceAction.SERVICED;
            if (e.Metadata.TryGetValue("templateId", out var tpl))
            {
                if (string.Equals(tpl, "pw-sensor-inspect", StringComparison.OrdinalIgnoreCase))
                {
                    action = SensorServiceAction.INSPECTED;
                }
                else if (string.Equals(tpl, "pw-sensor-test", StringComparison.OrdinalIgnoreCase))
                {
                    action = SensorServiceAction.TESTED;
                }
            }

            SensorServiceType teamType = SensorServiceType.PLANT_CREW;
            if (e.Metadata.TryGetValue("resourceType", out var rt)
                && string.Equals(rt, nameof(DispatchResourceType.EXTERNAL_CONTRACTOR), StringComparison.OrdinalIgnoreCase))
            {
                teamType = SensorServiceType.CONTRACTOR;
            }

            map[sensorId] = (action, teamType);
        }
        return map;
    }

    /// <summary>
    /// Deterministically advances a single sensor's health, soft glitches, reboot timer, and hardware failure events.
    /// </summary>
    public static SensorHealthRecord AdvanceSensor(
        SensorHealthRecord sensor,
        EngineId ownerEngine,
        long tick,
        int currentDay,
        int stepMinutes,
        double environmentalStressMultiplier,
        bool rebootRequested,
        bool servicedCompleted,
        double glitchRoll01,
        List<EventEnvelope> emitted,
        SensorServiceAction completedAction = SensorServiceAction.SERVICED,
        SensorServiceType completedTeamType = SensorServiceType.PLANT_CREW)
    {
        int effectiveInstalledDay = sensor.EffectiveInstalledDay;

        // 1. Field crew work order completion (Inspect / Test / Service)
        if (servicedCompleted)
        {
            string teamKey = completedTeamType == SensorServiceType.CONTRACTOR
                ? "sensor_team.contractor"
                : "sensor_team.plant_crew";
            var svcMeta = new Dictionary<string, string>
            {
                ["sensorSource"] = "SCADA Instrumentation & Field Maintenance",
                ["sensorId"] = sensor.SensorId
            };
            if (completedAction == SensorServiceAction.INSPECTED)
            {
                string findingKey = sensor.HardwareFaultActive || sensor.HealthPct <= 0.0
                    ? "sensor_insp.hw_fault"
                    : (sensor.SoftGlitchActive ? "sensor_insp.comms_timeout" : "sensor_insp.nominal");
                emitted.Add(ScadaEventEmitter.SessionUi.EmitMsgSysSensorInspected(
                    sourceEngine: ownerEngine,
                    eventId: $"sens-inspected-{sensor.SensorId}-t{tick}",
                    tick: tick,
                    targetEntityId: sensor.HostEntityId,
                    hostId: sensor.HostEntityId,
                    teamKey: teamKey,
                    sensorName: sensor.DisplayName,
                    sensorId: sensor.SensorId,
                    findingKey: findingKey,
                    metadata: svcMeta));

                return sensor with
                {
                    InstalledDay = effectiveInstalledDay,
                    LastServicedDay = currentDay,
                    LastServiceType = completedTeamType,
                    LastServiceAction = SensorServiceAction.INSPECTED
                };
            }

            if (completedAction == SensorServiceAction.TESTED)
            {
                bool hardFaultPersists = sensor.HardwareFaultActive || sensor.HealthPct <= 0.0;
                emitted.Add(hardFaultPersists
                    ? ScadaEventEmitter.SessionUi.EmitAltSysSensorTestHwPersists(
                        sourceEngine: ownerEngine,
                        eventId: $"sens-tested-{sensor.SensorId}-t{tick}",
                        tick: tick,
                        targetEntityId: sensor.HostEntityId,
                        hostId: sensor.HostEntityId,
                        teamKey: teamKey,
                        sensorName: sensor.DisplayName,
                        sensorId: sensor.SensorId,
                        controllerModuleId: sensor.ControllerModuleId,
                        metadata: svcMeta)
                    : ScadaEventEmitter.SessionUi.EmitMsgSysSensorTestedOk(
                        sourceEngine: ownerEngine,
                        eventId: $"sens-tested-{sensor.SensorId}-t{tick}",
                        tick: tick,
                        targetEntityId: sensor.HostEntityId,
                        hostId: sensor.HostEntityId,
                        teamKey: teamKey,
                        sensorName: sensor.DisplayName,
                        sensorId: sensor.SensorId,
                        metadata: svcMeta));

                return sensor with
                {
                    InstalledDay = effectiveInstalledDay,
                    LastServicedDay = currentDay,
                    LastServiceType = completedTeamType,
                    LastServiceAction = SensorServiceAction.TESTED,
                    SoftGlitchActive = false,
                    RebootTicksRemaining = 0
                };
            }

            emitted.Add(ScadaEventEmitter.SessionUi.EmitMsgSysSensorServicedReplaced(
                sourceEngine: ownerEngine,
                eventId: $"sens-replaced-{sensor.SensorId}-t{tick}",
                tick: tick,
                targetEntityId: sensor.HostEntityId,
                hostId: sensor.HostEntityId,
                teamKey: teamKey,
                sensorName: sensor.DisplayName,
                sensorId: sensor.SensorId,
                metadata: svcMeta));

            return sensor with
            {
                HealthPct = 100.0,
                InstalledDay = effectiveInstalledDay,
                LastServicedDay = currentDay,
                LastServiceType = completedTeamType,
                LastServiceAction = SensorServiceAction.SERVICED,
                SoftGlitchActive = false,
                HardwareFaultActive = false,
                RebootTicksRemaining = 0
            };
        }

        double health = sensor.HealthPct;
        bool softGlitch = sensor.SoftGlitchActive;
        bool hardFault = sensor.HardwareFaultActive;
        int rebootRem = sensor.RebootTicksRemaining;

        // 2. Operator requested sensor reboot
        if (rebootRequested && rebootRem == 0)
        {
            rebootRem = RebootDurationTicks;
            emitted.Add(ScadaEventEmitter.SessionUi.EmitNtcSysSensorRebootInitiated(
                sourceEngine: ownerEngine,
                eventId: $"sens-reboot-start-{sensor.SensorId}-t{tick}",
                tick: tick,
                targetEntityId: sensor.HostEntityId,
                hostId: sensor.HostEntityId,
                sensorName: sensor.DisplayName,
                sensorId: sensor.SensorId,
                metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "SCADA RTU / Sensor Diagnostics",
                    ["sensorId"] = sensor.SensorId
                }));
        }
        else if (rebootRem > 0)
        {
            rebootRem = Math.Max(0, rebootRem - 1);
            if (rebootRem == 0)
            {
                var rbMeta = new Dictionary<string, string>
                {
                    ["sensorSource"] = "SCADA RTU / Sensor Diagnostics",
                    ["sensorId"] = sensor.SensorId
                };
                if (hardFault || health <= 0.0)
                {
                    // Hardware wear fault cannot be cleared by a remote reboot!
                    emitted.Add(ScadaEventEmitter.SessionUi.EmitAltSysSensorRebootHwPersists(
                        sourceEngine: ownerEngine,
                        eventId: $"sens-reboot-fail-{sensor.SensorId}-t{tick}",
                        tick: tick,
                        targetEntityId: sensor.HostEntityId,
                        hostId: sensor.HostEntityId,
                        sensorName: sensor.DisplayName,
                        sensorId: sensor.SensorId,
                        controllerModuleId: sensor.ControllerModuleId,
                        metadata: rbMeta));
                }
                else
                {
                    bool clearedGlitch = softGlitch;
                    softGlitch = false;
                    emitted.Add(ScadaEventEmitter.SessionUi.EmitNtcSysSensorRebootCompleted(
                        sourceEngine: ownerEngine,
                        eventId: $"sens-reboot-ok-{sensor.SensorId}-t{tick}",
                        tick: tick,
                        targetEntityId: sensor.HostEntityId,
                        hostId: sensor.HostEntityId,
                        sensorName: sensor.DisplayName,
                        sensorId: sensor.SensorId,
                        outcomeKey: clearedGlitch ? "sensor_reboot.comms_restored" : "sensor_reboot.nominal",
                        metadata: rbMeta));
                }
            }
        }

        // 3. Gradual deterministic wear based on expected lifespan & environmental/mechanical stress
        double prevHealth = health;
        double daysElapsed = stepMinutes / 1440.0;
        double baseWearPct = (daysElapsed / Math.Max(1.0, sensor.ExpectedLifespanDays)) * 100.0;
        double wear = baseWearPct * Math.Clamp(environmentalStressMultiplier, 0.4, 3.5);
        health = Math.Clamp(health - wear, 0.0, 100.0);

        // Threshold crossings: <= 25% Degraded WARNING, 0% Hard Hardware Fault CRITICAL
        if (prevHealth > DegradedHealthWarningPct && health <= DegradedHealthWarningPct && !hardFault)
        {
            emitted.Add(ScadaEventEmitter.SessionUi.EmitAltSysSensorHealthDegraded(
                sourceEngine: ownerEngine,
                eventId: $"sens-degraded-{sensor.SensorId}-t{tick}",
                tick: tick,
                targetEntityId: sensor.HostEntityId,
                hostId: sensor.HostEntityId,
                sensorName: sensor.DisplayName,
                sensorId: sensor.SensorId,
                controllerModuleId: sensor.ControllerModuleId,
                metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = sensor.DisplayName,
                    ["sensorId"] = sensor.SensorId
                }));
        }

        if (health <= 0.0 && !hardFault)
        {
            hardFault = true;
            softGlitch = false;
            emitted.Add(ScadaEventEmitter.SessionUi.EmitAltSysSensorHardwareFailed(
                sourceEngine: ownerEngine,
                eventId: $"sens-hard-fault-{sensor.SensorId}-t{tick}",
                tick: tick,
                targetEntityId: sensor.HostEntityId,
                hostId: sensor.HostEntityId,
                sensorName: sensor.DisplayName,
                sensorId: sensor.SensorId,
                failureDetailKey: sensor.IsCriticalControlSensor
                    ? "sensor_fail.critical"
                    : "sensor_fail.standard",
                controllerModuleId: sensor.ControllerModuleId,
                metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = sensor.DisplayName,
                    ["sensorId"] = sensor.SensorId
                }));
        }

        // 4. Rare transient soft telemetry glitch (can be cleared by Reboot Sensor!)
        // Tuned conservatively so fleet-wide nuisance timeouts remain occasional (~1 every ~9-10 game days on a 6-unit farm)
        // with an 8-game-hour startup grace window.
        if (!hardFault && !softGlitch && rebootRem == 0 && tick > 480)
        {
            double baseGlitchPerDay = sensor.HighMechanicalStrain ? 0.0012 : 0.00035;
            double ageFactor = health < 50.0 ? 1.5 : 1.0;
            double prob = baseGlitchPerDay * ageFactor * daysElapsed;
            if (glitchRoll01 < prob)
            {
                softGlitch = true;
                emitted.Add(ScadaEventEmitter.SessionUi.EmitAltSysSensorSoftGlitch(
                    sourceEngine: ownerEngine,
                    eventId: $"sens-glitch-{sensor.SensorId}-t{tick}",
                    tick: tick,
                    targetEntityId: sensor.HostEntityId,
                    hostId: sensor.HostEntityId,
                    sensorName: sensor.DisplayName,
                    sensorId: sensor.SensorId,
                    controllerModuleId: sensor.ControllerModuleId,
                    metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = sensor.DisplayName,
                        ["sensorId"] = sensor.SensorId
                    }));
            }
        }

        return sensor with
        {
            HealthPct = Math.Round(health, 2),
            SoftGlitchActive = softGlitch,
            HardwareFaultActive = hardFault,
            RebootTicksRemaining = rebootRem
        };
    }

    /// <summary>
    /// Applies a -debug-ui sensor fault/heal override deterministically inside the owning engine.
    /// </summary>
    public static SensorHealthRecord ApplyDebugSensorAction(
        SensorHealthRecord sensor,
        string action,
        EngineId ownerEngine,
        long tick,
        int currentDay,
        List<EventEnvelope> emitted)
    {
        var dbgMeta = new Dictionary<string, string>
        {
            ["sensorSource"] = $"{sensor.DisplayName} [Debug]",
            ["sensorId"] = sensor.SensorId
        };
        switch (action.Trim().ToUpperInvariant())
        {
            case "GLITCH":
                emitted.Add(ScadaEventEmitter.SessionUi.EmitAltSysSensorSoftGlitch(
                    sourceEngine: ownerEngine,
                    eventId: $"dbg-sens-glitch-{sensor.SensorId}-t{tick}",
                    tick: tick,
                    targetEntityId: sensor.HostEntityId,
                    hostId: sensor.HostEntityId,
                    sensorName: sensor.DisplayName,
                    sensorId: sensor.SensorId,
                    controllerModuleId: sensor.ControllerModuleId,
                    metadata: dbgMeta));
                return sensor with { SoftGlitchActive = true, HardwareFaultActive = false, RebootTicksRemaining = 0 };

            case "FAIL":
                emitted.Add(ScadaEventEmitter.SessionUi.EmitAltSysSensorHardwareFailed(
                    sourceEngine: ownerEngine,
                    eventId: $"dbg-sens-fail-{sensor.SensorId}-t{tick}",
                    tick: tick,
                    targetEntityId: sensor.HostEntityId,
                    hostId: sensor.HostEntityId,
                    sensorName: sensor.DisplayName,
                    sensorId: sensor.SensorId,
                    failureDetailKey: sensor.IsCriticalControlSensor
                        ? "sensor_fail.critical"
                        : "sensor_fail.standard",
                    controllerModuleId: sensor.ControllerModuleId,
                    metadata: dbgMeta));
                return sensor with { HealthPct = 0.0, SoftGlitchActive = false, HardwareFaultActive = true, RebootTicksRemaining = 0 };

            case "DEGRADE_LOW":
                emitted.Add(ScadaEventEmitter.SessionUi.EmitAltSysSensorHealthDegraded(
                    sourceEngine: ownerEngine,
                    eventId: $"dbg-sens-deg-{sensor.SensorId}-t{tick}",
                    tick: tick,
                    targetEntityId: sensor.HostEntityId,
                    hostId: sensor.HostEntityId,
                    sensorName: sensor.DisplayName,
                    sensorId: sensor.SensorId,
                    controllerModuleId: sensor.ControllerModuleId,
                    metadata: dbgMeta));
                return sensor with { HealthPct = 18.0, SoftGlitchActive = false, HardwareFaultActive = false, RebootTicksRemaining = 0 };

            case "HEAL":
            default:
                return sensor with
                {
                    HealthPct = 100.0,
                    LastServicedDay = currentDay,
                    SoftGlitchActive = false,
                    HardwareFaultActive = false,
                    RebootTicksRemaining = 0
                };
        }
    }
}
