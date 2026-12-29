using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    private static void EmitHardwareFaultRestartOrBreakerBlockedAdvisory(
        List<EventEnvelope> events,
        string turbineId,
        TurbineLockoutReason fault,
        string alarmCode,
        bool isBreakerClose,
        long tick)
    {
        string verb = isBreakerClose ? "Breaker close blocked" : "Remote restart blocked";
        string suffix = isBreakerClose ? "brk" : "blk";
        if (fault == TurbineLockoutReason.PitchSafetyLockout)
        {
            events.Add(new EventEnvelope(
                EventId: $"pitch-401-{suffix}-{turbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbineId,
                EventType: "PITCH_LOCKOUT_COMMAND_BLOCKED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: alarmCode,
                Summary: $"{turbineId}: {verb}. Pitch safety lockout active.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbineId}-PLC-PTCH",
                    ["sensorId"] = $"{turbineId}-PITCH-RESV",
                    ["sensorSource"] = $"Hub Pitch PLC ({turbineId}-PLC-PTCH)"
                }));
            return;
        }

        if (fault == TurbineLockoutReason.StormBroadsideLockout)
        {
            events.Add(new EventEnvelope(
                EventId: $"yaw-405-{suffix}-{turbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbineId,
                EventType: "STORM_BROADSIDE_LOCKOUT_COMMAND_BLOCKED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: alarmCode,
                Summary: $"{turbineId}: {verb}. Storm broadside yaw damage lockout active until yaw service completes.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbineId}-PLC-YAWN",
                    ["sensorId"] = $"{turbineId}-YAW-ERR",
                    ["sensorSource"] = $"Yaw & Nacelle Safety PLC ({turbineId}-PLC-YAWN)"
                }));
            return;
        }

        events.Add(new EventEnvelope(
            EventId: $"hw-lock-{suffix}-{turbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: turbineId,
            EventType: "HARDWARE_LOCKOUT_COMMAND_BLOCKED",
            Severity: AlarmSeverity.ADVISORY,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: alarmCode,
            Summary: $"{turbineId}: {verb}. Yaw brake pad depletion lockout active until brake service completes.",
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = $"{turbineId}-PLC-YAWN",
                ["sensorSource"] = $"Yaw & Nacelle Safety PLC ({turbineId}-PLC-YAWN)"
            }));
    }

    private static TurbineUnitState ApplyTurbineSecurityEventsAndDebug(
        TurbineUnitState current,
        EngineTickInput input,
        List<EventEnvelope> events)
    {
        var pacs = current.SafeSecurityPacs;
        string pacsSensorId = $"{current.TurbineId}-BASE-DOOR";
        bool pacsOnline = current.Sensors is null
            || current.Sensors.FirstOrDefault(s => string.Equals(s.SensorId, pacsSensorId, StringComparison.OrdinalIgnoreCase)) is not { } sr
            || (!sr.HardwareFaultActive && !sr.SoftGlitchActive && sr.RebootTicksRemaining == 0);

        // 1. Police security clearance or Debug Clear
        bool clearSecurity = input.IncomingEvents.Any(e => e.EventType == "POLICE_SECURITY_CLEARED" && e.Tick == input.Tick)
            || input.Commands.Any(c =>
                c.CommandType == CommandType.DEBUG_SECURITY_OVERRIDE
                && (string.IsNullOrWhiteSpace(c.TargetEntityId) || string.Equals(c.TargetEntityId, current.TurbineId, StringComparison.OrdinalIgnoreCase))
                && c.Payload.TryGetValue("action", out var a)
                && string.Equals(a, "CLEAR_ALL", StringComparison.OrdinalIgnoreCase));
        if (clearSecurity)
        {
            pacs = TurbineSecurityPacsState.Default;
            current = current with
            {
                SecurityPacs = pacs,
                SecurityIntrusionLockout = false
            };
        }

        // 2. Authorized crew PACS access (ENTRY -> ACCESS_GRANTED; EXIT -> ARMED or fatigued DOOR_HELD_OPEN)
        foreach (var ev in input.IncomingEvents.Where(e =>
            e.EventType == "CREW_PACS_ACCESS"
            && e.Tick == input.Tick - 1
            && string.Equals(e.TargetEntityId, current.TurbineId, StringComparison.OrdinalIgnoreCase)))
        {
            bool heldOpen = ev.Metadata is not null
                && ev.Metadata.TryGetValue("doorHeldOpen", out var ho)
                && string.Equals(ho, "true", StringComparison.OrdinalIgnoreCase);
            bool crewExit = ev.Metadata is not null
                && ev.Metadata.TryGetValue("phase", out var ph)
                && string.Equals(ph, "EXIT", StringComparison.OrdinalIgnoreCase);

            if (heldOpen)
            {
                pacs = pacs with
                {
                    SecurityStatus = SecuritySensorStatus.DOOR_HELD_OPEN,
                    TowerBaseDoorOpen = true,
                    NacelleHatchTamper = false,
                    TowerLadderMotion = false,
                    NacelleMotion = false
                };
                current = current with { SecurityPacs = pacs };
                if (pacsOnline)
                {
                    events.Add(new EventEnvelope(
                        EventId: $"sec-208-held-{current.TurbineId}-t{input.Tick}",
                        Tick: input.Tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: current.TurbineId,
                        EventType: "TURBINE_DOOR_HELD_OPEN",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "SEC-208",
                        Summary: $"{current.TurbineId}: Tower base door or nacelle hatch unlatched (DOOR HELD OPEN).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["sensorSource"] = $"Tower Door, Hatch & Motion PACS ({current.TurbineId}-IO-NENV)",
                            ["sensorId"] = pacsSensorId
                        }));
                }
            }
            else if (crewExit)
            {
                pacs = TurbineSecurityPacsState.Default;
                current = current with { SecurityPacs = pacs };
            }
            else
            {
                pacs = pacs with
                {
                    SecurityStatus = SecuritySensorStatus.ACCESS_GRANTED,
                    TowerBaseDoorOpen = true,
                    TowerLadderMotion = true,
                    NacelleMotion = true,
                    NacelleHatchTamper = false
                };
                current = current with { SecurityPacs = pacs };
            }
        }

        // 3. Real security intrusion target impact (Vandalism, Theft, Sabotage, Arson, Intruder Injury Lockout)
        foreach (var ev in input.IncomingEvents.Where(e =>
            e.EventType == "INTERNAL_SECURITY_TARGET_IMPACT"
            && e.Tick == input.Tick
            && string.Equals(e.TargetEntityId, current.TurbineId, StringComparison.OrdinalIgnoreCase)))
        {
            string kind = ev.Metadata is not null && ev.Metadata.TryGetValue("impactKind", out var k) ? k : string.Empty;
            pacs = new TurbineSecurityPacsState(
                SecurityStatus: SecuritySensorStatus.DOOR_FORCED,
                TowerBaseDoorOpen: true,
                NacelleHatchTamper: kind is "SABOTAGE_SUBTERFUGE" or "ARSON_FIRE",
                TowerLadderMotion: true,
                NacelleMotion: kind is "SABOTAGE_SUBTERFUGE" or "ARSON_FIRE" or "INTRUDER_INJURY" or "SAFETY_LOCKOUT",
                IntrusionLockoutActive: kind == "SAFETY_LOCKOUT");

            if (kind is "VANDALISM_TRIP" or "THEFT_TRIP")
            {
                current = current with
                {
                    GroundFaultAlarm = true,
                    BreakerClosed = false,
                    OperationalState = TurbineOperationalState.FAULT_TRIP,
                    ActivePowerMw = 0.0,
                    SecurityPacs = pacs
                };
            }
            else if (kind == "SABOTAGE_SUBTERFUGE")
            {
                // Subterfuge: covertly degrades nacelle seal & tampers converter/nacelle without obvious smash-and-grab
                current = current with
                {
                    HousingSealIntegrityPct = Math.Min(current.HousingSealIntegrityPct, 42.0),
                    GroundFaultAlarm = true,
                    BreakerClosed = false,
                    OperationalState = TurbineOperationalState.FAULT_TRIP,
                    ActivePowerMw = 0.0,
                    SecurityPacs = pacs with { SecurityStatus = SecuritySensorStatus.TAMPER }
                };
            }
            else if (kind == "ARSON_FIRE")
            {
                current = current with
                {
                    NacelleFireActive = true,
                    BreakerClosed = false,
                    ParkedByOperator = true,
                    OperationalState = TurbineOperationalState.FAULT_TRIP,
                    ActivePowerMw = 0.0,
                    Telemetry = current.SafeTelemetry with { SmokeDetected = true, HoldingBrakeEngaged = true },
                    SecurityPacs = pacs
                };
            }
            else if (kind == "SAFETY_LOCKOUT")
            {
                current = current with
                {
                    ParkedByOperator = true,
                    BreakerClosed = false,
                    OperationalState = TurbineOperationalState.STANDBY,
                    ActivePowerMw = 0.0,
                    SecurityPacs = pacs,
                    SecurityIntrusionLockout = true
                };
            }
            else
            {
                current = current with { SecurityPacs = pacs };
            }

            if (pacsOnline)
            {
                events.Add(new EventEnvelope(
                    EventId: $"sec-408-{current.TurbineId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: current.TurbineId,
                    EventType: "TURBINE_DOOR_FORCED_TAMPER",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SEC-408",
                    Summary: $"{current.TurbineId}: PACS breach detected. Tower door or nacelle hatch tamper and motion ({kind}).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Tower Door, Hatch & Motion PACS ({current.TurbineId}-IO-NENV)",
                        ["sensorId"] = pacsSensorId
                    }));
            }
        }

        // 4. -debug-ui direct turbine door/hatch tamper injection
        foreach (var cmd in input.Commands.Where(c =>
            c.CommandType == CommandType.DEBUG_SECURITY_OVERRIDE
            && string.Equals(c.TargetEntityId, current.TurbineId, StringComparison.OrdinalIgnoreCase)
            && c.Payload.TryGetValue("action", out var a)
            && string.Equals(a, "FORCE_TURBINE_DOOR_TAMPER", StringComparison.OrdinalIgnoreCase)))
        {
            pacs = new TurbineSecurityPacsState(
                SecurityStatus: SecuritySensorStatus.DOOR_FORCED,
                TowerBaseDoorOpen: true,
                NacelleHatchTamper: true,
                TowerLadderMotion: true,
                NacelleMotion: true,
                IntrusionLockoutActive: false);
            current = current with { SecurityPacs = pacs };
            if (pacsOnline)
            {
                events.Add(new EventEnvelope(
                    EventId: $"sec-408-dbg-{current.TurbineId}-t{input.Tick}",
                    Tick: input.Tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: current.TurbineId,
                    EventType: "TURBINE_DOOR_FORCED_TAMPER",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "SEC-408",
                    Summary: $"{current.TurbineId}: PACS breach detected. Tower door forced, nacelle hatch tamper, and motion (Debug Injected).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Tower Door, Hatch & Motion PACS ({current.TurbineId}-IO-NENV)",
                        ["sensorId"] = pacsSensorId
                    }));
            }
        }

        return current;
    }

    private static (string BrakeNote, string MotorNote, bool HasFinding) BuildYawBrakeAndMotorInspectionNotes(
        TurbineUnitState current,
        TurbineComponentTelemetry tel)
    {
        string yawBrakeState = current.YawBrakeDepletedLockout
            ? "DEPLETED LOCKOUT"
            : (current.YawBrakeDragActive
                ? "CALIPER DRAG"
                : (tel.YawBrakePadDepthMm <= TurbineSensorDescriptors.YawBrakePadCriticalDepthMm
                    ? "CRITICAL"
                    : (tel.YawBrakePadDepthMm <= TurbineSensorDescriptors.YawBrakePadWarningDepthMm ? "LOW" : "OK")));
        string yawBrakeNote = $" Yaw Brake: {tel.YawBrakePadDepthMm:F1}/{TurbineSensorDescriptors.YawBrakePadNominalDepthMm:F1} mm ({yawBrakeState}).";
        string yawMotorState = current.YawMotorFailed
            ? "MOTOR FAULT"
            : (current.YawMotorThermalLockout
                ? "THERMAL HOLD"
                : (tel.YawMotorTempC >= TurbineSensorDescriptors.YawMotorTempWarningC ? "HIGH TEMP" : "OK"));
        string yawMotorNote = $" Yaw Motor: {tel.YawMotorTempC:F1} Â°C ({yawMotorState}).";
        bool hasFinding = tel.YawBrakePadDepthMm <= TurbineSensorDescriptors.YawBrakePadWarningDepthMm
            || current.YawBrakeDragActive
            || current.YawBrakeDepletedLockout
            || current.YawMotorFailed
            || current.YawMotorThermalLockout
            || tel.YawMotorTempC >= TurbineSensorDescriptors.YawMotorTempWarningC;
        return (yawBrakeNote, yawMotorNote, hasFinding);
    }

    private static bool IsMechanicalElectricalWrench(string? category) =>
        string.Equals(category, "MECHANICAL_ELECTRICAL", StringComparison.OrdinalIgnoreCase)
        || string.Equals(category, "MECHANICAL_ELECTRICAL_GLITCHES", StringComparison.OrdinalIgnoreCase);
}
