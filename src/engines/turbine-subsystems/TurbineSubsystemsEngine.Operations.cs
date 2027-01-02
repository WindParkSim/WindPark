using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    /// <summary>
    /// Returns true when the turbine's collector feeder and main substation POI breaker are energized and healthy.
    /// </summary>
    internal static bool IsTurbineFeederEnergized(
        TurbineUnitState turbine,
        PlantBessGridState? plant,
        out string blockReason)
    {
        if (plant is null)
        {
            blockReason = string.Empty;
            return true;
        }
        if (plant.UtilityBlackoutActive)
        {
            blockReason = $"Utility 138 kV grid blackout active; cannot energize {turbine.TurbineId}.";
            return false;
        }
        if (plant.SubstationTier <= 0)
        {
            blockReason = "Main substation SUB-001 is not commissioned yet.";
            return false;
        }
        var assets = plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>();
        var sub = assets.FirstOrDefault(static a => string.Equals(a.AssetId, "SUB-001", StringComparison.OrdinalIgnoreCase));
        if (sub is not null && (!sub.BreakerClosed || sub.LotoLocked || sub.Faulted))
        {
            string state = sub.Faulted ? "faulted" : (sub.LotoLocked ? "in LOTO" : "open");
            blockReason = $"Substation POI breaker SUB-001 is {state}.";
            return false;
        }
        var feeder = assets.FirstOrDefault(a => string.Equals(a.AssetId, turbine.FeederId, StringComparison.OrdinalIgnoreCase));
        if (feeder is not null && (!feeder.BreakerClosed || feeder.LotoLocked || feeder.Faulted))
        {
            string state = feeder.Faulted ? "faulted" : (feeder.LotoLocked ? "in LOTO" : "open");
            blockReason = $"Collector feeder {feeder.AssetId} is {state}.";
            return false;
        }
        blockReason = string.Empty;
        return true;
    }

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
        AuxBusSource auxBusSource = AuxBusSource.GRID_STATION_SERVICE,
        PlantBessGridState? plantState = null)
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
                events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbDerateRampComplete(
                    eventId: $"derate-done-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    capPct: targetCap));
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
                string profileKey = appliedAlgo switch
                {
                    PitchFeatherAlgorithm.WAKE_SHADOW_RECOVERY => "pitch_algo.wake_shadow_recovery",
                    PitchFeatherAlgorithm.LEADING_LOW_WIND_BOOST => "pitch_algo.leading_low_wind_boost",
                    PitchFeatherAlgorithm.HIGH_WIND_LOAD_SHED => "pitch_algo.high_wind_load_shed",
                    PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT => "pitch_algo.aggressive_max_output",
                    PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR => "pitch_algo.conservative_low_wear",
                    _ => "pitch_algo.balanced_nominal"
                };
                events.Add(ScadaEventEmitter.Turbine.EmitNtcTurbPitchProfileApplied(
                    eventId: $"algo-done-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    profileKey: profileKey));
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

        var unitSensors = turbine.Sensors;
        var (nominalSpinDownTicks, nominalSpinUpTicks) = ResolveNominalInertiaTicks(turbine, models);
        var modelRotorPhysics = TurbineRotorDynamics.ResolvePhysics(turbine, models);
        double ratedRpm = modelRotorPhysics.RatedRotorRpm;
        bool isDirectDriveUnit = turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        if (TryEvaluateTransitionOrStoppedState(
            ref turbine,
            ref internalState,
            tel,
            wind,
            weather,
            posture,
            anySubsystemFaulted,
            tick,
            stepMinutes,
            models,
            events,
            plantEmergencyActive,
            auxBusSource,
            exposureTier,
            unitSensors,
            nominalSpinDownTicks,
            nominalSpinUpTicks,
            ratedRpm,
            isDirectDriveUnit,
            out double startupRampFactor,
            plantState) is { } transitionedState)
        {
            return transitionedState;
        }

        TurbineModelCapabilities modelCaps = TurbineModelCapabilities.DefaultFor(turbine.Archetype);
        TurbineModelPreset? resolvedModel = null;
        if (models is not null && models.TryGetValue(turbine.ModelId, out var matchedModel))
        {
            resolvedModel = matchedModel;
            modelCaps = matchedModel.EffectiveCapabilities;
        }
        modelCaps = modelCaps.WithInstalledRetrofits(turbine.InstalledRetrofits);

        // Protective loss-of-mains / load-rejection trip if MV feeder or SUB-001 opens while turbine is running (Playtest #10).
        if (!turbine.ParkedByOperator
            && turbine.BreakerClosed
            && turbine.TransitionPhase == TurbineTransitionPhase.NONE
            && !TurbineLockoutPolicy.HasLoto(turbine.LockoutReasons)
            && turbine.OperationalState != TurbineOperationalState.FAULT_TRIP
            && plantState is not null
            && !plantState.UtilityBlackoutActive
            && !IsTurbineFeederEnergized(turbine, plantState, out string lossFeederReason))
        {
            var lrStep = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                Preset: resolvedModel,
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
                HoldingBrakeEngaged: false,
                Mode: RotorOperatingMode.LoadRejection,
                StepMinutes: stepMinutes));

            var (pitchTicks, brakeTicks) = ComputeSpinDownStageTicks(
                turbine with
                {
                    BreakerClosed = false,
                    Telemetry = tel with { RotorRpm = lrStep.PeakRpmDuringStep, PitchAngleDeg = Math.Min(tel.PitchAngleDeg + (modelRotorPhysics.EmergencyPitchSlewDegPerSec * 1.5), 88.0) }
                },
                wind.EffectiveWindSpeedMps,
                nominalSpinDownTicks,
                isEmergencyBraking: false,
                weather.AirDensityKgM3,
                models);
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbFeederLoadRejectionTrip(
                eventId: $"grid-211-lr-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                feederReason: lossFeederReason,
                peakRpm: lrStep.PeakRpmDuringStep,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                readingValue: lrStep.PeakRpmDuringStep,
                metadata: OtMetadata.ForController(TurbineControllerIds.For(turbine.TurbineId).PlcConv, turbineArchetype: turbine.Archetype)));
            // Surface the mid-tick load-rejection RPM peak on the trip tick so operators genuinely observe
            // the transient overspeed surge before pitch slew catches and feathers the rotor next tick.
            double reportedLrRpm = lrStep.PeakRpmDuringStep > tel.RotorRpm + 0.05
                ? lrStep.PeakRpmDuringStep
                : lrStep.NextRpm;
            double reportedLrGenRpm = reportedLrRpm <= 0.01 ? 0.0 : Math.Round(reportedLrRpm * modelRotorPhysics.GearboxRatio, 0);
            double reportedLrPitch = lrStep.PeakRpmDuringStep > tel.RotorRpm + 0.05
                ? Math.Round(Math.Min(tel.PitchAngleDeg + (modelRotorPhysics.EmergencyPitchSlewDegPerSec * 2.0), Math.Min(42.0, lrStep.NextPitchDeg)), 1)
                : lrStep.NextPitchDeg;
            return turbine with
            {
                BreakerClosed = false,
                ActivePowerMw = 0.0,
                ReactivePowerMvar = 0.0,
                TransitionPhase = lrStep.ReachedStopped && lrStep.PeakRpmDuringStep <= tel.RotorRpm + 0.05
                    ? TurbineTransitionPhase.NONE
                    : (pitchTicks > 0 ? TurbineTransitionPhase.SPINNING_DOWN_PITCH : TurbineTransitionPhase.SPINNING_DOWN_BRAKE),
                TransitionTicksRemaining = Math.Max(1, pitchTicks > 0 ? pitchTicks : brakeTicks),
                TransitionTotalTicks = Math.Max(1, pitchTicks > 0 ? pitchTicks : brakeTicks),
                ParkedByOperator = lrStep.ReachedStopped && lrStep.PeakRpmDuringStep <= tel.RotorRpm + 0.05,
                SpinDownEmergencyBraking = false,
                OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                WindExposureTier = exposureTier,
                Telemetry = tel with
                {
                    RotorRpm = reportedLrRpm,
                    GeneratorRpm = reportedLrGenRpm,
                    PitchAngleDeg = reportedLrPitch,
                    BrakeDiscTempC = lrStep.NextBrakeDiscTempC,
                    BrakePadWearPct = lrStep.NextBrakePadWearPct,
                    HoldingBrakeEngaged = reportedLrRpm <= 0.05 && lrStep.NextHoldingBrakeEngaged
                }
            };
        }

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
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbHwrtActive(
                    eventId: $"wind-105-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    windMps: wind.EffectiveWindSpeedMps,
                    taperPct: taperRatio * 100.0,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcPtch,
                    metadata: new Dictionary<string, string>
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
            double overspeedRpm = Math.Round(Math.Max(modelRotorPhysics.MaxOverspeedRpm, Math.Max(tel.RotorRpm, ratedRpm) * 1.32), 1);
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbRotorOverspeedEmergency(
                eventId: $"rotor-501-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                overspeedRpm: overspeedRpm,
                limitRpm: modelRotorPhysics.MaxOverspeedRpm,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).GearSpd,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoDrvt,
                readingValue: overspeedRpm,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).GearSpd, TurbineControllerIds.For(turbine.TurbineId).IoDrvt, turbineArchetype: turbine.Archetype, readingDisplay: $"{overspeedRpm:F1} RPM (limit >= {modelRotorPhysics.MaxOverspeedRpm:F1})", extra: [new("pitchReservePct", $"{tel.PitchReservePct:F1}%"), new("trigger", utilityBlackoutActive ? "UTILITY_BLACKOUT" : "HIGH_WIND_CUTOUT")])));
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
                Telemetry = FreezeCatastrophicTelemetry(
                    tel with
                    {
                        RotorRpm = overspeedRpm,
                        GeneratorRpm = Math.Round(overspeedRpm * modelRotorPhysics.GearboxRatio, 0),
                        GearboxWearPct = nextGearWearOverspeed,
                        GearboxVibrationMmS = 9.5,
                        BrakePadWearPct = Math.Min(100.0, Math.Round(tel.BrakePadWearPct + 25.0, 2)),
                        PitchReservePct = Math.Max(15.0, Math.Round(tel.PitchReservePct - 18.0, 1))
                    },
                    weather,
                    fireActive: false,
                    stepMinutes: stepMinutes)
            };
        }

        if (posture == PlantPosture.STORM_HIGH_WIND_SAFE_MODE || nextHighWindLatched || wind.EffectiveWindSpeedMps >= effectiveCutOut)
        {
            double cutOutQ = ComputeReactivePowerMvar(turbine, modelCaps, poiReactiveTargetMvar, fleetUnitCount, utilityBlackoutActive, isSpinningOnline: false);
            var cutOutTel = UpdateCoastingOrStoppedTelemetry(tel, weather, holdingBrake: false, fireActive: false, nominalSpinDownTicks, ratedRpm, isDirectDriveUnit, turbine, resolvedModel, wind.EffectiveWindSpeedMps, stepMinutes, highWindProtectiveFeather: true);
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

        // BL-160: Discrete plant-wide Avian/Bat curtailment (Ultrasonic Bat retrofit bypasses bat-only curtailment)
        // and fixed automatic onshore perimeter Shadow Flicker service.
        bool unitAvianCurtail = weather.AvianCurtailmentActive;
        bool unitBatCurtail = weather.BatCurtailmentActive && !turbine.HasRetrofit("ULTRASONIC_BAT");
        bool unitWildlifeCurtail = unitAvianCurtail || unitBatCurtail;
        bool unitShadowCurtail = weather.ShadowFlickerWindowActive
            && weather.SafeShadowFlickerAffectedTurbineIds.Contains(turbine.TurbineId, StringComparer.OrdinalIgnoreCase);

        if (unitWildlifeCurtail || unitShadowCurtail)
        {
            double curtQ = ComputeReactivePowerMvar(turbine, modelCaps, poiReactiveTargetMvar, fleetUnitCount, utilityBlackoutActive, isSpinningOnline: false);
            var curtTel = UpdateCoastingOrStoppedTelemetry(tel, weather, holdingBrake: false, fireActive: false, nominalSpinDownTicks, ratedRpm, isDirectDriveUnit, turbine, resolvedModel, wind.EffectiveWindSpeedMps, stepMinutes);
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
            var lullTel = UpdateCoastingOrStoppedTelemetry(tel, weather, holdingBrake: false, fireActive: false, nominalSpinDownTicks, ratedRpm, isDirectDriveUnit, turbine, resolvedModel, wind.EffectiveWindSpeedMps, stepMinutes);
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
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbPowerBoostAutoBackoff(
                    eventId: $"pwr-boost-backoff-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                    metadata: new Dictionary<string, string>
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
        uint hystMask = internalState.AlarmHysteresisMask;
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

        if (AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.BladeIceWarn, nextIcePct, TurbineSensorDescriptors.BladeIceWarningPct, TurbineSensorDescriptors.BladeIceWarningPct - 5.0))
        {
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbBladeIcingWarning(
                eventId: $"ice-201-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                icePct: nextIcePct,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).IceDet,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcPtch,
                readingValue: nextIcePct,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).IceDet, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextIcePct:F0}% (warn >= 20%)")));
        }
        if (AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.BladeIceCrit, nextIcePct, TurbineSensorDescriptors.BladeIceCriticalPct, TurbineSensorDescriptors.BladeIceCriticalPct - 7.0))
        {
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbBladeIcingCritical(
                eventId: $"ice-401-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                icePct: nextIcePct,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).IceDet,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcPtch,
                readingValue: nextIcePct,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).IceDet, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextIcePct:F0}% (crit >= 45%)")));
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
        // BL-160: Unified Low-Noise acoustic mode (applies immediately in both Local and Remote modes), Serrated Blades, and Aero Vortex Generators.
        bool isNightWindow = weather.MinuteOfDay < 360 || weather.MinuteOfDay >= 1320;
        bool lowNoiseActive = turbine.SafeEnvironmentalOverrides.LowNoiseEnabled;
        double vortexGenFactor = (turbine.HasRetrofit("AERO_VORTEX_GEN") && wind.EffectiveWindSpeedMps is >= 5.0 and <= 11.0)
            ? 1.025
            : 1.0;
        double retrofitAeroFactor = (turbine.HasRetrofit("SERRATED_BLADES") ? 0.996 : 1.0)
            * vortexGenFactor
            * (lowNoiseActive ? 0.92 : 1.0);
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
            : (weather.SmokePlumeDensityRatio * 0.035) + (weather.DustStormIntensityRatio * 0.048);
        double nextFoulingPct = Math.Round(Math.Clamp(prevFoulingPct + (airborneParticulateRate * (smokeRecircActive ? 0.20 : 1.0) * stepMinutes), 0.0, 100.0), 2);
        double nextIntakeDpPa = Math.Round(Math.Clamp(Math.Max(tel.IntakeFilterDeltaPPa, 60.0 + (nextFoulingPct * 3.6)), 55.0, 420.0), 1);

        if (AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.IntakeFouling, nextFoulingPct, 45.0, 35.0))
        {
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbIntakeFilterFouled(
                eventId: $"cool-201-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                deltaPPa: nextIntakeDpPa,
                foulingPct: nextFoulingPct,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).AirFilt,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoNenv,
                readingValue: nextIntakeDpPa,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).AirFilt, TurbineControllerIds.For(turbine.TurbineId).IoNenv, turbineArchetype: turbine.Archetype)));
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

        double foulingThermalPenaltyC = (nextFoulingPct * 0.24) + (smokeRecircActive ? 6.5 : 0.0) + boostThermalPenaltyC + hvacEval.InternalTempOffsetC;
        internalState = internalState with { AlarmHysteresisMask = hystMask };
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
        hystMask = internalState.AlarmHysteresisMask;
        finalPowerMw = Math.Max(0.0, Math.Round(finalPowerMw - multiLoopEval.BoostDrawMw, 3));
        loadRatio = Math.Clamp(finalPowerMw / Math.Max(0.1, ratedRef), 0.0, 1.15);

        // Exponential thermal relaxation prevents instantaneous 1-tick algebraic jumps on grid sync (BL-183).
        double thermalAlphaFast = 1.0 - Math.Pow(1.0 - 0.16, Math.Max(1, stepMinutes));
        double thermalAlphaMed = 1.0 - Math.Pow(1.0 - 0.12, Math.Max(1, stepMinutes));
        double targetStatorTempC = Math.Max(weather.AmbientTempC + 4.0, weather.AmbientTempC + 34.0 + (loadRatio * 26.0) + foulingThermalPenaltyC + multiLoopEval.StatorTempOffsetC);
        double targetConvTempC = Math.Max(weather.AmbientTempC + 4.0, weather.AmbientTempC + 24.0 + (loadRatio * 21.0) + (foulingThermalPenaltyC * 0.92) + multiLoopEval.ConverterTempOffsetC);
        double nextStatorTempC = Math.Round(tel.StatorWindingTempC + ((targetStatorTempC - tel.StatorWindingTempC) * thermalAlphaFast), 1);
        double nextConvTempC = Math.Round(tel.ConverterTempC + ((targetConvTempC - tel.ConverterTempC) * thermalAlphaFast), 1);
        bool nextThermalDerate = ambientThermalDeratePct >= 1.0;
        bool thermalTripOccurred = false;

        if (AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.StatorWarn, nextStatorTempC, 95.0, 90.0))
        {
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbStatorTempHigh(
                eventId: $"therm-201-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                tempC: nextStatorTempC,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).StatRtd,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoGenr,
                readingValue: nextStatorTempC,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).StatRtd, TurbineControllerIds.For(turbine.TurbineId).IoGenr, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextStatorTempC:F1} C (warn >= 95.0 C)")));
        }
        if (AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.ConvWarn, nextConvTempC, 82.0, 77.0))
        {
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbConverterTempHigh(
                eventId: $"conv-201-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                tempC: nextConvTempC,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).ConvTmp,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                readingValue: nextConvTempC,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).ConvTmp, TurbineControllerIds.For(turbine.TurbineId).PlcConv, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextConvTempC:F1} C (warn >= 82.0 C)")));
        }

        if (nextStatorTempC >= 112.0 || nextConvTempC >= TurbineSensorDescriptors.ConverterTempTripC)
        {
            thermalTripOccurred = true;
            finalPowerMw = 0.0;
            loadRatio = 0.0;
            bool statorTrippedNow = AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.StatorTrip, nextStatorTempC, 112.0, 100.0);
            bool convTrippedNow = AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.ConvTrip, nextConvTempC, TurbineSensorDescriptors.ConverterTempTripC, 86.0);
            if (statorTrippedNow)
            {
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbStatorOvertempTrip(
                    eventId: $"therm-401-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    tempC: nextStatorTempC,
                    sensorId: TurbineSensorIds.For(turbine.TurbineId).StatRtd,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoGenr,
                    readingValue: nextStatorTempC,
                    metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).StatRtd, TurbineControllerIds.For(turbine.TurbineId).IoGenr, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextStatorTempC:F1} C (crit >= 112.0 C)")));
            }
            if (convTrippedNow)
            {
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbConverterOvertempTrip(
                    eventId: $"conv-401-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    tempC: nextConvTempC,
                    sensorId: TurbineSensorIds.For(turbine.TurbineId).ConvTmp,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                    readingValue: nextConvTempC,
                    metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).ConvTmp, TurbineControllerIds.For(turbine.TurbineId).PlcConv, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextConvTempC:F1} C (crit >= 96.0 C)")));
            }
            if (statorTrippedNow || convTrippedNow)
            {
                EmitProtectiveShutdownComplete(events, turbine.TurbineId, tick, "therm-401");
            }
        }
        else if (nextStatorTempC >= TurbineSensorDescriptors.StatorTempDerateC || nextConvTempC >= TurbineSensorDescriptors.ConverterTempDerateC)
        {
            nextThermalDerate = true;
            finalPowerMw = Math.Round(finalPowerMw * 0.70, 3);
            loadRatio = Math.Clamp(finalPowerMw / Math.Max(0.1, ratedRef), 0.0, 1.0);
            if (AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.StatorDerate, nextStatorTempC, TurbineSensorDescriptors.StatorTempDerateC, TurbineSensorDescriptors.StatorTempDerateC - 5.0))
            {
                string statRtdId = TurbineSensorIds.For(turbine.TurbineId).StatRtd;
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbStatorThermalDerate(
                    eventId: $"therm-202-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    sensorId: statRtdId,
                    tempC: nextStatorTempC,
                    thresholdC: TurbineSensorDescriptors.StatorTempDerateC,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoGenr,
                    readingValue: nextStatorTempC,
                    metadata: OtMetadata.ForSensor(statRtdId, TurbineControllerIds.For(turbine.TurbineId).IoGenr, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextStatorTempC:F1} °C (derate >= {TurbineSensorDescriptors.StatorTempDerateC:F1} °C)")));
            }
            if (AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.ConvDerate, nextConvTempC, TurbineSensorDescriptors.ConverterTempDerateC, TurbineSensorDescriptors.ConverterTempDerateC - 5.0))
            {
                string convTmpId = TurbineSensorIds.For(turbine.TurbineId).ConvTmp;
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbConverterThermalDerate(
                    eventId: $"conv-203-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    sensorId: convTmpId,
                    tempC: nextConvTempC,
                    thresholdC: TurbineSensorDescriptors.ConverterTempDerateC,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                    readingValue: nextConvTempC,
                    metadata: OtMetadata.ForSensor(convTmpId, TurbineControllerIds.For(turbine.TurbineId).PlcConv, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextConvTempC:F1} °C (derate >= {TurbineSensorDescriptors.ConverterTempDerateC:F1} °C)")));
            }
        }

        if (!thermalTripOccurred && AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.AmbientDerate, ambientThermalDeratePct, 1.0, 0.0))
        {
            double derateStartC = modelCaps.AmbientDerateStartC + (turbine.HasRetrofit("HIGH_TEMP_COOLING") ? 5.0 : 0.0);
            string nacEnvId = TurbineSensorIds.For(turbine.TurbineId).NacEnv;
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbAmbientThermalDerate(
                eventId: $"therm-203-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                sensorId: nacEnvId,
                ambientC: weather.AmbientTempC,
                derateStartC: derateStartC,
                deratePct: ambientThermalDeratePct,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoNenv,
                readingValue: weather.AmbientTempC,
                metadata: OtMetadata.ForSensor(nacEnvId, TurbineControllerIds.For(turbine.TurbineId).IoNenv, turbineArchetype: turbine.Archetype, readingDisplay: $"{weather.AmbientTempC:F1} °C (derate > {derateStartC:F1} °C)")));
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
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbNacelleFire(
                    eventId: $"fire-901-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    sensorId: TurbineSensorIds.For(turbine.TurbineId).SmokeOpt,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcYawn,
                    metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).SmokeOpt, TurbineControllerIds.For(turbine.TurbineId).PlcYawn, turbineArchetype: turbine.Archetype, readingDisplay: "SMOKE / FLAME ALARM", extra: [new("gearboxOilPct", $"{nextOilPct:F1}%"), new("subsystem", "DRIVETRAIN_GEARBOX")])));
            }
            else
            {
                nextHealthPct = Math.Min(nextHealthPct, 12.0);
                double seizureVib = Math.Max(tel.GearboxVibrationMmS, 9.4);
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbDrivetrainSeizure(
                    eventId: $"gear-501-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    seizureVibMmS: seizureVib,
                    sensorId: TurbineSensorIds.For(turbine.TurbineId).CmsVib,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoDrvt,
                    readingValue: seizureVib,
                    metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).CmsVib, TurbineControllerIds.For(turbine.TurbineId).IoDrvt, turbineArchetype: turbine.Archetype, readingDisplay: $"{seizureVib:F1} mm/s (crit >= 8.0)", extra: [new("gearboxOilPct", $"{nextOilPct:F1}%"), new("subsystem", "DRIVETRAIN_GEARBOX")])));
            }
        }

        // Compute live component telemetry & per-component wear progression via inertia-backed rotor dynamics (BL-182).
        bool isDirectDrive = turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        bool aerodynamicallyStalled = actualYawErrorDeg >= 85.0 || scaledAeroMw <= 0.01;
        double rotorRpm;
        double pitchDeg;
        double genRpm;
        RotorStepOutput? tripSpinDownStep = null;
        if (nextCatastrophic)
        {
            // Freeze mechanical position/speed readings on catastrophic failure.
            rotorRpm = tel.RotorRpm;
            pitchDeg = tel.PitchAngleDeg;
            genRpm = tel.GeneratorRpm;
        }
        else if (thermalTripOccurred)
        {
            // Route thermal trips into smooth aerodynamic spin-down instead of snapping to 0 RPM / 88 deg (BL-199).
            var tripStep = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                Preset: resolvedModel,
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
                BladeIcePct: nextIcePct,
                LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
                PitchReservePct: tel.PitchReservePct,
                PitchBearingWearPct: internalState.PitchBearingWearPct,
                DerateFactor: 0.0,
                AlgoPitchBiasDeg: 0.0,
                HwrtPitchExtraDeg: 0.0,
                BreakerClosed: false,
                HoldingBrakeEngaged: false,
                Mode: RotorOperatingMode.NormalSpinDown,
                StepMinutes: stepMinutes));
            tripSpinDownStep = tripStep;
            rotorRpm = tripStep.NextRpm;
            pitchDeg = tripStep.NextPitchDeg;
            genRpm = tripStep.NextGeneratorRpm;
        }
        else if (aerodynamicallyStalled)
        {
            var stallStep = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                Preset: resolvedModel,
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
                BladeIcePct: nextIcePct,
                LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
                PitchReservePct: tel.PitchReservePct,
                PitchBearingWearPct: internalState.PitchBearingWearPct,
                DerateFactor: 0.0,
                AlgoPitchBiasDeg: 0.0,
                HwrtPitchExtraDeg: 0.0,
                BreakerClosed: false,
                HoldingBrakeEngaged: false,
                Mode: RotorOperatingMode.FreewheelIdle,
                StepMinutes: stepMinutes));
            rotorRpm = stallStep.NextRpm;
            pitchDeg = stallStep.NextPitchDeg;
            genRpm = 0.0;
        }
        else
        {
            var runStep = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                Preset: resolvedModel,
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
                BladeIcePct: nextIcePct,
                LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
                PitchReservePct: tel.PitchReservePct,
                PitchBearingWearPct: internalState.PitchBearingWearPct,
                DerateFactor: derateFactor,
                AlgoPitchBiasDeg: algoPitchBiasDeg,
                HwrtPitchExtraDeg: hwrtPitchExtraDeg,
                BreakerClosed: true,
                HoldingBrakeEngaged: false,
                Mode: RotorOperatingMode.Generating,
                StepMinutes: stepMinutes));
            rotorRpm = runStep.NextRpm;
            pitchDeg = runStep.NextPitchDeg;
            genRpm = runStep.NextGeneratorRpm;
        }

        double oilTempPenalty = nextFire ? 130.0 : (nextCatastrophic ? 78.0 : (nextOilPct <= CriticalGearOilThresholdPct ? 30.0 : (nextOilPct <= LowGearOilThresholdPct ? 11.0 : 0.0)));
        double targetGearOilTempC = Math.Max(weather.AmbientTempC + 4.0, weather.AmbientTempC + 26.0 + (loadRatio * 20.0) + oilTempPenalty + (boostThermalPenaltyC * 0.85) + multiLoopEval.GearboxOilTempOffsetC);
        double gearOilTempC = Math.Round(tel.GearboxOilTempC + ((targetGearOilTempC - tel.GearboxOilTempC) * thermalAlphaMed), 1);
        double gearOilBar = nextCatastrophic ? 0.1 : Math.Round(nextOilPct <= CriticalGearOilThresholdPct ? 1.05 : (nextOilPct <= LowGearOilThresholdPct ? 2.15 : 3.25), 2);
        // BL-073: Predictive Drivetrain CMS — Leading-indicator ferrous micro-pitting progression
        // OilDebrisPpm climbs days ahead of CMS vibration spikes (stage 0..45 -> debris advisory GEAR-205 >= 65 ppm; stage > 45 -> spalling drives VIB-201 >= 2.8 mm/s)
        double pittingStressRate = isDirectDrive ? 0.0
            : ((boostExcessRatio > 0.0 ? 0.024 * (1.0 + boostExcessRatio * 10.0) : 0.0)
               + (nextOilPct <= 40.0 ? 0.018 : 0.0)
               + (gearOilTempC >= 84.0 ? 0.008 : 0.0)
               + (loadRatio >= 0.85 ? 0.0007 * wearMult : 0.0));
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
            if (!nextCatastrophic && !nextFire && !thermalTripOccurred)
            {
                var bearingTripStep = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
                    Preset: resolvedModel,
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
                    BladeIcePct: nextIcePct,
                    LeadingEdgeErosionPct: tel.LeadingEdgeErosionPct,
                    PitchReservePct: tel.PitchReservePct,
                    PitchBearingWearPct: internalState.PitchBearingWearPct,
                    DerateFactor: 0.0,
                    AlgoPitchBiasDeg: 0.0,
                    HwrtPitchExtraDeg: 0.0,
                    BreakerClosed: false,
                    HoldingBrakeEngaged: false,
                    Mode: RotorOperatingMode.NormalSpinDown,
                    StepMinutes: stepMinutes));
                tripSpinDownStep = bearingTripStep;
                rotorRpm = bearingTripStep.NextRpm;
                pitchDeg = bearingTripStep.NextPitchDeg;
                genRpm = bearingTripStep.NextGeneratorRpm;
            }
        }

        double rainErosionBoost = weather.PrecipitationMmph >= 1.0 ? 1.6 : 1.0;
        double lepProtectionScale = turbine.HasRetrofit("PROBLADE_LEP")
            ? 0.45
            : (turbine.LepCoatingActive ? 0.55 : 1.0);
        double nextLeadingEdgeErosion = Math.Clamp(tel.LeadingEdgeErosionPct + (0.0014 * stepMinutes * exposureWearFactor * highWindFactor * rainErosionBoost * lepProtectionScale * lidarWearDamping), 0.0, 100.0);
        double nextGearWear = nextCatastrophic ? 100.0 : Math.Clamp(tel.GearboxWearPct + (0.0018 * stepMinutes * wearMult * lidarWearDamping) + spallingWearExtra, 0.0, 100.0);
        double nextOilDebrisPpm = Math.Round(8.0 + (nextGearWear * 0.95) + (oilTempPenalty * 0.5) + (nextMicroPitting * 1.85), 1);
        double nextLubeFilterDpBar = Math.Round(0.35 + (nextGearWear * 0.018) + (nextMicroPitting * 0.014), 2);

        if ((modelCaps.HasOilDebrisMonitor || turbine.HasRetrofit("OIL_DEBRIS_CMS"))
            && AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.GearOilDebris, nextOilDebrisPpm, 65.0, 55.0))
        {
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbGearboxOilDebrisHigh(
                eventId: $"gear-205-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                debrisPpm: nextOilDebrisPpm,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).OilDebris,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoDrvt,
                readingValue: nextOilDebrisPpm,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).OilDebris, TurbineControllerIds.For(turbine.TurbineId).IoDrvt, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextOilDebrisPpm:F1} ppm (warn >= 65.0)")));
        }

        if (nextMicroPitting > 45.0
            && !nextCatastrophic
            && AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.VibWarn, gearVibMmS, TurbineSensorDescriptors.DrivetrainVibWarningMmS, TurbineSensorDescriptors.DrivetrainVibWarningMmS - 0.45))
        {
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbDrivetrainVibrationHigh(
                eventId: $"vib-201-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                vibMmS: gearVibMmS,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).CmsVib,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoDrvt,
                readingValue: gearVibMmS,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).CmsVib, TurbineControllerIds.For(turbine.TurbineId).IoDrvt, turbineArchetype: turbine.Archetype)));
        }
        double sealWearScale = turbine.HasRetrofit("NACELLE_WEATHER_SEALS") ? 0.60 : 1.0;
        double nextGenWear = Math.Clamp(tel.GeneratorWearPct + (0.0010 * stepMinutes * exposureWearFactor * sealWearScale * (0.6 + 0.4 * loadRatio)), 0.0, 100.0);
        double nextBrakeWear = Math.Clamp(tel.BrakePadWearPct + (nextCatastrophic ? 18.0 : 0.0004 * stepMinutes * highWindFactor), 0.0, 100.0);
        double nextYawWear = Math.Clamp(tel.YawWearPct + (0.0008 * stepMinutes * exposureWearFactor * sealWearScale), 0.0, 100.0);
        double nextConvWear = Math.Clamp(tel.ConverterWearPct + (0.0009 * stepMinutes * (0.5 + 0.5 * loadRatio)), 0.0, 100.0);

        double drivetrainWearForAcoustics = isDirectDrive ? nextGenWear : Math.Max(nextGearWear, nextGenWear * 0.5);
        double acousticNoiseDba = ComputeAcousticNoiseDba(
            rotorRpm,
            wind.EffectiveWindSpeedMps,
            nextLeadingEdgeErosion,
            gearVibMmS,
            turbine.PitchAlgorithm,
            isDirectDrive,
            hasSerratedBlades: turbine.HasRetrofit("SERRATED_BLADES"),
            lowNoiseActive: lowNoiseActive,
            drivetrainWearPct: drivetrainWearForAcoustics);

        // BL-075 / BL-181: Nighttime residential acoustic permit monitoring (> 100.0 dBA emits NOISE-201 & erodes sentiment)
        if (isNightWindow
            && weather.EffectiveResidentialNoisePermitEnabled
            && finalPowerMw > 0.1
            && AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.NoiseWarn, acousticNoiseDba, 100.01, 97.5))
        {
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbNightAcousticBreach(
                eventId: $"noise-201-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                noiseDba: acousticNoiseDba,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).RotorAcoust,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcPtch,
                readingValue: acousticNoiseDba,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).RotorAcoust, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype)));
        }
        // Yaw caliper drag wears yaw brake pads via YawBrakeDragMultiplier in Yaw.cs, not the main rotor holding brake (BL-183).
        double nextBrakeWearRounded = Math.Round(Math.Clamp(nextBrakeWear, 0.0, 100.0), 2);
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
        if (nextAbsTwist >= 2.8 && !turbine.IsYawUntwistSequenceActive && !nextCatastrophic && !nextFire && !thermalTripOccurred && !bearingTrippedNow)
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
                string autoTwistText = $"{nextCableTwist:+0.00;-0.00}";
                var autoUntwistMeta = OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).YawTwist, TurbineControllerIds.For(turbine.TurbineId).PlcYawn, turbineArchetype: turbine.Archetype);
                events.Add(needsSpinDown
                    ? ScadaEventEmitter.Turbine.EmitNtcTurbYawAutoStagedUntwistStarted(
                        eventId: $"yaw-auto-untwist-{turbine.TurbineId}-t{tick}",
                        tick: tick,
                        targetEntityId: turbine.TurbineId,
                        unitId: turbine.TurbineId,
                        twistDisplay: autoTwistText,
                        estMinutes: autoUntwistTicks,
                        metadata: autoUntwistMeta)
                    : ScadaEventEmitter.Turbine.EmitNtcTurbYawAutoUntwistStarted(
                        eventId: $"yaw-auto-untwist-{turbine.TurbineId}-t{tick}",
                        tick: tick,
                        targetEntityId: turbine.TurbineId,
                        unitId: turbine.TurbineId,
                        twistDisplay: autoTwistText,
                        estMinutes: autoUntwistTicks,
                        metadata: autoUntwistMeta));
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
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbYawTwistWarning(
                eventId: $"yaw-202-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                twistDisplay: $"{nextCableTwist:+0.00;-0.00;0.00}",
                sensorId: TurbineSensorIds.For(turbine.TurbineId).YawTwist,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcYawn,
                readingValue: nextCableTwist,
                metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Yaw Cable Twist Counter ({turbine.TurbineId})",
                    ["sensorId"] = TurbineSensorIds.For(turbine.TurbineId).YawTwist,
                    ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).PlcYawn
                }));
        }

        if (prevAbsTwist < TurbineSensorDescriptors.YawTwistCriticalTurns
            && nextAbsTwist >= TurbineSensorDescriptors.YawTwistCriticalTurns)
        {
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbYawTwistLimit(
                eventId: $"yaw-401-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                twistDisplay: $"{nextCableTwist:+0.00;-0.00;0.00}",
                sensorId: TurbineSensorIds.For(turbine.TurbineId).YawTwist,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcYawn,
                readingValue: nextCableTwist,
                metadata: new Dictionary<string, string>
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
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbBrakePadWearHigh(
                eventId: $"brake-202-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                wearPct: nextBrakeWearRounded,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).BrkWear,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoBrak,
                readingValue: nextBrakeWearRounded,
                metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Mechanical Brake Pad Wear Sensor ({turbine.TurbineId})",
                    ["sensorId"] = TurbineSensorIds.For(turbine.TurbineId).BrkWear,
                    ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).IoBrak
                }));
        }

        if (!nextFire
            && AlarmHysteresis.EvaluateRising(ref hystMask, (uint)TurbineAlarmHysteresisFlags.YawAmbientWarn, nextNacelleTempC, TurbineSensorDescriptors.NacelleAmbientTempWarningC, TurbineSensorDescriptors.NacelleAmbientTempWarningC - 4.0))
        {
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbNacelleAmbientHigh(
                eventId: $"yaw-201-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                nacelleTempC: nextNacelleTempC,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).NacEnv,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoNenv,
                readingValue: nextNacelleTempC,
                metadata: new Dictionary<string, string>
                {
                    ["sensorSource"] = $"Nacelle Environmental Thermal Probe ({turbine.TurbineId})",
                    ["sensorId"] = TurbineSensorIds.For(turbine.TurbineId).NacEnv,
                    ["controllerModuleId"] = TurbineControllerIds.For(turbine.TurbineId).IoNenv
                }));
        }
        internalState = internalState with { AlarmHysteresisMask = hystMask };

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
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbPitchReserveLow(
                eventId: $"pitch-201-wear-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                reservePct: nextPitchReserve,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).PitchResv,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcPtch,
                readingValue: nextPitchReserve,
                eventTypeOverride: "TURBINE_PITCH_RESERVE_WARNING",
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).PitchResv, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextPitchReserve:F1}% (warn <= 75.0%)")));
        }
        else if (prevPitchReserve > 50.0 && nextPitchReserve <= 50.0)
        {
            nextPitchLockout = true;
            opState = TurbineOperationalState.FAULT_TRIP;
            finalPowerMw = 0.0;
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbPitchLockoutCritical(
                eventId: $"pitch-401-wear-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                reservePct: nextPitchReserve,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).PitchResv,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcPtch,
                readingValue: nextPitchReserve,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).PitchResv, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextPitchReserve:F1}% (crit <= 50.0%)")));
        }
        else if (tel.BladePitchDeltaDeg < 3.0 && nextBladePitchDelta >= 3.0)
        {
            nextPitchLockout = true;
            opState = TurbineOperationalState.FAULT_TRIP;
            finalPowerMw = 0.0;
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbPitchAsymmetryLockout(
                eventId: $"pitch-402-asym-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                deltaDeg: nextBladePitchDelta,
                sensorId: TurbineSensorIds.For(turbine.TurbineId).PitchAsym,
                controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcPtch,
                readingValue: nextBladePitchDelta,
                metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).PitchAsym, TurbineControllerIds.For(turbine.TurbineId).PlcPtch, turbineArchetype: turbine.Archetype, readingDisplay: $"{nextBladePitchDelta:F2} deg (crit >= 3.00)")));
        }

        double nextReactiveMvar = nextCatastrophic || thermalTripOccurred
            ? 0.0
            : ComputeReactivePowerMvar(turbine, modelCaps, poiReactiveTargetMvar, fleetUnitCount, utilityBlackoutActive, isSpinningOnline: finalPowerMw > 0.01);
        double statcomConvThermalC = Math.Abs(nextReactiveMvar) * 2.4;
        double nextConvTempWithQ = Math.Round(nextConvTempC + statcomConvThermalC, 1);

        double nextHubAzimuthDeg = rotorRpm > 0.05
            ? Math.Round(NormalizeCompassDeg(tel.RotorHubAzimuthDeg + (rotorRpm * 6.0 * stepMinutes * 0.37)), 1)
            : NormalizeCompassDeg(tel.RotorHubAzimuthDeg);

        bool tripNeedsSpinDown = tripSpinDownStep.HasValue && !tripSpinDownStep.Value.ReachedStopped && !nextCatastrophic && !nextFire;
        if (tripNeedsSpinDown)
        {
            var (estPitchTicks, estBrakeTicks) = TurbineRotorDynamics.EstimateSpinDownTicks(
                turbine with
                {
                    BreakerClosed = false,
                    Telemetry = tel with
                    {
                        RotorRpm = rotorRpm,
                        PitchAngleDeg = pitchDeg,
                        BrakeDiscTempC = tripSpinDownStep!.Value.NextBrakeDiscTempC,
                        BrakePadWearPct = tripSpinDownStep.Value.NextBrakePadWearPct,
                        HoldingBrakeEngaged = tripSpinDownStep.Value.NextHoldingBrakeEngaged
                    }
                },
                models,
                wind.EffectiveWindSpeedMps,
                weather.AirDensityKgM3,
                isEmergencyBraking: false,
                stepMinutes: stepMinutes,
                ambientTempC: weather.AmbientTempC,
                pitchBearingWearPct: internalState.PitchBearingWearPct);
            nextTransitionPhase = tripSpinDownStep.Value.NextHoldingBrakeEngaged
                ? TurbineTransitionPhase.SPINNING_DOWN_BRAKE
                : TurbineTransitionPhase.SPINNING_DOWN_PITCH;
            nextTransitionTicks = Math.Max(1, tripSpinDownStep.Value.NextHoldingBrakeEngaged ? estBrakeTicks : estPitchTicks);
            nextTransitionTotal = nextTransitionTicks;
            nextSpinDownEmerg = false;
        }

        bool nextHoldingBrake = nextCatastrophic || nextFire
            ? true
            : (tripSpinDownStep.HasValue ? tripSpinDownStep.Value.NextHoldingBrakeEngaged : false);
        double nextBrakeDiscTempC = nextCatastrophic || nextFire
            ? Math.Round(weather.AmbientTempC + 95.0, 1)
            : (tripSpinDownStep.HasValue ? tripSpinDownStep.Value.NextBrakeDiscTempC : Math.Round(weather.AmbientTempC + 16.0, 1));
        double finalBrakePadWearPct = tripSpinDownStep.HasValue
            ? Math.Round(Math.Clamp(Math.Max(nextBrakeWearRounded, tripSpinDownStep.Value.NextBrakePadWearPct), 0.0, 100.0), 2)
            : nextBrakeWearRounded;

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
            HoldingBrakeEngaged = nextHoldingBrake,
            BrakePadWearPct = finalBrakePadWearPct,
            BrakeDiscTempC = nextBrakeDiscTempC,
            YawAngleDeg = yawStep.NextYawAngleDeg,
            YawErrorDeg = yawStep.NextYawErrorDeg,
            CableTwistTurns = nextCableTwist,
            TowerVibrationMmS = Math.Round(0.55 + (loadRatio * 0.45) + (wind.LocalTurbulenceRatio * 2.4) + (nextIcePct * 0.045) + hwrtTowerVibExtra + (pitchImbalanceExcess * 0.35), 2),
            YawWearPct = Math.Round(nextYawWear, 2),
            SmokeDetected = nextSmoke,
            ConverterTempC = nextConvTempWithQ,
            TransformerTempC = Math.Round(tel.TransformerTempC + ((Math.Max(weather.AmbientTempC + 4.0, weather.AmbientTempC + 28.0 + (loadRatio * 24.0) + (nextFoulingPct * 0.16)) - tel.TransformerTempC) * thermalAlphaMed), 1),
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

        if (!nextCatastrophic && !nextFire)
        {
            nextTel = TurbineRotorDynamics.ApplyPhysicalTransitionBounds(tel, nextTel, modelRotorPhysics, isEmergency: thermalTripOccurred, stepMinutes: stepMinutes);
        }

        return turbine with
        {
            OperationalState = opState,
            TransitionPhase = nextTransitionPhase,
            TransitionTicksRemaining = nextTransitionTicks,
            TransitionTotalTicks = nextTransitionTotal,
            SpinDownEmergencyBraking = nextSpinDownEmerg,
            ActivePowerMw = Math.Round(finalPowerMw, 3),
            OperatingHours = Math.Round(turbine.OperatingHours + (finalPowerMw > 0.01 ? stepMinutes / 60.0 : 0.0), 4),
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
