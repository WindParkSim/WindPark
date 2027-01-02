using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;

namespace WindPark.Engines.TurbineSubsystems;

public sealed partial class TurbineSubsystemsEngine
{
    private readonly record struct MultiLoopCoolingStepResult(
        double GearboxOilTempOffsetC,
        double StatorTempOffsetC,
        double ConverterTempOffsetC,
        double GearboxOilCoolerFlowPct,
        bool GearboxCoolerFanRunning,
        double GeneratorCoolingFlowPct,
        double ConverterGlycolPressureBar,
        bool ConverterPumpRunning,
        double CoolerTopDeltaTC,
        double BoostDrawMw,
        bool ConverterCoolantLowFault);

    /// <summary>
    /// Evaluates model-authentic multi-loop cooling physics, passive wind-driven CoolerTop heat rejection,
    /// fin fouling from dust/smoke/salt/icing, MANUAL_BOOST thermal margin &amp; wear, and standby pump failover (BL-137).
    /// </summary>
    private static MultiLoopCoolingStepResult EvaluateMultiLoopCoolingStep(
        TurbineUnitState turbine,
        ref TurbineInternalState internalState,
        TurbineModelCapabilities modelCaps,
        WeatherSiteState weather,
        double localWindMps,
        double loadRatio,
        double nextGenWear,
        double nextFoulingPct,
        double nextIcePct,
        int stepMinutes,
        long tick,
        List<EventEnvelope> events)
    {
        bool isDirectDrive = turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        var arch = modelCaps.EffectiveCoolingArchitecture(turbine.Archetype);
        bool hasExtendedUpgrade = turbine.HasRetrofit("HIGH_TEMP_COOLING");
        var tel = turbine.SafeTelemetry;

        double boostDrawMw = 0.0;
        double gbxTempOffsetC = 0.0;
        double statorTempOffsetC = 0.0;
        double convTempOffsetC = 0.0;

        // Hidden wear progression
        double gbxPumpWearDelta = 0.0;
        double fanWearDelta = 0.0;
        double convPumpWearDelta = 0.0;

        // 1. External CoolerTop / Roof Radiator Rejection & Fouling (strictly on the 7 verified models)
        double coolerTopDeltaTC = 0.0;
        double coolerTopTempAdjustmentC = 0.0;
        if (arch.HasFactoryCoolerTop)
        {
            double dustRate = Math.Max(0.0, weather.DustStormIntensityRatio) * 0.020;
            double smokeRate = Math.Max(0.0, weather.SmokePlumeDensityRatio) * 0.020;
            double saltRate = weather.SiteAccessMode == SiteAccessMode.OFFSHORE ? 0.0014 : 0.0;
            double iceRate = nextIcePct >= 15.0 ? 0.0045 : 0.0;
            double foulingAdd = (dustRate + smokeRate + saltRate + iceRate) * stepMinutes;
            double nextCtFouling = Math.Round(Math.Clamp(internalState.CoolerTopFoulingPct + foulingAdd, 0.0, 100.0), 3);
            internalState = internalState with { CoolerTopFoulingPct = nextCtFouling };

            double foulingEfficiency = Math.Clamp(1.0 - (nextCtFouling * 0.0072), 0.28, 1.0);
            double upgradeFactor = hasExtendedUpgrade ? 1.35 : 1.0;

            if (arch.CoolerTopKind == CoolerTopKind.VESTAS_PASSIVE_FREE_FLOW)
            {
                // Passive wind-driven Vestas CoolerTop: zero parasitic fan draw!
                double windFactor = Math.Clamp(0.55 + (localWindMps / 16.0), 0.55, 1.35);
                coolerTopDeltaTC = Math.Round(Math.Max(1.0, (4.0 + (loadRatio * 10.5)) * windFactor * upgradeFactor * foulingEfficiency), 1);
            }
            else
            {
                // External closed-loop liquid-to-air radiator (Cypress 6.1, SG 6.0-154, SG 18-260)
                coolerTopDeltaTC = Math.Round(Math.Max(1.0, (4.5 + (loadRatio * 11.5)) * upgradeFactor * foulingEfficiency), 1);
            }

            // Degraded fin efficiency elevates internal loop temps; extended upgrade lowers them
            double foulingHeatPenaltyC = (nextCtFouling * 0.14) * (hasExtendedUpgrade ? 0.72 : 1.0);
            double upgradeMarginC = hasExtendedUpgrade ? -4.0 : 0.0;
            coolerTopTempAdjustmentC = foulingHeatPenaltyC + upgradeMarginC;

            uint ctMask = internalState.AlarmHysteresisMask;
            if (loadRatio > 0.25 && AlarmHysteresis.EvaluateFalling(ref ctMask, (uint)TurbineAlarmHysteresisFlags.CoolerTopDeltaT, coolerTopDeltaTC, 5.0, 6.5))
            {
                events.Add(ScadaEventEmitter.Turbine.EmitAltTurbCoolertopRejectionLow(
                    eventId: $"cool-204-{turbine.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: turbine.TurbineId,
                    unitId: turbine.TurbineId,
                    deltaTC: coolerTopDeltaTC,
                    sensorId: TurbineSensorIds.For(turbine.TurbineId).CtopDt,
                    controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoNenv,
                    readingValue: coolerTopDeltaTC,
                    metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).CtopDt, TurbineControllerIds.For(turbine.TurbineId).IoNenv, turbineArchetype: turbine.Archetype)));
            }
            internalState = internalState with { AlarmHysteresisMask = ctMask };
        }
        else if (hasExtendedUpgrade)
        {
            // Non-CoolerTop models retain internal high-temp upgrade margin without roof radiator hardware
            coolerTopTempAdjustmentC = -4.0;
        }

        // 2. Gearbox Oil Cooling Loop (strictly geared models only)
        double gbxFlowPct = 0.0;
        bool gbxFanRunning = false;
        if (!isDirectDrive && arch.GearboxCoolingKind != GearboxCoolingKind.NONE)
        {
            bool boostGbx = turbine.GearboxCoolingMode == CoolingLoopMode.MANUAL_BOOST;
            bool priFaulted = turbine.GearboxPrimaryPumpFaulted;
            bool onStandby = turbine.GearboxActivePump == CoolingPumpSelection.STANDBY;
            bool passiveOilLoop = arch.CoolerTopKind == CoolerTopKind.VESTAS_PASSIVE_FREE_FLOW;

            if (priFaulted && !onStandby)
            {
                gbxFlowPct = Math.Round(Math.Clamp(18.0 - (internalState.GearboxPumpWearPct * 0.06), 8.0, 22.0), 1);
                gbxTempOffsetC += 16.0;
                if (tel.GearboxOilCoolerFlowPct > 30.0)
                {
                    events.Add(ScadaEventEmitter.Turbine.EmitAltTurbGearboxCoolerFlowCritical(
                        eventId: $"cool-403-{turbine.TurbineId}-t{tick}",
                        tick: tick,
                        targetEntityId: turbine.TurbineId,
                        unitId: turbine.TurbineId,
                        flowPct: gbxFlowPct,
                        sensorId: TurbineSensorIds.For(turbine.TurbineId).GbxCflw,
                        controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).IoDrvt,
                        readingValue: gbxFlowPct,
                        metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).GbxCflw, TurbineControllerIds.For(turbine.TurbineId).IoDrvt, turbineArchetype: turbine.Archetype)));
                }
            }
            else
            {
                gbxFlowPct = boostGbx
                    ? 100.0
                    : Math.Round(Math.Clamp((onStandby ? 93.0 : 96.0) - (internalState.GearboxPumpWearPct * 0.14), 50.0, 100.0), 1);
            }

            if (turbine.GearboxFanFaulted)
            {
                gbxFanRunning = false;
                gbxTempOffsetC += 11.0;
            }
            else
            {
                gbxFanRunning = !passiveOilLoop && (boostGbx || loadRatio > 0.15 || weather.AmbientTempC >= 20.0);
            }

            if (boostGbx)
            {
                gbxTempOffsetC -= 6.0;
                if (!passiveOilLoop)
                {
                    boostDrawMw += 0.015;
                }
                else
                {
                    // Vestas free-flow passive radiator still boosts oil pump circulation at low draw (zero fan draw)
                    boostDrawMw += 0.004;
                }
                gbxPumpWearDelta = 0.0018 * stepMinutes;
                fanWearDelta += passiveOilLoop ? 0.0 : 0.0014 * stepMinutes;
            }
            else
            {
                gbxPumpWearDelta = 0.0010 * stepMinutes;
                fanWearDelta += passiveOilLoop ? 0.0 : 0.0007 * stepMinutes;
            }

            gbxTempOffsetC += coolerTopTempAdjustmentC * 0.65;
        }

        // 3. Generator Cooling Loop
        bool boostGen = turbine.GeneratorCoolingMode == CoolingLoopMode.MANUAL_BOOST;
        bool passiveGenCooler = arch.CoolerTopKind == CoolerTopKind.VESTAS_PASSIVE_FREE_FLOW;
        double genFlowPct;
        if (turbine.GeneratorFanFaulted)
        {
            genFlowPct = Math.Round(Math.Clamp(48.0 - (nextFoulingPct * 0.15), 25.0, 52.0), 1);
            statorTempOffsetC += 13.0;
        }
        else
        {
            genFlowPct = boostGen
                ? 100.0
                : Math.Round(Math.Clamp(98.0 - (nextGenWear * 0.15) - (nextFoulingPct * 0.55), 25.0, 100.0), 1);
        }

        if (boostGen)
        {
            statorTempOffsetC -= 5.5;
            boostDrawMw += passiveGenCooler ? 0.005 : 0.014;
            fanWearDelta += passiveGenCooler ? 0.0 : 0.0017 * stepMinutes;
        }
        else
        {
            fanWearDelta += passiveGenCooler ? 0.0 : 0.0008 * stepMinutes;
        }
        statorTempOffsetC += coolerTopTempAdjustmentC;

        // 4. Power Converter / IGBT Liquid-Cooling Loop
        double convPressureBar = tel.ConverterGlycolPressureBar;
        bool convPumpRunning = false;
        bool nextConvLowFault = turbine.ConverterCoolantLowFault;
        if (arch.ConverterCoolingKind == ConverterCoolingKind.LIQUID_GLYCOL_LOOP)
        {
            bool boostConv = turbine.ConverterCoolingMode == CoolingLoopMode.MANUAL_BOOST;
            bool priFaulted = turbine.ConverterPrimaryPumpFaulted;
            bool onStandby = turbine.ConverterActivePump == CoolingPumpSelection.STANDBY;

            // Coolant seepage drains loop pressure slowly until serviced
            if (internalState.ConverterCoolantSeepageRate > 0.0)
            {
                double prevBar = convPressureBar;
                convPressureBar = Math.Round(Math.Clamp(convPressureBar - (internalState.ConverterCoolantSeepageRate * stepMinutes), 0.2, 3.0), 2);
                if (prevBar > 1.4 && convPressureBar <= 1.4)
                {
                    events.Add(ScadaEventEmitter.Turbine.EmitAltTurbConverterGlycolLow(
                        eventId: $"conv-202-{turbine.TurbineId}-t{tick}",
                        tick: tick,
                        targetEntityId: turbine.TurbineId,
                        unitId: turbine.TurbineId,
                        pressureBar: convPressureBar,
                        sensorId: TurbineSensorIds.For(turbine.TurbineId).ConvPbar,
                        controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                        readingValue: convPressureBar,
                        metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).ConvPbar, TurbineControllerIds.For(turbine.TurbineId).PlcConv, turbineArchetype: turbine.Archetype)));
                }
                if (prevBar > 0.9 && convPressureBar <= 0.9)
                {
                    nextConvLowFault = true;
                    events.Add(ScadaEventEmitter.Turbine.EmitAltTurbConverterGlycolCritical(
                        eventId: $"conv-402-{turbine.TurbineId}-t{tick}",
                        tick: tick,
                        targetEntityId: turbine.TurbineId,
                        unitId: turbine.TurbineId,
                        pressureBar: convPressureBar,
                        sensorId: TurbineSensorIds.For(turbine.TurbineId).ConvPbar,
                        controllerModuleId: TurbineControllerIds.For(turbine.TurbineId).PlcConv,
                        readingValue: convPressureBar,
                        metadata: OtMetadata.ForSensor(TurbineSensorIds.For(turbine.TurbineId).ConvPbar, TurbineControllerIds.For(turbine.TurbineId).PlcConv, turbineArchetype: turbine.Archetype)));
                }
            }

            if (priFaulted && !onStandby)
            {
                convPumpRunning = false;
                convTempOffsetC += 14.0;
            }
            else
            {
                convPumpRunning = true;
            }

            if (nextConvLowFault || convPressureBar <= 0.9)
            {
                convTempOffsetC += 16.0;
            }

            if (boostConv)
            {
                convTempOffsetC -= 5.0;
                boostDrawMw += 0.010;
                convPumpWearDelta = 0.0018 * stepMinutes;
            }
            else
            {
                convPumpWearDelta = 0.0009 * stepMinutes;
            }
            convTempOffsetC += coolerTopTempAdjustmentC * 0.85;
        }
        else
        {
            // Air-cooled converter stack on compact/legacy models
            convTempOffsetC += coolerTopTempAdjustmentC * 0.50;
            convPressureBar = 0.0;
        }

        internalState = internalState with
        {
            GearboxPumpWearPct = Math.Round(Math.Clamp(internalState.GearboxPumpWearPct + gbxPumpWearDelta, 0.0, 100.0), 3),
            CoolingFanWearPct = Math.Round(Math.Clamp(internalState.CoolingFanWearPct + fanWearDelta, 0.0, 100.0), 3),
            ConverterPumpWearPct = Math.Round(Math.Clamp(internalState.ConverterPumpWearPct + convPumpWearDelta, 0.0, 100.0), 3)
        };

        return new MultiLoopCoolingStepResult(
            GearboxOilTempOffsetC: gbxTempOffsetC,
            StatorTempOffsetC: statorTempOffsetC,
            ConverterTempOffsetC: convTempOffsetC,
            GearboxOilCoolerFlowPct: gbxFlowPct,
            GearboxCoolerFanRunning: gbxFanRunning,
            GeneratorCoolingFlowPct: genFlowPct,
            ConverterGlycolPressureBar: convPressureBar,
            ConverterPumpRunning: convPumpRunning,
            CoolerTopDeltaTC: coolerTopDeltaTC,
            BoostDrawMw: Math.Round(boostDrawMw, 4),
            ConverterCoolantLowFault: nextConvLowFault);
    }

    // ---- BL-114: 5 Hidden Bearing Assemblies, Observable Sensor Clues & 3-Stage Escalation ----

    private readonly record struct BearingStepResult(
        double MainBearingTempExtraC,
        double GenBearingTempExtraC,
        double VibrationExtraMmS,
        double YawMotorTempExtraC,
        bool Stage2TripTriggered,
        BearingAssemblyKind TrippedAssembly,
        string TripSummary);

    private static BearingStepResult EvaluateBearingWearAndEscalationStep(
        TurbineUnitState turbine,
        ref TurbineInternalState internalState,
        TurbineModelCapabilities modelCaps,
        double loadRatio,
        double localTurbulenceRatio,
        double oilTempC,
        double oilLevelPct,
        double statorTempC,
        double nextIcePct,
        int currentDay,
        int stepMinutes,
        ISeededRng rng,
        long tick,
        List<EventEnvelope> events)
    {
        bool isDirectDrive = turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS;
        double jitter = 0.85 + (rng.NextUnitDouble() * 0.30);

        // ~3-4x real-world accelerated career pacing (heavy-crane swaps remain rare across healthy fleets)
        double mainRate = (0.000045 + (localTurbulenceRatio * 0.00018) + (nextIcePct * 0.000003)) * (0.5 + 0.5 * loadRatio) * jitter;

        int oilChangeLimitDays = (modelCaps.HasOilDebrisMonitor || turbine.HasRetrofit("OIL_DEBRIS_CMS")) ? 540 : 360;
        bool oilChangeOverdue = !isDirectDrive && (currentDay - turbine.LastGearboxOilChangeDay) > oilChangeLimitDays;
        double gbxRate = isDirectDrive
            ? 0.0
            : ((0.000095 * (0.6 + 0.4 * loadRatio))
               + (oilTempC >= 70.0 ? 0.00024 : 0.0)
               + (oilLevelPct <= 35.0 ? 0.00038 : 0.0)
               + (oilChangeOverdue ? 0.00022 : 0.0)) * jitter;

        bool complianceOverdue = currentDay > turbine.NextComplianceDueDay + 7;
        double genRate = (0.000062 + (statorTempC >= 90.0 ? 0.00016 : 0.0) + (complianceOverdue ? 0.00014 : 0.0)) * (0.55 + 0.45 * loadRatio) * jitter;

        bool pitchExerciseOverdue = (currentDay - turbine.LastPitchExerciseDay) > 30;
        double pitchRate = (0.000035 + (pitchExerciseOverdue ? 0.00018 : 0.0) + (localTurbulenceRatio < 0.08 ? 0.00004 : 0.0)) * jitter;

        double dragMult = Math.Max(1.0, internalState.YawBrakeDragMultiplier);
        double yawRate = (0.000018 * dragMult + (turbine.YawBrakeDragActive ? 0.00009 : 0.0)) * jitter;

        double nextMain = Math.Round(Math.Clamp(internalState.MainBearingWearPct + (mainRate * stepMinutes), 0.0, 100.0), 4);
        double nextGbx = isDirectDrive
            ? 0.0
            : Math.Round(Math.Clamp(Math.Max(internalState.GearboxBearingWearPct + (gbxRate * stepMinutes), internalState.BearingMicroPittingStage * 0.65), 0.0, 100.0), 4);
        double nextGen = Math.Round(Math.Clamp(internalState.GeneratorBearingWearPct + (genRate * stepMinutes), 0.0, 100.0), 4);
        double nextPitch = Math.Round(Math.Clamp(internalState.PitchBearingWearPct + (pitchRate * stepMinutes), 0.0, 100.0), 4);
        double nextYaw = Math.Round(Math.Clamp(internalState.YawBearingWearPct + (yawRate * stepMinutes), 0.0, 100.0), 4);

        internalState = internalState with
        {
            MainBearingWearPct = nextMain,
            GearboxBearingWearPct = nextGbx,
            GeneratorBearingWearPct = nextGen,
            PitchBearingWearPct = nextPitch,
            YawBearingWearPct = nextYaw
        };

        // Observable continuous sensor clues (zero hidden wear % exposure)
        double mainExtraC = Math.Round(nextMain * 0.24, 1);
        double genExtraC = Math.Round(nextGen * 0.30, 1);
        double vibExtraMmS = Math.Round(Math.Max(nextMain, Math.Max(nextGbx, nextGen)) * 0.032, 2);
        double yawMotorExtraC = Math.Round(nextYaw * 0.18, 1);

        // Stage-2 protective trip (>= 80% hidden wear on any assembly while running online)
        const double Stage2TripThreshold = 80.0;
        BearingAssemblyKind tripped = BearingAssemblyKind.NONE;
        if (nextMain >= Stage2TripThreshold) tripped = BearingAssemblyKind.MAIN_SHAFT;
        else if (!isDirectDrive && nextGbx >= Stage2TripThreshold) tripped = BearingAssemblyKind.GEARBOX;
        else if (nextGen >= Stage2TripThreshold) tripped = BearingAssemblyKind.GENERATOR;
        else if (nextPitch >= Stage2TripThreshold) tripped = BearingAssemblyKind.PITCH;
        else if (nextYaw >= Stage2TripThreshold) tripped = BearingAssemblyKind.YAW;

        if (tripped != BearingAssemblyKind.NONE && !turbine.BearingOverridableTripActive)
        {
            internalState = internalState with { TrippedBearingAssembly = tripped };
            string bearingTripKey = tripped switch
            {
                BearingAssemblyKind.MAIN_SHAFT => "bearing_trip.main_shaft",
                BearingAssemblyKind.GEARBOX => "bearing_trip.gearbox",
                BearingAssemblyKind.GENERATOR => "bearing_trip.generator",
                BearingAssemblyKind.PITCH => "bearing_trip.pitch",
                _ => "bearing_trip.yaw"
            };
            string brgCtrlId = tripped == BearingAssemblyKind.GENERATOR
                ? TurbineControllerIds.For(turbine.TurbineId).IoGenr
                : (tripped == BearingAssemblyKind.YAW ? TurbineControllerIds.For(turbine.TurbineId).PlcYawn : TurbineControllerIds.For(turbine.TurbineId).IoDrvt);
            string brgSensId = tripped == BearingAssemblyKind.GENERATOR
                ? TurbineSensorIds.For(turbine.TurbineId).GbrgRtd
                : (tripped == BearingAssemblyKind.MAIN_SHAFT ? TurbineSensorIds.For(turbine.TurbineId).MbrgRtd : TurbineSensorIds.For(turbine.TurbineId).CmsVib);
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbBearingProtectiveTrip(
                eventId: $"brg-401-{turbine.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: turbine.TurbineId,
                unitId: turbine.TurbineId,
                bearingTripKey: bearingTripKey,
                sensorId: brgSensId,
                controllerModuleId: brgCtrlId,
                metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = brgCtrlId,
                    ["sensorId"] = brgSensId,
                    ["sensorSource"] = "Bearing Condition Monitoring Protection"
                }));

            return new BearingStepResult(mainExtraC, genExtraC, vibExtraMmS, yawMotorExtraC, true, tripped, bearingTripKey);
        }

        return new BearingStepResult(mainExtraC, genExtraC, vibExtraMmS, yawMotorExtraC, false, BearingAssemblyKind.NONE, string.Empty);
    }

    private static string BuildBearingDiagnosticFinding(TurbineUnitState turbine, TurbineInternalState internalState)
    {
        var findings = new List<string>(5);
        if (internalState.MainBearingWearPct >= 35.0) findings.Add("Main shaft bearing shows early spalling / grease discoloration");
        if (turbine.Archetype != DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS && internalState.GearboxBearingWearPct >= 35.0) findings.Add("Gearbox bearing raceways show elevated micropitting debris");
        if (internalState.GeneratorBearingWearPct >= 35.0) findings.Add("Generator DE/NDE bearing shows electrical fluting / shaft-brush wear");
        if (internalState.PitchBearingWearPct >= 35.0) findings.Add("Pitch bearing root seal seepage / false-brinelling indicators observed");
        if (internalState.YawBearingWearPct >= 35.0) findings.Add("Yaw bearing deck shows uneven grease distribution / slewing wear");
        return findings.Count == 0 ? string.Empty : $" Bearing findings: {string.Join("; ", findings)}.";
    }

    private static void ApplyBearingReplacementReset(
        ref TurbineUnitState current,
        ref TurbineInternalState internalState,
        BearingAssemblyKind assembly,
        WeatherSiteState weather,
        int currentDay)
    {
        var tel = current.SafeTelemetry;
        switch (assembly)
        {
            case BearingAssemblyKind.MAIN_SHAFT:
                internalState = internalState with { MainBearingWearPct = 0.0 };
                tel = tel with { MainBearingTempC = Math.Min(tel.MainBearingTempC, Math.Max(42.0, weather.AmbientTempC + 20.0)) };
                break;
            case BearingAssemblyKind.GEARBOX:
                internalState = internalState with { GearboxBearingWearPct = 0.0, BearingMicroPittingStage = 0.0 };
                tel = tel with
                {
                    OilDebrisPpm = 8.0,
                    LubeFilterDeltaPBar = 0.35,
                    GearboxVibrationMmS = Math.Min(tel.GearboxVibrationMmS, 1.2),
                    GearboxOilTempC = Math.Min(tel.GearboxOilTempC, Math.Max(42.0, weather.AmbientTempC + 28.0)),
                    GearboxLastServiceDay = currentDay
                };
                break;
            case BearingAssemblyKind.GENERATOR:
                internalState = internalState with { GeneratorBearingWearPct = 0.0 };
                tel = tel with
                {
                    GenBearingDeTempC = Math.Min(tel.GenBearingDeTempC, Math.Max(42.0, weather.AmbientTempC + 22.0)),
                    GenBearingNdeTempC = Math.Min(tel.GenBearingNdeTempC, Math.Max(38.0, weather.AmbientTempC + 18.0)),
                    GeneratorLastServiceDay = currentDay
                };
                break;
            case BearingAssemblyKind.PITCH:
                internalState = internalState with { PitchBearingWearPct = 0.0 };
                current = current with { LastPitchExerciseDay = currentDay };
                break;
            case BearingAssemblyKind.YAW:
                internalState = internalState with { YawBearingWearPct = 0.0, YawBrakeDragMultiplier = 1.0 };
                tel = tel with { YawMotorTempC = Math.Min(tel.YawMotorTempC, Math.Max(28.0, weather.AmbientTempC + 8.0)) };
                break;
        }

        if (internalState.TrippedBearingAssembly == assembly || assembly != BearingAssemblyKind.NONE)
        {
            internalState = internalState with { BearingTripOverrideCount = 0, TrippedBearingAssembly = BearingAssemblyKind.NONE };
        }

        current = current with
        {
            BearingOverridableTripActive = false,
            CatastrophicFailure = current.NacelleFireActive ? current.CatastrophicFailure : false,
            OverallHealthPct = Math.Min(100.0, Math.Max(current.OverallHealthPct, 90.0)),
            LastServiceDay = currentDay,
            Telemetry = tel
        };
    }

    private static bool TryHandlePhase4WorkOrderTemplate(
        string? templateId,
        ref TurbineUnitState current,
        ref TurbineInternalState internalState,
        ref TurbineComponentTelemetry tel,
        WeatherSiteState weather,
        EventEnvelope ev,
        long tick,
        int currentDay,
        int currentMin,
        List<EventEnvelope> events)
    {
        if (string.IsNullOrWhiteSpace(templateId)) return false;

        if (string.Equals(templateId, "pw-gearbox-full-oil-change", StringComparison.OrdinalIgnoreCase))
        {
            tel = tel with
            {
                GearboxOilLevelPct = 100.0,
                OilDebrisPpm = 8.0,
                LubeFilterDeltaPBar = 0.35,
                GearboxOilTempC = Math.Min(tel.GearboxOilTempC, Math.Max(42.0, weather.AmbientTempC + 28.0)),
                GearboxOilPressureBar = 3.3,
                GearboxLastServiceDay = currentDay
            };
            internalState = internalState with { BearingMicroPittingStage = Math.Max(0.0, internalState.BearingMicroPittingStage - 25.0) };
            current = current with { LastGearboxOilChangeDay = currentDay, OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 14.0), LastServiceDay = currentDay, LastServiceMinuteOfDay = currentMin, Telemetry = tel };
            events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbGearboxFullOilChangeOk(
                eventId: $"gear-full-oil-{current.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                unitId: current.TurbineId,
                dayNumber: currentDay,
                metadata: BuildWorkOrderMetadata(ev.Metadata!, "Field Crew Oil Change")));
            return true;
        }

        if (string.Equals(templateId, "pw-gearbox-bearing-overhaul", StringComparison.OrdinalIgnoreCase)
            || string.Equals(templateId, "ec-gearbox-bearing-overhaul", StringComparison.OrdinalIgnoreCase))
        {
            if (IsFinalShiftCompletion(ev.Metadata))
            {
                ApplyBearingReplacementReset(ref current, ref internalState, BearingAssemblyKind.GEARBOX, weather, currentDay);
                tel = current.SafeTelemetry;
                events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbGearboxBearingOverhaulOk(
                    eventId: $"brg-gbx-ok-{current.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: current.TurbineId,
                    unitId: current.TurbineId,
                    metadata: BuildWorkOrderMetadata(ev.Metadata!, "Bearing Overhaul Team")));
            }
            return true;
        }

        if (string.Equals(templateId, "pw-generator-bearing-swap", StringComparison.OrdinalIgnoreCase)
            || string.Equals(templateId, "ec-generator-bearing-swap", StringComparison.OrdinalIgnoreCase))
        {
            if (IsFinalShiftCompletion(ev.Metadata))
            {
                ApplyBearingReplacementReset(ref current, ref internalState, BearingAssemblyKind.GENERATOR, weather, currentDay);
                tel = current.SafeTelemetry;
                events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbGenBearingSwapOk(
                    eventId: $"brg-gen-ok-{current.TurbineId}-t{tick}",
                    tick: tick,
                    targetEntityId: current.TurbineId,
                    unitId: current.TurbineId,
                    metadata: BuildWorkOrderMetadata(ev.Metadata!, "Generator Bearing Team")));
            }
            return true;
        }

        if (string.Equals(templateId, "pw-cooling-pump-overhaul", StringComparison.OrdinalIgnoreCase))
        {
            internalState = internalState with { GearboxPumpWearPct = 0.0, ConverterPumpWearPct = 0.0 };
            tel = tel with
            {
                GearboxOilCoolerFlowPct = current.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 0.0 : 96.0,
                GearboxOilTempC = Math.Min(tel.GearboxOilTempC, Math.Max(42.0, weather.AmbientTempC + 30.0)),
                ConverterPumpRunning = true,
                ConverterTempC = Math.Min(tel.ConverterTempC, Math.Max(weather.AmbientTempC + 22.0, 52.0))
            };
            current = current with { GearboxPrimaryPumpFaulted = false, GearboxActivePump = CoolingPumpSelection.PRIMARY, ConverterPrimaryPumpFaulted = false, ConverterActivePump = CoolingPumpSelection.PRIMARY, OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 8.0), LastServiceDay = currentDay, LastServiceMinuteOfDay = currentMin, Telemetry = tel };
            events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbCoolingPumpOverhaulOk(
                eventId: $"cool-pump-ok-{current.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                unitId: current.TurbineId,
                metadata: BuildWorkOrderMetadata(ev.Metadata!, "Field Crew Pump Overhaul")));
            return true;
        }

        if (string.Equals(templateId, "pw-cooling-fan-contactor-service", StringComparison.OrdinalIgnoreCase))
        {
            internalState = internalState with { CoolingFanWearPct = 0.0 };
            tel = tel with
            {
                CoolingFlowPct = 100.0,
                GearboxCoolerFanRunning = current.Archetype != DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS,
                StatorWindingTempC = Math.Min(tel.StatorWindingTempC, Math.Max(weather.AmbientTempC + 25.0, 58.0)),
                GearboxOilTempC = Math.Min(tel.GearboxOilTempC, Math.Max(42.0, weather.AmbientTempC + 30.0))
            };
            current = current with { GeneratorFanFaulted = false, GearboxFanFaulted = false, OverallHealthPct = Math.Min(100.0, current.OverallHealthPct + 6.0), LastServiceDay = currentDay, LastServiceMinuteOfDay = currentMin, Telemetry = tel };
            events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbCoolingFanServiceOk(
                eventId: $"cool-fan-ok-{current.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                unitId: current.TurbineId,
                metadata: BuildWorkOrderMetadata(ev.Metadata!, "Field Crew Fan Service")));
            return true;
        }

        if (string.Equals(templateId, "pw-converter-glycol-service", StringComparison.OrdinalIgnoreCase))
        {
            internalState = internalState with { ConverterCoolantSeepageRate = 0.0 };
            tel = tel with
            {
                ConverterGlycolPressureBar = 2.4,
                ConverterPumpRunning = true,
                ConverterCoolantTempC = Math.Min(tel.ConverterCoolantTempC, Math.Max(weather.AmbientTempC + 16.0, 42.0)),
                ConverterTempC = Math.Min(tel.ConverterTempC, Math.Max(weather.AmbientTempC + 18.0, 48.0)),
                ConverterLastServiceDay = currentDay
            };
            current = current with { ConverterCoolantLowFault = false, LastServiceDay = currentDay, LastServiceMinuteOfDay = currentMin, Telemetry = tel };
            events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbConverterGlycolServiceOk(
                eventId: $"conv-glyc-ok-{current.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                unitId: current.TurbineId,
                metadata: BuildWorkOrderMetadata(ev.Metadata!, "Field Crew Glycol Service")));
            return true;
        }

        if (string.Equals(templateId, "pw-coolertop-fin-wash", StringComparison.OrdinalIgnoreCase))
        {
            internalState = internalState with { CoolerTopFoulingPct = 0.0 };
            tel = tel with
            {
                CoolerTopDeltaTC = Math.Max(tel.CoolerTopDeltaTC, 12.5),
                StatorWindingTempC = Math.Min(tel.StatorWindingTempC, Math.Max(weather.AmbientTempC + 25.0, 58.0)),
                ConverterTempC = Math.Min(tel.ConverterTempC, Math.Max(weather.AmbientTempC + 22.0, 52.0)),
                GearboxOilTempC = Math.Min(tel.GearboxOilTempC, Math.Max(weather.AmbientTempC + 30.0, 56.0))
            };
            current = current with { ThermalDerateActive = false, AmbientThermalDeratePct = 0.0, LastServiceDay = currentDay, LastServiceMinuteOfDay = currentMin, Telemetry = tel };
            events.Add(ScadaEventEmitter.Turbine.EmitMsgTurbCoolertopFinWashOk(
                eventId: $"cool-wash-ok-{current.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                unitId: current.TurbineId,
                metadata: BuildWorkOrderMetadata(ev.Metadata!, "Field Crew Radiator Wash")));
            return true;
        }

        return false;
    }

    private static bool IsFinalShiftCompletion(IReadOnlyDictionary<string, string>? metadata) =>
        metadata is null
        || !metadata.TryGetValue("phaseIndex", out var rawPi)
        || !metadata.TryGetValue("phaseTotalCount", out var rawPt)
        || !int.TryParse(rawPi, out int pi)
        || !int.TryParse(rawPt, out int pt)
        || pi >= pt;

    private static void HandleSetCoolingLoopModeCommand(
        CommandEnvelope cmd,
        ref TurbineUnitState current,
        long tick,
        List<EventEnvelope> events)
    {
        if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
            && TurbineLockoutPolicy.TryGetStandardSubsystemControlBlocker(current, "Cooling loop mode", false, false, false, out string blockReason, out _))
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, blockReason));
            return;
        }
        if (cmd.Payload.TryGetValue("loop", out var rawLoop)
            && Enum.TryParse<CoolingLoopKind>(rawLoop, true, out var loop)
            && cmd.Payload.TryGetValue("mode", out var rawMode)
            && Enum.TryParse<CoolingLoopMode>(rawMode, true, out var mode))
        {
            if (loop == CoolingLoopKind.GEARBOX_OIL && current.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
            {
                events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Direct-drive unit has no gearbox oil cooling loop."));
                return;
            }
            current = loop switch
            {
                CoolingLoopKind.GEARBOX_OIL => current with { GearboxCoolingMode = mode },
                CoolingLoopKind.GENERATOR => current with { GeneratorCoolingMode = mode },
                CoolingLoopKind.CONVERTER_GLYCOL => current with { ConverterCoolingMode = mode },
                _ => current
            };
            events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED, $"{current.TurbineId}: {loop} cooling set to {mode}."));
        }
    }

    private static void HandleSwitchCoolingStandbyPumpCommand(
        CommandEnvelope cmd,
        ref TurbineUnitState current,
        TurbineModelCapabilities? capabilities,
        long tick,
        List<EventEnvelope> events)
    {
        if (cmd.Issuer != CommandIssuer.DEBUG_TOOLS
            && TurbineLockoutPolicy.TryGetStandardSubsystemControlBlocker(current, "Cooling pump switchover", false, false, false, out string blockReason, out _))
        {
            events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, blockReason));
            return;
        }
        if (cmd.Payload.TryGetValue("loop", out var rawLoop)
            && Enum.TryParse<CoolingLoopKind>(rawLoop, true, out var loop)
            && cmd.Payload.TryGetValue("pump", out var rawPump)
            && Enum.TryParse<CoolingPumpSelection>(rawPump, true, out var pump))
        {
            var arch = (capabilities ?? TurbineModelCapabilities.DefaultFor(current.Archetype)).EffectiveCoolingArchitecture(current.Archetype);
            if (pump == CoolingPumpSelection.STANDBY && !arch.HasDualRedundantPumps)
            {
                events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Model lacks dual redundant cooling pumps."));
                return;
            }
            if (loop == CoolingLoopKind.GEARBOX_OIL)
            {
                if (current.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
                {
                    events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: Direct-drive unit has no gearbox oil pump."));
                    return;
                }
                current = current with { GearboxActivePump = pump };
            }
            else if (loop == CoolingLoopKind.CONVERTER_GLYCOL)
            {
                current = current with { ConverterActivePump = pump };
            }
            events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.COMPLETED, $"{current.TurbineId}: {loop} switched to {pump} pump."));
        }
    }

    private static bool TryHandleBearingTripRestartOverride(
        CommandEnvelope cmd,
        ref TurbineUnitState current,
        ref TurbineInternalState internalState,
        long tick,
        List<EventEnvelope> events)
    {
        if (!current.BearingOverridableTripActive) return false;
        int nextCount = internalState.BearingTripOverrideCount + 1;
        internalState = internalState with { BearingTripOverrideCount = nextCount };
        if (nextCount >= 2)
        {
            current = current with
            {
                BearingOverridableTripActive = false,
                CatastrophicFailure = true,
                BreakerClosed = false,
                OperationalState = TurbineOperationalState.FAULT_TRIP,
                ActivePowerMw = 0.0,
                OverallHealthPct = Math.Min(current.OverallHealthPct, 12.0),
                Telemetry = current.SafeTelemetry with { HoldingBrakeEngaged = true, RotorRpm = 0.0, GeneratorRpm = 0.0 }
            };
            events.Add(ScadaEventEmitter.Turbine.EmitAltTurbBearingCatastrophicSeizure(
                eventId: $"brg-501-{current.TurbineId}-t{tick}",
                tick: tick,
                targetEntityId: current.TurbineId,
                unitId: current.TurbineId,
                sensorId: TurbineSensorIds.For(current.TurbineId).CmsVib,
                controllerModuleId: TurbineControllerIds.For(current.TurbineId).IoDrvt,
                metadata: new Dictionary<string, string>
                {
                    ["controllerModuleId"] = TurbineControllerIds.For(current.TurbineId).IoDrvt,
                    ["sensorId"] = TurbineSensorIds.For(current.TurbineId).CmsVib,
                    ["sensorSource"] = "Bearing Protection System"
                }));
            events.Add(ActionButtonCatalog.CreateReceiptEvent(tick, EngineId.TURBINE_SUBSYSTEMS, cmd, ActuatorProgressState.REJECTED, $"{current.TurbineId}: BRG-501 catastrophic bearing seizure."));
            return true;
        }
        current = current with { BearingOverridableTripActive = false };
        events.Add(ScadaEventEmitter.Turbine.EmitAltTurbBearingTripOverridden(
            eventId: $"brg-202-{current.TurbineId}-t{tick}",
            tick: tick,
            targetEntityId: current.TurbineId,
            unitId: current.TurbineId,
            overrideCount: nextCount,
            metadata: new Dictionary<string, string> { ["sensorSource"] = "Bearing Protection System" }));
        return false;
    }
}
