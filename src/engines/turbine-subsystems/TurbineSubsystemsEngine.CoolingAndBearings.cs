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
            double dustRate = Math.Max(0.0, weather.DustStormIntensityRatio) * 0.045;
            double smokeRate = Math.Max(0.0, weather.SmokePlumeDensityRatio) * 0.038;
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

            if (tel.CoolerTopDeltaTC > 5.0 && coolerTopDeltaTC <= 5.0 && loadRatio > 0.25)
            {
                events.Add(new EventEnvelope(
                    EventId: $"cool-204-{turbine.TurbineId}-t{tick}",
                    Tick: tick,
                    SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: turbine.TurbineId,
                    EventType: "COOLERTOP_REJECTION_DEGRADED",
                    Severity: AlarmSeverity.WARNING,
                    Visibility: EventVisibility.PLAYER_SCADA,
                    AlarmCode: "COOL-204",
                    Summary: $"{turbine.TurbineId}: External CoolerTop radiator heat rejection dropped to {coolerTopDeltaTC:F1} °C ΔT. Schedule radiator fin wash inspection.",
                    Metadata: new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = $"{turbine.TurbineId}-IO-NENV",
                        ["sensorId"] = $"{turbine.TurbineId}-CTOP-DT",
                        ["sensorSource"] = $"CoolerTop Heat Rejection Delta-T ({turbine.TurbineId}-IO-NENV)"
                    }));
            }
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
                    events.Add(new EventEnvelope(
                        EventId: $"cool-403-{turbine.TurbineId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: turbine.TurbineId,
                        EventType: "GEARBOX_COOLER_FLOW_CRITICAL",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "COOL-403",
                        Summary: $"{turbine.TurbineId}: Gearbox oil cooler flow critical ({gbxFlowPct:F0}%). Primary pump faulted.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = $"{turbine.TurbineId}-IO-DRVT",
                            ["sensorId"] = $"{turbine.TurbineId}-GBX-CFLW",
                            ["sensorSource"] = $"Gearbox Oil Cooler Flow Sensor ({turbine.TurbineId}-IO-DRVT)"
                        }));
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
                    events.Add(new EventEnvelope(
                        EventId: $"conv-202-{turbine.TurbineId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: turbine.TurbineId,
                        EventType: "CONVERTER_GLYCOL_PRESSURE_LOW",
                        Severity: AlarmSeverity.WARNING,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "CONV-202",
                        Summary: $"{turbine.TurbineId}: Converter glycol loop pressure low ({convPressureBar:F2} bar, warning <= 1.40 bar).",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-CONV",
                            ["sensorId"] = $"{turbine.TurbineId}-CONV-PBAR",
                            ["sensorSource"] = $"Converter Glycol Loop Pressure Sensor ({turbine.TurbineId}-PLC-CONV)"
                        }));
                }
                if (prevBar > 0.9 && convPressureBar <= 0.9)
                {
                    nextConvLowFault = true;
                    events.Add(new EventEnvelope(
                        EventId: $"conv-402-{turbine.TurbineId}-t{tick}",
                        Tick: tick,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: turbine.TurbineId,
                        EventType: "CONVERTER_GLYCOL_PRESSURE_CRITICAL",
                        Severity: AlarmSeverity.CRITICAL,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "CONV-402",
                        Summary: $"{turbine.TurbineId}: Converter glycol loop pressure critical ({convPressureBar:F2} bar). Coolant seepage loss detected.",
                        Metadata: new Dictionary<string, string>
                        {
                            ["controllerModuleId"] = $"{turbine.TurbineId}-PLC-CONV",
                            ["sensorId"] = $"{turbine.TurbineId}-CONV-PBAR",
                            ["sensorSource"] = $"Converter Glycol Loop Pressure Sensor ({turbine.TurbineId}-PLC-CONV)"
                        }));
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
}
