using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    private static TurbineUnitState? TryEvaluateTransitionOrStoppedState(
        ref TurbineUnitState turbine,
        ref TurbineInternalState internalState,
        TurbineComponentTelemetry tel,
        TurbineWindSample wind,
        WeatherSiteState weather,
        PlantPosture posture,
        bool anySubsystemFaulted,
        long tick,
        int stepMinutes,
        IReadOnlyDictionary<string, TurbineModelPreset>? models,
        List<EventEnvelope> events,
        bool plantEmergencyActive,
        AuxBusSource auxBusSource,
        WindExposureTier exposureTier,
        IReadOnlyList<SensorHealthRecord>? unitSensors,
        int nominalSpinDownTicks,
        int nominalSpinUpTicks,
        double ratedRpm,
        bool isDirectDriveUnit,
        out double startupRampFactor,
        PlantBessGridState? plantState = null)
    {
        startupRampFactor = 1.0;
        // Handle multi-tick pulsing-Red Unit SYS ARM re-arming sequence before LOTO/lockout early returns
        // (post-E-Stop units remain LOTO-locked until the operator explicitly removes LOTO after SYS ARM).
        if (turbine.TransitionPhase == TurbineTransitionPhase.ROTOR_INDEXING)
        {
            double targetAz = NormalizeCompassDeg(turbine.TargetRotorHubAzimuthDeg ?? tel.RotorHubAzimuthDeg);
            int remIdx = Math.Max(0, turbine.TransitionTicksRemaining - 1);
            if (remIdx <= 0)
            {
                events.Add(new EventEnvelope(
                    EventId: $"rotor-idx-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_ROTOR_INDEX_COMPLETED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "ROTOR-103",
                    Summary: $"{turbine.TurbineId}: Rotor hub indexed to {targetAz:F0}°. Holding brake engaged.",
                    Metadata: OtMetadata.ForController(TurbineControllerIds.For(turbine.TurbineId).IoBrak, turbineArchetype: turbine.Archetype)));
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    "ACTION_BTN:TURBINE:ROTOR_INDEX:ACTIVE",
                    CommandType.COMMAND_TURBINE_ROTOR_INDEX,
                    ActionButtonKind.ONE_SHOT,
                    turbine.TurbineId,
                    $"{turbine.TurbineId.ToUpperInvariant()}:ROTOR_INDEX",
                    ActuatorProgressState.COMPLETED,
                    $"{turbine.TurbineId}: Rotor indexed to {targetAz:F0}°."));
                return turbine with
                {
                    TransitionPhase = TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = 0,
                    TransitionTotalTicks = 0,
                    TargetRotorHubAzimuthDeg = null,
                    ParkedByOperator = true,
                    BreakerClosed = false,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                    ActivePowerMw = 0.0,
                    ReactivePowerMvar = 0.0,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
                    {
                        RotorHubAzimuthDeg = Math.Round(targetAz, 1),
                        PitchAngleDeg = turbine.ManualFeatherOverride ? 88.0 : tel.PitchAngleDeg
                    }
                };
            }

            double deltaAz = ((targetAz - tel.RotorHubAzimuthDeg + 540.0) % 360.0) - 180.0;
            double midAz = NormalizeCompassDeg(tel.RotorHubAzimuthDeg + (deltaAz * 0.5));
            return turbine with
            {
                TransitionTicksRemaining = remIdx,
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = 0.0,
                BreakerClosed = false,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: false, fireActive: false) with
                {
                    RotorHubAzimuthDeg = Math.Round(midAz, 1),
                    HoldingBrakeEngaged = false,
                    PitchAngleDeg = turbine.ManualFeatherOverride ? 88.0 : tel.PitchAngleDeg
                }
            };
        }

        if (turbine.TransitionPhase == TurbineTransitionPhase.PITCH_EXERCISING)
        {
            int remEx = Math.Max(0, turbine.TransitionTicksRemaining - 1);
            if (remEx >= 2)
            {
                return turbine with
                {
                    TransitionTicksRemaining = remEx,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                    ActivePowerMw = 0.0,
                    ReactivePowerMvar = 0.0,
                    BreakerClosed = false,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
                    {
                        PitchAngleDeg = 44.0
                    }
                };
            }
            if (remEx == 1)
            {
                return turbine with
                {
                    TransitionTicksRemaining = remEx,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                    ActivePowerMw = 0.0,
                    ReactivePowerMvar = 0.0,
                    BreakerClosed = false,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
                    {
                        PitchAngleDeg = 0.0
                    }
                };
            }

            double nextExDelta = internalState.PitchSealSeepageRate > 0.0
                ? Math.Round(Math.Min(tel.BladePitchDeltaDeg >= 2.95 ? tel.BladePitchDeltaDeg : 2.95, tel.BladePitchDeltaDeg + 0.25), 2)
                : Math.Round(Math.Max(0.15, tel.BladePitchDeltaDeg - 0.08), 2);
            // BL-114: Reset pitch exercise interval and relieve early incipient false brinelling (< 60% wear).
            if (internalState.PitchBearingWearPct < 60.0)
            {
                internalState = internalState with
                {
                    PitchBearingWearPct = Math.Round(Math.Max(0.0, internalState.PitchBearingWearPct - 4.0), 4)
                };
            }
            events.Add(new EventEnvelope(
                EventId: $"pitch-ex-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_PITCH_EXERCISE_COMPLETED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "PITCH-105",
                Summary: $"{turbine.TurbineId}: Full-stroke pitch exercise complete (88° -> 0° -> 88°). Asymmetry {nextExDelta:F2}°, reserve {tel.PitchReservePct:F0}%.",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).PitchAsym, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype)));
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick,
                EngineId.TURBINE_SUBSYSTEMS,
                "ACTION_BTN:TURBINE:PITCH_EXERCISE",
                CommandType.COMMAND_TURBINE_PITCH_EXERCISE,
                ActionButtonKind.ONE_SHOT,
                turbine.TurbineId,
                $"{turbine.TurbineId.ToUpperInvariant()}:PITCH_EXERCISE",
                ActuatorProgressState.COMPLETED,
                $"{turbine.TurbineId}: Pitch exercise complete."));
            return turbine with
            {
                TransitionPhase = TurbineTransitionPhase.NONE,
                TransitionTicksRemaining = 0,
                TransitionTotalTicks = 0,
                ParkedByOperator = true,
                BreakerClosed = false,
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = 0.0,
                LastPitchExerciseDay = Math.Max(1, weather.DayNumber),
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
                {
                    PitchAngleDeg = 88.0,
                    BladePitchDeltaDeg = nextExDelta
                }
            };
        }

        if (turbine.TransitionPhase == TurbineTransitionPhase.EMERGENCY_SYS_ARMING)
        {
            int remArm = Math.Max(0, turbine.TransitionTicksRemaining - 1);
            if (remArm <= 0)
            {
                string scope = turbine.TurbineId.ToUpperInvariant();
                events.Add(new EventEnvelope(
                    EventId: $"estop-armed-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "EMERGENCY_LOCKOUT_CLEARED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "MAINT-105",
                    Summary: $"{turbine.TurbineId}: Emergency safety interlocks verified and armed. Unit ready for normal operation.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["sensorSource"] = $"Safety Interlock & E-Stop Panel ({turbine.TurbineId})"
                    }));
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    "ACTION_BTN:TURBINE:UNIT_SYS_ARM",
                    CommandType.ARM_TURBINE_EMERGENCY,
                    ActionButtonKind.SYS_ARM_RED,
                    turbine.TurbineId,
                    $"{scope}:EMERGENCY",
                    ActuatorProgressState.COMPLETED,
                    $"{turbine.TurbineId}: Emergency interlocks armed."));
                return turbine with
                {
                    EmergencyStopLockout = false,
                    EmergencyInspectionCompleted = false,
                    EmergencyRepairCompleted = false,
                    TransitionPhase = TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = 0,
                    TransitionTotalTicks = 0,
                    YawUntwistAfterSpinDown = false,
                    YawUntwistRealigning = false,
                    ParkedByOperator = true,
                    BreakerClosed = false,
                    OperationalState = turbine.LotoLocked
                        ? TurbineOperationalState.LOTO_MAINTENANCE
                        : TurbineOperationalState.STANDBY,
                    ActivePowerMw = 0.0,
                    ReactivePowerMvar = 0.0,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
                };
            }

            return turbine with
            {
                TransitionTicksRemaining = remArm,
                OperationalState = turbine.LotoLocked
                    ? TurbineOperationalState.LOTO_MAINTENANCE
                    : TurbineOperationalState.FAULT_TRIP,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = 0.0,
                BreakerClosed = false,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
            };
        }

        // Handle 3-tick physical LOTO engage/remove transitions before general LOTO early-return (Playtest #9 / #21).
        if (turbine.TransitionPhase is TurbineTransitionPhase.ENGAGING_LOTO or TurbineTransitionPhase.REMOVING_LOTO)
        {
            bool engaging = turbine.TransitionPhase == TurbineTransitionPhase.ENGAGING_LOTO;
            int rem = Math.Max(0, turbine.TransitionTicksRemaining - 1);
            if (rem > 0)
            {
                return turbine with
                {
                    TransitionTicksRemaining = rem,
                    ActivePowerMw = 0.0,
                    ReactivePowerMvar = 0.0,
                    BreakerClosed = false,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
                };
            }

            string lotoScope = turbine.TurbineId.ToUpperInvariant();
            events.Add(new EventEnvelope(
                EventId: engaging ? $"loto-engaged-{turbine.TurbineId}-t{tick}" : $"loto-removed-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: engaging ? "TURBINE_LOTO_ENGAGED" : "TURBINE_LOTO_REMOVED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: engaging ? "LOTO-101" : "LOTO-104",
                Summary: engaging
                    ? "Lock-Out / Tag-Out engaged. Breaker locked open and rotor holding brake engaged."
                    : "Lock-Out / Tag-Out removed. Unit returned to parked control.",
                Metadata: new Dictionary<string, string>
                {
                    ["commandSource"] = engaging ? "ENGAGE_LOTO" : "REMOVE_LOTO",
                    ["isLoto"] = "true",
                    ["sensorId"] = TurbineSensorIds.For(turbine.TurbineId).LotoSw,
                    ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                    ["sensorSource"] = engaging ? "CMD: ENGAGE_LOTO" : "CMD: REMOVE_LOTO"
                }));
            events.Add(ActionButtonCatalog.CreateReceiptEvent(
                tick,
                EngineId.TURBINE_SUBSYSTEMS,
                engaging ? "ACTION_BTN:TURBINE:LOTO:ON" : "ACTION_BTN:TURBINE:LOTO:OFF",
                engaging ? CommandType.ENGAGE_TURBINE_LOTO : CommandType.REMOVE_TURBINE_LOTO,
                ActionButtonKind.STATEFUL,
                turbine.TurbineId,
                $"{lotoScope}:LOTO",
                ActuatorProgressState.COMPLETED,
                engaging ? $"{turbine.TurbineId}: LOTO engaged." : $"{turbine.TurbineId}: LOTO removed."));
            return turbine with
            {
                LotoLocked = engaging,
                ParkedByOperator = true,
                BreakerClosed = false,
                OperationalState = engaging ? TurbineOperationalState.LOTO_MAINTENANCE : TurbineOperationalState.STANDBY,
                TransitionPhase = TurbineTransitionPhase.NONE,
                TransitionTicksRemaining = 0,
                TransitionTotalTicks = 0,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = 0.0,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
            };
        }

        // Determine stopped / faulted / LOTO states first.
        if (TurbineLockoutPolicy.HasLoto(turbine.LockoutReasons))
        {
            return turbine with
            {
                OperationalState = TurbineOperationalState.LOTO_MAINTENANCE,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = 0.0,
                BreakerClosed = false,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
            };
        }

        // Handle staged physical PLC reboot before general fault check so reboot completes smoothly!
        if (turbine.TransitionPhase == TurbineTransitionPhase.PLC_REBOOTING)
        {
            int rem = turbine.TransitionTicksRemaining - 1;
            if (rem <= 0)
            {
                string scope = turbine.TurbineId.ToUpperInvariant();
                events.Add(new EventEnvelope(
                    EventId: $"plc-reboot-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_CONTROLLER_REBOOTED",
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "PLC-101",
                    Summary: $"Local PLC reboot complete on {TurbineControllerIds.For(turbine.TurbineId).PlcConv}. Soft protection fault cleared; grid resync in progress.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                        ["sensorSource"] = "Local Turbine PLC"
                    }));
                events.Add(ActionButtonCatalog.CreateReceiptEvent(
                    tick,
                    EngineId.TURBINE_SUBSYSTEMS,
                    "ACTION_BTN:TURBINE:REBOOT_PLC",
                    CommandType.REBOOT_TURBINE_CONTROLLER,
                    ActionButtonKind.ONE_SHOT,
                    turbine.TurbineId,
                    $"{scope}:REBOOT_PLC",
                    ActuatorProgressState.COMPLETED,
                    $"{turbine.TurbineId}: Local PLC reboot complete."));
                var convCtrlId = TurbineControllerIds.For(turbine.TurbineId).PlcConv;
                var updatedControllers = turbine.SafeControllerStates
                    .Select(c => string.Equals(c.ControllerModuleId, convCtrlId, StringComparison.OrdinalIgnoreCase) && c.SoftFaultActive
                        ? c with { SoftFaultActive = false, RebootTicksRemaining = 0, RebootInducedSafeStop = false }
                        : c)
                    .ToList();
                return turbine with
                {
                    LockoutReasons = TurbineLockoutPolicy.ClearPlcRebootResettableTrips(turbine.LockoutReasons),
                    PlcHeartbeatOk = true,
                    ControllerStates = updatedControllers.Count > 0 ? updatedControllers : turbine.ControllerStates,
                    TransitionPhase = TurbineTransitionPhase.STARTING_GRID_SYNC,
                    TransitionTicksRemaining = 1,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                    ActivePowerMw = 0.0,
                    WindExposureTier = exposureTier,
                    Telemetry = tel with
                    {
                        RotorRpm = 3.2,
                        PitchAngleDeg = 38.0,
                        HoldingBrakeEngaged = false,
                        YawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg),
                        YawErrorDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg)
                    }
                };
            }

            return turbine with
            {
                TransitionTicksRemaining = rem,
                PlcHeartbeatOk = false,
                OperationalState = TurbineOperationalState.FAULT_TRIP,
                ActivePowerMw = 0.0,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
            };
        }

        // Critical SCADA sensor hardware faults impact turbine safety or tracking efficiency!
        bool criticalTripSensorFailed = unitSensors is not null && unitSensors.Any(static s =>
            s.HardwareFaultActive
            && (s.SensorId.EndsWith("-GEAR-SPD", StringComparison.OrdinalIgnoreCase)
                || s.SensorId.EndsWith("-GND-IED", StringComparison.OrdinalIgnoreCase)));

        bool hasCatastrophicOrEmergencyLock = TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(turbine.LockoutReasons);
        bool hasNonCatastrophicTrip = criticalTripSensorFailed
            || TurbineLockoutPolicy.HasNonCatastrophicProtectiveTrip(turbine.LockoutReasons)
            || anySubsystemFaulted
            || (posture == PlantPosture.EMERGENCY_PLANT_TRIP && !plantEmergencyActive);

        // Execute realistic staged physical spin-down & park sequence (pitch -> breaker trip -> holding brake -> parked)
        // scaled per OEM model inertia, live rotor RPM/wind load, brake pad wear, and 2x emergency braking
        // BEFORE non-catastrophic FAULT_TRIP short-circuits so operators can always spin down & park faulted units (e.g., ELEC-402) before engaging LOTO!
        if (!hasCatastrophicOrEmergencyLock && turbine.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_PITCH)
        {
            int totalPitch = Math.Max(1, turbine.TransitionTotalTicks > 0 ? turbine.TransitionTotalTicks : turbine.TransitionTicksRemaining);
            int rem = Math.Max(0, turbine.TransitionTicksRemaining - 1);
            double progress = Math.Clamp(1.0 - (rem / (double)totalPitch), 0.0, 1.0);
            var (pitchVal, nextRpm, nextMw) = ComputeAerodynamicFeatherStep(
                turbine,
                wind.EffectiveWindSpeedMps,
                weather.AirDensityKgM3,
                totalPitch,
                rem,
                turbine.SpinDownEmergencyBraking,
                !hasNonCatastrophicTrip && turbine.BreakerClosed);
            double nextGenRpm = nextRpm <= 0.01 ? 0.0 : Math.Round(isDirectDriveUnit ? nextRpm : nextRpm * 104.5, 0);

            double pitchBrakeWear = tel.BrakePadWearPct;
            double pitchBrakeDiscTemp = tel.BrakeDiscTempC;
            double pitchRotorErosion = tel.LeadingEdgeErosionPct;
            double pitchGearWear = tel.GearboxWearPct;
            double pitchHealth = turbine.OverallHealthPct;

            if (turbine.SpinDownEmergencyBraking && tel.RotorRpm > 0.2)
            {
                double inertiaFactor = Math.Clamp(nominalSpinDownTicks / 5.0, 0.7, 3.0) / Math.Max(1, totalPitch);
                pitchBrakeWear = Math.Min(100.0, Math.Round(tel.BrakePadWearPct + (1.15 * inertiaFactor), 2));
                pitchRotorErosion = Math.Min(100.0, Math.Round(tel.LeadingEdgeErosionPct + (0.45 * inertiaFactor), 2));
                if (!isDirectDriveUnit)
                {
                    pitchGearWear = Math.Min(100.0, Math.Round(tel.GearboxWearPct + (0.85 * inertiaFactor), 2));
                }
                pitchBrakeDiscTemp = Math.Round(Math.Max(tel.BrakeDiscTempC, weather.AmbientTempC + 55.0 + (progress * 30.0)), 1);
                pitchHealth = Math.Max(15.0, Math.Round(turbine.OverallHealthPct - (0.25 * inertiaFactor), 2));
            }

            TurbineTransitionPhase nextPhase;
            int nextRem;
            int nextTotal;
            if (rem > 0)
            {
                nextPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH;
                nextRem = rem;
                nextTotal = totalPitch;
            }
            else if (!turbine.BreakerClosed)
            {
                int brakeTicksSkip = ComputeSpinDownBrakeTicks(turbine, nominalSpinDownTicks, turbine.SpinDownEmergencyBraking);
                nextPhase = TurbineTransitionPhase.SPINNING_DOWN_BRAKE;
                nextRem = brakeTicksSkip;
                nextTotal = brakeTicksSkip;
            }
            else
            {
                nextPhase = TurbineTransitionPhase.SPINNING_DOWN_BREAKER;
                nextRem = 1;
                nextTotal = 1;
            }

            var pitchCaps = models is not null && models.TryGetValue(turbine.ModelId, out var pm)
                ? pm.EffectiveCapabilities.WithInstalledRetrofits(turbine.InstalledRetrofits)
                : TurbineModelCapabilities.DefaultFor(turbine.Archetype).WithInstalledRetrofits(turbine.InstalledRetrofits);
            var pitchYawTel = ApplyParkedYawTracking(
                tel with
                {
                    RotorRpm = nextRpm,
                    GeneratorRpm = nextGenRpm,
                    PitchAngleDeg = pitchVal,
                    HoldingBrakeEngaged = turbine.SpinDownEmergencyBraking,
                    BrakePadWearPct = pitchBrakeWear,
                    BrakeDiscTempC = pitchBrakeDiscTemp,
                    LeadingEdgeErosionPct = pitchRotorErosion,
                    GearboxWearPct = pitchGearWear
                },
                turbine,
                pitchCaps,
                weather,
                auxBusSource,
                plantEmergencyActive,
                anySubsystemFaulted,
                stepMinutes);
            return turbine with
            {
                TransitionPhase = nextPhase,
                TransitionTicksRemaining = nextRem,
                TransitionTotalTicks = nextTotal,
                OperationalState = hasNonCatastrophicTrip ? TurbineOperationalState.FAULT_TRIP : TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = nextMw,
                OverallHealthPct = pitchHealth,
                WindExposureTier = exposureTier,
                Telemetry = pitchYawTel
            };
        }

        if (!hasCatastrophicOrEmergencyLock && turbine.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_BREAKER)
        {
            int brakeTicks = ComputeSpinDownBrakeTicks(turbine, nominalSpinDownTicks, turbine.SpinDownEmergencyBraking);
            double coastRpm = tel.RotorRpm <= 0.1
                ? 0.0
                : Math.Round(Math.Min(tel.RotorRpm, Math.Max(1.2, tel.RotorRpm * 0.72)), 2);
            events.Add(new EventEnvelope(
                EventId: $"park-brk-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_BREAKER_OPENED_PARK",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: $"{turbine.TurbineId}: Generator unloaded to 0.0 MW. MV unit breaker opened, rotor coasting to stop (~{brakeTicks} min braking)."));
            var brkCaps = models is not null && models.TryGetValue(turbine.ModelId, out var bm)
                ? bm.EffectiveCapabilities.WithInstalledRetrofits(turbine.InstalledRetrofits)
                : TurbineModelCapabilities.DefaultFor(turbine.Archetype).WithInstalledRetrofits(turbine.InstalledRetrofits);
            var brkYawTel = ApplyParkedYawTracking(
                tel with
                {
                    RotorRpm = coastRpm,
                    GeneratorRpm = 0.0,
                    PitchAngleDeg = 85.0,
                    HoldingBrakeEngaged = turbine.SpinDownEmergencyBraking
                },
                turbine,
                brkCaps,
                weather,
                auxBusSource,
                plantEmergencyActive,
                anySubsystemFaulted,
                stepMinutes);
            return turbine with
            {
                TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
                TransitionTicksRemaining = brakeTicks,
                TransitionTotalTicks = brakeTicks,
                BreakerClosed = false,
                OperationalState = hasNonCatastrophicTrip ? TurbineOperationalState.FAULT_TRIP : TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = 0.0,
                WindExposureTier = exposureTier,
                Telemetry = brkYawTel
            };
        }

        if (!hasCatastrophicOrEmergencyLock && turbine.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_BRAKE)
        {
            int totalBrake = Math.Max(1, turbine.TransitionTotalTicks > 0 ? turbine.TransitionTotalTicks : turbine.TransitionTicksRemaining);
            int rem = Math.Max(0, turbine.TransitionTicksRemaining - 1);
            double wearRatio = Math.Clamp((tel.BrakePadWearPct - 20.0) / 80.0, 0.0, 1.0);
            double inertiaScale = Math.Clamp(nominalSpinDownTicks / 5.0, 0.7, 3.0);

            double padWearStep = turbine.SpinDownEmergencyBraking
                ? Math.Round((2.2 * inertiaScale) / totalBrake, 2)
                : Math.Round(0.08 + (0.14 * wearRatio), 2);
            double stopBrakeWear = Math.Min(100.0, Math.Round(tel.BrakePadWearPct + padWearStep, 2));
            double targetDiscTemp = turbine.SpinDownEmergencyBraking
                ? weather.AmbientTempC + 80.0 + (22.0 * inertiaScale)
                : weather.AmbientTempC + 20.0 + (38.0 * wearRatio);
            double stopDiscTemp = Math.Round(Math.Max(tel.BrakeDiscTempC, targetDiscTemp), 1);

            double stopRotorErosion = tel.LeadingEdgeErosionPct;
            double stopGearWear = tel.GearboxWearPct;
            double stopHealth = turbine.OverallHealthPct;
            if (turbine.SpinDownEmergencyBraking && tel.RotorRpm > 0.1)
            {
                double arrestFactor = inertiaScale / totalBrake;
                stopRotorErosion = Math.Min(100.0, Math.Round(tel.LeadingEdgeErosionPct + (0.55 * arrestFactor), 2));
                if (!isDirectDriveUnit)
                {
                    stopGearWear = Math.Min(100.0, Math.Round(tel.GearboxWearPct + (0.95 * arrestFactor), 2));
                }
                stopHealth = Math.Max(15.0, Math.Round(turbine.OverallHealthPct - (0.30 * arrestFactor), 2));
            }

            if (rem > 0)
            {
                double nextRpm = tel.RotorRpm <= 0.1
                    ? 0.0
                    : Math.Round(Math.Max(0.15, tel.RotorRpm * (rem / (double)(rem + 1))), 2);
                double nextPitch = Math.Round(Math.Min(88.0, tel.PitchAngleDeg + (3.0 / totalBrake)), 1);
                var stopCaps = models is not null && models.TryGetValue(turbine.ModelId, out var sm)
                    ? sm.EffectiveCapabilities.WithInstalledRetrofits(turbine.InstalledRetrofits)
                    : TurbineModelCapabilities.DefaultFor(turbine.Archetype).WithInstalledRetrofits(turbine.InstalledRetrofits);
                var stopYawTel = ApplyParkedYawTracking(
                    tel with
                    {
                        RotorRpm = nextRpm,
                        GeneratorRpm = 0.0,
                        PitchAngleDeg = nextPitch,
                        HoldingBrakeEngaged = true,
                        BrakePadWearPct = stopBrakeWear,
                        BrakeDiscTempC = stopDiscTemp,
                        LeadingEdgeErosionPct = stopRotorErosion,
                        GearboxWearPct = stopGearWear
                    },
                    turbine,
                    stopCaps,
                    weather,
                    auxBusSource,
                    plantEmergencyActive,
                    anySubsystemFaulted,
                    stepMinutes);
                return turbine with
                {
                    TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
                    TransitionTicksRemaining = rem,
                    TransitionTotalTicks = totalBrake,
                    BreakerClosed = false,
                    OperationalState = hasNonCatastrophicTrip ? TurbineOperationalState.FAULT_TRIP : TurbineOperationalState.PITCH_TO_FEATHER,
                    ActivePowerMw = 0.0,
                    OverallHealthPct = stopHealth,
                    WindExposureTier = exposureTier,
                    Telemetry = stopYawTel
                };
            }

            bool enteringYawUntwist = turbine.YawUntwistAfterSpinDown && !hasNonCatastrophicTrip;
            int untwistTicks = enteringYawUntwist
                ? TurbineUnitState.ComputeYawUntwistDurationTicks(tel.CableTwistTurns, tel.YawAngleDeg, weather.WindDirectionDeg)
                : 0;
            events.Add(new EventEnvelope(
                EventId: $"park-done-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_PARK_COMPLETED",
                Severity: AlarmSeverity.INFO,
                Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                AlarmCode: null,
                Summary: enteringYawUntwist
                    ? $"{turbine.TurbineId}: Mechanical holding brake engaged (0.0 RPM, 88° feather). Unit parked for down-tower cable untwist."
                    : $"{turbine.TurbineId}: Mechanical holding brake engaged (0.0 RPM, 88° feather). Unit parked."));
            return turbine with
            {
                TransitionPhase = enteringYawUntwist ? TurbineTransitionPhase.YAW_UNTWISTING : TurbineTransitionPhase.NONE,
                TransitionTicksRemaining = untwistTicks,
                TransitionTotalTicks = untwistTicks,
                SpinDownEmergencyBraking = false,
                YawUntwistAfterSpinDown = false,
                YawUntwistRealigning = false,
                ParkedByOperator = true,
                BreakerClosed = false,
                OperationalState = enteringYawUntwist
                    ? TurbineOperationalState.YAW_CABLE_UNTWIST
                    : (hasNonCatastrophicTrip ? TurbineOperationalState.FAULT_TRIP : TurbineOperationalState.PITCH_TO_FEATHER),
                ActivePowerMw = 0.0,
                OverallHealthPct = stopHealth,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
                {
                    BrakePadWearPct = stopBrakeWear,
                    BrakeDiscTempC = stopDiscTemp,
                    LeadingEdgeErosionPct = stopRotorErosion,
                    GearboxWearPct = stopGearWear
                }
            };
        }

        if (hasCatastrophicOrEmergencyLock || hasNonCatastrophicTrip)
        {
            // Unit E-Stop (non-seized, non-fire): heavy 2x emergency braking decelerates high-inertia rotors over ticks with slip wear & heat!
            if (turbine.EmergencyStopLockout
                && !turbine.CatastrophicFailure
                && !turbine.NacelleFireActive
                && tel.RotorRpm > 0.05)
            {
                double wearFade = 1.0 - (Math.Clamp((tel.BrakePadWearPct - 20.0) / 80.0, 0.0, 1.0) * 0.45);
                double emergStopTicks = Math.Max(1.2, (nominalSpinDownTicks * 0.50) / Math.Max(0.55, wearFade));
                double decelPerTick = Math.Max(1.6, ratedRpm / emergStopTicks);
                double nextRpm = tel.RotorRpm <= decelPerTick + 0.15
                    ? 0.0
                    : Math.Round(tel.RotorRpm - decelPerTick, 2);

                double inertiaScale = Math.Clamp(nominalSpinDownTicks / 5.0, 0.7, 3.0);
                double slipBrakeWear = Math.Min(100.0, Math.Round(tel.BrakePadWearPct + (0.85 * inertiaScale), 2));
                double slipRotorWear = Math.Min(100.0, Math.Round(tel.LeadingEdgeErosionPct + (0.35 * inertiaScale), 2));
                double slipGearWear = isDirectDriveUnit
                    ? tel.GearboxWearPct
                    : Math.Min(100.0, Math.Round(tel.GearboxWearPct + (0.65 * inertiaScale), 2));
                double nextDiscTemp = Math.Round(Math.Max(tel.BrakeDiscTempC, weather.AmbientTempC + 78.0 + (15.0 * inertiaScale)), 1);

                var emergTel = nextRpm <= 0.05
                    ? UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
                    {
                        BrakePadWearPct = slipBrakeWear,
                        BrakeDiscTempC = nextDiscTemp,
                        LeadingEdgeErosionPct = slipRotorWear,
                        GearboxWearPct = slipGearWear
                    }
                    : tel with
                    {
                        RotorRpm = nextRpm,
                        GeneratorRpm = 0.0,
                        PitchAngleDeg = Math.Round(Math.Min(88.0, Math.Max(tel.PitchAngleDeg + 20.0, 74.0)), 1),
                        HoldingBrakeEngaged = true,
                        BrakePadWearPct = slipBrakeWear,
                        BrakeDiscTempC = nextDiscTemp,
                        LeadingEdgeErosionPct = slipRotorWear,
                        GearboxWearPct = slipGearWear,
                        YawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg),
                        YawErrorDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg)
                    };

                return turbine with
                {
                    TransitionPhase = TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = 0,
                    TransitionTotalTicks = 0,
                    SpinDownEmergencyBraking = nextRpm > 0.05,
                    YawUntwistAfterSpinDown = false,
                    YawUntwistRealigning = false,
                    OperationalState = TurbineOperationalState.FAULT_TRIP,
                    ActivePowerMw = 0.0,
                    BreakerClosed = false,
                    PlcHeartbeatOk = !anySubsystemFaulted,
                    WindExposureTier = exposureTier,
                    Telemetry = emergTel
                };
            }

            // Non-catastrophic ELEC-402 ground fault: breaker opens immediately and turbine auto-executes
            // the standard staged aerodynamic spin-down -> park sequence instead of snapping instantly to 0 RPM.
            if (!hasCatastrophicOrEmergencyLock
                && turbine.GroundFaultAlarm
                && !turbine.PitchLockoutActive
                && !turbine.ParkedByOperator)
            {
                if (turbine.BreakerClosed || tel.RotorRpm > 0.1 || turbine.ActivePowerMw > 0.01)
                {
                    var (pitchTicks, _) = ComputeSpinDownStageTicks(turbine, wind.EffectiveWindSpeedMps, nominalSpinDownTicks, isEmergencyBraking: false);
                    var (pitchVal, nextRpm, _) = ComputeAerodynamicFeatherStep(
                        turbine,
                        wind.EffectiveWindSpeedMps,
                        weather.AirDensityKgM3,
                        Math.Max(1, pitchTicks),
                        Math.Max(0, pitchTicks - 1),
                        isEmergencyBraking: false,
                        breakerClosedAndHealthy: false);
                    double nextGenRpm = nextRpm <= 0.01 ? 0.0 : Math.Round(isDirectDriveUnit ? nextRpm : nextRpm * 104.5, 0);
                    int remPitch = Math.Max(0, pitchTicks - 1);
                    int brakeTicks = ComputeSpinDownBrakeTicks(turbine, nominalSpinDownTicks, isEmergencyBraking: false);

                    return turbine with
                    {
                        TransitionPhase = remPitch > 0 ? TurbineTransitionPhase.SPINNING_DOWN_PITCH : TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
                        TransitionTicksRemaining = remPitch > 0 ? remPitch : brakeTicks,
                        TransitionTotalTicks = remPitch > 0 ? pitchTicks : brakeTicks,
                        SpinDownEmergencyBraking = false,
                        YawUntwistAfterSpinDown = false,
                        YawUntwistRealigning = false,
                        BreakerClosed = false,
                        OperationalState = TurbineOperationalState.FAULT_TRIP,
                        ActivePowerMw = 0.0,
                        PlcHeartbeatOk = !anySubsystemFaulted,
                        WindExposureTier = exposureTier,
                        Telemetry = tel with
                        {
                            RotorRpm = nextRpm,
                            GeneratorRpm = nextGenRpm,
                            PitchAngleDeg = pitchVal,
                            HoldingBrakeEngaged = false,
                            YawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg),
                            YawErrorDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg)
                        }
                    };
                }

                return turbine with
                {
                    TransitionPhase = TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = 0,
                    TransitionTotalTicks = 0,
                    SpinDownEmergencyBraking = false,
                    YawUntwistAfterSpinDown = false,
                    YawUntwistRealigning = false,
                    ParkedByOperator = true,
                    BreakerClosed = false,
                    OperationalState = TurbineOperationalState.FAULT_TRIP,
                    ActivePowerMw = 0.0,
                    PlcHeartbeatOk = !anySubsystemFaulted,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
                };
            }

            return turbine with
            {
                TransitionPhase = TurbineTransitionPhase.NONE,
                TransitionTicksRemaining = 0,
                TransitionTotalTicks = 0,
                SpinDownEmergencyBraking = false,
                YawUntwistAfterSpinDown = false,
                YawUntwistRealigning = false,
                OperationalState = TurbineOperationalState.FAULT_TRIP,
                ActivePowerMw = 0.0,
                BreakerClosed = (turbine.LockoutReasons & TurbineLockoutPolicy.ForcedOpenBreakerMask) == 0
                    && posture != PlantPosture.EMERGENCY_PLANT_TRIP
                    && turbine.BreakerClosed,
                PlcHeartbeatOk = !anySubsystemFaulted,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive)
            };
        }

        // BL-030 / BL-125 / BL-135 Wave 3C: Active down-tower cable untwist transition phase (requires parked/feathered rotor first,
        // unwinds nacelle to 0.00 turns, then remains parked until the operator authorizes Spin-Up / Run).
        if (turbine.TransitionPhase == TurbineTransitionPhase.YAW_UNTWISTING)
        {
            // Defensive guard: if untwist is entered on a still-spinning or grid-connected unit (e.g., hand-crafted state),
            // execute the full staged aerodynamic spin-down before unwinding.
            if (turbine.BreakerClosed || tel.RotorRpm > 0.1 || turbine.ActivePowerMw > 0.01)
            {
                var (pitchTicks, _) = ComputeSpinDownStageTicks(turbine, wind.EffectiveWindSpeedMps, nominalSpinDownTicks, isEmergencyBraking: false);
                return turbine with
                {
                    TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH,
                    TransitionTicksRemaining = pitchTicks,
                    TransitionTotalTicks = pitchTicks,
                    SpinDownEmergencyBraking = false,
                    YawUntwistAfterSpinDown = true,
                    YawUntwistRealigning = false,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                    WindExposureTier = exposureTier
                };
            }

            if (turbine.YawMotorFailed)
            {
                events.Add(new EventEnvelope(
                    EventId: $"yaw-untwist-abort-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "YAW_UNTWIST_ABORTED_MOTOR_FAILED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "YAW-304",
                    Summary: $"{turbine.TurbineId}: Yaw cable untwist aborted. Yaw drive motor failed; unit parked for LOTO repair.",
                    Metadata: OtMetadata.ForController(TurbineControllerIds.For(turbine.TurbineId).PlcYawn, turbineArchetype: turbine.Archetype)));
                return turbine with
                {
                    TransitionPhase = TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = 0,
                    TransitionTotalTicks = 0,
                    YawUntwistAfterSpinDown = false,
                    YawUntwistRealigning = false,
                    ParkedByOperator = true,
                    OperationalState = TurbineOperationalState.STANDBY,
                    ActivePowerMw = 0.0,
                    BreakerClosed = false,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false, stepMinutes: stepMinutes)
                };
            }

            TurbineModelCapabilities untwistCaps = TurbineModelCapabilities.DefaultFor(turbine.Archetype);
            if (models is not null && models.TryGetValue(turbine.ModelId, out var untwistModel))
            {
                untwistCaps = untwistModel.EffectiveCapabilities;
            }
            untwistCaps = untwistCaps.WithInstalledRetrofits(turbine.InstalledRetrofits);
            bool canYawUntwist = CanActivelyTrackYaw(turbine, untwistCaps, auxBusSource, plantEmergencyActive, anySubsystemFaulted);
            var untwistStep = StepYawUntwist(
                tel.YawAngleDeg,
                tel.CableTwistTurns,
                weather.WindDirectionDeg,
                stepMinutes,
                turbine.YawUntwistRealigning,
                canYawUntwist);

            if (untwistStep.Completed)
            {
                events.Add(new EventEnvelope(
                    EventId: $"yaw-untwist-done-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "YAW_CABLE_UNTWIST_COMPLETED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "YAW-104",
                    Summary: $"{turbine.TurbineId}: Down-tower cable untwist complete (unwound to 0.00 turns, aligned into wind at {untwistStep.NextYawAngleDeg:F0} deg, {untwistStep.NextCableTwistTurns:+0.00;-0.00;0.00} turns). Unit remains parked; command Spin-Up / Run to resynchronize.",
                    Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).YawTwist, TurbineControllerIds.For(turbine.TurbineId).PlcYawn, turbineArchetype: turbine.Archetype)));

                // Always remain parked after untwist (consistent across both manual and automatic untwist cycles)
                // so the operator explicitly authorizes Spin-Up / Run back onto the grid.
                return turbine with
                {
                    TransitionPhase = TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = 0,
                    TransitionTotalTicks = 0,
                    YawUntwistAfterSpinDown = false,
                    YawUntwistRealigning = false,
                    ParkedByOperator = true,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                    ActivePowerMw = 0.0,
                    BreakerClosed = false,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
                    {
                        CableTwistTurns = untwistStep.NextCableTwistTurns,
                        YawAngleDeg = untwistStep.NextYawAngleDeg,
                        YawErrorDeg = untwistStep.NextYawErrorDeg
                    }
                };
            }

            return turbine with
            {
                TransitionPhase = TurbineTransitionPhase.YAW_UNTWISTING,
                TransitionTicksRemaining = untwistStep.EstimatedMinutesRemaining,
                TransitionTotalTicks = Math.Max(turbine.TransitionTotalTicks, untwistStep.EstimatedMinutesRemaining),
                YawUntwistAfterSpinDown = false,
                YawUntwistRealigning = untwistStep.NextRealigning,
                OperationalState = TurbineOperationalState.YAW_CABLE_UNTWIST,
                ActivePowerMw = 0.0,
                BreakerClosed = false,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false, stepMinutes: stepMinutes) with
                {
                    CableTwistTurns = untwistStep.NextCableTwistTurns,
                    YawAngleDeg = untwistStep.NextYawAngleDeg,
                    YawErrorDeg = untwistStep.NextYawErrorDeg
                }
            };
        }

        // BL-134 Step 1C: Pre-start wind-envelope alignment gate holds blades feathered (88°) and holding brake engaged
        // until |yawError| <= 10 deg before handing off to STARTING_BRAKE_RELEASE -> STARTING_GRID_SYNC.
        if (turbine.TransitionPhase == TurbineTransitionPhase.STARTING_YAW_ALIGNMENT)
        {
            if (turbine.YawMotorFailed)
            {
                events.Add(new EventEnvelope(
                    EventId: $"yaw-align-abort-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "YAW_ALIGNMENT_ABORTED_MOTOR_FAILED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "YAW-304",
                    Summary: $"{turbine.TurbineId}: Pre-start yaw alignment aborted. Yaw drive motor failed; unit parked for LOTO repair.",
                    Metadata: OtMetadata.ForController(TurbineControllerIds.For(turbine.TurbineId).PlcYawn, turbineArchetype: turbine.Archetype)));
                return turbine with
                {
                    TransitionPhase = TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = 0,
                    TransitionTotalTicks = 0,
                    ParkedByOperator = true,
                    OperationalState = TurbineOperationalState.STANDBY,
                    ActivePowerMw = 0.0,
                    BreakerClosed = false,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false, stepMinutes: stepMinutes)
                };
            }

            TurbineModelCapabilities alignCaps = TurbineModelCapabilities.DefaultFor(turbine.Archetype);
            if (models is not null && models.TryGetValue(turbine.ModelId, out var alignModel))
            {
                alignCaps = alignModel.EffectiveCapabilities;
            }
            alignCaps = alignCaps.WithInstalledRetrofits(turbine.InstalledRetrofits);
            bool canAlignYaw = CanActivelyTrackYaw(turbine, alignCaps, auxBusSource, plantEmergencyActive, anySubsystemFaulted);
            var alignStep = StepPreStartYawAlignment(
                tel.YawAngleDeg,
                tel.CableTwistTurns,
                weather.WindDirectionDeg,
                stepMinutes,
                canAlignYaw);

            if (alignStep.Completed)
            {
                var (brakeRelTicks, _) = ComputeSpinUpStageTicks(nominalSpinUpTicks);
                events.Add(new EventEnvelope(
                    EventId: $"yaw-align-done-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_YAW_ALIGNMENT_COMPLETED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                    AlarmCode: null,
                    Summary: $"{turbine.TurbineId}: Pre-start yaw alignment within envelope ({alignStep.NextYawErrorDeg:+0.0;-0.0;0.0} deg). Releasing holding brake."));

                return turbine with
                {
                    TransitionPhase = TurbineTransitionPhase.STARTING_BRAKE_RELEASE,
                    TransitionTicksRemaining = brakeRelTicks,
                    TransitionTotalTicks = brakeRelTicks,
                    ParkedByOperator = false,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                    ActivePowerMw = 0.0,
                    BreakerClosed = false,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
                    {
                        YawAngleDeg = alignStep.NextYawAngleDeg,
                        YawErrorDeg = alignStep.NextYawErrorDeg,
                        CableTwistTurns = alignStep.NextCableTwistTurns
                    }
                };
            }

            return turbine with
            {
                TransitionPhase = TurbineTransitionPhase.STARTING_YAW_ALIGNMENT,
                TransitionTicksRemaining = alignStep.EstimatedMinutesRemaining,
                TransitionTotalTicks = Math.Max(turbine.TransitionTotalTicks, alignStep.EstimatedMinutesRemaining),
                ParkedByOperator = false,
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = 0.0,
                BreakerClosed = false,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
                {
                    YawAngleDeg = alignStep.NextYawAngleDeg,
                    YawErrorDeg = alignStep.NextYawErrorDeg,
                    CableTwistTurns = alignStep.NextCableTwistTurns
                }
            };
        }

        // Execute realistic staged startup sequence scaled by per-model rotor inertia (release brake -> freewheel & sync breaker -> ramp up)!
        if (turbine.TransitionPhase == TurbineTransitionPhase.STARTING_BRAKE_RELEASE)
        {
            var (_, syncTicks) = ComputeSpinUpStageTicks(
                nominalSpinUpTicks,
                wind.EffectiveWindSpeedMps,
                weather.AirDensityKgM3,
                turbine.BladeIceAccumulationPct,
                tel.YawErrorDeg,
                turbine.Archetype);
            int totalRel = Math.Max(1, turbine.TransitionTotalTicks > 0 ? turbine.TransitionTotalTicks : turbine.TransitionTicksRemaining);
            int remRel = Math.Max(0, turbine.TransitionTicksRemaining - 1);
            double relProgress = Math.Clamp(1.0 - (remRel / (double)totalRel), 0.0, 1.0);
            double yawCos = Math.Max(0.35, Math.Abs(Math.Cos(tel.YawErrorDeg * Math.PI / 180.0)));
            double densityRatio = Math.Clamp(weather.AirDensityKgM3 / 1.225, 0.72, 1.25);
            double icingInertia = 1.0 + (Math.Clamp(turbine.BladeIceAccumulationPct, 0.0, 100.0) / 100.0 * 0.35);
            double aeroSpinScale = Math.Clamp((wind.EffectiveWindSpeedMps * yawCos / 10.0) * densityRatio / icingInertia, 0.55, 1.35);
            double nextRpm = Math.Round(Math.Max(tel.RotorRpm, 1.4 + (1.6 * relProgress * Math.Sqrt(aeroSpinScale))), 2);
            double unfeatherEase = relProgress * relProgress * (3.0 - (2.0 * relProgress));
            double nextPitch = Math.Round(Math.Clamp(82.0 - (40.0 * unfeatherEase), 42.0, 82.0), 1);
            double nextGenRpm = Math.Round(isDirectDriveUnit ? nextRpm : nextRpm * 85.0, 0);

            return turbine with
            {
                TransitionPhase = remRel > 0 ? TurbineTransitionPhase.STARTING_BRAKE_RELEASE : TurbineTransitionPhase.STARTING_GRID_SYNC,
                TransitionTicksRemaining = remRel > 0 ? remRel : syncTicks,
                TransitionTotalTicks = remRel > 0 ? totalRel : syncTicks,
                ParkedByOperator = false,
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = 0.0,
                WindExposureTier = exposureTier,
                Telemetry = tel with
                {
                    RotorRpm = nextRpm,
                    GeneratorRpm = nextGenRpm,
                    PitchAngleDeg = nextPitch,
                    HoldingBrakeEngaged = false,
                    YawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg),
                    YawErrorDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg)
                }
            };
        }

        if (turbine.TransitionPhase == TurbineTransitionPhase.STARTING_GRID_SYNC)
        {
            if (!IsTurbineFeederEnergized(turbine, plantState, out string syncFeederReason))
            {
                events.Add(new EventEnvelope(
                    EventId: $"elec-202-sync-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: EventTypes.TurbineStartBlockedFeederOpen,
                    Severity: AlarmSeverity.ADVISORY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "ELEC-202",
                    Summary: $"{turbine.TurbineId}: Grid sync aborted: {syncFeederReason}",
                    Metadata: OtMetadata.ForController(TurbineControllerIds.For(turbine.TurbineId).PlcConv, turbineArchetype: turbine.Archetype)));
                return turbine with
                {
                    BreakerClosed = false,
                    ParkedByOperator = true,
                    ActivePowerMw = 0.0,
                    TransitionPhase = TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = 0,
                    TransitionTotalTicks = 0,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false)
                };
            }
            bool fromPlcReboot = turbine.TransitionTotalTicks == 0;
            int totalSync = Math.Max(1, turbine.TransitionTotalTicks > 0 ? turbine.TransitionTotalTicks : turbine.TransitionTicksRemaining);
            int rem = Math.Max(0, turbine.TransitionTicksRemaining - 1);
            double syncProgress = Math.Clamp(1.0 - (rem / (double)totalSync), 0.0, 1.0);
            turbine = turbine with
            {
                BreakerClosed = true,
                TransitionPhase = rem > 0 ? TurbineTransitionPhase.STARTING_GRID_SYNC : TurbineTransitionPhase.NONE,
                TransitionTicksRemaining = rem,
                TransitionTotalTicks = rem > 0 ? totalSync : 0
            };
            startupRampFactor = Math.Clamp(0.28 + (0.62 * syncProgress), 0.28, 0.90);
            if (rem <= 0)
            {
                events.Add(new EventEnvelope(
                    EventId: $"start-done-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_STARTUP_COMPLETED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                    AlarmCode: null,
                    Summary: $"{turbine.TurbineId}: Unit breaker closed. Generator synchronized to grid."));
                if (fromPlcReboot)
                {
                    events.Add(new EventEnvelope(
                        EventId: $"tur-105-resync-{turbine.TurbineId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: turbine.TurbineId,
                        EventType: "TURBINE_GRID_RESYNC_COMPLETED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "TUR-105",
                        Summary: "Grid resynchronization complete. Unit breaker closed and online.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                            ["sensorSource"] = "Local Turbine PLC"
                        }));
                }
            }
        }
        return null;
    }
}
