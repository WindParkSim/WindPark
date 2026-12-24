using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    private static TurbineUnitState ApplyDirectLightningStrike(
        TurbineUnitState current,
        long tick,
        ISeededRng rng,
        List<EventEnvelope> events)
    {
        var tel = current.SafeTelemetry;
        int nextStrikes = tel.LightningStrikeCount + 1;
        double lightningMitigation = current.HasRetrofit("LIGHTNING_BRUSH_KIT") ? 0.50 : 1.0;
        double integrityLoss = Math.Round((14.0 + (rng.NextUnitDouble() * 8.0)) * lightningMitigation, 1);
        double nextIntegrity = Math.Round(Math.Clamp(current.LpsReceptorIntegrityPct - integrityLoss, 0.0, 100.0), 1);

        if (nextIntegrity >= 55.0)
        {
            // Intact LPS shunts lightning surge cleanly to earth!
            tel = tel with { LightningStrikeCount = nextStrikes };
            events.Add(new EventEnvelope(
                EventId: $"lps-101-{current.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: current.TurbineId,
                EventType: "TURBINE_LIGHTNING_STRIKE_SHUNTED",
                Severity: AlarmSeverity.ADVISORY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "LPS-101",
                Summary: $"{current.TurbineId}: Direct lightning strike logged ({nextStrikes} total). Blade LPS shunted surge to ground.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{current.TurbineId}-RTU-CMS",
                    ["sensorId"] = $"{current.TurbineId}-LPS-CNT",
                    ["sensorSource"] = $"Blade Lightning Protection Strike Counter ({current.TurbineId}-RTU-CMS)",
                    ["strikeCount"] = nextStrikes.ToString()
                }));
            return current with
            {
                LpsReceptorIntegrityPct = nextIntegrity,
                Telemetry = tel
            };
        }

        if (nextIntegrity >= 25.0)
        {
            // Degraded LPS: partial surge leakage trips converter/ground-fault relay!
            tel = tel with
            {
                LightningStrikeCount = nextStrikes,
                LpsIntact = false
            };
            events.Add(new EventEnvelope(
                EventId: $"lps-201-{current.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: current.TurbineId,
                EventType: "TURBINE_LIGHTNING_SURGE_TRIP",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "LPS-201",
                Summary: $"Converter surge detected following lightning strike #{nextStrikes}. Breaker automatically opened to isolate unit.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{current.TurbineId}-RTU-CMS",
                    ["sensorId"] = $"{current.TurbineId}-LPS-CNT",
                    ["readingDisplay"] = $"Strike #{nextStrikes}",
                    ["sensorSource"] = $"Blade Lightning Protection Strike Counter ({current.TurbineId}-RTU-CMS)",
                    ["strikeCount"] = nextStrikes.ToString()
                }));
            return current with
            {
                GroundFaultAlarm = true,
                BreakerClosed = false,
                OperationalState = TurbineOperationalState.FAULT_TRIP,
                ActivePowerMw = 0.0,
                LpsReceptorIntegrityPct = nextIntegrity,
                OverallHealthPct = Math.Max(15.0, Math.Round(current.OverallHealthPct - 6.0, 2)),
                Telemetry = tel
            };
        }

        // Compromised LPS (< 25%): shattered blade tip composite + severe surge trip + 20% blade/nacelle fire chance!
        bool fireIgnited = rng.NextUnitDouble() < 0.20;
        tel = tel with
        {
            LightningStrikeCount = nextStrikes,
            LpsIntact = false,
            LeadingEdgeErosionPct = Math.Clamp(Math.Round(tel.LeadingEdgeErosionPct + 25.0, 2), 0.0, 100.0),
            SmokeDetected = fireIgnited || tel.SmokeDetected
        };
        events.Add(new EventEnvelope(
            EventId: $"lps-401-{current.TurbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: current.TurbineId,
            EventType: "TURBINE_LIGHTNING_BLADE_DAMAGE",
            Severity: fireIgnited ? AlarmSeverity.EMERGENCY : AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: fireIgnited ? "FIRE-901" : "LPS-401",
            Summary: fireIgnited
                ? "Nacelle fire detected. Breaker automatically opened to isolate unit. Dispatch Emergency Services (Fire / 911)."
                : $"Blade structural fault and converter surge following lightning strike #{nextStrikes}. Breaker automatically opened to isolate unit; fault interlock engaged, remote restart disabled.",
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = fireIgnited ? $"{current.TurbineId}-PLC-YAWN" : $"{current.TurbineId}-RTU-CMS",
                ["sensorId"] = fireIgnited ? $"{current.TurbineId}-SMOKE-OPT" : $"{current.TurbineId}-LPS-CNT",
                ["readingDisplay"] = fireIgnited ? "SMOKE / FLAME ALARM" : $"Strike #{nextStrikes}",
                ["sensorSource"] = fireIgnited ? $"Nacelle Optical Smoke Detector ({current.TurbineId}-PLC-YAWN)" : $"Blade Lightning Protection Strike Counter ({current.TurbineId}-RTU-CMS)",
                ["strikeCount"] = nextStrikes.ToString()
            }));
        return current with
        {
            GroundFaultAlarm = true,
            BreakerClosed = false,
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            ActivePowerMw = 0.0,
            SubsurfaceDelaminationLatent = true,
            NacelleFireActive = fireIgnited || current.NacelleFireActive,
            LpsReceptorIntegrityPct = nextIntegrity,
            OverallHealthPct = Math.Max(10.0, Math.Round(current.OverallHealthPct - 24.0, 2)),
            Telemetry = tel
        };
    }

    private static TurbineUnitState AbortInProgressTurbineActuators(
        TurbineUnitState unit,
        long tick,
        List<EventEnvelope> events,
        string reason)
    {
        string scope = unit.TurbineId.ToUpperInvariant();
        bool abortedAny = false;

        if (unit.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH
            or TurbineTransitionPhase.SPINNING_DOWN_BREAKER
            or TurbineTransitionPhase.SPINNING_DOWN_BRAKE)
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, "ACTION_BTN:TURBINE:SPIN_DOWN_PARK",
                CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, ActionButtonKind.STATEFUL,
                unit.TurbineId, $"{scope}:RUN_STATE", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }
        else if (unit.TransitionPhase is TurbineTransitionPhase.STARTING_BRAKE_RELEASE
            or TurbineTransitionPhase.STARTING_GRID_SYNC)
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, "ACTION_BTN:TURBINE:SPIN_UP_RUN",
                CommandType.COMMAND_TURBINE_RESTART, ActionButtonKind.STATEFUL,
                unit.TurbineId, $"{scope}:RUN_STATE", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }
        else if (unit.TransitionPhase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING)
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, "ACTION_BTN:TURBINE:UNIT_SYS_ARM",
                CommandType.ARM_TURBINE_EMERGENCY, ActionButtonKind.SYS_ARM_RED,
                unit.TurbineId, $"{scope}:EMERGENCY", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }

        if (unit.TargetDerateCapPct.HasValue)
        {
            int pct = (int)Math.Round(unit.TargetDerateCapPct.Value);
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, $"ACTION_BTN:TURBINE:DERATE:{pct}",
                CommandType.SET_TURBINE_DERATE_CAP, ActionButtonKind.STATEFUL,
                unit.TurbineId, $"{scope}:DERATE", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }

        if (unit.TargetPitchAlgorithm.HasValue && unit.PitchAlgorithmTransitionTicks > 0)
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, $"ACTION_BTN:TURBINE:PITCH:{unit.TargetPitchAlgorithm.Value}",
                CommandType.SET_TURBINE_PITCH_ALGORITHM, ActionButtonKind.STATEFUL,
                unit.TurbineId, $"{scope}:PITCH", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }

        if (unit.TargetWakeSteeringOffsetDeg.HasValue)
        {
            int deg = (int)Math.Round(unit.TargetWakeSteeringOffsetDeg.Value);
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, $"ACTION_BTN:TURBINE:WAKE_STEER:{deg}",
                CommandType.SET_WAKE_STEERING_OFFSET, ActionButtonKind.STATEFUL,
                unit.TurbineId, $"{scope}:WAKE_STEER", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }

        if (unit.YawUntwistTicksRemaining > 0)
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick, EngineId.TURBINE_SUBSYSTEMS, "ACTION_BTN:TURBINE:YAW_UNTWIST",
                CommandType.COMMAND_YAW_UNTWIST, ActionButtonKind.ONE_SHOT,
                unit.TurbineId, $"{scope}:YAW_UNTWIST", ActuatorProgressState.REJECTED, reason));
            abortedAny = true;
        }

        if (!abortedAny)
        {
            return unit;
        }

        events.Add(new EventEnvelope(
            EventId: $"plc-abort-{unit.TurbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: unit.TurbineId,
            EventType: "TURBINE_ACTUATOR_ABORTED_PLC_OFFLINE",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "PLC-402",
            Summary: reason,
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = $"{unit.TurbineId}-PLC-CONV",
                ["sensorSource"] = $"Turbine {unit.TurbineId} Local PLC Controller"
            }));

        return unit with
        {
            TransitionPhase = TurbineTransitionPhase.NONE,
            TransitionTicksRemaining = 0,
            EmergencySysArmTicksRemaining = 0,
            TargetDerateCapPct = null,
            TargetPitchAlgorithm = null,
            PitchAlgorithmTransitionTicks = 0,
            TargetWakeSteeringOffsetDeg = null,
            YawUntwistTicksRemaining = 0
        };
    }

    private static (double PowerFactor, double WearFactor, double PitchBiasDeg) EvaluatePitchAlgorithmModifiers(
        PitchFeatherAlgorithm algorithm,
        double localWindMps,
        double wakeDeficitRatio,
        WindExposureTier exposure) => algorithm switch
    {
        PitchFeatherAlgorithm.WAKE_SHADOW_RECOVERY => wakeDeficitRatio >= 0.04
            ? (1.13, 0.94, -0.6)  // Strong recovery in turbulent wake shadow
            : (0.95, 0.96, 0.4),  // Slightly suboptimal in unobstructed leading-edge air

        PitchFeatherAlgorithm.LEADING_LOW_WIND_BOOST => exposure == WindExposureTier.LEADING_EDGE && localWindMps < 9.5
            ? (1.15, 1.04, -1.0)  // Fine-pitch high-lift capture in calm leading-edge air
            : (localWindMps >= 11.5 ? (1.00, 1.22, -0.8) : (1.05, 1.06, -0.5)),

        PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED => localWindMps >= 12.5
            ? (0.98, 0.72, 4.2)   // Major wear reduction under high winds
            : (0.93, 0.85, 2.0),  // Slight yield trade-off in calm/moderate air

        PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT => (1.12, 1.42, -1.2),

        PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR => (0.74, 0.65, 6.5),

        PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE => (0.97, 0.94, 1.8),

        _ => (1.00, 1.00, 0.0)    // BALANCED_NOMINAL
    };

    private static void EmitLotoBlockedAdvisory(List<EventEnvelope> events, TurbineUnitState unit, long tick)
    {
        events.Add(new EventEnvelope(
            EventId: $"loto-203-{unit.TurbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: unit.TurbineId,
            EventType: "LOTO_COMMAND_BLOCKED",
            Severity: AlarmSeverity.ADVISORY,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "LOTO-203",
            Summary: $"{unit.TurbineId}: Control command blocked. LOTO active.",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"Safety Interlock & LOTO Panel ({unit.TurbineId})"
            }));
    }

    private static void EmitLockoutBlockedAdvisory(List<EventEnvelope> events, TurbineUnitState unit, long tick)
    {
        string needed = (!unit.EmergencyInspectionCompleted, !unit.EmergencyRepairCompleted) switch
        {
            (true, true) => "safety inspection AND mechanical brake/drivetrain repair",
            (true, false) => "safety inspection",
            (false, true) => "mechanical brake/drivetrain repair",
            _ => "active hazard clearance"
        };

        events.Add(new EventEnvelope(
            EventId: $"lock-201-{unit.TurbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: unit.TurbineId,
            EventType: "EMERGENCY_LOCKOUT_COMMAND_BLOCKED",
            Severity: AlarmSeverity.ADVISORY,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "LOCK-201",
            Summary: $"{unit.TurbineId}: Control command blocked. E-Stop lockout active (pending: {needed}).",
            Metadata: new Dictionary<string, string>
            {
                ["sensorSource"] = $"Safety Interlock & Lockout PLC ({unit.TurbineId})"
            }));
    }

    private static TurbineUnitState EvaluateRoutineCompliance(
        TurbineUnitState turbine,
        WeatherSiteState weather,
        long tick,
        ISeededRng rng,
        List<EventEnvelope> events)
    {
        int currentDay = Math.Max(1, weather.DayNumber);
        var current = turbine;

        // 1. Raise SCADA informational alert once turbine reaches its 30-day routine compliance due date.
        if (currentDay >= current.NextComplianceDueDay && current.ComplianceRequestRaisedDay is null)
        {
            double roll = rng.NextUnitDouble();
            RoutineInspectionKind kind = roll switch
            {
                < 0.34 => RoutineInspectionKind.COMPLIANCE_INSPECTION,
                < 0.67 => RoutineInspectionKind.SAFETY_INSPECTION,
                _ => RoutineInspectionKind.GROUNDS_INSPECTION
            };

            string kindText = kind switch
            {
                RoutineInspectionKind.SAFETY_INSPECTION => "Safety Inspection",
                RoutineInspectionKind.GROUNDS_INSPECTION => "Grounds Inspection",
                _ => "Compliance Inspection"
            };

            current = current with
            {
                ComplianceRequestRaisedDay = currentDay,
                PendingComplianceKind = kind
            };

            events.Add(new EventEnvelope(
                EventId: $"maint-101-{current.TurbineId}-d{currentDay}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: current.TurbineId,
                EventType: "ROUTINE_MAINTENANCE_REQUESTED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "MAINT-101",
                Summary: $"{current.TurbineId}: 30-day routine {kindText} due within {ComplianceGraceDays} days.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = "Site Compliance & Routine Maintenance Scheduler",
                    ["inspectionKind"] = kind.ToString(),
                    ["graceDeadlineDay"] = (currentDay + ComplianceGraceDays).ToString()
                }));
        }

        // 2. Track whether the turbine is actively operated while a routine compliance inspection is required.
        //    If parked before due and kept out of service until inspected, OperatedWithoutCompliance remains false (no fine!).
        if (current.ComplianceRequestRaisedDay is not null)
        {
            bool activelyOperating = !current.ParkedByOperator
                && !current.LotoLocked
                && current.OperationalState is TurbineOperationalState.NOMINAL
                    or TurbineOperationalState.POWER_MAX
                    or TurbineOperationalState.DERATED
                    or TurbineOperationalState.CURTAILMENT
                && current.ActivePowerMw > 0.05;

            if (activelyOperating && !current.OperatedWithoutCompliance)
            {
                current = current with { OperatedWithoutCompliance = true };
            }

            // 3. After 7 overdue days, levy a regulatory compliance fine ONLY if the unit was operated without inspection.
            if (currentDay >= current.ComplianceRequestRaisedDay.Value + ComplianceGraceDays
                && current.OperatedWithoutCompliance
                && !current.ComplianceFineLeviedForCycle)
            {
                current = current with { ComplianceFineLeviedForCycle = true };
                events.Add(new EventEnvelope(
                    EventId: $"maint-205-{current.TurbineId}-d{currentDay}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: current.TurbineId,
                    EventType: "COMPLIANCE_FINE_LEVIED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "MAINT-205",
                    Summary: $"{current.TurbineId}: Compliance fine levied (${ComplianceFineUsd:N0}). Operated past 7-day routine inspection deadline.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = "Regulatory Compliance Audit Monitor",
                        ["costUsd"] = ComplianceFineUsd.ToString(System.Globalization.CultureInfo.InvariantCulture),
                        ["fineUsd"] = ComplianceFineUsd.ToString(System.Globalization.CultureInfo.InvariantCulture)
                    }));
            }
        }

        return current;
    }

    private static TurbineUnitState EvaluateTurbineSensorHealth(
        TurbineUnitState turbine,
        TurbineWindSample localWind,
        WeatherSiteState weather,
        EngineTickInput input,
        ISeededRng rng,
        List<EventEnvelope> events,
        TurbineModelCapabilities? capabilities = null)
    {
        int currentDay = Math.Max(1, weather.DayNumber);
        int stepMinutes = Math.Max(1, input.SimulatedMinutesPerTick);

        var sensors = SensorCatalog.EnsureAllTurbineSensors(
            turbine.Sensors,
            turbine.TurbineId,
            turbine.Archetype,
            currentDay,
            capabilities);

        var rebootSensorIds = input.Commands
            .Where(static c => c.CommandType == CommandType.REBOOT_SENSOR)
            .Select(static c => c.Payload.TryGetValue("sensorId", out var sid) && !string.IsNullOrWhiteSpace(sid) ? sid : c.TargetEntityId)
            .Where(static s => !string.IsNullOrWhiteSpace(s))
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        var servicedSensorIds = input.IncomingEvents
            .Where(static e => e.EventType == "WORK_ORDER_COMPLETED" && e.Metadata is not null && e.Metadata.ContainsKey("targetSensorId"))
            .Select(static e => e.Metadata!["targetSensorId"])
            .ToHashSet(StringComparer.OrdinalIgnoreCase);

        double windFactor = 0.8 + Math.Clamp(localWind.EffectiveWindSpeedMps / 12.0, 0.2, 2.2);
        double exposureFactor = turbine.WindExposureTier switch
        {
            WindExposureTier.LEADING_EDGE => 1.25,
            WindExposureTier.MID_ARRAY => 1.0,
            _ => 0.90
        };

        var debugSensorActions = input.Commands
            .Where(static c => c.CommandType == CommandType.DEBUG_SET_SENSOR_STATE
                && c.Payload.ContainsKey("sensorId")
                && c.Payload.ContainsKey("action"))
            .ToDictionary(
                static c => c.Payload["sensorId"],
                static c => c.Payload["action"],
                StringComparer.OrdinalIgnoreCase);

        for (int i = 0; i < sensors.Count; i++)
        {
            var rec = sensors[i];
            if (debugSensorActions.TryGetValue(rec.SensorId, out string? dbgAction))
            {
                sensors[i] = SensorCatalog.ApplyDebugSensorAction(
                    rec, dbgAction, EngineId.TURBINE_SUBSYSTEMS, input.Tick, currentDay, events);
                continue;
            }

            double stress = rec.HighMechanicalStrain
                ? windFactor * exposureFactor * (1.0 + (localWind.LocalTurbulenceRatio * 1.4))
                : 1.0;

            if (turbine.NacelleFireActive)
            {
                stress *= 3.0;
            }

            sensors[i] = SensorCatalog.AdvanceSensor(
                rec,
                EngineId.TURBINE_SUBSYSTEMS,
                input.Tick,
                currentDay,
                stepMinutes,
                stress,
                rebootRequested: rebootSensorIds.Contains(rec.SensorId),
                servicedCompleted: servicedSensorIds.Contains(rec.SensorId),
                glitchRoll01: rng.NextUnitDouble(),
                events);
        }

        return turbine with { Sensors = sensors };
    }

    internal static (int SpinDownTicks, int SpinUpTicks) ResolveNominalInertiaTicks(
        TurbineUnitState turbine,
        IReadOnlyDictionary<string, TurbineModelPreset>? models)
    {
        if (models is not null && models.TryGetValue(turbine.ModelId, out var preset))
        {
            return (preset.EffectiveNominalSpinDownTicks, preset.EffectiveNominalSpinUpTicks);
        }

        int down = TurbineModelPreset.ComputeFallbackNominalSpinDownTicks(
            turbine.RotorDiameterM,
            turbine.RatedPowerMw,
            turbine.Archetype);
        int up = TurbineModelPreset.ComputeFallbackNominalSpinUpTicks(down);
        return (down, up);
    }

    internal static double ComputeRatedRotorRpm(DrivetrainArchetype archetype) =>
        archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 11.2 : 15.3;

    internal static (int BrakeReleaseTicks, int SyncTicks) ComputeSpinUpStageTicks(int nominalSpinUpTicks)
    {
        int clamped = Math.Clamp(nominalSpinUpTicks, 2, 16);
        int releaseTicks = clamped >= 6 ? 2 : 1;
        int syncTicks = Math.Max(1, clamped - releaseTicks);
        return (releaseTicks, syncTicks);
    }

    internal static int ComputeSpinDownBrakeTicks(
        TurbineUnitState turbine,
        int nominalSpinDownTicks,
        bool isEmergencyBraking)
    {
        double currentRpm = Math.Max(0.0, turbine.SafeTelemetry.RotorRpm);
        if (currentRpm <= 0.15)
        {
            return 1;
        }

        double emergScale = isEmergencyBraking ? 0.50 : 1.0;
        int baseBrake = nominalSpinDownTicks >= 13 ? 3 : (nominalSpinDownTicks >= 8 ? 2 : 1);
        if (isEmergencyBraking)
        {
            baseBrake = Math.Max(1, (int)Math.Ceiling(baseBrake * 0.5));
        }

        double wear = Math.Clamp(turbine.SafeTelemetry.BrakePadWearPct, 0.0, 100.0);
        double wearExcess = Math.Max(0.0, (wear - 20.0) / 80.0);
        double wearCurve = (0.45 * wearExcess) + (0.55 * wearExcess * wearExcess);
        int extraBrake = (int)Math.Round(wearCurve * Math.Max(4.0, nominalSpinDownTicks * 0.65) * emergScale);
        return Math.Max(1, baseBrake + extraBrake);
    }

    internal static (int PitchTicks, int BrakeTicks) ComputeSpinDownStageTicks(
        TurbineUnitState turbine,
        double localWindMps,
        int nominalSpinDownTicks,
        bool isEmergencyBraking)
    {
        double currentRpm = Math.Max(0.0, turbine.SafeTelemetry.RotorRpm);
        if (currentRpm <= 0.15)
        {
            // Already at standstill (e.g., post-fault trip): brief 2-tick feather check + breaker + brake latch.
            return (isEmergencyBraking ? 1 : 2, 1);
        }

        double ratedRpm = ComputeRatedRotorRpm(turbine.Archetype);
        double rpmRatio = Math.Clamp(currentRpm / ratedRpm, 0.20, 1.35);
        double windFactor = Math.Clamp((localWindMps - 8.5) / 14.0, -0.15, 0.35);
        double speedScale = Math.Clamp(0.55 + (0.45 * rpmRatio) + (windFactor * 0.55), 0.50, 1.45);
        double emergScale = isEmergencyBraking ? 0.50 : 1.0;

        int scaledBaseTotal = Math.Max(3, (int)Math.Round(nominalSpinDownTicks * speedScale * emergScale));
        int baseBrake = scaledBaseTotal >= 13 ? 3 : (scaledBaseTotal >= 8 ? 2 : 1);
        if (isEmergencyBraking)
        {
            baseBrake = Math.Max(1, (int)Math.Ceiling(baseBrake * 0.5));
        }

        int pitchTicks = Math.Max(1, scaledBaseTotal - 1 - baseBrake);
        int brakeTicks = ComputeSpinDownBrakeTicks(turbine, nominalSpinDownTicks, isEmergencyBraking);
        return (pitchTicks, brakeTicks);
    }

    private static TurbineComponentTelemetry UpdateCoastingOrStoppedTelemetry(
        TurbineComponentTelemetry tel,
        WeatherSiteState weather,
        bool holdingBrake,
        bool fireActive,
        int nominalSpinDownTicks,
        double ratedRpm,
        bool isDirectDrive)
    {
        var stopped = UpdateStoppedTelemetry(tel, weather, holdingBrake, fireActive);
        if (fireActive || holdingBrake || tel.RotorRpm <= 0.15)
        {
            return stopped;
        }

        double coastStep = Math.Max(0.45, ratedRpm / Math.Max(2.0, nominalSpinDownTicks * 0.85));
        double nextRpm = tel.RotorRpm <= coastStep + 0.15
            ? 0.0
            : Math.Round(tel.RotorRpm - coastStep, 2);
        if (nextRpm <= 0.05)
        {
            return stopped;
        }

        double nextPitch = Math.Round(Math.Min(88.0, Math.Max(tel.PitchAngleDeg + 14.0, 74.0)), 1);
        double nextGenRpm = Math.Round(isDirectDrive ? nextRpm : nextRpm * 65.0, 0);
        return stopped with
        {
            RotorRpm = nextRpm,
            GeneratorRpm = nextGenRpm,
            PitchAngleDeg = nextPitch
        };
    }

    private static TurbineComponentTelemetry UpdateStoppedTelemetry(
        TurbineComponentTelemetry tel,
        WeatherSiteState weather,
        bool holdingBrake,
        bool fireActive) =>
        tel with
        {
            RotorRpm = 0.0,
            PitchAngleDeg = 88.0,
            GeneratorRpm = 0.0,
            GearboxOilPressureBar = 0.0,
            GearboxOilTempC = Math.Round(fireActive ? 192.0 : Math.Max(weather.AmbientTempC + 8.0, tel.GearboxOilTempC - 0.8), 1),
            GearboxVibrationMmS = 0.1,
            HoldingBrakeEngaged = holdingBrake,
            TowerVibrationMmS = 0.2,
            NacelleAmbientTempC = Math.Round(weather.AmbientTempC + (fireActive ? 110.0 : 4.0), 1),
            HeatersActive = false,
            AcousticNoiseDba = Math.Round(32.0 + Math.Clamp(weather.FreeStreamWindSpeedMps * 0.45, 0.0, 12.0), 1)
        };

    private readonly record struct BladeHeaterStepResult(
        bool Engaged,
        double DrawMw,
        double RuntimeHours,
        double HoursSinceService,
        bool Faulted);

    /// <summary>
    /// BL-063: Evaluates electro-thermal blade heater engagement (including dry-cold AUTO false-activation at &lt;= 2.0 C),
    /// model-scaled draw (bladeHeaterDrawKw), cumulative runtime hours, 90-day calendar 30% fail-to-engage risk,
    /// and the 30-day (720 hr) safe floor -> 90-day (2,160 hr) linear 75% runtime wear failure curve.
    /// </summary>
    private static BladeHeaterStepResult EvaluateBladeHeaterStep(
        TurbineUnitState turbine,
        TurbineModelCapabilities modelCaps,
        WeatherSiteState weather,
        double prevIcePct,
        int stepMinutes,
        long tick,
        ISeededRng rng,
        List<EventEnvelope> events)
    {
        if (!modelCaps.HasBladeHeaterSystem)
        {
            return new BladeHeaterStepResult(false, 0.0, turbine.BladeHeaterRuntimeHours, turbine.BladeHeaterHoursSinceService, false);
        }

        bool wantsHeater = !turbine.LotoLocked
            && (turbine.BladeHeaterMode == BladeHeaterMode.MANUAL_ON
                || (turbine.BladeHeaterMode == BladeHeaterMode.AUTO && (weather.AmbientTempC <= 2.0 || prevIcePct > 1.0)));

        if (!wantsHeater)
        {
            return new BladeHeaterStepResult(false, 0.0, turbine.BladeHeaterRuntimeHours, turbine.BladeHeaterHoursSinceService, turbine.BladeHeaterFaulted);
        }

        if (turbine.BladeHeaterFaulted)
        {
            return new BladeHeaterStepResult(false, 0.0, turbine.BladeHeaterRuntimeHours, turbine.BladeHeaterHoursSinceService, true);
        }

        bool wasEngaged = turbine.SafeTelemetry.HeatersActive || turbine.BladeHeaterDrawMw > 0.001;
        int currentDay = Math.Max(1, weather.DayNumber);
        if (!wasEngaged)
        {
            int daysSinceChecked = Math.Max(0, currentDay - turbine.BladeHeaterLastCheckedDay);
            if (daysSinceChecked > 90 && rng.NextUnitDouble() < 0.30)
            {
                events.Add(new EventEnvelope(
                    EventId: $"htr-401-90d-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "BLADE_HEATER_FAULT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "HTR-401",
                    Summary: "Blade anti-ice heater contactor failed to engage (output 0 kW).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-PTCH",
                        ["sensorId"] = $"{turbine.TurbineId}-HEAT-RLY",
                        ["readingDisplay"] = "FAULT (0 kW)",
                        ["sensorSource"] = $"Blade Anti-Ice Heater Relay ({turbine.TurbineId}-PLC-PTCH)"
                    }));
                return new BladeHeaterStepResult(false, 0.0, turbine.BladeHeaterRuntimeHours, turbine.BladeHeaterHoursSinceService, true);
            }
        }

        double deltaHours = Math.Max(1, stepMinutes) / 60.0;
        double nextRuntimeHrs = Math.Round(turbine.BladeHeaterRuntimeHours + deltaHours, 4);
        double nextServiceHrs = Math.Round(turbine.BladeHeaterHoursSinceService + deltaHours, 4);

        // 30-day safe floor (720 hr) -> linear 0%..75% cumulative failure probability across 720..2,160 hr (step-size invariant hazard rate)
        if (nextServiceHrs > 720.0)
        {
            double progress = Math.Clamp((nextServiceHrs - 720.0) / 1440.0, 0.0, 1.0);
            double dx = deltaHours / 1440.0;
            double pFailStep = Math.Clamp((0.75 * dx) / Math.Max(0.25, 1.0 - (0.75 * progress)), 0.0, 1.0);
            if (rng.NextUnitDouble() < pFailStep)
            {
                events.Add(new EventEnvelope(
                    EventId: $"htr-401-wear-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "BLADE_HEATER_FAULT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "HTR-401",
                    Summary: "Blade anti-ice heater contactor failed to engage (output 0 kW).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-PTCH",
                        ["sensorId"] = $"{turbine.TurbineId}-HEAT-RLY",
                        ["readingDisplay"] = "FAULT (0 kW)",
                        ["sensorSource"] = $"Blade Anti-Ice Heater Relay ({turbine.TurbineId}-PLC-PTCH)"
                    }));
                return new BladeHeaterStepResult(false, 0.0, nextRuntimeHrs, nextServiceHrs, true);
            }
        }

        double drawMw = Math.Round(Math.Max(0.01, modelCaps.BladeHeaterDrawKw / 1000.0), 4);
        return new BladeHeaterStepResult(true, drawMw, nextRuntimeHrs, nextServiceHrs, false);
    }

    private readonly record struct NacelleHvacStepResult(
        double DrawMw,
        double RuntimeHours,
        double HoursSinceLastService,
        bool CoolingFaulted,
        double InternalTempOffsetC,
        double AmbientThermalDeratePct);

    /// <summary>
    /// BL-064: Evaluates model-specific nacelle cooling hardware (PASSIVE_VENT / FORCED_AIR_FANS / ACTIVE_HVAC_CHILLER),
    /// smooth OEM ambient high-temperature power curve derating (> ambientDerateStartC up to ambientTempMaxC),
    /// mild-weather AUTO chiller trap (>= 22 C or SMOKE_RECIRC), 1.75x fouled-filter wear acceleration,
    /// 90-day untested 30% fail-to-start risk, and the 720..2,160 hr linear 0..75% burnout curve (HVAC-401).
    /// </summary>
    private static NacelleHvacStepResult EvaluateNacelleCoolingAndHvacStep(
        TurbineUnitState turbine,
        TurbineModelCapabilities modelCaps,
        WeatherSiteState weather,
        double foulingPct,
        double ratedRefMw,
        int stepMinutes,
        long tick,
        ISeededRng rng,
        List<EventEnvelope> events)
    {
        double derateStartC = modelCaps.AmbientDerateStartC + (turbine.HasRetrofit("HIGH_TEMP_COOLING") ? 5.0 : 0.0);
        double highTempBonusC = turbine.HasRetrofit("HIGH_TEMP_COOLING") ? -4.0 : 0.0;
        double tempMaxC = Math.Max(derateStartC + 1.0, modelCaps.AmbientTempMaxC + (turbine.HasRetrofit("HIGH_TEMP_COOLING") ? 3.0 : 0.0));
        double overRatio = weather.AmbientTempC > derateStartC
            ? Math.Clamp((weather.AmbientTempC - derateStartC) / (tempMaxC - derateStartC), 0.0, 1.0)
            : 0.0;

        if (modelCaps.NacelleCoolingType == NacelleCoolingType.PASSIVE_VENT)
        {
            double passiveDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 55.0, 1) : 0.0;
            return new NacelleHvacStepResult(0.0, turbine.HvacRuntimeHours, turbine.HvacHoursSinceLastService, false, 4.5 + highTempBonusC, passiveDeratePct);
        }

        if (modelCaps.NacelleCoolingType == NacelleCoolingType.FORCED_AIR_FANS)
        {
            bool fansRunning = !turbine.LotoLocked && (weather.AmbientTempC >= 24.0 || turbine.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC);
            double fanDraw = fansRunning ? 0.02 : 0.0;
            double fanDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 42.0, 1) : 0.0;
            double starvedFanPenaltyC = foulingPct >= 45.0 ? 3.5 : 0.0;
            return new NacelleHvacStepResult(fanDraw, turbine.HvacRuntimeHours, turbine.HvacHoursSinceLastService, false, starvedFanPenaltyC + highTempBonusC, fanDeratePct);
        }

        // ACTIVE_HVAC_CHILLER
        bool smokeRecirc = turbine.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC;
        bool wantsChiller = !turbine.LotoLocked
            && turbine.HvacCoolingMode == HvacCoolingMode.AUTO
            && (weather.AmbientTempC >= 22.0 || smokeRecirc);

        if (turbine.HvacCoolingFaulted)
        {
            double faultDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 48.0, 1) : 0.0;
            return new NacelleHvacStepResult(0.0, turbine.HvacRuntimeHours, turbine.HvacHoursSinceLastService, true, 14.0, faultDeratePct);
        }

        if (!wantsChiller)
        {
            double ecoDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 40.0, 1) : 0.0;
            return new NacelleHvacStepResult(0.0, turbine.HvacRuntimeHours, turbine.HvacHoursSinceLastService, false, 2.0, ecoDeratePct);
        }

        bool wasRunning = turbine.HvacDrawMw > 0.025;
        int currentDay = Math.Max(1, weather.DayNumber);
        if (!wasRunning)
        {
            int daysSinceChecked = Math.Max(0, currentDay - turbine.HvacLastCheckedDay);
            if (daysSinceChecked > 90 && rng.NextUnitDouble() < 0.30)
            {
                events.Add(new EventEnvelope(
                    EventId: $"hvac-401-90d-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "HVAC_CHILLER_FAULT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "HVAC-401",
                    Summary: "Nacelle HVAC chiller failed to run (status OFF, output 0 kW).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-IO-NENV",
                        ["sensorId"] = $"{turbine.TurbineId}-HVAC-RUN",
                        ["readingDisplay"] = "OFF (FAULT)",
                        ["sensorSource"] = $"Nacelle HVAC Chiller Run Status ({turbine.TurbineId}-IO-NENV)"
                    }));
                double faultDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 48.0, 1) : 0.0;
                return new NacelleHvacStepResult(0.0, turbine.HvacRuntimeHours, turbine.HvacHoursSinceLastService, true, 14.0, faultDeratePct);
            }
        }

        double deltaHours = Math.Max(1, stepMinutes) / 60.0;
        double foulingWearMult = foulingPct >= 45.0 ? 1.75 : 1.0;
        double nextRunHrs = Math.Round(turbine.HvacRuntimeHours + deltaHours, 4);
        double nextSvcHrs = Math.Round(turbine.HvacHoursSinceLastService + (deltaHours * foulingWearMult), 4);

        if (nextSvcHrs > 720.0)
        {
            double progress = Math.Clamp((nextSvcHrs - 720.0) / 1440.0, 0.0, 1.0);
            double dx = (deltaHours * foulingWearMult) / 1440.0;
            double pFailStep = Math.Clamp((0.75 * dx) / Math.Max(0.25, 1.0 - (0.75 * progress)), 0.0, 1.0);
            if (rng.NextUnitDouble() < pFailStep)
            {
                events.Add(new EventEnvelope(
                    EventId: $"hvac-401-wear-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "HVAC_CHILLER_FAULT",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "HVAC-401",
                    Summary: "Nacelle HVAC chiller failed to run (status OFF, output 0 kW).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-IO-NENV",
                        ["sensorId"] = $"{turbine.TurbineId}-HVAC-RUN",
                        ["readingDisplay"] = "OFF (FAULT)",
                        ["sensorSource"] = $"Nacelle HVAC Chiller Run Status ({turbine.TurbineId}-IO-NENV)"
                    }));
                double faultDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 48.0, 1) : 0.0;
                return new NacelleHvacStepResult(0.0, nextRunHrs, nextSvcHrs, true, 14.0, faultDeratePct);
            }
        }

        double chillerDrawMw = Math.Round(Math.Clamp(0.05 + (ratedRefMw * 0.003), 0.05, 0.08), 4);
        double activeDeratePct = overRatio > 0.0 ? Math.Round(overRatio * 22.0, 1) : 0.0;
        return new NacelleHvacStepResult(chillerDrawMw, nextRunHrs, nextSvcHrs, false, -5.5, activeDeratePct);
    }

    /// <summary>
    /// BL-072: Computes live converter reactive power output (MVAr) gated by capabilities.ReactivePowerCapability,
    /// supporting stopped-rotor STATCOM (WindFREE™) grid voltage support below cut-in and during storm cut-out.
    /// </summary>
    private static double ComputeReactivePowerMvar(
        TurbineUnitState turbine,
        TurbineModelCapabilities modelCaps,
        double poiReactiveTargetMvar,
        int fleetUnitCount,
        bool utilityBlackoutActive,
        bool isSpinningOnline)
    {
        if (utilityBlackoutActive
            || turbine.LotoLocked
            || !turbine.BreakerClosed
            || turbine.CatastrophicFailure
            || turbine.GroundFaultAlarm
            || !turbine.PlcHeartbeatOk
            || modelCaps.ReactivePowerCapability == ReactivePowerCapability.NONE
            || modelCaps.MaxReactiveMvar <= 0.01)
        {
            return 0.0;
        }

        double maxQ = modelCaps.MaxReactiveMvar;
        if (isSpinningOnline)
        {
            return turbine.ReactivePowerMode switch
            {
                ReactivePowerMode.UNITY_PF => 0.0,
                ReactivePowerMode.MANUAL_MVAR => Math.Round(Math.Clamp(turbine.ReactivePowerTargetMvar, -maxQ, maxQ), 2),
                ReactivePowerMode.AUTO_VOLTAGE_Q or ReactivePowerMode.STOPPED_ROTOR_STATCOM =>
                    Math.Round(Math.Clamp(poiReactiveTargetMvar / Math.Max(1, fleetUnitCount), -maxQ, maxQ), 2),
                _ => 0.0
            };
        }

        // Stopped rotor (below cut-in, storm cut-out, or environmental curtailment):
        // ONLY STOPPED_ROTOR_STATCOM (WindFREE™) models in STOPPED_ROTOR_STATCOM mode supply reactive MVAr!
        if (modelCaps.ReactivePowerCapability == ReactivePowerCapability.STOPPED_ROTOR_STATCOM
            && turbine.ReactivePowerMode == ReactivePowerMode.STOPPED_ROTOR_STATCOM)
        {
            double desired = Math.Abs(poiReactiveTargetMvar) >= 0.1
                ? poiReactiveTargetMvar / Math.Max(1, fleetUnitCount)
                : (Math.Abs(turbine.ReactivePowerTargetMvar) >= 0.1 ? turbine.ReactivePowerTargetMvar : maxQ * 0.6);
            return Math.Round(Math.Clamp(desired, -maxQ, maxQ), 2);
        }

        return 0.0;
    }

    /// <summary>
    /// BL-074: Evaluates external Yaw Control Power Backup during high-wind blackouts (AuxBusSource == DE_ENERGIZED &amp;&amp; wind &gt;= 18 m/s).
    /// Equipped units drain backup battery to hold nacelle into shifting storm gusts (recharging once BESS/Diesel restores aux bus);
    /// unequipped or depleted units stall broadside (&gt;35 deg), amplifying tower/blade structural damage and latching YAW-405.
    /// </summary>
    private static TurbineUnitState EvaluateStormYawBackupStep(
        TurbineUnitState turbine,
        TurbineWindSample wind,
        WeatherSiteState weather,
        AuxBusSource auxBusSource,
        TurbineModelCapabilities modelCaps,
        long tick,
        int stepMinutes,
        List<EventEnvelope> events)
    {
        if (turbine.LotoLocked || turbine.CatastrophicFailure)
        {
            return turbine;
        }

        bool hasBatt = modelCaps.HasYawBackupBattery || turbine.HasRetrofit("YAW_BACKUP_BATTERY");
        double extendedEnduranceScale = (modelCaps.HasYawBackupBattery && turbine.HasRetrofit("YAW_BACKUP_BATTERY")) ? 0.50 : 1.0;
        int currentDay = Math.Max(1, weather.DayNumber);
        int daysSinceTest = Math.Max(0, currentDay - turbine.YawBackupBatteryLastTestedDay);
        double nextHealthPct = turbine.YawBackupBatteryHealthPct;
        if (hasBatt && daysSinceTest > 90)
        {
            // Gradual calendar capacity degradation past 90-day test/service window
            double targetHealth = Math.Clamp(100.0 - ((daysSinceTest - 90) * 0.35), 35.0, 100.0);
            nextHealthPct = Math.Min(nextHealthPct, Math.Round(targetHealth, 2));
        }

        if (auxBusSource != AuxBusSource.DE_ENERGIZED)
        {
            if (hasBatt && turbine.YawBackupBatterySocPct < 100.0)
            {
                double recharged = Math.Round(Math.Clamp(turbine.YawBackupBatterySocPct + (0.80 * stepMinutes), 0.0, 100.0), 2);
                return turbine with { YawBackupBatterySocPct = recharged, YawBackupBatteryHealthPct = nextHealthPct };
            }
            return nextHealthPct < turbine.YawBackupBatteryHealthPct
                ? turbine with { YawBackupBatteryHealthPct = nextHealthPct }
                : turbine;
        }

        // Station aux bus is DE_ENERGIZED (blackout without BESS/Diesel black-start)
        if (wind.EffectiveWindSpeedMps < 18.0)
        {
            return nextHealthPct < turbine.YawBackupBatteryHealthPct
                ? turbine with { YawBackupBatteryHealthPct = nextHealthPct }
                : turbine;
        }

        // High-wind blackout (>= 18 m/s): shifting storm gusts demand active yaw torque!
        if (hasBatt && turbine.YawBackupBatterySocPct > 0.5)
        {
            double healthScale = 100.0 / Math.Max(35.0, nextHealthPct);
            double drain = 0.55 * stepMinutes * healthScale * extendedEnduranceScale;
            double prevSoc = turbine.YawBackupBatterySocPct;
            double nextSoc = Math.Round(Math.Clamp(prevSoc - drain, 0.0, 100.0), 2);

            if (prevSoc > TurbineSensorDescriptors.YawBackupBatteryWarningSocPct
                && nextSoc <= TurbineSensorDescriptors.YawBackupBatteryWarningSocPct)
            {
                events.Add(new EventEnvelope(
                    EventId: $"yaw-205-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "YAW_BACKUP_BATTERY_LOW",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "YAW-205",
                    Summary: $"Yaw storm backup battery reserve at {nextSoc:F1} % SoC (warning threshold <= 35.0 %).",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-YAWN",
                        ["sensorId"] = $"{turbine.TurbineId}-YAW-BATT",
                        ["readingDisplay"] = $"{nextSoc:F1}% SoC (warn <= 35.0%)",
                        ["sensorSource"] = $"Yaw Backup Battery State of Charge ({turbine.TurbineId}-PLC-YAWN)"
                    }));
            }

            if (nextSoc > 0.5)
            {
                // Battery kept nacelle pointed safely into incoming storm winds!
                return turbine with
                {
                    YawBackupBatterySocPct = nextSoc,
                    YawBackupBatteryHealthPct = nextHealthPct
                };
            }

            // Battery depleted during this step -> fall through into broadside gust exposure!
            turbine = turbine with { YawBackupBatterySocPct = 0.0, YawBackupBatteryHealthPct = nextHealthPct };
        }

        // Unequipped or depleted yaw backup battery during high-wind blackout -> nacelle stalls broadside (>35 deg)!
        var tel = turbine.SafeTelemetry;
        double broadsideErrDeg = Math.Round(Math.Clamp(Math.Max(Math.Abs(tel.YawErrorDeg), 44.0) + (wind.LocalTurbulenceRatio * 18.0), 42.0, 75.0), 1);
        double nextTowerVib = Math.Round(Math.Max(tel.TowerVibrationMmS, 5.2 + (wind.EffectiveWindSpeedMps - 18.0) * 0.25), 2);
        double nextBladeStrain = Math.Round(Math.Max(tel.BladeRootStrainUe, 1650.0 + (wind.EffectiveWindSpeedMps - 18.0) * 45.0), 0);
        double nextYawWear = Math.Round(Math.Clamp(tel.YawWearPct + (0.35 * stepMinutes), 0.0, 100.0), 2);
        double nextHealth = Math.Round(Math.Clamp(turbine.OverallHealthPct - (0.45 * stepMinutes), 5.0, 100.0), 2);

        if (!turbine.StormBroadsideDamageActive)
        {
            events.Add(new EventEnvelope(
                EventId: $"yaw-405-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_STORM_BROADSIDE_DAMAGE",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "YAW-405",
                Summary: $"Yaw heading alignment fault (yaw error {broadsideErrDeg:F0} deg; yaw setting cannot be maintained). Yaw protection interlock engaged; remote restart disabled.",
                Metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-YAWN",
                    ["sensorId"] = $"{turbine.TurbineId}-YAW-ERR",
                    ["readingDisplay"] = $"{broadsideErrDeg:F0} deg error (crit >= 35)",
                    ["sensorSource"] = $"Nacelle Yaw Heading Error Sensor ({turbine.TurbineId}-PLC-YAWN)"
                }));
        }

        return turbine with
        {
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            ActivePowerMw = 0.0,
            ReactivePowerMvar = 0.0,
            BreakerClosed = false,
            StormBroadsideDamageActive = true,
            OverallHealthPct = nextHealth,
            YawBackupBatteryHealthPct = nextHealthPct,
            Telemetry = tel with
            {
                YawErrorDeg = broadsideErrDeg,
                TowerVibrationMmS = nextTowerVib,
                BladeRootStrainUe = nextBladeStrain,
                YawWearPct = nextYawWear
            }
        };
    }

    public static double ComputeAcousticNoiseDba(
        double rotorRpm,
        double localWindMps,
        double leadingEdgeErosionPct,
        double gearboxVibrationMmS,
        PitchFeatherAlgorithm pitchAlgorithm,
        bool isDirectDrive)
    {
        if (rotorRpm <= 0.2)
        {
            return Math.Round(32.0 + Math.Clamp(localWindMps * 0.45, 0.0, 12.0), 1);
        }

        double algoDeltaDba = pitchAlgorithm switch
        {
            PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT => 4.5,
            PitchFeatherAlgorithm.LEADING_LOW_WIND_BOOST => 1.5,
            PitchFeatherAlgorithm.WAKE_SHADOW_RECOVERY => 0.8,
            PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED => -2.8,
            PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR => -5.2,
            PitchFeatherAlgorithm.NOISE_SUPPRESSION_TIP_TURBULENCE => -15.0,
            _ => 0.0
        };

        double driveDeltaDba = isDirectDrive ? -1.8 : 0.0;
        double rawDba = 76.0
            + (rotorRpm * 1.45)
            + (Math.Clamp(localWindMps, 0.0, 28.0) * 0.65)
            + (Math.Clamp(leadingEdgeErosionPct, 0.0, 100.0) * 0.08)
            + (Math.Clamp(gearboxVibrationMmS, 0.0, 12.0) * 0.85)
            + algoDeltaDba
            + driveDeltaDba;

        return Math.Round(Math.Clamp(rawDba, 32.0, 118.0), 1);
    }

    private static void EmitLowOilWarning(List<EventEnvelope> events, string turbineId, DrivetrainArchetype archetype, double oilPct, long tick)
    {
        string label = archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? "MAIN BEARING LUBE" : "GEARBOX OIL";
        events.Add(new EventEnvelope(
            EventId: $"gear-201-{turbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: turbineId,
            EventType: "LOW_GEARBOX_OIL_WARNING",
            Severity: AlarmSeverity.WARNING,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "GEAR-201",
            Summary: $"{label} level at {oilPct:F1} % (warning threshold <= 30.0 %).",
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = $"{turbineId}-IO-DRVT",
                ["sensorId"] = $"{turbineId}-OIL-LVL",
                ["readingDisplay"] = $"{oilPct:F1}% (warn <= 30.0%)",
                ["sensorSource"] = $"Gearbox Sump Level Transmitter ({turbineId}-IO-DRVT)",
                ["gearboxOilPct"] = $"{oilPct:F1}%",
                ["subsystem"] = "DRIVETRAIN_GEARBOX"
            }));
    }

    private static void EmitCriticalOilAlert(List<EventEnvelope> events, string turbineId, DrivetrainArchetype archetype, double oilPct, long tick)
    {
        string label = archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? "Main bearing lube" : "Gearbox lubrication oil";
        events.Add(new EventEnvelope(
            EventId: $"gear-401-{turbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: turbineId,
            EventType: "CRITICAL_GEARBOX_OIL_ALERT",
            Severity: AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "GEAR-401",
            Summary: $"{label} level at {oilPct:F1} % (critical limit <= 15.0 %).",
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = $"{turbineId}-IO-DRVT",
                ["sensorId"] = $"{turbineId}-OIL-LVL",
                ["readingDisplay"] = $"{oilPct:F1}% (crit <= 15.0%)",
                ["sensorSource"] = $"Gearbox Sump Level Transmitter ({turbineId}-IO-DRVT)",
                ["gearboxOilPct"] = $"{oilPct:F1}%",
                ["subsystem"] = "DRIVETRAIN_GEARBOX"
            }));
    }

    private static void EmitProtectiveShutdownComplete(List<EventEnvelope> events, string turbineId, long tick, string causeTag)
    {
        events.Add(new EventEnvelope(
            EventId: $"tur-104-{causeTag}-{turbineId}-t{tick}",
            Tick: tick,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: turbineId,
            EventType: "TURBINE_PROTECTIVE_SHUTDOWN_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "TUR-104",
            Summary: "Automated protective shutdown complete. Rotor stopped; breaker automatically opened to isolate unit.",
            Metadata: new Dictionary<string, string>
            {
                ["controllerModuleId"] = $"{turbineId}-PLC-CONV",
                ["sensorSource"] = "Turbine Protection Relay"
            }));
    }

    private static Dictionary<string, string> BuildWorkOrderMetadata(
        IReadOnlyDictionary<string, string>? incomingMeta,
        string fallbackSource,
        string? controllerModuleId = null,
        string? sensorId = null,
        string? readingDisplay = null,
        string? extraKey = null,
        string? extraValue = null)
    {
        var meta = new Dictionary<string, string>
        {
            ["sensorSource"] = fallbackSource
        };
        if (incomingMeta is not null
            && incomingMeta.TryGetValue("workOrderId", out var woId)
            && !string.IsNullOrWhiteSpace(woId))
        {
            meta["workOrderId"] = woId.Trim().ToUpperInvariant();
        }
        if (!string.IsNullOrWhiteSpace(controllerModuleId)) meta["controllerModuleId"] = controllerModuleId;
        if (!string.IsNullOrWhiteSpace(sensorId)) meta["sensorId"] = sensorId;
        if (!string.IsNullOrWhiteSpace(readingDisplay)) meta["readingDisplay"] = readingDisplay;
        if (!string.IsNullOrWhiteSpace(extraKey) && extraValue is not null) meta[extraKey] = extraValue;
        return meta;
    }
}
