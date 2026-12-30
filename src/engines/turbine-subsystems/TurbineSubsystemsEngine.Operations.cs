using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    private static TurbineUnitState EvaluateOperationalStateAndTelemetry(
        TurbineUnitState turbine,
        ref TurbineInternalState internalState,
        TurbineWindSample wind,
        WeatherSiteState weather,
        PlantPosture posture,
        bool anySubsystemFaulted,
        long tick,
        int stepMinutes,
        ISeededRng rng,
        IReadOnlyDictionary<string, TurbineModelPreset>? models,
        List<EventEnvelope> events,
        bool utilityBlackoutActive = false,
        double poiReactiveTargetMvar = 0.0,
        int fleetUnitCount = 1,
        bool plantEmergencyActive = false,
        AuxBusSource auxBusSource = AuxBusSource.GRID_STATION_SERVICE)
    {
        var tel = turbine.SafeTelemetry;

        // Classify leading-edge vs. trailing-edge wind exposure from upstream wake shielding.
        WindExposureTier exposureTier = wind.WakeDeficitRatio switch
        {
            < 0.03 => WindExposureTier.LEADING_EDGE,
            < 0.09 => WindExposureTier.MID_ARRAY,
            _ => WindExposureTier.TRAILING_WAKE
        };

        double exposureWearFactor = exposureTier switch
        {
            WindExposureTier.LEADING_EDGE => 1.22,
            WindExposureTier.MID_ARRAY => 1.04,
            _ => 0.88
        };

        // Smoothly slew derate cap & blade pitch feathering algorithm transitions over realistic physical ticks.
        if (turbine.TargetDerateCapPct.HasValue)
        {
            double targetCap = turbine.TargetDerateCapPct.Value;
            double diff = targetCap - turbine.DerateCapPct;
            if (Math.Abs(diff) <= 15.0)
            {
                turbine = turbine with { DerateCapPct = targetCap, TargetDerateCapPct = null };
                events.Add(new EventEnvelope(
                    EventId: $"derate-done-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_DERATE_APPLIED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                    AlarmCode: null,
                    Summary: $"{turbine.TurbineId}: Output derate cap ramp complete ({targetCap:F0}%)."));
            }
            else
            {
                turbine = turbine with { DerateCapPct = Math.Round(turbine.DerateCapPct + Math.Sign(diff) * 15.0, 1) };
            }
        }

        if (turbine.TargetPitchAlgorithm.HasValue)
        {
            int remAlgo = turbine.PitchAlgorithmTransitionTicks - 1;
            if (remAlgo <= 0)
            {
                var appliedAlgo = turbine.TargetPitchAlgorithm.Value;
                turbine = turbine with
                {
                    PitchAlgorithm = appliedAlgo,
                    TargetPitchAlgorithm = null,
                    PitchAlgorithmTransitionTicks = 0
                };
                events.Add(new EventEnvelope(
                    EventId: $"algo-done-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_PITCH_ALGORITHM_APPLIED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.INTERNAL_BUS_ONLY,
                    AlarmCode: null,
                    Summary: $"{turbine.TurbineId}: Blade pitch profile applied: {PitchAlgorithmCatalog.Get(appliedAlgo).DisplayName}."));
            }
            else
            {
                turbine = turbine with { PitchAlgorithmTransitionTicks = remAlgo };
            }
        }

        // BL-030: Smoothly slew intentional yaw-offset wake steering (-15°..+15°) over realistic nacelle slew ticks.
        if (turbine.TargetWakeSteeringOffsetDeg.HasValue)
        {
            double targetYawOff = Math.Clamp(turbine.TargetWakeSteeringOffsetDeg.Value, -15.0, 15.0);
            double diffYaw = targetYawOff - turbine.WakeSteeringOffsetDeg;
            double maxStepDeg = Math.Max(5.0, 2.5 * stepMinutes);
            if (Math.Abs(diffYaw) <= maxStepDeg)
            {
                turbine = turbine with { WakeSteeringOffsetDeg = Math.Round(targetYawOff, 1), TargetWakeSteeringOffsetDeg = null };
            }
            else
            {
                turbine = turbine with { WakeSteeringOffsetDeg = Math.Round(turbine.WakeSteeringOffsetDeg + Math.Sign(diffYaw) * maxStepDeg, 1) };
            }
        }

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
        var unitSensors = turbine.Sensors;
        bool criticalTripSensorFailed = unitSensors is not null && unitSensors.Any(static s =>
            s.HardwareFaultActive
            && (s.SensorId.EndsWith("-GEAR-SPD", StringComparison.OrdinalIgnoreCase)
                || s.SensorId.EndsWith("-GND-IED", StringComparison.OrdinalIgnoreCase)));

        bool hasCatastrophicOrEmergencyLock = TurbineLockoutPolicy.HasNonLotoHardSafetyLockout(turbine.LockoutReasons);
        bool hasNonCatastrophicTrip = criticalTripSensorFailed
            || TurbineLockoutPolicy.HasNonCatastrophicProtectiveTrip(turbine.LockoutReasons)
            || anySubsystemFaulted
            || (posture == PlantPosture.EMERGENCY_PLANT_TRIP && !plantEmergencyActive);
        var (nominalSpinDownTicks, nominalSpinUpTicks) = ResolveNominalInertiaTicks(turbine, models);
        double ratedRpm = ComputeRatedRotorRpm(turbine.Archetype);
        bool isDirectDriveUnit = turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;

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

            return turbine with
            {
                TransitionPhase = nextPhase,
                TransitionTicksRemaining = nextRem,
                TransitionTotalTicks = nextTotal,
                OperationalState = hasNonCatastrophicTrip ? TurbineOperationalState.FAULT_TRIP : TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = nextMw,
                OverallHealthPct = pitchHealth,
                WindExposureTier = exposureTier,
                Telemetry = tel with
                {
                    RotorRpm = nextRpm,
                    GeneratorRpm = nextGenRpm,
                    PitchAngleDeg = pitchVal,
                    HoldingBrakeEngaged = turbine.SpinDownEmergencyBraking,
                    BrakePadWearPct = pitchBrakeWear,
                    BrakeDiscTempC = pitchBrakeDiscTemp,
                    LeadingEdgeErosionPct = pitchRotorErosion,
                    GearboxWearPct = pitchGearWear,
                    YawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg),
                    YawErrorDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg)
                }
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
            return turbine with
            {
                TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
                TransitionTicksRemaining = brakeTicks,
                TransitionTotalTicks = brakeTicks,
                BreakerClosed = false,
                OperationalState = hasNonCatastrophicTrip ? TurbineOperationalState.FAULT_TRIP : TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = 0.0,
                WindExposureTier = exposureTier,
                Telemetry = tel with
                {
                    RotorRpm = coastRpm,
                    GeneratorRpm = 0.0,
                    PitchAngleDeg = 85.0,
                    HoldingBrakeEngaged = turbine.SpinDownEmergencyBraking,
                    YawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg),
                    YawErrorDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg)
                }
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
                    Telemetry = tel with
                    {
                        RotorRpm = nextRpm,
                        GeneratorRpm = 0.0,
                        PitchAngleDeg = nextPitch,
                        HoldingBrakeEngaged = true,
                        BrakePadWearPct = stopBrakeWear,
                        BrakeDiscTempC = stopDiscTemp,
                        LeadingEdgeErosionPct = stopRotorErosion,
                        GearboxWearPct = stopGearWear,
                        YawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg),
                        YawErrorDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg)
                    }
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

        double startupRampFactor = 1.0;
        if (turbine.TransitionPhase == TurbineTransitionPhase.STARTING_GRID_SYNC)
        {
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

        TurbineModelCapabilities modelCaps = TurbineModelCapabilities.DefaultFor(turbine.Archetype);
        TurbineModelPreset? resolvedModel = null;
        if (models is not null && models.TryGetValue(turbine.ModelId, out var matchedModel))
        {
            resolvedModel = matchedModel;
            modelCaps = matchedModel.EffectiveCapabilities;
        }
        modelCaps = modelCaps.WithInstalledRetrofits(turbine.InstalledRetrofits);

        if (turbine.ParkedByOperator || !turbine.BreakerClosed)
        {
            var parkedHtr = EvaluateBladeHeaterStep(
                turbine,
                modelCaps,
                weather,
                turbine.BladeIceAccumulationPct,
                stepMinutes,
                tick,
                rng,
                events);
            var parkedHvac = EvaluateNacelleCoolingAndHvacStep(
                turbine,
                modelCaps,
                weather,
                turbine.IntakeFilterFoulingPct,
                turbine.RatedPowerMw,
                stepMinutes,
                tick,
                rng,
                events);
            double parkedMelt = (parkedHtr.Engaged ? 1.40 : 0.0) + (weather.AmbientTempC >= 3.0 ? 0.30 : 0.0);
            double parkedIce = Math.Round(Math.Clamp(turbine.BladeIceAccumulationPct - (parkedMelt * stepMinutes), 0.0, 100.0), 2);
            var stoppedOpState = !turbine.ParkedByOperator && turbine.OperationalState == TurbineOperationalState.FAULT_TRIP
                ? TurbineOperationalState.FAULT_TRIP
                : TurbineOperationalState.PITCH_TO_FEATHER;
            var stoppedTel = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
            {
                HeatersActive = parkedHtr.Engaged,
                PitchAngleDeg = turbine.ManualFeatherOverride ? 88.0 : tel.PitchAngleDeg
            };
            if (stoppedOpState != TurbineOperationalState.FAULT_TRIP)
            {
                stoppedTel = ApplyParkedYawTracking(
                    stoppedTel,
                    turbine,
                    modelCaps,
                    weather,
                    auxBusSource,
                    plantEmergencyActive,
                    anySubsystemFaulted,
                    stepMinutes);
            }
            return turbine with
            {
                OperationalState = stoppedOpState,
                ActivePowerMw = 0.0,
                WindExposureTier = exposureTier,
                BladeHeaterDrawMw = parkedHtr.DrawMw,
                BladeHeaterRuntimeHours = parkedHtr.RuntimeHours,
                BladeHeaterHoursSinceService = parkedHtr.HoursSinceService,
                BladeHeaterFaulted = parkedHtr.Faulted,
                HvacDrawMw = parkedHvac.DrawMw,
                HvacRuntimeHours = parkedHvac.RuntimeHours,
                HvacHoursSinceLastService = parkedHvac.HoursSinceLastService,
                HvacCoolingFaulted = parkedHvac.CoolingFaulted,
                AmbientThermalDeratePct = 0.0,
                BladeIceAccumulationPct = parkedIce,
                Telemetry = stoppedTel
            };
        }

        double cutIn = 3.0;
        double cutOut = 25.0;
        double reCutIn = 20.0;
        double rawPowerMw;
        double ratedRef = turbine.RatedPowerMw > 0.0
            ? turbine.RatedPowerMw
            : (turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 6.0 : 3.0);

        if (resolvedModel is not null)
        {
            cutIn = resolvedModel.CutInWindSpeedMps;
            cutOut = resolvedModel.CutOutWindSpeedMps;
            reCutIn = resolvedModel.ReCutInWindSpeedMps;
            rawPowerMw = resolvedModel.InterpolatePowerMw(wind.EffectiveWindSpeedMps);
        }
        else
        {
            double normalized = Math.Clamp((wind.EffectiveWindSpeedMps - cutIn) / 8.5, 0.0, 1.0);
            rawPowerMw = wind.EffectiveWindSpeedMps < cutIn || wind.EffectiveWindSpeedMps >= cutOut
                ? 0.0
                : ratedRef * normalized;
        }

        // BL-071: High-Wind Ride-Through (HWRT) progressive power taper & true re-cut-in hysteresis
        bool hwrtEnabled = turbine.HighWindOperationMode == HighWindOperationMode.HIGH_WIND_RIDE_THROUGH
            && modelCaps.HighWindRideThroughSupported
            && modelCaps.HwrtRampStartMps.HasValue
            && modelCaps.HwrtFinalCutOutMps.HasValue
            && modelCaps.HwrtFinalCutOutMps.Value > modelCaps.HwrtRampStartMps.Value;
        // BL-162: Spinner LiDAR inflow preview grants +1.5 m/s gust nuisance-trip margin and pre-pitch wear damping.
        bool hasSpinnerLidar = modelCaps.HasSpinnerLidarPack;
        double effectiveCutOut = (hwrtEnabled ? modelCaps.HwrtFinalCutOutMps!.Value : cutOut) + (hasSpinnerLidar ? 1.5 : 0.0);

        // BL-163: Unheated mechanical cup anemometer icing degrades sensor quality (GOOD -> STALE -> BAD) and tracking capture.
        bool hasHeatedSonic = modelCaps.HasHeatedSonicAnemometer;
        SensorQualityFlag anemometerQuality = SensorQualityFlag.GOOD;
        if (!hasHeatedSonic)
        {
            if (turbine.BladeIceAccumulationPct >= 45.0)
            {
                anemometerQuality = SensorQualityFlag.BAD;
            }
            else if (turbine.BladeIceAccumulationPct >= 15.0
                || (weather.AmbientTempC <= 0.5 && weather.PrecipitationMmph >= 0.5))
            {
                anemometerQuality = SensorQualityFlag.STALE;
            }
        }
        double anemometerCaptureScale = anemometerQuality switch
        {
            SensorQualityFlag.BAD => 0.86,
            SensorQualityFlag.STALE => 0.95,
            _ => 1.00
        };
        rawPowerMw *= anemometerCaptureScale;

        double gustSpreadMps = Math.Max(0.0, weather.GustWindSpeedMps - weather.FreeStreamWindSpeedMps);
        double lidarPreviewWindMps = hasSpinnerLidar
            ? Math.Round(Math.Max(wind.EffectiveWindSpeedMps, wind.EffectiveWindSpeedMps + (gustSpreadMps * 0.65)), 2)
            : 0.0;
        double localTiPct = Math.Round(Math.Clamp(wind.LocalTurbulenceRatio * 100.0, 2.0, 60.0), 1);
        double lidarWearDamping = hasSpinnerLidar && (wind.LocalTurbulenceRatio > 0.14 || gustSpreadMps > 2.0)
            ? 0.72
            : 1.0;
        bool nextHighWindLatched = turbine.HighWindCutOutLatched;
        if (wind.EffectiveWindSpeedMps >= effectiveCutOut)
        {
            nextHighWindLatched = true;
        }
        else if (nextHighWindLatched && wind.EffectiveWindSpeedMps <= reCutIn)
        {
            nextHighWindLatched = false;
        }

        bool hwrtActiveNow = false;
        double hwrtPitchExtraDeg = 0.0;
        double hwrtFatigueFactor = 1.0;
        double hwrtTowerVibExtra = 0.0;
        if (!nextHighWindLatched && hwrtEnabled && wind.EffectiveWindSpeedMps >= modelCaps.HwrtRampStartMps!.Value && wind.EffectiveWindSpeedMps < effectiveCutOut)
        {
            hwrtActiveNow = true;
            double rampStart = modelCaps.HwrtRampStartMps!.Value;
            double taperRatio = Math.Clamp((effectiveCutOut - wind.EffectiveWindSpeedMps) / Math.Max(0.5, effectiveCutOut - rampStart), 0.08, 1.0);
            rawPowerMw = ratedRef * taperRatio;
            hwrtPitchExtraDeg = (1.0 - taperRatio) * 32.0;
            hwrtFatigueFactor = 1.35;
            hwrtTowerVibExtra = 0.40 * (1.0 - taperRatio);
            if (!turbine.HwrtActive)
            {
                events.Add(new EventEnvelope(
                    EventId: $"wind-105-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_HWRT_ACTIVE",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "WIND-105",
                    Summary: $"High-Wind Ride-Through active at {wind.EffectiveWindSpeedMps:F1} m/s. Active power output automatically tapered to {taperRatio * 100.0:F0} % rated.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).PlcPtch,
                        ["sensorSource"] = "HWRT Pitch Controller"
                    }));
            }
        }

        // BL-029: Deterministic convective thunderstorm direct lightning strike evaluation
        if (weather.PrecipitationMmph >= 8.0 && weather.FreeStreamWindSpeedMps >= 12.0 && !turbine.CatastrophicFailure)
        {
            double strikeProb = Math.Clamp(0.0022 * stepMinutes, 0.0, 0.08);
            if (rng.NextUnitDouble() < strikeProb)
            {
                turbine = ApplyDirectLightningStrike(turbine, ref internalState, tick, rng, events);
                tel = turbine.SafeTelemetry;
                if (turbine.GroundFaultAlarm || turbine.NacelleFireActive || !turbine.BreakerClosed)
                {
                    return turbine with
                    {
                        OperationalState = TurbineOperationalState.FAULT_TRIP,
                        ActivePowerMw = 0.0,
                        WindExposureTier = exposureTier
                    };
                }
            }
        }

        // BL-031: Compound Blackout / High-Wind Cut-Out Overspeed Crisis (ROTOR-501).
        // Healthy pitch backup (> 60% reserve) safely feathers blades; degraded reserve (<= 60%) risks uncontrolled rotor overspeed!
        if ((utilityBlackoutActive || wind.EffectiveWindSpeedMps >= effectiveCutOut)
            && wind.EffectiveWindSpeedMps >= cutIn
            && tel.PitchReservePct <= 60.0)
        {
            double nextGearWearOverspeed = Math.Min(100.0, Math.Round(tel.GearboxWearPct + 40.0, 2));
            double nextHealthOverspeed = Math.Max(5.0, Math.Round(turbine.OverallHealthPct - 35.0, 2));
            double overspeedRpm = Math.Max(22.5, Math.Round(Math.Max(tel.RotorRpm, ComputeRatedRotorRpm(turbine.Archetype)) * 1.45, 1));
            events.Add(new EventEnvelope(
                EventId: $"rotor-501-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_ROTOR_OVERSPEED_EMERGENCY",
                Severity: AlarmSeverity.EMERGENCY,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "ROTOR-501",
                Summary: $"Rotor overspeed detected ({overspeedRpm:F1} RPM; limit >= 21.0 RPM). Automated protective shutdown in progress; drivetrain fault interlock engaged, remote restart disabled.",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).GearSpd, TurbineControllerIds.For(turbine.TurbineId).IoDrvt, turbineArchetype: turbine.Archetype, readingDisplay: $"{overspeedRpm:F1} RPM (limit >= 21.0)", extra: [new("pitchReservePct", $"{tel.PitchReservePct:F1}%"), new("trigger", utilityBlackoutActive ? "UTILITY_BLACKOUT" : "HIGH_WIND_CUTOUT")])));
            EmitProtectiveShutdownComplete(events, turbine.TurbineId, tick, "rotor-501");

            return turbine with
            {
                OperationalState = TurbineOperationalState.FAULT_TRIP,
                ActivePowerMw = 0.0,
                BreakerClosed = false,
                CatastrophicFailure = true,
                PitchLockoutActive = true,
                OverallHealthPct = nextHealthOverspeed,
                WindExposureTier = exposureTier,
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false) with
                {
                    GearboxWearPct = nextGearWearOverspeed,
                    GearboxVibrationMmS = 9.5,
                    BrakePadWearPct = Math.Min(100.0, Math.Round(tel.BrakePadWearPct + 25.0, 2)),
                    PitchReservePct = Math.Max(15.0, Math.Round(tel.PitchReservePct - 18.0, 1))
                }
            };
        }

        if (posture == PlantPosture.STORM_HIGH_WIND_SAFE_MODE || nextHighWindLatched || wind.EffectiveWindSpeedMps >= effectiveCutOut)
        {
            double cutOutQ = ComputeReactivePowerMvar(turbine, modelCaps, poiReactiveTargetMvar, fleetUnitCount, utilityBlackoutActive, isSpinningOnline: false);
            var cutOutTel = UpdateCoastingOrStoppedTelemetry(tel, weather, holdingBrake: false, fireActive: false, nominalSpinDownTicks, ratedRpm, isDirectDriveUnit);
            cutOutTel = ApplyParkedYawTracking(
                cutOutTel,
                turbine,
                modelCaps,
                weather,
                auxBusSource,
                plantEmergencyActive,
                anySubsystemFaulted,
                stepMinutes);
            if (Math.Abs(cutOutQ) > 0.01)
            {
                cutOutTel = cutOutTel with
                {
                    ConverterTempC = Math.Round(Math.Max(cutOutTel.ConverterTempC, weather.AmbientTempC + 20.0 + (Math.Abs(cutOutQ) * 4.0)), 1)
                };
            }
            return turbine with
            {
                OperationalState = TurbineOperationalState.HIGH_WIND_WARN,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = cutOutQ,
                WindExposureTier = exposureTier,
                HighWindCutOutLatched = nextHighWindLatched,
                HwrtActive = false,
                Telemetry = cutOutTel
            };
        }

        // BL-075: Per-turbine environmental overrides & Ultrasonic Bat Deterrent retrofit evaluation
        var envOv = turbine.SafeEnvironmentalOverrides;
        bool unitShadowEnabled = !envOv.InheritFleet && envOv.ShadowFlickerOverride != ComplianceOverrideSetting.INHERIT
            ? envOv.ShadowFlickerOverride == ComplianceOverrideSetting.FORCE_ON
            : weather.ShadowFlickerCurtailmentEnabled;
        bool unitShadowCurtail = weather.ShadowFlickerWindowActive && unitShadowEnabled;

        bool batOnlyWindow = weather.WildlifeCurtailmentActive && weather.AvianFlockActivityRatio < 0.35 && weather.BatActivityRatio >= 0.30;
        bool unitWildlifeCurtail = weather.WildlifeCurtailmentActive;
        if (batOnlyWindow && turbine.HasRetrofit("ULTRASONIC_BAT"))
        {
            // Ultrasonic bat deterrent array keeps unit online during bat-only curtailment windows!
            unitWildlifeCurtail = false;
        }
        else if (!envOv.InheritFleet && envOv.BatCurtailmentOverride != ComplianceOverrideSetting.INHERIT && batOnlyWindow)
        {
            unitWildlifeCurtail = envOv.BatCurtailmentOverride == ComplianceOverrideSetting.FORCE_ON;
        }

        if (unitWildlifeCurtail || unitShadowCurtail)
        {
            double curtQ = ComputeReactivePowerMvar(turbine, modelCaps, poiReactiveTargetMvar, fleetUnitCount, utilityBlackoutActive, isSpinningOnline: false);
            var curtTel = UpdateStoppedTelemetry(tel, weather, holdingBrake: false, fireActive: false) with
            {
                PitchAngleDeg = 76.0,
                RotorRpm = 0.8
            };
            curtTel = ApplyParkedYawTracking(
                curtTel,
                turbine,
                modelCaps,
                weather,
                auxBusSource,
                plantEmergencyActive,
                anySubsystemFaulted,
                stepMinutes);
            if (Math.Abs(curtQ) > 0.01)
            {
                curtTel = curtTel with
                {
                    ConverterTempC = Math.Round(Math.Max(curtTel.ConverterTempC, weather.AmbientTempC + 20.0 + (Math.Abs(curtQ) * 4.0)), 1)
                };
            }
            return turbine with
            {
                OperationalState = TurbineOperationalState.CURTAILMENT,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = curtQ,
                WindExposureTier = exposureTier,
                Telemetry = curtTel
            };
        }

        if (wind.EffectiveWindSpeedMps < cutIn)
        {
            double lullQ = ComputeReactivePowerMvar(turbine, modelCaps, poiReactiveTargetMvar, fleetUnitCount, utilityBlackoutActive, isSpinningOnline: false);
            var lullTel = UpdateCoastingOrStoppedTelemetry(tel, weather, holdingBrake: false, fireActive: false, nominalSpinDownTicks, ratedRpm, isDirectDriveUnit);
            lullTel = ApplyParkedYawTracking(
                lullTel,
                turbine,
                modelCaps,
                weather,
                auxBusSource,
                plantEmergencyActive,
                anySubsystemFaulted,
                stepMinutes);
            if (Math.Abs(lullQ) > 0.01)
            {
                lullTel = lullTel with
                {
                    ConverterTempC = Math.Round(Math.Max(lullTel.ConverterTempC, weather.AmbientTempC + 20.0 + (Math.Abs(lullQ) * 4.0)), 1)
                };
            }
            return turbine with
            {
                OperationalState = TurbineOperationalState.STANDBY,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = lullQ,
                WindExposureTier = exposureTier,
                Telemetry = lullTel
            };
        }

        // Apply selectable blade pitch / prop feathering algorithm efficiency & wear modifiers!
        var (algoPowerFactor, algoWearFactor, algoPitchBiasDeg) = EvaluatePitchAlgorithmModifiers(
            turbine.PitchAlgorithm,
            wind.EffectiveWindSpeedMps,
            wind.WakeDeficitRatio,
            exposureTier);

        double criticalSensorAeroFactor = (turbine.Sensors is not null && turbine.Sensors.Any(static s =>
            s.HardwareFaultActive
            && (s.SensorId.EndsWith("-NAC-ANEM", StringComparison.OrdinalIgnoreCase)
                || s.SensorId.EndsWith("-PITCH-RES", StringComparison.OrdinalIgnoreCase))))
            ? 0.86
            : 1.0;

        // BL-070: Health & thermal protection interlock for Power Boost (> 100% rated output)
        bool boostBackedOff = turbine.BoostAutoBackoffActive;
        if (turbine.DerateCapPct > 100.1)
        {
            bool unsafeForBoost = turbine.OverallHealthPct < 75.0
                || turbine.ThermalDerateActive
                || tel.GearboxOilLevelPct <= LowGearOilThresholdPct
                || tel.GearboxVibrationMmS >= 2.8;
            if (unsafeForBoost)
            {
                turbine = turbine with
                {
                    DerateCapPct = 100.0,
                    TargetDerateCapPct = null,
                    BoostAutoBackoffActive = true
                };
                boostBackedOff = true;
                events.Add(new EventEnvelope(
                    EventId: $"pwr-boost-backoff-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "POWER_BOOST_AUTO_BACKOFF",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "PWR-206",
                    Summary: "Active power output automatically reduced from Power Boost to 100 % rated due to thermal protection margin.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                        ["sensorSource"] = "Turbine PLC Interlock"
                    }));
            }
        }
        else if (turbine.DerateCapPct <= 100.0 && boostBackedOff && !turbine.ThermalDerateActive && turbine.OverallHealthPct >= 75.0)
        {
            boostBackedOff = false;
        }

        double postureFactor = posture == PlantPosture.CURTAILMENT_GRID_HOLD ? 0.25 : 1.0;
        double derateFactor = turbine.DerateCapPct / 100.0;
        double boostExcessRatio = Math.Max(0.0, derateFactor - 1.0);
        double boostWearFactor = boostExcessRatio > 0.0
            ? 1.0 + (boostExcessRatio * 6.5) + (boostExcessRatio * boostExcessRatio * 10.0)
            : 1.0;
        double boostThermalPenaltyC = boostExcessRatio * 85.0;
        // BL-026 + BL-063: Blade Icing Accumulation & Electro-Thermal Anti-Icing / Reliability Physics
        double prevIcePct = turbine.BladeIceAccumulationPct;
        bool icingWeatherActive = weather.AmbientTempC <= 1.5 && (weather.PrecipitationMmph >= 0.3 || wind.BladeIceAccumulationPct >= 2.0);
        var heaterEval = EvaluateBladeHeaterStep(
            turbine,
            modelCaps,
            weather,
            prevIcePct,
            stepMinutes,
            tick,
            rng,
            events);
        bool bladeHeatersEngaged = heaterEval.Engaged;
        double heaterDrawMw = heaterEval.DrawMw;
        double iceAccretionPerMin = icingWeatherActive
            ? (0.18 + Math.Min(0.45, weather.PrecipitationMmph * 0.07))
            : 0.0;
        double iceMeltPerMin = 0.0;
        if (weather.AmbientTempC >= 3.0)
        {
            iceMeltPerMin += 0.25 + ((weather.AmbientTempC - 3.0) * 0.04);
        }
        if (bladeHeatersEngaged)
        {
            // Light/moderate ice (<= 35%) melts in-flight; heavy ice (> 35%) requires parked/feathered rotor for full de-icing!
            iceMeltPerMin += prevIcePct <= 35.0 ? 0.55 : 0.14;
        }
        double nextIcePct = Math.Round(Math.Clamp(prevIcePct + ((iceAccretionPerMin - iceMeltPerMin) * stepMinutes), 0.0, 100.0), 2);
        double iceAeroFactor = Math.Clamp(1.0 - (nextIcePct * 0.0085), 0.45, 1.0);

        if (prevIcePct < TurbineSensorDescriptors.BladeIceWarningPct
            && nextIcePct >= TurbineSensorDescriptors.BladeIceWarningPct)
        {
            events.Add(new EventEnvelope(
                EventId: $"ice-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_BLADE_ICING_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "ICE-201",
                Summary: $"Blade ice accretion at {nextIcePct:F0} % (warning threshold >= 20 %).",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).IceDet, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextIcePct:F0}% (warn >= 20%)")));
        }
        else if (prevIcePct < TurbineSensorDescriptors.BladeIceCriticalPct
            && nextIcePct >= TurbineSensorDescriptors.BladeIceCriticalPct)
        {
            events.Add(new EventEnvelope(
                EventId: $"ice-401-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_HEAVY_BLADE_ICING_CRITICAL",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "ICE-401",
                Summary: $"Blade ice accretion at {nextIcePct:F0} % (critical threshold >= 45 %).",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).IceDet, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextIcePct:F0}% (crit >= 45%)")));
        }

        // BL-027: Hidden Leading-Edge Erosion aerodynamic drag (negligible until gelcoat breaks through >35% LEE, then up to -12% AEP)
        double leeAeroFactor = tel.LeadingEdgeErosionPct <= 35.0
            ? 1.0
            : Math.Clamp(1.0 - ((tel.LeadingEdgeErosionPct - 35.0) * 0.0018), 0.88, 1.0);
        // BL-032: Air-density aerodynamic scaling (heat waves lower air density rho and peak aerodynamic capture)
        double airDensityFactor = weather.AirDensityKgM3 > 0.5
            ? Math.Clamp(weather.AirDensityKgM3 / 1.225, 0.82, 1.08)
            : 1.0;
        // BL-030 / BL-111: Compute aerodynamic yaw misalignment directly from nacelle heading vs. live wind direction.
        // Severely misaligned units (>= 90 deg) extract zero aerodynamic capture and coast down to 0 RPM until active yaw realigns.
        double actualYawErrorDeg = Math.Abs(ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg));
        double aeroYawCos = Math.Max(0.0, Math.Cos(actualYawErrorDeg * (Math.PI / 180.0)));
        double yawSteeringPowerFactor = aeroYawCos * aeroYawCos;
        double yawSteeringWearFactor = 1.0 + ((Math.Abs(turbine.WakeSteeringOffsetDeg) / 15.0) * 0.14);
        double maxPowerCeiling = ratedRef * Math.Max(
            turbine.PitchAlgorithm == PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT ? 1.06 : 1.0,
            derateFactor);
        // BL-075 + BL-100: Per-turbine Nighttime Low-Noise compliance mode, Serrated Blades, and Aero Vortex Generators
        bool isNightWindow = weather.MinuteOfDay < 360 || weather.MinuteOfDay >= 1320;
        bool nightLowNoiseActive = (turbine.RemoteFleetControl || isNightWindow) && turbine.SafeEnvironmentalOverrides.NightLowNoiseEnabled;
        double vortexGenFactor = (turbine.HasRetrofit("AERO_VORTEX_GEN") && wind.EffectiveWindSpeedMps is >= 5.0 and <= 11.0)
            ? 1.025
            : 1.0;
        double retrofitAeroFactor = (turbine.HasRetrofit("SERRATED_BLADES") ? 0.996 : 1.0)
            * vortexGenFactor
            * (nightLowNoiseActive ? 0.92 : 1.0);
        double scaledAeroMw = rawPowerMw * airDensityFactor * yawSteeringPowerFactor * algoPowerFactor * criticalSensorAeroFactor * iceAeroFactor * leeAeroFactor * retrofitAeroFactor;
        double desiredPostDerateMw = derateFactor > 1.0
            ? Math.Min(maxPowerCeiling, scaledAeroMw * derateFactor) * postureFactor * startupRampFactor
            : Math.Min(maxPowerCeiling, scaledAeroMw) * postureFactor * derateFactor * startupRampFactor;
        double finalPowerMw = Math.Max(0.0, desiredPostDerateMw - heaterDrawMw);
        double loadRatio = Math.Clamp(finalPowerMw / Math.Max(0.1, ratedRef), 0.0, 1.15);

        // BL-032 + BL-064: Smoke/dust intake filter fouling, cooling hardware class, active HVAC reliability & OEM ambient thermal derating (> 30 C)
        bool smokeRecircActive = modelCaps.NacelleCoolingType != NacelleCoolingType.PASSIVE_VENT
            && turbine.HvacRecirculationMode == HvacRecirculationMode.SMOKE_RECIRC;
        double prevFoulingPct = turbine.IntakeFilterFoulingPct;
        double airborneParticulateRate = modelCaps.NacelleCoolingType == NacelleCoolingType.PASSIVE_VENT
            ? 0.0
            : (weather.SmokePlumeDensityRatio * 0.14) + (weather.DustStormIntensityRatio * 0.30);
        double nextFoulingPct = Math.Round(Math.Clamp(prevFoulingPct + (airborneParticulateRate * (smokeRecircActive ? 0.20 : 1.0) * stepMinutes), 0.0, 100.0), 2);
        double nextIntakeDpPa = Math.Round(Math.Clamp(Math.Max(tel.IntakeFilterDeltaPPa, 60.0 + (nextFoulingPct * 3.6)), 55.0, 420.0), 1);

        if (prevFoulingPct < 45.0 && nextFoulingPct >= 45.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"cool-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_INTAKE_FILTER_FOULED",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "COOL-201",
                Summary: $"{turbine.TurbineId}: Nacelle intake filter ΔP exceeded threshold ({nextIntakeDpPa:F0} Pa, {nextFoulingPct:F0}% fouled).",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).AirFilt, TurbineControllerIds.For(turbine.TurbineId).IoNenv, turbineArchetype: turbine.Archetype)));
        }

        var hvacEval = EvaluateNacelleCoolingAndHvacStep(
            turbine,
            modelCaps,
            weather,
            nextFoulingPct,
            ratedRef,
            stepMinutes,
            tick,
            rng,
            events);

        // Apply smooth OEM ambient thermal envelope derating above modelCaps.AmbientDerateStartC and HVAC parasitic draw
        double ambientThermalDeratePct = hvacEval.AmbientThermalDeratePct;
        if (ambientThermalDeratePct > 0.0)
        {
            finalPowerMw = Math.Round(finalPowerMw * (1.0 - (ambientThermalDeratePct / 100.0)), 3);
        }
        finalPowerMw = Math.Max(0.0, Math.Round(finalPowerMw - hvacEval.DrawMw, 3));
        loadRatio = Math.Clamp(finalPowerMw / Math.Max(0.1, ratedRef), 0.0, 1.15);

        double foulingThermalPenaltyC = (nextFoulingPct * 0.42) + (smokeRecircActive ? 6.5 : 0.0) + boostThermalPenaltyC + hvacEval.InternalTempOffsetC;
        var multiLoopEval = EvaluateMultiLoopCoolingStep(
            turbine,
            ref internalState,
            modelCaps,
            weather,
            wind.EffectiveWindSpeedMps,
            loadRatio,
            tel.GeneratorWearPct,
            nextFoulingPct,
            nextIcePct,
            stepMinutes,
            tick,
            events);
        finalPowerMw = Math.Max(0.0, Math.Round(finalPowerMw - multiLoopEval.BoostDrawMw, 3));
        loadRatio = Math.Clamp(finalPowerMw / Math.Max(0.1, ratedRef), 0.0, 1.15);

        double nextStatorTempC = Math.Round(Math.Max(weather.AmbientTempC + 4.0, weather.AmbientTempC + 34.0 + (loadRatio * 26.0) + foulingThermalPenaltyC + multiLoopEval.StatorTempOffsetC), 1);
        double nextConvTempC = Math.Round(Math.Max(weather.AmbientTempC + 4.0, weather.AmbientTempC + 24.0 + (loadRatio * 21.0) + (foulingThermalPenaltyC * 0.92) + multiLoopEval.ConverterTempOffsetC), 1);
        bool nextThermalDerate = ambientThermalDeratePct >= 1.0;
        bool thermalTripOccurred = false;

        if (tel.StatorWindingTempC < 95.0 && nextStatorTempC >= 95.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"therm-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_THERMAL_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "THERM-201",
                Summary: $"Generator stator winding temperature at {nextStatorTempC:F1} C (warning threshold >= 95.0 C).",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).StatRtd, TurbineControllerIds.For(turbine.TurbineId).IoGenr, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextStatorTempC:F1} C (warn >= 95.0 C)")));
        }
        if (tel.ConverterTempC < 82.0 && nextConvTempC >= 82.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"conv-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_CONVERTER_THERMAL_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "CONV-201",
                Summary: $"Converter IGBT junction temperature at {nextConvTempC:F1} C (warning threshold >= 82.0 C).",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).ConvTmp, TurbineControllerIds.For(turbine.TurbineId).PlcConv, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextConvTempC:F1} C (warn >= 82.0 C)")));
        }

        if (nextStatorTempC >= 112.0 || nextConvTempC >= TurbineSensorDescriptors.ConverterTempTripC)
        {
            thermalTripOccurred = true;
            finalPowerMw = 0.0;
            loadRatio = 0.0;
            if (nextStatorTempC >= 112.0)
            {
                events.Add(new EventEnvelope(
                    EventId: $"therm-401-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_OVERTEMP_TRIP",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "THERM-401",
                    Summary: $"Generator stator winding temperature at {nextStatorTempC:F1} C (critical limit >= 112.0 C). Automated protective shutdown in progress.",
                    Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).StatRtd, TurbineControllerIds.For(turbine.TurbineId).IoGenr, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextStatorTempC:F1} C (crit >= 112.0 C)")));
            }
            if (nextConvTempC >= TurbineSensorDescriptors.ConverterTempTripC)
            {
                events.Add(new EventEnvelope(
                    EventId: $"conv-401-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_CONVERTER_OVERTEMP_TRIP",
                    Severity: AlarmSeverity.CRITICAL,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "CONV-401",
                    Summary: $"Converter IGBT junction temperature at {nextConvTempC:F1} C (critical limit >= 96.0 C). Automated protective shutdown in progress.",
                    Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).ConvTmp, TurbineControllerIds.For(turbine.TurbineId).PlcConv, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextConvTempC:F1} C (crit >= 96.0 C)")));
            }
            EmitProtectiveShutdownComplete(events, turbine.TurbineId, tick, "therm-401");
        }
        else if (nextStatorTempC >= TurbineSensorDescriptors.StatorTempDerateC || nextConvTempC >= TurbineSensorDescriptors.ConverterTempDerateC)
        {
            nextThermalDerate = true;
            finalPowerMw = Math.Round(finalPowerMw * 0.70, 3);
            loadRatio = Math.Clamp(finalPowerMw / Math.Max(0.1, ratedRef), 0.0, 1.0);
            if (tel.StatorWindingTempC < TurbineSensorDescriptors.StatorTempDerateC && nextStatorTempC >= TurbineSensorDescriptors.StatorTempDerateC)
            {
                string statRtdId = TurbineSensorIds.For(turbine.TurbineId).StatRtd;
                events.Add(new EventEnvelope(
                    EventId: $"therm-202-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_STATOR_THERMAL_DERATE",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "THERM-202",
                    Summary: $"Generator stator winding RTD ({statRtdId}) at {nextStatorTempC:F1} °C (derate threshold >= {TurbineSensorDescriptors.StatorTempDerateC:F1} °C). Protective output derate active.",
                    Metadata: OtMetadata.ForSensor(statRtdId, TurbineControllerIds.For(turbine.TurbineId).IoGenr, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextStatorTempC:F1} °C (derate >= {TurbineSensorDescriptors.StatorTempDerateC:F1} °C)")));
            }
            if (tel.ConverterTempC < TurbineSensorDescriptors.ConverterTempDerateC && nextConvTempC >= TurbineSensorDescriptors.ConverterTempDerateC)
            {
                string convTmpId = TurbineSensorIds.For(turbine.TurbineId).ConvTmp;
                events.Add(new EventEnvelope(
                    EventId: $"conv-203-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_CONVERTER_THERMAL_DERATE",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "CONV-203",
                    Summary: $"Converter IGBT RTD ({convTmpId}) at {nextConvTempC:F1} °C (derate threshold >= {TurbineSensorDescriptors.ConverterTempDerateC:F1} °C). Protective output derate active.",
                    Metadata: OtMetadata.ForSensor(convTmpId, TurbineControllerIds.For(turbine.TurbineId).PlcConv, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextConvTempC:F1} °C (derate >= {TurbineSensorDescriptors.ConverterTempDerateC:F1} °C)")));
            }
        }

        if (!thermalTripOccurred && turbine.AmbientThermalDeratePct < 1.0 && ambientThermalDeratePct >= 1.0)
        {
            double derateStartC = modelCaps.AmbientDerateStartC + (turbine.HasRetrofit("HIGH_TEMP_COOLING") ? 5.0 : 0.0);
            string nacEnvId = TurbineSensorIds.For(turbine.TurbineId).NacEnv;
            events.Add(new EventEnvelope(
                EventId: $"therm-203-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_AMBIENT_THERMAL_DERATE",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "THERM-203",
                Summary: $"Ambient temperature probe ({nacEnvId}) at {weather.AmbientTempC:F1} °C (OEM derate threshold > {derateStartC:F1} °C). Protective output derate active (-{ambientThermalDeratePct:F0}%).",
                Metadata: OtMetadata.ForSensor(nacEnvId, TurbineControllerIds.For(turbine.TurbineId).IoNenv, turbineArchetype: turbine.Archetype, readingDisplay: $"{weather.AmbientTempC:F1} °C (derate > {derateStartC:F1} °C)")));
        }

        TurbineOperationalState opState;
        if (thermalTripOccurred)
        {
            opState = TurbineOperationalState.FAULT_TRIP;
        }
        else if (posture == PlantPosture.CURTAILMENT_GRID_HOLD)
        {
            opState = TurbineOperationalState.CURTAILMENT;
        }
        else if (turbine.DerateCapPct < 99.9 || nextThermalDerate)
        {
            opState = TurbineOperationalState.DERATED;
        }
        else
        {
            opState = finalPowerMw >= ratedRef * 0.98
                ? TurbineOperationalState.POWER_MAX
                : TurbineOperationalState.NOMINAL;
        }

        // Combined wear rate: aerodynamic wind exposure (leading-edge > mid-array > trailing-wake)
        // + selectable pitch/feathering algorithm + high-wind stress (>= 14 m/s) + low-oil friction penalty.
        double highWindFactor = wind.EffectiveWindSpeedMps >= 14.0
            ? 1.0 + ((wind.EffectiveWindSpeedMps - 13.5) * 0.45)
            : 1.0;
        double oilStressFactor = tel.GearboxOilLevelPct <= CriticalGearOilThresholdPct
            ? 3.5
            : (tel.GearboxOilLevelPct <= LowGearOilThresholdPct ? 1.65 : 1.0);
        double wearMult = exposureWearFactor * algoWearFactor * yawSteeringWearFactor * highWindFactor * oilStressFactor * boostWearFactor * hwrtFatigueFactor * (0.4 + (0.6 * Math.Min(1.0, derateFactor)));
        if (turbine.InspectionBoostTicksRemaining > 0)
        {
            wearMult *= 0.60;
        }

        // Multi-week Gearbox Oil (or Direct-Drive Main Bearing Lube) consumption:
        // Leading-edge turbines and aggressive feathering algorithms consume oil faster than trailing/conservative units.
        double prevOilPct = tel.GearboxOilLevelPct;
        double baseOilBurnPerMin = turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS
            ? 0.00075
            : 0.00210;
        double oilBurn = baseOilBurnPerMin * stepMinutes * exposureWearFactor * algoWearFactor * highWindFactor * (0.55 + (0.45 * loadRatio));
        if (turbine.InspectionBoostTicksRemaining > 0)
        {
            oilBurn *= 0.70;
        }
        double nextOilPct = Math.Clamp(prevOilPct - oilBurn, 0.0, 100.0);

        bool nextCatastrophic = turbine.CatastrophicFailure;
        bool nextFire = turbine.NacelleFireActive;
        bool nextSmoke = tel.SmokeDetected;
        double nextHealthPct = Math.Clamp(turbine.OverallHealthPct - (0.0025 * stepMinutes * wearMult), 0.0, 100.0);

        // Edge-triggered progressive oil neglect escalation chain!
        if (prevOilPct > LowGearOilThresholdPct && nextOilPct <= LowGearOilThresholdPct && nextOilPct > CriticalGearOilThresholdPct)
        {
            EmitLowOilWarning(events, turbine.TurbineId, turbine.Archetype, nextOilPct, tick);
        }
        else if (prevOilPct > CriticalGearOilThresholdPct && nextOilPct <= CriticalGearOilThresholdPct && nextOilPct > CatastrophicGearOilThresholdPct)
        {
            EmitCriticalOilAlert(events, turbine.TurbineId, turbine.Archetype, nextOilPct, tick);
        }
        else if (prevOilPct > CatastrophicGearOilThresholdPct && nextOilPct <= CatastrophicGearOilThresholdPct)
        {
            nextCatastrophic = true;
            opState = TurbineOperationalState.FAULT_TRIP;
            finalPowerMw = 0.0;

            bool fireOccurs = rng.NextUnitDouble() < 0.45;
            if (fireOccurs)
            {
                nextFire = true;
                nextSmoke = true;
                nextHealthPct = Math.Min(nextHealthPct, 5.0);
                events.Add(new EventEnvelope(
                    EventId: $"fire-901-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_NACELLE_FIRE",
                    Severity: AlarmSeverity.EMERGENCY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "FIRE-901",
                    Summary: "Nacelle fire detected. Breaker automatically opened to isolate unit. Dispatch Emergency Services (Fire / 911).",
                    Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).SmokeOpt, TurbineControllerIds.For(turbine.TurbineId).PlcYawn, turbineArchetype: turbine.Archetype, readingDisplay: "SMOKE / FLAME ALARM", extra: [new("gearboxOilPct", $"{nextOilPct:F1}%"), new("subsystem", "DRIVETRAIN_GEARBOX")])));
            }
            else
            {
                nextHealthPct = Math.Min(nextHealthPct, 12.0);
                double seizureVib = Math.Max(tel.GearboxVibrationMmS, 9.4);
                events.Add(new EventEnvelope(
                    EventId: $"gear-501-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "TURBINE_CATASTROPHIC_FAILURE",
                    Severity: AlarmSeverity.EMERGENCY,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "GEAR-501",
                    Summary: $"Drivetrain CMS vibration limit exceeded ({seizureVib:F1} mm/s; critical limit >= 8.0 mm/s). Breaker automatically opened to isolate unit. Drivetrain fault interlock engaged; remote restart disabled.",
                    Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).CmsVib, TurbineControllerIds.For(turbine.TurbineId).IoDrvt, turbineArchetype: turbine.Archetype, readingDisplay: $"{seizureVib:F1} mm/s (crit >= 8.0)", extra: [new("gearboxOilPct", $"{nextOilPct:F1}%"), new("subsystem", "DRIVETRAIN_GEARBOX")])));
            }
        }

        // Compute live component telemetry & per-component wear progression.
        bool isDirectDrive = turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        bool aerodynamicallyStalled = actualYawErrorDeg >= 85.0 || scaledAeroMw <= 0.01;
        double rotorRpm;
        if (nextCatastrophic || thermalTripOccurred)
        {
            rotorRpm = 0.0;
        }
        else if (aerodynamicallyStalled)
        {
            double coastDecelPerTick = Math.Max(1.8, ratedRpm / Math.Max(1.5, nominalSpinDownTicks));
            rotorRpm = tel.RotorRpm <= coastDecelPerTick + 0.1
                ? 0.0
                : Math.Round(tel.RotorRpm - coastDecelPerTick, 2);
        }
        else
        {
            double rpmYawScale = Math.Sqrt(aeroYawCos);
            rotorRpm = Math.Round((isDirectDrive ? 5.2 + (loadRatio * 6.0) : 7.5 + (loadRatio * 7.8)) * rpmYawScale, 2);
        }
        double basePitch = wind.EffectiveWindSpeedMps > 11.5
            ? Math.Clamp((wind.EffectiveWindSpeedMps - 11.0) * 1.9, 2.0, 26.0)
            : 1.5 + (1.0 - derateFactor) * 14.0;
        double pitchDeg = nextCatastrophic ? 88.0 : Math.Round(Math.Clamp(basePitch + algoPitchBiasDeg + hwrtPitchExtraDeg, 0.0, 72.0), 1);
        double genRpm = (nextCatastrophic || thermalTripOccurred || aerodynamicallyStalled || rotorRpm <= 0.01)
            ? 0.0
            : Math.Round(isDirectDrive ? rotorRpm : rotorRpm * 104.5, 0);

        double oilTempPenalty = nextFire ? 130.0 : (nextCatastrophic ? 78.0 : (nextOilPct <= CriticalGearOilThresholdPct ? 30.0 : (nextOilPct <= LowGearOilThresholdPct ? 11.0 : 0.0)));
        double gearOilTempC = Math.Round(Math.Max(weather.AmbientTempC + 4.0, weather.AmbientTempC + 26.0 + (loadRatio * 20.0) + oilTempPenalty + (boostThermalPenaltyC * 0.85) + multiLoopEval.GearboxOilTempOffsetC), 1);
        double gearOilBar = nextCatastrophic ? 0.1 : Math.Round(nextOilPct <= CriticalGearOilThresholdPct ? 1.05 : (nextOilPct <= LowGearOilThresholdPct ? 2.15 : 3.25), 2);
        // BL-073: Predictive Drivetrain CMS — Leading-indicator ferrous micro-pitting progression
        // OilDebrisPpm climbs days ahead of CMS vibration spikes (stage 0..45 -> debris advisory GEAR-205 >= 65 ppm; stage > 45 -> spalling drives VIB-201 >= 2.8 mm/s)
        double pittingStressRate = isDirectDrive ? 0.0
            : ((boostExcessRatio > 0.0 ? 0.024 * (1.0 + boostExcessRatio * 10.0) : 0.0)
               + (nextOilPct <= 40.0 ? 0.018 : 0.0)
               + (gearOilTempC >= 70.0 ? 0.012 : 0.0)
               + (loadRatio >= 0.85 ? 0.0022 * wearMult : 0.0));
        double nextMicroPitting = isDirectDrive
            ? 0.0
            : Math.Round(Math.Clamp(internalState.BearingMicroPittingStage + (pittingStressRate * stepMinutes), 0.0, 100.0), 3);
        internalState = internalState with { BearingMicroPittingStage = nextMicroPitting };
        double spallingVibExtra = nextMicroPitting > 45.0
            ? (nextMicroPitting - 45.0) * 0.068
            : (nextMicroPitting * 0.006);
        double spallingWearExtra = nextMicroPitting > 45.0
            ? (nextMicroPitting - 45.0) * 0.0012 * stepMinutes
            : 0.0;

        double gearVibMmS = nextCatastrophic ? 9.8 : Math.Round(1.0 + (loadRatio * 0.7) + (nextIcePct * 0.065) + spallingVibExtra + (nextOilPct <= CriticalGearOilThresholdPct ? 4.8 : (nextOilPct <= LowGearOilThresholdPct ? 1.8 : 0.0)), 2);

        // BL-114: 5 Hidden Bearing Assemblies + observable sensor clues + Stage-2 overridable trip
        var bearingEval = EvaluateBearingWearAndEscalationStep(
            turbine,
            ref internalState,
            modelCaps,
            loadRatio,
            wind.LocalTurbulenceRatio,
            gearOilTempC,
            nextOilPct,
            nextStatorTempC,
            nextIcePct,
            Math.Max(1, weather.DayNumber),
            stepMinutes,
            rng,
            tick,
            events);
        if (!nextCatastrophic)
        {
            gearVibMmS = Math.Round(gearVibMmS + bearingEval.VibrationExtraMmS, 2);
        }
        bool bearingTrippedNow = bearingEval.Stage2TripTriggered;
        if (bearingTrippedNow)
        {
            opState = TurbineOperationalState.FAULT_TRIP;
            finalPowerMw = 0.0;
        }

        double rainErosionBoost = weather.PrecipitationMmph >= 1.0 ? 1.6 : 1.0;
        double lepProtectionScale = turbine.HasRetrofit("PROBLADE_LEP")
            ? 0.45
            : (turbine.LepCoatingActive ? 0.55 : 1.0);
        double nextLeadingEdgeErosion = Math.Clamp(tel.LeadingEdgeErosionPct + (0.0014 * stepMinutes * exposureWearFactor * highWindFactor * rainErosionBoost * lepProtectionScale * lidarWearDamping), 0.0, 100.0);
        double nextGearWear = nextCatastrophic ? 100.0 : Math.Clamp(tel.GearboxWearPct + (0.0018 * stepMinutes * wearMult * lidarWearDamping) + spallingWearExtra, 0.0, 100.0);
        double nextOilDebrisPpm = Math.Round(8.0 + (nextGearWear * 0.95) + (oilTempPenalty * 0.5) + (nextMicroPitting * 1.85), 1);
        double nextLubeFilterDpBar = Math.Round(0.35 + (nextGearWear * 0.018) + (nextMicroPitting * 0.014), 2);

        if ((modelCaps.HasOilDebrisMonitor || turbine.HasRetrofit("OIL_DEBRIS_CMS")) && tel.OilDebrisPpm < 65.0 && nextOilDebrisPpm >= 65.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"gear-205-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "GEARBOX_OIL_DEBRIS_ADVISORY",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "GEAR-205",
                Summary: $"Gearbox oil ferrous wear debris at {nextOilDebrisPpm:F1} ppm (warning threshold >= 65.0 ppm).",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).OilDebris, TurbineControllerIds.For(turbine.TurbineId).IoDrvt, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextOilDebrisPpm:F1} ppm (warn >= 65.0)")));
        }

        if (nextMicroPitting > 45.0
            && tel.GearboxVibrationMmS < TurbineSensorDescriptors.DrivetrainVibWarningMmS
            && gearVibMmS >= TurbineSensorDescriptors.DrivetrainVibWarningMmS
            && !nextCatastrophic)
        {
            events.Add(new EventEnvelope(
                EventId: $"vib-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "DRIVETRAIN_VIBRATION_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "VIB-201",
                Summary: $"{turbine.TurbineId}: Drivetrain CMS vibration elevated to {gearVibMmS:F2} mm/s (threshold >= 2.80 mm/s).",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).CmsVib, TurbineControllerIds.For(turbine.TurbineId).IoDrvt, turbineArchetype: turbine.Archetype)));
        }
        double sealWearScale = turbine.HasRetrofit("NACELLE_WEATHER_SEALS") ? 0.60 : 1.0;
        double nextGenWear = Math.Clamp(tel.GeneratorWearPct + (0.0010 * stepMinutes * exposureWearFactor * sealWearScale * (0.6 + 0.4 * loadRatio)), 0.0, 100.0);
        double nextBrakeWear = Math.Clamp(tel.BrakePadWearPct + (nextCatastrophic ? 18.0 : 0.0004 * stepMinutes * highWindFactor), 0.0, 100.0);
        double nextYawWear = Math.Clamp(tel.YawWearPct + (0.0008 * stepMinutes * exposureWearFactor * sealWearScale), 0.0, 100.0);
        double nextConvWear = Math.Clamp(tel.ConverterWearPct + (0.0009 * stepMinutes * (0.5 + 0.5 * loadRatio)), 0.0, 100.0);

        double acousticNoiseDba = ComputeAcousticNoiseDba(
            rotorRpm,
            wind.EffectiveWindSpeedMps,
            nextLeadingEdgeErosion,
            gearVibMmS,
            turbine.PitchAlgorithm,
            isDirectDrive);
        if (turbine.HasRetrofit("SERRATED_BLADES"))
        {
            acousticNoiseDba = Math.Round(Math.Max(32.0, acousticNoiseDba - 5.2), 1);
        }
        if (nightLowNoiseActive)
        {
            acousticNoiseDba = Math.Round(Math.Max(32.0, acousticNoiseDba - 8.0), 1);
        }

        // BL-075: Onshore nighttime residential acoustic permit monitoring (> 100.0 dBA emits NOISE-201 & erodes sentiment)
        if (isNightWindow
            && weather.SiteAccessMode == SiteAccessMode.ONSHORE
            && finalPowerMw > 0.1
            && acousticNoiseDba > 100.0
            && tel.AcousticNoiseDba <= 100.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"noise-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "NIGHTTIME_ACOUSTIC_BREACH",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "NOISE-201",
                Summary: $"{turbine.TurbineId}: Nighttime onshore acoustic emission ({acousticNoiseDba:F1} dBA) exceeded 100.0 dBA residential permit. Enable Night Low-Noise mode or install Serrated Blades retrofit.",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).RotorAcoust, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype)));
        }
        double nextBrakeWearRounded = Math.Round(Math.Clamp(nextBrakeWear + (turbine.YawBrakeDragActive ? 0.12 * stepMinutes : 0.0), 0.0, 100.0), 2);
        double yawDragHeatC = turbine.YawBrakeDragActive ? Math.Min(32.0, 14.0 + (tel.YawWearPct * 0.45)) : 0.0;
        double nextNacelleTempC = Math.Round(weather.AmbientTempC + 9.0 + yawDragHeatC + (nextFire ? 95.0 : 0.0), 1);
        double desiredYawDeg = NormalizeCompassDeg(weather.WindDirectionDeg + turbine.WakeSteeringOffsetDeg);
        bool canTrackRunningYaw = !nextCatastrophic
            && !thermalTripOccurred
            && CanActivelyTrackYaw(turbine, modelCaps, auxBusSource, plantEmergencyActive, anySubsystemFaulted);
        var yawStep = StepYawTracking(
            tel.YawAngleDeg,
            desiredYawDeg,
            weather.WindDirectionDeg,
            tel.CableTwistTurns,
            RunningYawDeadbandDeg,
            stepMinutes,
            canTrackRunningYaw);
        double nextCableTwist = yawStep.NextCableTwistTurns;
        double prevAbsTwist = Math.Abs(tel.CableTwistTurns);
        double nextAbsTwist = Math.Abs(nextCableTwist);

        // BL-030 / BL-125 / BL-135 Wave 3C: Automatic PLC cable untwist at >= 2.8 turns (or YAW-301 hang fault if yaw twist encoder hardware is faulted).
        // Initiates staged aerodynamic pitch-to-feather spin-down -> breaker open -> park -> YAW_UNTWISTING.
        bool nextYawUntwistAfterSpinDown = turbine.YawUntwistAfterSpinDown;
        bool autoTwistHang = turbine.YawTwistHangFault;
        var nextTransitionPhase = turbine.TransitionPhase;
        int nextTransitionTicks = turbine.TransitionTicksRemaining;
        int nextTransitionTotal = turbine.TransitionTotalTicks;
        bool nextSpinDownEmerg = turbine.SpinDownEmergencyBraking;
        if (nextAbsTwist >= 2.8 && !turbine.IsYawUntwistSequenceActive && !nextCatastrophic)
        {
            bool yawEncFaulted = turbine.Sensors is not null && turbine.Sensors.Any(static s =>
                s.HardwareFaultActive && s.SensorId.EndsWith("-YAW-TWIST", StringComparison.OrdinalIgnoreCase));
            if (yawEncFaulted)
            {
                autoTwistHang = true;
                opState = TurbineOperationalState.FAULT_TRIP;
                finalPowerMw = 0.0;
            }
            else
            {
                int autoUntwistTicks = TurbineUnitState.ComputeYawUntwistDurationTicks(
                    nextCableTwist,
                    yawStep.NextYawAngleDeg,
                    weather.WindDirectionDeg);
                bool needsSpinDown = turbine.BreakerClosed || finalPowerMw > 0.01 || tel.RotorRpm > 0.1;
                if (needsSpinDown)
                {
                    var (pitchTicks, _) = ComputeSpinDownStageTicks(turbine, wind.EffectiveWindSpeedMps, nominalSpinDownTicks, isEmergencyBraking: false);
                    nextTransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH;
                    nextTransitionTicks = pitchTicks;
                    nextTransitionTotal = pitchTicks;
                    nextSpinDownEmerg = false;
                    nextYawUntwistAfterSpinDown = true;
                    opState = TurbineOperationalState.PITCH_TO_FEATHER;
                }
                else
                {
                    nextTransitionPhase = TurbineTransitionPhase.YAW_UNTWISTING;
                    nextTransitionTicks = autoUntwistTicks;
                    nextTransitionTotal = autoUntwistTicks;
                    nextYawUntwistAfterSpinDown = false;
                    opState = TurbineOperationalState.YAW_CABLE_UNTWIST;
                    finalPowerMw = 0.0;
                }
                events.Add(new EventEnvelope(
                    EventId: $"yaw-auto-untwist-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "YAW_CABLE_UNTWIST_STARTED",
                    Severity: AlarmSeverity.INFO,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "YAW-103",
                    Summary: needsSpinDown
                        ? $"{turbine.TurbineId}: Automatic staged spin-down and down-tower cable untwist initiated at {nextCableTwist:+0.00;-0.00} turns (~{autoUntwistTicks} min unwind)."
                        : $"{turbine.TurbineId}: Automatic down-tower cable untwist initiated at {nextCableTwist:+0.00;-0.00} turns (~{autoUntwistTicks} min).",
                    Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).YawTwist, TurbineControllerIds.For(turbine.TurbineId).PlcYawn, turbineArchetype: turbine.Archetype)));
            }
        }

        // Authentic OEM threshold-crossing alerts tied 1:1 to their physical sensors & tracked PLC/I/O modules.
        if ((prevAbsTwist < TurbineSensorDescriptors.YawTwistWarningTurns || tick == 1)
            && nextAbsTwist >= TurbineSensorDescriptors.YawTwistWarningTurns
            && nextAbsTwist < TurbineSensorDescriptors.YawTwistCriticalTurns
            && !turbine.IsYawUntwistSequenceActive
            && nextTransitionPhase != TurbineTransitionPhase.YAW_UNTWISTING
            && !nextYawUntwistAfterSpinDown)
        {
            events.Add(new EventEnvelope(
                EventId: $"yaw-202-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "YAW_CABLE_TWIST_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "YAW-202",
                Summary: $"{turbine.TurbineId}: Yaw cable twist reached {nextCableTwist:+0.00;-0.00;0.00} turns (limit: ±3.0 turns).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Yaw Cable Twist Counter ({turbine.TurbineId})",
                    ["sensorId"] = TurbineSensorIds.For(turbine.TurbineId).YawTwist,
                    ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).PlcYawn
                }));
        }

        if (prevAbsTwist < TurbineSensorDescriptors.YawTwistCriticalTurns
            && nextAbsTwist >= TurbineSensorDescriptors.YawTwistCriticalTurns)
        {
            events.Add(new EventEnvelope(
                EventId: $"yaw-401-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "YAW_MAX_CABLE_TWIST_LIMIT",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "YAW-401",
                Summary: $"Yaw cable twist limit reached ({nextCableTwist:+0.00;-0.00;0.00} turns; critical limit >= 3.00 turns). Automated rotor park and cable untwist cycle in progress.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Yaw Cable Twist Counter ({turbine.TurbineId})",
                    ["sensorId"] = TurbineSensorIds.For(turbine.TurbineId).YawTwist,
                    ["readingDisplay"] = $"{nextCableTwist:+0.00;-0.00;0.00} turns (crit >= 3.00)",
                    ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).PlcYawn
                }));
        }
        if (tel.BrakePadWearPct < TurbineSensorDescriptors.BrakePadWearWarningPct
            && nextBrakeWearRounded >= TurbineSensorDescriptors.BrakePadWearWarningPct)
        {
            events.Add(new EventEnvelope(
                EventId: $"brake-202-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "BRAKE_PAD_WEAR_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "BRAKE-202",
                Summary: $"{turbine.TurbineId}: Holding brake pad wear reached {nextBrakeWearRounded:F1}% (limit: 65.0%).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Mechanical Brake Pad Wear Sensor ({turbine.TurbineId})",
                    ["sensorId"] = TurbineSensorIds.For(turbine.TurbineId).BrkWear,
                    ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).IoBrak
                }));
        }

        if (tel.NacelleAmbientTempC < TurbineSensorDescriptors.NacelleAmbientTempWarningC
            && nextNacelleTempC >= TurbineSensorDescriptors.NacelleAmbientTempWarningC
            && !nextFire)
        {
            events.Add(new EventEnvelope(
                EventId: $"yaw-201-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "NACELLE_THERMAL_LOAD_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "YAW-201",
                Summary: $"{turbine.TurbineId}: Nacelle ambient temperature exceeded threshold ({nextNacelleTempC:F1} °C, limit: 45.0 °C).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Nacelle Environmental Thermal Probe ({turbine.TurbineId})",
                    ["sensorId"] = TurbineSensorIds.For(turbine.TurbineId).NacEnv,
                    ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).IoNenv
                }));
        }

        // BL-031: Pitch hydraulic / backup accumulator degradation under high cycling or seal seepage
        double prevPitchReserve = tel.PitchReservePct > 0.0 ? tel.PitchReservePct : 98.0;
        double pitchCyclicDecayPerMin = internalState.PitchSealSeepageRate
            + (turbine.PitchAlgorithm == PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT ? 0.0025 : 0.0)
            + (wind.LocalTurbulenceRatio >= 0.25 ? 0.0020 : 0.0);
        double nextPitchReserve = Math.Round(Math.Clamp(prevPitchReserve - (pitchCyclicDecayPerMin * stepMinutes), 15.0, 100.0), 2);
        double nextBladePitchDelta = Math.Round(Math.Clamp(
            Math.Max(tel.BladePitchDeltaDeg, 0.15 + (wind.LocalTurbulenceRatio * 0.45)) + (internalState.PitchSealSeepageRate * 0.15 * stepMinutes),
            0.15,
            10.0), 2);
        // Hybrid Option A sensors / Option B mechanical coupling: blade pitch imbalance feeds into drivetrain/tower vibration & root strain.
        double pitchImbalanceExcess = Math.Max(0.0, nextBladePitchDelta - 0.6);
        if (!nextCatastrophic && pitchImbalanceExcess > 0.0)
        {
            gearVibMmS = Math.Round(gearVibMmS + (pitchImbalanceExcess * 0.45), 2);
        }
        bool nextPitchLockout = turbine.PitchLockoutActive;

        if (prevPitchReserve > 75.0 && nextPitchReserve <= 75.0)
        {
            events.Add(new EventEnvelope(
                EventId: $"pitch-201-wear-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_PITCH_RESERVE_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "PITCH-201",
                Summary: $"Pitch backup accumulator reserve at {nextPitchReserve:F1} % (warning threshold <= 75.0 %).",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).PitchResv, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextPitchReserve:F1}% (warn <= 75.0%)")));
        }
        else if (prevPitchReserve > 50.0 && nextPitchReserve <= 50.0)
        {
            nextPitchLockout = true;
            opState = TurbineOperationalState.FAULT_TRIP;
            finalPowerMw = 0.0;
            events.Add(new EventEnvelope(
                EventId: $"pitch-401-wear-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_PITCH_LOCKOUT_CRITICAL",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "PITCH-401",
                Summary: $"Pitch safety limit reached (reserve {nextPitchReserve:F1} %; critical limit <= 50.0 %). Pitch protection interlock engaged; remote restart disabled.",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).PitchResv, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextPitchReserve:F1}% (crit <= 50.0%)")));
        }
        else if (tel.BladePitchDeltaDeg < 3.0 && nextBladePitchDelta >= 3.0)
        {
            nextPitchLockout = true;
            opState = TurbineOperationalState.FAULT_TRIP;
            finalPowerMw = 0.0;
            events.Add(new EventEnvelope(
                EventId: $"pitch-402-asym-{turbine.TurbineId}-t{tick}",
                Tick: tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: turbine.TurbineId,
                EventType: "TURBINE_PITCH_ASYMMETRY_LOCKOUT",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "PITCH-402",
                Summary: $"Blade pitch asymmetry limit reached ({nextBladePitchDelta:F2} deg; critical limit >= 3.00 deg). Pitch protection interlock engaged; remote restart disabled.",
                Metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).PitchAsym, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextBladePitchDelta:F2} deg (crit >= 3.00)")));
        }

        double nextReactiveMvar = nextCatastrophic || thermalTripOccurred
            ? 0.0
            : ComputeReactivePowerMvar(turbine, modelCaps, poiReactiveTargetMvar, fleetUnitCount, utilityBlackoutActive, isSpinningOnline: finalPowerMw > 0.01);
        double statcomConvThermalC = Math.Abs(nextReactiveMvar) * 2.4;
        double nextConvTempWithQ = Math.Round(nextConvTempC + statcomConvThermalC, 1);

        double nextHubAzimuthDeg = rotorRpm > 0.05
            ? Math.Round(NormalizeCompassDeg(tel.RotorHubAzimuthDeg + (rotorRpm * 6.0 * stepMinutes * 0.37)), 1)
            : NormalizeCompassDeg(tel.RotorHubAzimuthDeg);

        var nextTel = tel with
        {
            RotorRpm = rotorRpm,
            RotorHubAzimuthDeg = nextHubAzimuthDeg,
            PitchAngleDeg = pitchDeg,
            LidarPreviewWindSpeedMps = lidarPreviewWindMps,
            LocalTurbulenceIntensityPct = localTiPct,
            AnemometerQuality = anemometerQuality,
            LeadingEdgeErosionPct = Math.Round(nextLeadingEdgeErosion, 2),
            GearboxOilLevelPct = Math.Round(nextOilPct, 3),
            GearboxOilTempC = gearOilTempC,
            GearboxOilPressureBar = gearOilBar,
            GearboxVibrationMmS = gearVibMmS,
            GearboxWearPct = Math.Round(nextGearWear, 2),
            GeneratorRpm = genRpm,
            StatorWindingTempC = nextStatorTempC,
            MainBearingTempC = Math.Round(weather.AmbientTempC + 22.0 + (loadRatio * 18.0) + (oilTempPenalty * 0.35) + bearingEval.MainBearingTempExtraC, 1),
            CoolingFlowPct = multiLoopEval.GeneratorCoolingFlowPct,
            GearboxOilCoolerFlowPct = multiLoopEval.GearboxOilCoolerFlowPct,
            GearboxCoolerFanRunning = multiLoopEval.GearboxCoolerFanRunning,
            ConverterGlycolPressureBar = multiLoopEval.ConverterGlycolPressureBar,
            ConverterPumpRunning = multiLoopEval.ConverterPumpRunning,
            CoolerTopDeltaTC = multiLoopEval.CoolerTopDeltaTC,
            GeneratorWearPct = Math.Round(Math.Clamp(nextGenWear + (thermalTripOccurred ? 1.5 : 0.0), 0.0, 100.0), 2),
            HoldingBrakeEngaged = nextCatastrophic || thermalTripOccurred,
            BrakePadWearPct = nextBrakeWearRounded,
            BrakeDiscTempC = Math.Round(weather.AmbientTempC + (nextCatastrophic ? 95.0 : 16.0), 1),
            YawAngleDeg = yawStep.NextYawAngleDeg,
            YawErrorDeg = yawStep.NextYawErrorDeg,
            CableTwistTurns = nextCableTwist,
            TowerVibrationMmS = Math.Round(0.55 + (loadRatio * 0.45) + (wind.LocalTurbulenceRatio * 2.4) + (nextIcePct * 0.045) + hwrtTowerVibExtra + (pitchImbalanceExcess * 0.35), 2),
            YawWearPct = Math.Round(nextYawWear, 2),
            SmokeDetected = nextSmoke,
            ConverterTempC = nextConvTempWithQ,
            TransformerTempC = Math.Round(weather.AmbientTempC + 28.0 + (loadRatio * 24.0) + (nextFoulingPct * 0.25), 1),
            ConverterWearPct = Math.Round(Math.Clamp(nextConvWear + (thermalTripOccurred ? 1.5 : 0.0), 0.0, 100.0), 2),
            NacelleAmbientTempC = Math.Round(nextNacelleTempC + (smokeRecircActive ? 4.5 : 0.0), 1),
            NacelleHumidityPct = Math.Round(weather.PrecipitationMmph >= 1.0 ? (turbine.HasRetrofit("NACELLE_WEATHER_SEALS") ? 52.0 : 74.0) : 46.0, 1),
            HeatersActive = bladeHeatersEngaged,
            AcousticNoiseDba = acousticNoiseDba,
            DcLinkVoltageV = Math.Round(nextCatastrophic || thermalTripOccurred ? 0.0 : 1095.0 + (loadRatio * 52.0), 1),
            GridSyncDeltaHz = Math.Round(nextCatastrophic || thermalTripOccurred ? 0.0 : 0.01 + (wind.LocalTurbulenceRatio * 0.08), 3),
            PowerFactor = Math.Round(nextCatastrophic || thermalTripOccurred ? 0.0 : Math.Clamp(0.995 - (loadRatio * 0.012), 0.95, 1.0), 3),
            ConverterCoolantTempC = Math.Round(weather.AmbientTempC + 19.0 + (loadRatio * 20.0) + (foulingThermalPenaltyC * 0.85), 1),
            StatorPhaseDeltaC = Math.Round(1.8 + (nextGenWear * 0.06) + (loadRatio * 1.4), 1),
            GenBearingDeTempC = Math.Round(weather.AmbientTempC + 24.0 + (loadRatio * 21.0) + (nextGenWear * 0.14) + bearingEval.GenBearingTempExtraC, 1),
            GenBearingNdeTempC = Math.Round(weather.AmbientTempC + 20.0 + (loadRatio * 17.0) + (nextGenWear * 0.10) + (bearingEval.GenBearingTempExtraC * 0.8), 1),
            OilDebrisPpm = nextOilDebrisPpm,
            LubeFilterDeltaPBar = nextLubeFilterDpBar,
            BladePitchDeltaDeg = nextBladePitchDelta,
            PitchReservePct = nextPitchReserve,
            BladeRootStrainUe = Math.Round(240.0 + (loadRatio * 640.0) + (nextIcePct * 11.5) + (nextLeadingEdgeErosion * 4.2) + (internalState.SubsurfaceDelaminationLatent ? 420.0 : 0.0) + (wind.LocalTurbulenceRatio * 220.0) + (pitchImbalanceExcess * 95.0), 0),
            LightningStrikeCount = tel.LightningStrikeCount,
            IntakeFilterDeltaPPa = nextIntakeDpPa
        };

        return turbine with
        {
            OperationalState = opState,
            TransitionPhase = nextTransitionPhase,
            TransitionTicksRemaining = nextTransitionTicks,
            TransitionTotalTicks = nextTransitionTotal,
            SpinDownEmergencyBraking = nextSpinDownEmerg,
            ActivePowerMw = Math.Round(finalPowerMw, 3),
            ReactivePowerMvar = nextReactiveMvar,
            BreakerClosed = !nextCatastrophic && !nextPitchLockout && !thermalTripOccurred && !bearingTrippedNow && turbine.BreakerClosed,
            PlcHeartbeatOk = turbine.PlcHeartbeatOk,
            OverallHealthPct = Math.Round(nextHealthPct, 2),
            WearRateMultiplier = Math.Round(wearMult, 2),
            WindExposureTier = exposureTier,
            CatastrophicFailure = nextCatastrophic,
            NacelleFireActive = nextFire,
            PitchLockoutActive = nextPitchLockout,
            BearingOverridableTripActive = turbine.BearingOverridableTripActive || bearingTrippedNow,
            YawUntwistAfterSpinDown = !nextCatastrophic && !nextPitchLockout && !thermalTripOccurred && !autoTwistHang && nextYawUntwistAfterSpinDown,
            YawUntwistRealigning = false,
            YawTwistHangFault = autoTwistHang,
            IntakeFilterFoulingPct = nextFoulingPct,
            ThermalDerateActive = nextThermalDerate,
            AmbientThermalDeratePct = ambientThermalDeratePct,
            HvacDrawMw = hvacEval.DrawMw,
            HvacRuntimeHours = hvacEval.RuntimeHours,
            HvacHoursSinceLastService = hvacEval.HoursSinceLastService,
            HvacCoolingFaulted = hvacEval.CoolingFaulted,
            CoolingBoostDrawMw = multiLoopEval.BoostDrawMw,
            ConverterCoolantLowFault = multiLoopEval.ConverterCoolantLowFault,
            BladeHeaterDrawMw = heaterDrawMw,
            BladeHeaterRuntimeHours = heaterEval.RuntimeHours,
            BladeHeaterHoursSinceService = heaterEval.HoursSinceService,
            BladeHeaterFaulted = heaterEval.Faulted,
            BladeIceAccumulationPct = nextIcePct,
            BoostAutoBackoffActive = boostBackedOff,
            HighWindCutOutLatched = nextHighWindLatched,
            HwrtActive = hwrtActiveNow,
            Telemetry = nextTel,
            Sensors = UpdateAnemometerQualityFlag(unitSensors, turbine.TurbineId, anemometerQuality)
        };
    }

    private static IReadOnlyList<SensorHealthRecord>? UpdateAnemometerQualityFlag(
        IReadOnlyList<SensorHealthRecord>? sensors,
        string turbineId,
        SensorQualityFlag quality)
    {
        if (sensors is null)
        {
            return null;
        }

        string anemId = TurbineSensorIds.For(turbineId).NacAnem;
        for (int i = 0; i < sensors.Count; i++)
        {
            var rec = sensors[i];
            if (!string.Equals(rec.SensorId, anemId, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }
            if (rec.QualityFlag == quality)
            {
                return sensors;
            }

            var copy = new SensorHealthRecord[sensors.Count];
            for (int j = 0; j < sensors.Count; j++)
            {
                copy[j] = j == i ? rec with { QualityFlag = quality } : sensors[j];
            }
            return copy;
        }

        return sensors;
    }
}
