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
                events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbRotorIndexCompleted(
                    eventId: $"rotor-idx-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    azimuthDeg: targetAz,
                    metadata: OtMetadata.ForController(TurbineControllerIds.For(turbine.TurbineId).IoBrak, turbineArchetype: turbine.Archetype)));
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
            events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbPitchExerciseCompleted(
                eventId: $"pitch-ex-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                asymmetryDeg: nextExDelta,
                reservePct: tel.PitchReservePct,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).PitchAsym, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype)));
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
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbEstopLockoutCleared(
                    eventId: $"estop-armed-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    metadata: new Dictionary<string, string>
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
            var lotoMeta = new Dictionary<string, string>
            {
                ["commandSource"] = engaging ? "ENGAGE_LOTO" : "REMOVE_LOTO",
                ["isLoto"] = "true",
                ["sensorId"] = TurbineSensorIds.For(turbine.TurbineId).LotoSw,
                ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                ["sensorSource"] = engaging ? "CMD: ENGAGE_LOTO" : "CMD: REMOVE_LOTO"
            };
            events.Add(engaging
                ? ScadaEventEmitter.Turbine.EmitNtcTurbLotoEngaged(
                    eventId: $"loto-engaged-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    metadata: lotoMeta)
                : ScadaEventEmitter.Turbine.EmitNtcTurbLotoRemoved(
                    eventId: $"loto-removed-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    metadata: lotoMeta));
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
                string convPlcId = TurbineControllerIds.For(turbine.TurbineId).PlcConv;
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbPlcRebootCompleted(
                    eventId: $"plc-reboot-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    controllerModuleId: convPlcId,
                    metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = convPlcId,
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
                var rebootCleared = turbine with
                {
                    LockoutReasons = TurbineLockoutPolicy.ClearPlcRebootResettableTrips(turbine.LockoutReasons),
                    PlcHeartbeatOk = true,
                    ControllerStates = updatedControllers.Count > 0 ? updatedControllers : turbine.ControllerStates,
                    TransitionPhase = TurbineTransitionPhase.STARTING_GRID_SYNC,
                    // Keep TransitionTotalTicks = 0 so STARTING_GRID_SYNC knows this resume came from PLC reboot and emits TUR-105.
                    TransitionTotalTicks = 0,
                    OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                    ActivePowerMw = 0.0,
                    WindExposureTier = exposureTier,
                    Telemetry = tel with
                    {
                        HoldingBrakeEngaged = false,
                        YawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg),
                        YawErrorDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg)
                    }
                };
                var (rbRelEst, rbSyncEst) = TurbineRotorDynamics.EstimateSpinUpTicks(
                    rebootCleared,
                    models,
                    wind.EffectiveWindSpeedMps,
                    weather.AirDensityKgM3,
                    stepMinutes: stepMinutes,
                    ambientTempC: weather.AmbientTempC,
                    pitchBearingWearPct: internalState.PitchBearingWearPct);
                return rebootCleared with
                {
                    TransitionTicksRemaining = Math.Max(1, rbRelEst + rbSyncEst)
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

        // Execute realistic staged physical spin-down & park sequence driven by TurbineRotorDynamics (BL-182).
        if (!hasCatastrophicOrEmergencyLock && turbine.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_PITCH)
        {
            TurbineModelPreset? spModel = null;
            if (models is not null) models.TryGetValue(turbine.ModelId, out spModel);
            var spRp = TurbineRotorDynamics.ResolvePhysics(spModel, turbine.RotorDiameterM, turbine.RatedPowerMw, turbine.Archetype);

            // Fast-path: already parked & feathered (0 RPM, >= 85 deg) -> latch holding brake & complete in 1 tick.
            if (tel.RotorRpm <= 0.15 && tel.PitchAngleDeg >= 85.0)
            {
                bool enteringYawUntwistFast = turbine.YawUntwistAfterSpinDown && !hasNonCatastrophicTrip;
                int untwistFastTicks = enteringYawUntwistFast
                    ? TurbineUnitState.ComputeYawUntwistDurationTicks(tel.CableTwistTurns, tel.YawAngleDeg, weather.WindDirectionDeg)
                    : 0;
                events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbParkCompleted(
                    eventId: $"park-done-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId));
                return turbine with
                {
                    TransitionPhase = enteringYawUntwistFast ? TurbineTransitionPhase.YAW_UNTWISTING : TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = untwistFastTicks,
                    TransitionTotalTicks = untwistFastTicks,
                    SpinDownEmergencyBraking = false,
                    YawUntwistAfterSpinDown = false,
                    YawUntwistRealigning = false,
                    ParkedByOperator = true,
                    BreakerClosed = false,
                    OperationalState = enteringYawUntwistFast
                        ? TurbineOperationalState.YAW_CABLE_UNTWIST
                        : (hasNonCatastrophicTrip ? TurbineOperationalState.FAULT_TRIP : TurbineOperationalState.PITCH_TO_FEATHER),
                    ActivePowerMw = 0.0,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false, stepMinutes: stepMinutes)
                };
            }

            bool isEmerg = turbine.SpinDownEmergencyBraking;
            var spStep = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                Preset: spModel,
                Archetype: turbine.Archetype,
                RotorDiameterM: turbine.RotorDiameterM,
                RatedPowerMw: turbine.RatedPowerMw,
                CurrentRpm: tel.RotorRpm,
                CurrentPitchDeg: tel.PitchAngleDeg,
                CurrentBrakeDiscTempC: tel.BrakeDiscTempC,
                CurrentBrakePadWearPct: tel.BrakePadWearPct,
                WindSpeedMps: wind.EffectiveWindSpeedMps,
                AirDensityKgM3: weather.AirDensityKgM3,
                AmbientTempC: weather.AmbientTempC,
                YawErrorDeg: tel.YawErrorDeg,
                BladeIcePct: turbine.BladeIceAccumulationPct,
                LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
                PitchReservePct: tel.PitchReservePct,
                PitchBearingWearPct: internalState.PitchBearingWearPct,
                DerateFactor: turbine.DerateCapPct / 100.0,
                AlgoPitchBiasDeg: 0.0,
                HwrtPitchExtraDeg: 0.0,
                BreakerClosed: !hasNonCatastrophicTrip && turbine.BreakerClosed,
                HoldingBrakeEngaged: isEmerg && tel.HoldingBrakeEngaged,
                Mode: isEmerg ? RotorOperatingMode.EmergencyStop : RotorOperatingMode.NormalSpinDown,
                StepMinutes: stepMinutes));

            double energyFrac = spStep.BrakeEnergyDissipatedMj / Math.Max(0.5, spRp.RatedKineticEnergyMj);
            double pitchRotorErosion = isEmerg && energyFrac > 0.02
                ? Math.Min(100.0, Math.Round(tel.LeadingEdgeErosionPct + (0.9 * energyFrac), 2))
                : tel.LeadingEdgeErosionPct;
            double pitchGearWear = isEmerg && !isDirectDriveUnit && energyFrac > 0.02
                ? Math.Min(100.0, Math.Round(tel.GearboxWearPct + (1.4 * energyFrac), 2))
                : tel.GearboxWearPct;
            double pitchHealth = isEmerg && energyFrac > 0.02
                ? Math.Max(15.0, Math.Round(turbine.OverallHealthPct - (0.4 * energyFrac), 2))
                : turbine.OverallHealthPct;

            if (spStep.ReachedStopped)
            {
                bool enteringYawUntwist = turbine.YawUntwistAfterSpinDown && !hasNonCatastrophicTrip;
                int untwistTicks = enteringYawUntwist
                    ? TurbineUnitState.ComputeYawUntwistDurationTicks(tel.CableTwistTurns, tel.YawAngleDeg, weather.WindDirectionDeg)
                    : 0;
                events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbParkCompleted(
                    eventId: $"park-done-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId));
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
                    OverallHealthPct = pitchHealth,
                    WindExposureTier = exposureTier,
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false, stepMinutes: stepMinutes) with
                    {
                        BrakePadWearPct = spStep.NextBrakePadWearPct,
                        BrakeDiscTempC = spStep.NextBrakeDiscTempC,
                        LeadingEdgeErosionPct = pitchRotorErosion,
                        GearboxWearPct = pitchGearWear
                    }
                };
            }

            var (remPitchEst, remBrakeEst) = TurbineRotorDynamics.EstimateSpinDownTicks(
                turbine with
                {
                    BreakerClosed = spStep.NextBreakerClosed,
                    Telemetry = tel with
                    {
                        RotorRpm = spStep.NextRpm,
                        PitchAngleDeg = spStep.NextPitchDeg,
                        BrakeDiscTempC = spStep.NextBrakeDiscTempC,
                        BrakePadWearPct = spStep.NextBrakePadWearPct,
                        HoldingBrakeEngaged = spStep.NextHoldingBrakeEngaged
                    }
                },
                models,
                wind.EffectiveWindSpeedMps,
                weather.AirDensityKgM3,
                isEmerg,
                stepMinutes: stepMinutes,
                ambientTempC: weather.AmbientTempC,
                pitchBearingWearPct: internalState.PitchBearingWearPct);

            TurbineTransitionPhase nextPhase;
            int nextRem;
            if (turbine.BreakerClosed && !spStep.NextBreakerClosed)
            {
                // Always emit an observable SPINNING_DOWN_BREAKER handoff stage when the MV breaker opens mid-park.
                nextPhase = TurbineTransitionPhase.SPINNING_DOWN_BREAKER;
                nextRem = 1;
            }
            else if (spStep.NextHoldingBrakeEngaged)
            {
                nextPhase = TurbineTransitionPhase.SPINNING_DOWN_BRAKE;
                nextRem = Math.Max(1, remBrakeEst);
            }
            else
            {
                nextPhase = TurbineTransitionPhase.SPINNING_DOWN_PITCH;
                nextRem = Math.Max(1, remPitchEst);
            }
            int nextTotal = Math.Max(turbine.TransitionTotalTicks, nextRem);

            var pitchCaps = spModel is not null
                ? spModel.EffectiveCapabilities.WithInstalledRetrofits(turbine.InstalledRetrofits)
                : TurbineModelCapabilities.DefaultFor(turbine.Archetype).WithInstalledRetrofits(turbine.InstalledRetrofits);
            var pitchYawTel = ApplyParkedYawTracking(
                tel with
                {
                    RotorRpm = spStep.NextRpm,
                    GeneratorRpm = spStep.NextGeneratorRpm,
                    PitchAngleDeg = spStep.NextPitchDeg,
                    HoldingBrakeEngaged = spStep.NextHoldingBrakeEngaged,
                    BrakePadWearPct = spStep.NextBrakePadWearPct,
                    BrakeDiscTempC = spStep.NextBrakeDiscTempC,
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
                BreakerClosed = spStep.NextBreakerClosed,
                OperationalState = hasNonCatastrophicTrip ? TurbineOperationalState.FAULT_TRIP : TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = spStep.NextActiveMw,
                OverallHealthPct = pitchHealth,
                WindExposureTier = exposureTier,
                Telemetry = pitchYawTel
            };
        }

        if (!hasCatastrophicOrEmergencyLock && turbine.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_BREAKER)
        {
            TurbineModelPreset? brkModel = null;
            if (models is not null) models.TryGetValue(turbine.ModelId, out brkModel);
            var brkRp = TurbineRotorDynamics.ResolvePhysics(brkModel, turbine.RotorDiameterM, turbine.RatedPowerMw, turbine.Archetype);
            var brkStep = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                Preset: brkModel,
                Archetype: turbine.Archetype,
                RotorDiameterM: turbine.RotorDiameterM,
                RatedPowerMw: turbine.RatedPowerMw,
                CurrentRpm: tel.RotorRpm,
                CurrentPitchDeg: tel.PitchAngleDeg,
                CurrentBrakeDiscTempC: tel.BrakeDiscTempC,
                CurrentBrakePadWearPct: tel.BrakePadWearPct,
                WindSpeedMps: wind.EffectiveWindSpeedMps,
                AirDensityKgM3: weather.AirDensityKgM3,
                AmbientTempC: weather.AmbientTempC,
                YawErrorDeg: tel.YawErrorDeg,
                BladeIcePct: turbine.BladeIceAccumulationPct,
                LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
                PitchReservePct: tel.PitchReservePct,
                PitchBearingWearPct: internalState.PitchBearingWearPct,
                DerateFactor: 0.0,
                AlgoPitchBiasDeg: 0.0,
                HwrtPitchExtraDeg: 0.0,
                BreakerClosed: false,
                HoldingBrakeEngaged: tel.HoldingBrakeEngaged || turbine.SpinDownEmergencyBraking,
                Mode: turbine.SpinDownEmergencyBraking ? RotorOperatingMode.EmergencyStop : RotorOperatingMode.NormalSpinDown,
                StepMinutes: stepMinutes));

            double brkEnergyFrac = brkStep.BrakeEnergyDissipatedMj / Math.Max(0.5, brkRp.RatedKineticEnergyMj);
            double brkRotorErosion = turbine.SpinDownEmergencyBraking && brkEnergyFrac > 0.02
                ? Math.Min(100.0, Math.Round(tel.LeadingEdgeErosionPct + (0.9 * brkEnergyFrac), 2))
                : tel.LeadingEdgeErosionPct;
            double brkGearWear = turbine.SpinDownEmergencyBraking && !isDirectDriveUnit && brkEnergyFrac > 0.02
                ? Math.Min(100.0, Math.Round(tel.GearboxWearPct + (1.4 * brkEnergyFrac), 2))
                : tel.GearboxWearPct;
            double brkHealth = turbine.SpinDownEmergencyBraking && brkEnergyFrac > 0.02
                ? Math.Max(15.0, Math.Round(turbine.OverallHealthPct - (0.4 * brkEnergyFrac), 2))
                : turbine.OverallHealthPct;

            var (_, estBrakeTicks) = TurbineRotorDynamics.EstimateSpinDownTicks(
                turbine with
                {
                    BreakerClosed = false,
                    Telemetry = tel with
                    {
                        RotorRpm = brkStep.NextRpm,
                        PitchAngleDeg = brkStep.NextPitchDeg,
                        BrakeDiscTempC = brkStep.NextBrakeDiscTempC,
                        BrakePadWearPct = brkStep.NextBrakePadWearPct,
                        HoldingBrakeEngaged = brkStep.NextHoldingBrakeEngaged
                    }
                },
                models, wind.EffectiveWindSpeedMps, weather.AirDensityKgM3, turbine.SpinDownEmergencyBraking, stepMinutes: stepMinutes, ambientTempC: weather.AmbientTempC, pitchBearingWearPct: internalState.PitchBearingWearPct);
            events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbBreakerOpenedPark(
                eventId: $"park-brk-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId));
            var brkCaps = brkModel is not null
                ? brkModel.EffectiveCapabilities.WithInstalledRetrofits(turbine.InstalledRetrofits)
                : TurbineModelCapabilities.DefaultFor(turbine.Archetype).WithInstalledRetrofits(turbine.InstalledRetrofits);
            var brkYawTel = ApplyParkedYawTracking(
                tel with
                {
                    RotorRpm = brkStep.NextRpm,
                    GeneratorRpm = brkStep.NextGeneratorRpm,
                    PitchAngleDeg = brkStep.NextPitchDeg,
                    BrakeDiscTempC = brkStep.NextBrakeDiscTempC,
                    BrakePadWearPct = brkStep.NextBrakePadWearPct,
                    HoldingBrakeEngaged = brkStep.NextHoldingBrakeEngaged,
                    LeadingEdgeErosionPct = brkRotorErosion,
                    GearboxWearPct = brkGearWear
                },
                turbine,
                brkCaps,
                weather,
                auxBusSource,
                plantEmergencyActive,
                anySubsystemFaulted,
                stepMinutes);
            bool brkEnteringYawUntwist = brkStep.ReachedStopped && turbine.YawUntwistAfterSpinDown && !hasNonCatastrophicTrip;
            int brkUntwistTicks = brkEnteringYawUntwist
                ? TurbineUnitState.ComputeYawUntwistDurationTicks(brkYawTel.CableTwistTurns, brkYawTel.YawAngleDeg, weather.WindDirectionDeg)
                : 0;
            if (brkStep.ReachedStopped)
            {
                events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbParkCompleted(
                    eventId: $"park-done-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId));
            }
            var brkFinalTel = brkStep.ReachedStopped
                ? UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false, stepMinutes: stepMinutes) with
                {
                    BrakePadWearPct = brkStep.NextBrakePadWearPct,
                    BrakeDiscTempC = brkStep.NextBrakeDiscTempC,
                    LeadingEdgeErosionPct = brkRotorErosion,
                    GearboxWearPct = brkGearWear,
                    YawAngleDeg = brkYawTel.YawAngleDeg,
                    YawErrorDeg = brkYawTel.YawErrorDeg,
                    CableTwistTurns = brkYawTel.CableTwistTurns
                }
                : brkYawTel;
            return turbine with
            {
                TransitionPhase = brkEnteringYawUntwist
                    ? TurbineTransitionPhase.YAW_UNTWISTING
                    : (brkStep.ReachedStopped ? TurbineTransitionPhase.NONE : TurbineTransitionPhase.SPINNING_DOWN_BRAKE),
                TransitionTicksRemaining = brkEnteringYawUntwist
                    ? brkUntwistTicks
                    : (brkStep.ReachedStopped ? 0 : Math.Max(1, estBrakeTicks)),
                TransitionTotalTicks = brkEnteringYawUntwist
                    ? brkUntwistTicks
                    : (brkStep.ReachedStopped ? 0 : Math.Max(1, estBrakeTicks)),
                YawUntwistAfterSpinDown = !brkStep.ReachedStopped && turbine.YawUntwistAfterSpinDown,
                YawUntwistRealigning = false,
                SpinDownEmergencyBraking = !brkStep.ReachedStopped && turbine.SpinDownEmergencyBraking,
                ParkedByOperator = brkStep.ReachedStopped && !brkEnteringYawUntwist,
                BreakerClosed = false,
                OperationalState = brkEnteringYawUntwist
                    ? TurbineOperationalState.YAW_CABLE_UNTWIST
                    : (hasNonCatastrophicTrip ? TurbineOperationalState.FAULT_TRIP : TurbineOperationalState.PITCH_TO_FEATHER),
                ActivePowerMw = 0.0,
                OverallHealthPct = brkHealth,
                WindExposureTier = exposureTier,
                Telemetry = brkFinalTel
            };
        }

        if (!hasCatastrophicOrEmergencyLock && turbine.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_BRAKE)
        {
            TurbineModelPreset? stopModel = null;
            if (models is not null) models.TryGetValue(turbine.ModelId, out stopModel);
            var stopRp = TurbineRotorDynamics.ResolvePhysics(stopModel, turbine.RotorDiameterM, turbine.RatedPowerMw, turbine.Archetype);

            var stopStep = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                Preset: stopModel,
                Archetype: turbine.Archetype,
                RotorDiameterM: turbine.RotorDiameterM,
                RatedPowerMw: turbine.RatedPowerMw,
                CurrentRpm: tel.RotorRpm,
                CurrentPitchDeg: tel.PitchAngleDeg,
                CurrentBrakeDiscTempC: tel.BrakeDiscTempC,
                CurrentBrakePadWearPct: tel.BrakePadWearPct,
                WindSpeedMps: wind.EffectiveWindSpeedMps,
                AirDensityKgM3: weather.AirDensityKgM3,
                AmbientTempC: weather.AmbientTempC,
                YawErrorDeg: tel.YawErrorDeg,
                BladeIcePct: turbine.BladeIceAccumulationPct,
                LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
                PitchReservePct: tel.PitchReservePct,
                PitchBearingWearPct: internalState.PitchBearingWearPct,
                DerateFactor: 0.0,
                AlgoPitchBiasDeg: 0.0,
                HwrtPitchExtraDeg: 0.0,
                BreakerClosed: false,
                HoldingBrakeEngaged: tel.HoldingBrakeEngaged || turbine.SpinDownEmergencyBraking,
                Mode: turbine.SpinDownEmergencyBraking ? RotorOperatingMode.EmergencyStop : RotorOperatingMode.NormalSpinDown,
                StepMinutes: stepMinutes));

            double energyFrac = stopStep.BrakeEnergyDissipatedMj / Math.Max(0.5, stopRp.RatedKineticEnergyMj);
            double stopRotorErosion = turbine.SpinDownEmergencyBraking && energyFrac > 0.02
                ? Math.Min(100.0, Math.Round(tel.LeadingEdgeErosionPct + (0.9 * energyFrac), 2))
                : tel.LeadingEdgeErosionPct;
            double stopGearWear = turbine.SpinDownEmergencyBraking && !isDirectDriveUnit && energyFrac > 0.02
                ? Math.Min(100.0, Math.Round(tel.GearboxWearPct + (1.4 * energyFrac), 2))
                : tel.GearboxWearPct;
            double stopHealth = turbine.SpinDownEmergencyBraking && energyFrac > 0.02
                ? Math.Max(15.0, Math.Round(turbine.OverallHealthPct - (0.4 * energyFrac), 2))
                : turbine.OverallHealthPct;

            if (!stopStep.ReachedStopped)
            {
                var (_, remBrk) = TurbineRotorDynamics.EstimateSpinDownTicks(
                    turbine with
                    {
                        BreakerClosed = false,
                        Telemetry = tel with
                        {
                            RotorRpm = stopStep.NextRpm,
                            PitchAngleDeg = stopStep.NextPitchDeg,
                            BrakeDiscTempC = stopStep.NextBrakeDiscTempC,
                            BrakePadWearPct = stopStep.NextBrakePadWearPct,
                            HoldingBrakeEngaged = stopStep.NextHoldingBrakeEngaged
                        }
                    },
                    models, wind.EffectiveWindSpeedMps, weather.AirDensityKgM3, turbine.SpinDownEmergencyBraking, stepMinutes: stepMinutes, ambientTempC: weather.AmbientTempC, pitchBearingWearPct: internalState.PitchBearingWearPct);
                int nextRem = Math.Max(1, remBrk);
                var stopCaps = stopModel is not null
                    ? stopModel.EffectiveCapabilities.WithInstalledRetrofits(turbine.InstalledRetrofits)
                    : TurbineModelCapabilities.DefaultFor(turbine.Archetype).WithInstalledRetrofits(turbine.InstalledRetrofits);
                var stopYawTel = ApplyParkedYawTracking(
                    tel with
                    {
                        RotorRpm = stopStep.NextRpm,
                        GeneratorRpm = stopStep.NextGeneratorRpm,
                        PitchAngleDeg = stopStep.NextPitchDeg,
                        HoldingBrakeEngaged = stopStep.NextHoldingBrakeEngaged,
                        BrakePadWearPct = stopStep.NextBrakePadWearPct,
                        BrakeDiscTempC = stopStep.NextBrakeDiscTempC,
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
                    TransitionTicksRemaining = nextRem,
                    TransitionTotalTicks = Math.Max(turbine.TransitionTotalTicks, nextRem),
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
            events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbParkCompleted(
                eventId: $"park-done-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId));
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
                Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false, stepMinutes: stepMinutes) with
                {
                    BrakePadWearPct = stopStep.NextBrakePadWearPct,
                    BrakeDiscTempC = stopStep.NextBrakeDiscTempC,
                    LeadingEdgeErosionPct = stopRotorErosion,
                    GearboxWearPct = stopGearWear
                }
            };
        }

        if (hasCatastrophicOrEmergencyLock || hasNonCatastrophicTrip)
        {
            // Unit E-Stop (non-seized, non-fire): physics-calibrated fast feather + 1/2 J w^2 emergency braking (BL-182).
            if (turbine.EmergencyStopLockout
                && !turbine.CatastrophicFailure
                && !turbine.NacelleFireActive
                && (tel.RotorRpm > 0.05 || tel.PitchAngleDeg < 87.9))
            {
                TurbineModelPreset? esModel = null;
                if (models is not null) models.TryGetValue(turbine.ModelId, out esModel);
                var esRp = TurbineRotorDynamics.ResolvePhysics(esModel, turbine.RotorDiameterM, turbine.RatedPowerMw, turbine.Archetype);

                var esStep = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                    Preset: esModel,
                    Archetype: turbine.Archetype,
                    RotorDiameterM: turbine.RotorDiameterM,
                    RatedPowerMw: turbine.RatedPowerMw,
                    CurrentRpm: tel.RotorRpm,
                    CurrentPitchDeg: tel.PitchAngleDeg,
                    CurrentBrakeDiscTempC: tel.BrakeDiscTempC,
                    CurrentBrakePadWearPct: tel.BrakePadWearPct,
                    WindSpeedMps: wind.EffectiveWindSpeedMps,
                    AirDensityKgM3: weather.AirDensityKgM3,
                    AmbientTempC: weather.AmbientTempC,
                    YawErrorDeg: tel.YawErrorDeg,
                    BladeIcePct: turbine.BladeIceAccumulationPct,
                    LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
                    PitchReservePct: tel.PitchReservePct,
                    PitchBearingWearPct: internalState.PitchBearingWearPct,
                    DerateFactor: 0.0,
                    AlgoPitchBiasDeg: 0.0,
                    HwrtPitchExtraDeg: 0.0,
                    BreakerClosed: false,
                    HoldingBrakeEngaged: tel.HoldingBrakeEngaged,
                    Mode: RotorOperatingMode.EmergencyStop,
                    StepMinutes: stepMinutes));

                // Unified single-owner E-Stop mechanical wear: shock stress on trigger tick + energy-proportional braking wear.
                bool isTriggerTickWithKe = !tel.HoldingBrakeEngaged && tel.RotorRpm > esRp.BrakeEngagementMaxRpm;
                double shockRotor = 0.0;
                double shockGear = 0.0;
                if (isTriggerTickWithKe)
                {
                    bool isHighWind = wind.EffectiveWindSpeedMps >= EmergencyStopHighWindThresholdMps;
                    double rpmRatio = Math.Clamp(tel.RotorRpm / Math.Max(1.0, esRp.RatedRotorRpm), 0.0, 1.45);
                    shockRotor = Math.Round((isHighWind ? 2.6 : 1.6) * rpmRatio, 2);
                    shockGear = isDirectDriveUnit ? 0.0 : Math.Round(shockRotor * 1.45, 2);
                }

                double energyFrac = esStep.BrakeEnergyDissipatedMj / Math.Max(0.5, esRp.RatedKineticEnergyMj);
                double brakeRotorWear = energyFrac > 0.02 ? (0.9 * energyFrac) : 0.0;
                double brakeGearWear = !isDirectDriveUnit && energyFrac > 0.02 ? (1.4 * energyFrac) : 0.0;
                double slipRotorWear = Math.Min(100.0, Math.Round(tel.LeadingEdgeErosionPct + shockRotor + brakeRotorWear, 2));
                double slipGearWear = isDirectDriveUnit
                    ? tel.GearboxWearPct
                    : Math.Min(100.0, Math.Round(tel.GearboxWearPct + shockGear + brakeGearWear, 2));
                double nextHealth = Math.Max(15.0, Math.Round(turbine.OverallHealthPct - (0.4 * energyFrac), 2));

                var emergTel = esStep.ReachedStopped
                    ? UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false, stepMinutes: stepMinutes) with
                    {
                        PitchAngleDeg = esStep.NextPitchDeg,
                        BrakePadWearPct = esStep.NextBrakePadWearPct,
                        BrakeDiscTempC = esStep.NextBrakeDiscTempC,
                        LeadingEdgeErosionPct = slipRotorWear,
                        GearboxWearPct = slipGearWear
                    }
                    : tel with
                    {
                        RotorRpm = esStep.NextRpm,
                        GeneratorRpm = esStep.NextGeneratorRpm,
                        PitchAngleDeg = esStep.NextPitchDeg,
                        HoldingBrakeEngaged = esStep.NextHoldingBrakeEngaged,
                        BrakePadWearPct = esStep.NextBrakePadWearPct,
                        BrakeDiscTempC = esStep.NextBrakeDiscTempC,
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
                    SpinDownEmergencyBraking = !esStep.ReachedStopped || esStep.NextPitchDeg < 87.9,
                    YawUntwistAfterSpinDown = false,
                    YawUntwistRealigning = false,
                    OperationalState = TurbineOperationalState.FAULT_TRIP,
                    ActivePowerMw = 0.0,
                    OverallHealthPct = nextHealth,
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
                    var (pitchTicks, brakeTicks) = ComputeSpinDownStageTicks(turbine, wind.EffectiveWindSpeedMps, nominalSpinDownTicks, isEmergencyBraking: false, weather.AirDensityKgM3, models, stepMinutes: stepMinutes);
                    return turbine with
                    {
                        TransitionPhase = pitchTicks > 0 ? TurbineTransitionPhase.SPINNING_DOWN_PITCH : TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
                        TransitionTicksRemaining = pitchTicks > 0 ? pitchTicks : brakeTicks,
                        TransitionTotalTicks = pitchTicks > 0 ? pitchTicks : brakeTicks,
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

            bool freezeCatastrophic = turbine.CatastrophicFailure || turbine.NacelleFireActive;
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
                Telemetry = freezeCatastrophic
                    ? FreezeCatastrophicTelemetry(tel, weather, turbine.NacelleFireActive, stepMinutes)
                    : UpdateStoppedTelemetry(tel, weather, holdingBrake: true, turbine.NacelleFireActive, stepMinutes)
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
                var (pitchTicks, _) = ComputeSpinDownStageTicks(turbine, wind.EffectiveWindSpeedMps, nominalSpinDownTicks, isEmergencyBraking: false, weather.AirDensityKgM3, models, stepMinutes: stepMinutes);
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
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbYawUntwistAbortedMotor(
                    eventId: $"yaw-untwist-abort-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcYawn,
                    metadata: OtMetadata.ForController(TurbineControllerIds.For(turbine.TurbineId).PlcYawn, turbineArchetype: turbine.Archetype)));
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
                events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbYawUntwistCompleted(
                    eventId: $"yaw-untwist-done-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    yawDeg: untwistStep.NextYawAngleDeg,
                    twistDisplay: $"{untwistStep.NextCableTwistTurns:+0.00;-0.00;0.00}",
                    metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).YawTwist, TurbineControllerIds.For(turbine.TurbineId).PlcYawn, turbineArchetype: turbine.Archetype)));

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
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbYawAlignAbortedMotor(
                    eventId: $"yaw-align-abort-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcYawn,
                    metadata: OtMetadata.ForController(TurbineControllerIds.For(turbine.TurbineId).PlcYawn, turbineArchetype: turbine.Archetype)));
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
                events.Add(EventEnvelope.CreateInternal(
                    eventId: $"yaw-align-done-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    sourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    targetEntityId: turbine.TurbineId,
                    eventType: "TURBINE_YAW_ALIGNMENT_COMPLETED"));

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

        // Execute realistic staged startup sequence driven by TurbineRotorDynamics (BL-182).
        if (turbine.TransitionPhase == TurbineTransitionPhase.STARTING_BRAKE_RELEASE)
        {
            TurbineModelPreset? suModel = null;
            if (models is not null) models.TryGetValue(turbine.ModelId, out suModel);
            var suStep = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                Preset: suModel,
                Archetype: turbine.Archetype,
                RotorDiameterM: turbine.RotorDiameterM,
                RatedPowerMw: turbine.RatedPowerMw,
                CurrentRpm: tel.RotorRpm,
                CurrentPitchDeg: tel.PitchAngleDeg,
                CurrentBrakeDiscTempC: tel.BrakeDiscTempC,
                CurrentBrakePadWearPct: tel.BrakePadWearPct,
                WindSpeedMps: wind.EffectiveWindSpeedMps,
                AirDensityKgM3: weather.AirDensityKgM3,
                AmbientTempC: weather.AmbientTempC,
                YawErrorDeg: tel.YawErrorDeg,
                BladeIcePct: turbine.BladeIceAccumulationPct,
                LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
                PitchReservePct: tel.PitchReservePct,
                PitchBearingWearPct: internalState.PitchBearingWearPct,
                DerateFactor: turbine.DerateCapPct / 100.0,
                AlgoPitchBiasDeg: 0.0,
                HwrtPitchExtraDeg: 0.0,
                BreakerClosed: false,
                HoldingBrakeEngaged: false,
                Mode: RotorOperatingMode.SpinUp,
                StepMinutes: stepMinutes));

            var (remRelEst, remSyncEst) = TurbineRotorDynamics.EstimateSpinUpTicks(
                turbine with
                {
                    Telemetry = tel with
                    {
                        RotorRpm = suStep.NextRpm,
                        PitchAngleDeg = suStep.NextPitchDeg,
                        HoldingBrakeEngaged = false
                    }
                },
                models, wind.EffectiveWindSpeedMps, weather.AirDensityKgM3, stepMinutes: stepMinutes, ambientTempC: weather.AmbientTempC, pitchBearingWearPct: internalState.PitchBearingWearPct);

            bool readyForSync = suStep.ReachedSyncReady || suStep.NextPitchDeg <= 30.0 || turbine.TransitionTicksRemaining <= 1;
            return turbine with
            {
                TransitionPhase = readyForSync ? TurbineTransitionPhase.STARTING_GRID_SYNC : TurbineTransitionPhase.STARTING_BRAKE_RELEASE,
                TransitionTicksRemaining = readyForSync ? Math.Max(1, remSyncEst) : Math.Max(1, remRelEst),
                TransitionTotalTicks = readyForSync ? Math.Max(turbine.TransitionTotalTicks, remSyncEst) : Math.Max(turbine.TransitionTotalTicks, remRelEst),
                ParkedByOperator = false,
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = 0.0,
                WindExposureTier = exposureTier,
                Telemetry = tel with
                {
                    RotorRpm = suStep.NextRpm,
                    GeneratorRpm = suStep.NextGeneratorRpm,
                    PitchAngleDeg = suStep.NextPitchDeg,
                    HoldingBrakeEngaged = false,
                    BrakeDiscTempC = suStep.NextBrakeDiscTempC,
                    YawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg),
                    YawErrorDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg)
                }
            };
        }

        if (turbine.TransitionPhase == TurbineTransitionPhase.STARTING_GRID_SYNC)
        {
            if (!IsTurbineFeederEnergized(turbine, plantState, out string syncFeederReason))
            {
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbGridSyncAbortedFeederOpen(
                    eventId: $"elec-202-sync-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    feederReason: syncFeederReason,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                    metadata: OtMetadata.ForController(TurbineControllerIds.For(turbine.TurbineId).PlcConv, turbineArchetype: turbine.Archetype)));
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
                    Telemetry = UpdateStoppedTelemetry(tel, weather, holdingBrake: true, fireActive: false, stepMinutes: stepMinutes)
                };
            }
            bool fromPlcReboot = turbine.TransitionTotalTicks == 0;
            TurbineModelPreset? syModel = null;
            if (models is not null) models.TryGetValue(turbine.ModelId, out syModel);
            var syRp = TurbineRotorDynamics.ResolvePhysics(syModel, turbine.RotorDiameterM, turbine.RatedPowerMw, turbine.Archetype);
            var syStep = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                Preset: syModel,
                Archetype: turbine.Archetype,
                RotorDiameterM: turbine.RotorDiameterM,
                RatedPowerMw: turbine.RatedPowerMw,
                CurrentRpm: tel.RotorRpm,
                CurrentPitchDeg: tel.PitchAngleDeg,
                CurrentBrakeDiscTempC: tel.BrakeDiscTempC,
                CurrentBrakePadWearPct: tel.BrakePadWearPct,
                WindSpeedMps: wind.EffectiveWindSpeedMps,
                AirDensityKgM3: weather.AirDensityKgM3,
                AmbientTempC: weather.AmbientTempC,
                YawErrorDeg: tel.YawErrorDeg,
                BladeIcePct: turbine.BladeIceAccumulationPct,
                LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
                PitchReservePct: tel.PitchReservePct,
                PitchBearingWearPct: internalState.PitchBearingWearPct,
                DerateFactor: turbine.DerateCapPct / 100.0,
                AlgoPitchBiasDeg: 0.0,
                HwrtPitchExtraDeg: 0.0,
                BreakerClosed: false,
                HoldingBrakeEngaged: false,
                Mode: RotorOperatingMode.SpinUp,
                StepMinutes: stepMinutes));

            bool syncComplete = syStep.ReachedSyncReady || syStep.NextRpm >= syRp.MinOperatingRpm * 0.90;
            if (syncComplete)
            {
                events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbStartupCompleted(
                    eventId: $"start-done-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId));
                if (fromPlcReboot)
                {
                    events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbGridResyncCompleted(
                        eventId: $"tur-105-resync-{turbine.TurbineId}-t{tick}",
                        tick: tick,
                        targetEntityId: turbine.TurbineId,
                        unitId: turbine.TurbineId,
                        metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                            ["sensorSource"] = "Local Turbine PLC"
                        }));
                }
                // Align grid-sync ActivePowerMw handoff with the Operations power curve to eliminate 1-tick jump on NOMINAL (BL-199).
                double rawSyncMw;
                if (syModel is not null)
                {
                    rawSyncMw = syModel.InterpolatePowerMw(wind.EffectiveWindSpeedMps);
                }
                else
                {
                    double cutInFallback = 3.0;
                    double normWind = Math.Clamp((wind.EffectiveWindSpeedMps - cutInFallback) / 8.5, 0.0, 1.0);
                    rawSyncMw = wind.EffectiveWindSpeedMps < cutInFallback ? 0.0 : turbine.RatedPowerMw * normWind;
                }
                double syncDensityFactor = Math.Clamp(weather.AirDensityKgM3 / 1.225, 0.70, 1.20);
                double syncYawCos = Math.Max(0.0, Math.Cos(Math.Abs(tel.YawErrorDeg) * (Math.PI / 180.0)));
                double syncDerateFactor = Math.Clamp(turbine.DerateCapPct / 100.0, 0.0, 1.15);
                double syncAlignedMw = Math.Round(Math.Max(0.0, rawSyncMw * syncDensityFactor * syncYawCos * syncYawCos * syncDerateFactor), 3);
                return turbine with
                {
                    BreakerClosed = true,
                    TransitionPhase = TurbineTransitionPhase.NONE,
                    TransitionTicksRemaining = 0,
                    TransitionTotalTicks = 0,
                    OperationalState = TurbineOperationalState.NOMINAL,
                    ActivePowerMw = syncAlignedMw,
                    WindExposureTier = exposureTier,
                    Telemetry = tel with
                    {
                        RotorRpm = syStep.NextRpm,
                        GeneratorRpm = syStep.NextGeneratorRpm,
                        PitchAngleDeg = syStep.NextPitchDeg,
                        HoldingBrakeEngaged = false,
                        BrakeDiscTempC = syStep.NextBrakeDiscTempC,
                        YawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg),
                        YawErrorDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg)
                    }
                };
            }

            return turbine with
            {
                BreakerClosed = false,
                TransitionPhase = TurbineTransitionPhase.STARTING_GRID_SYNC,
                TransitionTicksRemaining = Math.Max(1, turbine.TransitionTicksRemaining - 1),
                TransitionTotalTicks = fromPlcReboot ? 0 : Math.Max(turbine.TransitionTotalTicks, 1),
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                ActivePowerMw = 0.0,
                WindExposureTier = exposureTier,
                Telemetry = tel with
                {
                    RotorRpm = syStep.NextRpm,
                    GeneratorRpm = syStep.NextGeneratorRpm,
                    PitchAngleDeg = syStep.NextPitchDeg,
                    HoldingBrakeEngaged = false,
                    BrakeDiscTempC = syStep.NextBrakeDiscTempC,
                    YawAngleDeg = NormalizeRoundedCompassDeg(tel.YawAngleDeg),
                    YawErrorDeg = ComputeYawErrorDeg(tel.YawAngleDeg, weather.WindDirectionDeg)
                }
            };
        }
        return null;
    }
}
