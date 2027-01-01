using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;

namespace WindPark.TurbinePhysicsLab;

/// <summary>
/// High-resolution (default 0.1 s) RK2 midpoint aero-thermal reference solver implementing:
/// - Smooth Cq(lambda, beta) torque curve with strict feather-before-deceleration causality
/// - Freewheeling windmilling idle equilibrium when feathered with brake open
/// - Natural load-rejection RPM surge when breaker trips under load
/// - Rate-limited pitch actuator with reserve/bearing-wear/icing degradation
/// - 1/2 J w^2 brake disc thermodynamics, thermal fade (>220 C), hydraulic caliper ramp, and pad wear
/// - Explicit SCADA observability time dilation mapping physical seconds onto 1-minute game ticks
/// </summary>
public static class ReferenceAeroThermalSolver
{
    public const double DefaultDtSec = 0.1;
    public const double DefaultScadaTimeDilation = 5.5;

    private enum SolverMode
    {
        Generating,
        FreewheelIdle,
        NormalSpinDown,
        EmergencyStop,
        LoadRejection,
        SpinUp,
        ParkedBraked
    }

    public static TraceResult Run(
        TurbineModelPreset preset,
        LabScenario scenario,
        double dtSec = DefaultDtSec,
        double scadaTimeDilation = DefaultScadaTimeDilation)
    {
        var rp = preset.EffectiveRotorPhysics;
        double radiusM = preset.RotorDiameterM * 0.5;
        double sweptAreaM2 = Math.PI * radiusM * radiusM;
        double effInertiaKgM2 = rp.RotorInertiaKgM2 * (1.0 + (0.35 * Math.Clamp(scenario.BladeIcePct, 0.0, 100.0) / 100.0));
        double yawCos = Math.Max(0.0, Math.Cos(Math.Abs(scenario.YawErrorDeg) * (Math.PI / 180.0)));
        double pitchSlewFactor = ComputePitchSlewFactor(scenario.PitchReservePct, scenario.PitchBearingWearPct, scenario.BladeIcePct);

        // Initial state derived strictly from scenario mode & model preset
        SolverMode mode = scenario.InitialMode switch
        {
            LabInitialMode.ParkedStopped => SolverMode.ParkedBraked,
            LabInitialMode.CurtailedIdle => SolverMode.FreewheelIdle,
            _ => SolverMode.Generating
        };

        double initWind = scenario.InitialWindMps;
        double rpm;
        double pitchDeg;
        bool breakerClosed;
        bool holdingBrake;
        double brakeTempC;
        double padWearPct = Math.Clamp(scenario.BrakePadWearPct, 0.0, 100.0);

        switch (scenario.InitialMode)
        {
            case LabInitialMode.ParkedStopped:
                rpm = 0.0;
                pitchDeg = 88.0;
                breakerClosed = false;
                holdingBrake = true;
                brakeTempC = scenario.AmbientTempC + 2.0;
                break;

            case LabInitialMode.CurtailedIdle:
                pitchDeg = 84.0;
                rpm = ComputeFreewheelEquilibriumRpm(preset, rp, initWind * yawCos, scenario.AirDensityKgM3);
                breakerClosed = false;
                holdingBrake = false;
                brakeTempC = scenario.AmbientTempC + 8.0;
                break;

            case LabInitialMode.LowWindRunning:
                rpm = Math.Max(rp.MinOperatingRpm * 0.65, ComputeTargetGeneratingRpm(preset, rp, Math.Max(initWind, preset.CutInWindSpeedMps * 0.85)));
                pitchDeg = 2.0;
                breakerClosed = initWind >= preset.CutInWindSpeedMps * 0.7;
                holdingBrake = false;
                brakeTempC = scenario.AmbientTempC + 10.0;
                break;

            default:
                rpm = ComputeTargetGeneratingRpm(preset, rp, initWind);
                pitchDeg = ComputeSteadyPitchDeg(preset, initWind);
                breakerClosed = true;
                holdingBrake = false;
                brakeTempC = scenario.AmbientTempC + 14.0;
                break;
        }

        double omega = RpmToRadPerSec(rpm);
        double caliperRamp = holdingBrake ? 1.0 : 0.0;
        double emergencyTimerSec = 0.0;
        double brakeEnergyJ = 0.0;
        double initialRpm = rpm;
        double initialPitchDeg = pitchDeg;
        double initialKeMj = 0.5 * effInertiaKgM2 * omega * omega / 1_000_000.0;

        double ratedOmega = rp.RatedAngularVelocityRadPerSec;
        double ratedKeJ = Math.Max(1.0, 0.5 * rp.RotorInertiaKgM2 * ratedOmega * ratedOmega);

        var samples = new List<TimeSeriesSample>((int)Math.Ceiling(scenario.DurationSec) + 2);
        int cmdIdx = 0;
        double sampleIntervalSec = 1.0;
        double nextSampleTime = 0.0;

        int totalSteps = Math.Max(1, (int)Math.Ceiling(scenario.DurationSec / dtSec));
        double commandTriggerTime = scenario.Commands.Count > 0 ? scenario.Commands[0].TimeSec : double.MaxValue;
        double parkStartRpm = rpm;

        for (int step = 0; step <= totalSteps; step++)
        {
            double t = step * dtSec;
            double windMps = scenario.EvaluateWindMps(t);
            double effWindMps = windMps * yawCos;

            // Fire scheduled commands
            while (cmdIdx < scenario.Commands.Count && t + 1e-9 >= scenario.Commands[cmdIdx].TimeSec)
            {
                var cmd = scenario.Commands[cmdIdx++];
                switch (cmd.Kind)
                {
                    case LabCommandKind.NormalPark:
                        if (mode == SolverMode.ParkedBraked) break;
                        parkStartRpm = RadPerSecToRpm(omega);
                        if (parkStartRpm <= 0.15 && pitchDeg >= 85.0)
                        {
                            omega = 0.0;
                            pitchDeg = 88.0;
                            breakerClosed = false;
                            holdingBrake = true;
                            caliperRamp = 1.0;
                            mode = SolverMode.ParkedBraked;
                        }
                        else
                        {
                            mode = SolverMode.NormalSpinDown;
                        }
                        break;

                    case LabCommandKind.EmergencyStop:
                        if (mode == SolverMode.ParkedBraked && omega <= 0.01) break;
                        parkStartRpm = RadPerSecToRpm(omega);
                        breakerClosed = false;
                        emergencyTimerSec = 0.0;
                        mode = SolverMode.EmergencyStop;
                        break;

                    case LabCommandKind.Startup:
                        if (mode == SolverMode.Generating) break;
                        holdingBrake = false;
                        caliperRamp = 0.0;
                        mode = SolverMode.SpinUp;
                        break;

                    case LabCommandKind.BreakerTripLoadRejection:
                        breakerClosed = false;
                        emergencyTimerSec = 0.0;
                        mode = SolverMode.LoadRejection;
                        break;

                    case LabCommandKind.EnterCurtailment:
                        breakerClosed = false;
                        holdingBrake = false;
                        caliperRamp = 0.0;
                        mode = SolverMode.FreewheelIdle;
                        break;
                }
            }

            // Compute desired pitch & actuator slew
            bool useEmergencyPitch = mode is SolverMode.EmergencyStop or SolverMode.LoadRejection;
            double maxPitchSlew = (useEmergencyPitch ? rp.EmergencyPitchSlewDegPerSec : rp.NormalPitchSlewDegPerSec) * pitchSlewFactor;
            double currentRpm = RadPerSecToRpm(omega);

            // Automatic environmental mode transitions inside Generating
            if (mode == SolverMode.Generating && windMps < preset.CutInWindSpeedMps * 0.85)
            {
                breakerClosed = false;
                mode = SolverMode.FreewheelIdle;
            }
            else if (mode == SolverMode.FreewheelIdle && windMps >= preset.CutInWindSpeedMps && !HasLaterCommand(scenario, t, LabCommandKind.EnterCurtailment))
            {
                // Stay idling if explicitly curtailed; auto-resume only when not curtailed.
                if (cmdIdx == 0 || scenario.Commands[cmdIdx - 1].Kind != LabCommandKind.EnterCurtailment)
                {
                    mode = SolverMode.SpinUp;
                }
            }

            double targetPitchDeg = mode switch
            {
                SolverMode.ParkedBraked => 88.0,
                SolverMode.NormalSpinDown => 88.0,
                SolverMode.EmergencyStop => 88.0,
                SolverMode.LoadRejection => 88.0,
                SolverMode.FreewheelIdle => 84.0,
                SolverMode.SpinUp => ComputeSpinUpPitchTargetDeg(preset, rp, currentRpm, windMps),
                _ => ComputeSteadyPitchDeg(preset, windMps)
            };

            // Preserve already-feathered blades (never un-feather 88° down during park)
            if (mode is SolverMode.NormalSpinDown or SolverMode.EmergencyStop or SolverMode.LoadRejection or SolverMode.ParkedBraked)
            {
                targetPitchDeg = Math.Max(pitchDeg, targetPitchDeg);
            }

            // Evaluate torque snapshot for logging before advancing step
            var (tAeroNm, tGenNm, tBrakeNm, tLossNm) = EvaluateTorquesNm(
                preset, rp, radiusM, sweptAreaM2, scenario.AirDensityKgM3, effWindMps,
                omega, pitchDeg, mode, breakerClosed, holdingBrake, caliperRamp,
                padWearPct, brakeTempC, scenario.BladeIcePct);

            if (t + 1e-9 >= nextSampleTime || step == totalSteps)
            {
                double simTick = (t * scadaTimeDilation) / 60.0;
                double activeMw = breakerClosed ? Math.Max(0.0, (tGenNm * omega) / 1_000_000.0) : 0.0;
                samples.Add(new TimeSeriesSample(
                    TimeSec: Math.Round(t, 2),
                    SimulatedTick: Math.Round(simTick, 3),
                    WindMps: Math.Round(windMps, 2),
                    PitchDeg: Math.Round(pitchDeg, 2),
                    RotorRpm: Math.Round(currentRpm, 3),
                    GeneratorRpm: Math.Round(currentRpm <= 0.01 ? 0.0 : currentRpm * rp.GearboxRatio, 1),
                    ActiveMw: Math.Round(activeMw, 3),
                    AeroTorqueKnm: Math.Round(tAeroNm / 1000.0, 2),
                    GenTorqueKnm: Math.Round(tGenNm / 1000.0, 2),
                    BrakeTorqueKnm: Math.Round(tBrakeNm / 1000.0, 2),
                    FrictionTorqueKnm: Math.Round(tLossNm / 1000.0, 2),
                    BrakeDiscTempC: Math.Round(brakeTempC, 2),
                    BrakePadWearPct: Math.Round(padWearPct, 3),
                    HoldingBrakeEngaged: holdingBrake,
                    BreakerClosed: breakerClosed,
                    ModeLabel: mode.ToString()));
                nextSampleTime += sampleIntervalSec;
            }

            if (step == totalSteps) break;

            // Advance pitch actuator
            double pitchDelta = targetPitchDeg - pitchDeg;
            double maxDelta = maxPitchSlew * dtSec;
            double nextPitchDeg = Math.Abs(pitchDelta) <= maxDelta
                ? targetPitchDeg
                : pitchDeg + (Math.Sign(pitchDelta) * maxDelta);
            nextPitchDeg = Math.Clamp(nextPitchDeg, 0.0, 88.0);
            double midPitchDeg = 0.5 * (pitchDeg + nextPitchDeg);

            // Advance hydraulic brake caliper ramp
            if (mode == SolverMode.EmergencyStop)
            {
                emergencyTimerSec += dtSec;
                if (emergencyTimerSec >= 0.8 && omega > 0.01)
                {
                    holdingBrake = true;
                    caliperRamp = Math.Min(1.0, caliperRamp + (dtSec / 1.5));
                }
            }
            else if (mode == SolverMode.NormalSpinDown)
            {
                if (currentRpm <= rp.BrakeEngagementMaxRpm && pitchDeg >= 70.0)
                {
                    holdingBrake = true;
                    caliperRamp = Math.Min(1.0, caliperRamp + (dtSec / 2.2));
                }
                else
                {
                    holdingBrake = false;
                    caliperRamp = Math.Max(0.0, caliperRamp - (dtSec / 1.0));
                }
            }
            else if (mode == SolverMode.LoadRejection)
            {
                // On pure breaker trip load rejection, pitch catches rotor first; holding brake latches below safe RPM
                if (currentRpm <= rp.BrakeEngagementMaxRpm && pitchDeg >= 78.0)
                {
                    holdingBrake = true;
                    caliperRamp = Math.Min(1.0, caliperRamp + (dtSec / 2.0));
                }
                else
                {
                    holdingBrake = false;
                    caliperRamp = 0.0;
                }
            }
            else if (mode == SolverMode.ParkedBraked)
            {
                holdingBrake = true;
                caliperRamp = 1.0;
            }
            else
            {
                holdingBrake = false;
                caliperRamp = 0.0;
            }

            // RK2 midpoint integration for rotational speed omega (with exact zero-crossing arrest when net braking brings omega <= 0)
            double k1 = ComputeAlpha(preset, rp, radiusM, sweptAreaM2, scenario.AirDensityKgM3, effWindMps,
                effInertiaKgM2, omega, pitchDeg, mode, breakerClosed, holdingBrake, caliperRamp,
                padWearPct, brakeTempC, scenario.BladeIcePct);
            double eulerMid = omega + (0.5 * dtSec * k1);
            double nextOmega;
            if (eulerMid <= 0.0)
            {
                nextOmega = 0.0;
            }
            else
            {
                double nextWindMps = scenario.EvaluateWindMps(t + (0.5 * dtSec));
                double k2 = ComputeAlpha(preset, rp, radiusM, sweptAreaM2, scenario.AirDensityKgM3, nextWindMps * yawCos,
                    effInertiaKgM2, eulerMid, midPitchDeg, mode, breakerClosed, holdingBrake, caliperRamp,
                    padWearPct, brakeTempC, scenario.BladeIcePct);
                nextOmega = Math.Max(0.0, omega + (dtSec * k2));
                if (nextOmega < 0.006 && k1 < 0.0)
                {
                    nextOmega = 0.0;
                }
            }

            // Brake thermal energy dissipation (1/2 J w^2) & wear
            double powerBrakeW = tBrakeNm * Math.Max(0.0, 0.5 * (omega + nextOmega));
            double stepBrakeEnergyJ = powerBrakeW * dtSec;
            brakeEnergyJ += stepBrakeEnergyJ;
            double discCoolRatePerSec = 0.0045;
            double dT = (stepBrakeEnergyJ / (rp.BrakeThermalCapacityKjPerC * 1000.0))
                        - (discCoolRatePerSec * (brakeTempC - scenario.AmbientTempC) * dtSec);
            brakeTempC = Math.Max(scenario.AmbientTempC + 2.0, brakeTempC + dT);

            if (stepBrakeEnergyJ > 0.0)
            {
                double energyFrac = stepBrakeEnergyJ / ratedKeJ;
                double wearHeatMult = brakeTempC > 220.0 ? 1.85 : (brakeTempC > 150.0 ? 1.3 : 1.0);
                // Normal low-RPM latch dissipates <2% rated KE (~<0.3% wear); full-speed E-stop dissipates ~35-70% (~8-20% wear)
                padWearPct = Math.Min(100.0, padWearPct + (energyFrac * 18.0 * wearHeatMult));
            }

            // Also arrest cleanly at zero RPM when braking torque exceeds aerodynamic driving torque at standstill
            if (holdingBrake && nextOmega <= 0.0 && (tAeroNm <= (rp.MechanicalBrakeTorqueKnm * 1000.0 * Math.Max(0.1, caliperRamp))))
            {
                nextOmega = 0.0;
                if (mode == SolverMode.NormalSpinDown || mode == SolverMode.EmergencyStop || mode == SolverMode.LoadRejection)
                {
                    if (nextPitchDeg >= 87.5 || mode == SolverMode.EmergencyStop)
                    {
                        mode = SolverMode.ParkedBraked;
                    }
                }
            }

            // State transitions driven strictly by live physical RPM & pitch
            double nextRpm = RadPerSecToRpm(nextOmega);
            if (mode == SolverMode.NormalSpinDown)
            {
                if (breakerClosed && (pitchDeg >= 52.0 || (tAeroNm <= 0.0 && nextRpm <= rp.MinOperatingRpm * 0.72)))
                {
                    breakerClosed = false;
                }
                if (holdingBrake && nextRpm <= 0.04 && nextPitchDeg >= 87.5)
                {
                    nextOmega = 0.0;
                    nextPitchDeg = 88.0;
                    breakerClosed = false;
                    mode = SolverMode.ParkedBraked;
                }
            }
            else if (mode == SolverMode.EmergencyStop)
            {
                if (holdingBrake && nextRpm <= 0.04)
                {
                    nextOmega = 0.0;
                    mode = SolverMode.ParkedBraked;
                }
            }
            else if (mode == SolverMode.LoadRejection)
            {
                if (holdingBrake && nextRpm <= 0.04 && nextPitchDeg >= 87.5)
                {
                    nextOmega = 0.0;
                    nextPitchDeg = 88.0;
                    mode = SolverMode.ParkedBraked;
                }
            }
            else if (mode == SolverMode.SpinUp)
            {
                if (!breakerClosed && nextRpm >= rp.MinOperatingRpm * 0.90 && windMps >= preset.CutInWindSpeedMps)
                {
                    breakerClosed = true;
                    mode = SolverMode.Generating;
                }
            }
            else if (mode == SolverMode.ParkedBraked)
            {
                nextOmega = 0.0;
            }

            // Enforce hard physical RPM ceiling only against runaway numeric issues
            omega = Math.Clamp(nextOmega, 0.0, RpmToRadPerSec(rp.MaxOverspeedRpm * 1.45));
            pitchDeg = nextPitchDeg;
        }

        var metrics = ComputeMetrics(samples, scenario, rp, initialRpm, initialPitchDeg, initialKeMj, brakeEnergyJ, commandTriggerTime, scadaTimeDilation);
        var invariants = EvaluateInvariants(scenario, rp, samples, metrics, commandTriggerTime);
        return new TraceResult("Reference (0.1 s RK2)", samples, metrics, invariants);
    }

    private static bool HasLaterCommand(LabScenario scenario, double t, LabCommandKind kind)
    {
        for (int i = 0; i < scenario.Commands.Count; i++)
        {
            if (scenario.Commands[i].Kind == kind && scenario.Commands[i].TimeSec <= t)
            {
                return true;
            }
        }
        return false;
    }

    private static double ComputePitchSlewFactor(double pitchReservePct, double pitchBearingWearPct, double bladeIcePct)
    {
        double reserveFactor = pitchReservePct >= 75.0
            ? 1.0
            : Math.Clamp(0.35 + (0.65 * (pitchReservePct / 75.0)), 0.30, 1.0);
        double bearingFactor = pitchBearingWearPct <= 40.0
            ? 1.0
            : Math.Clamp(1.0 - (((pitchBearingWearPct - 40.0) / 60.0) * 0.32), 0.68, 1.0);
        double iceFactor = Math.Clamp(1.0 - ((bladeIcePct / 100.0) * 0.28), 0.72, 1.0);
        return reserveFactor * bearingFactor * iceFactor;
    }

    private static double ComputeTargetGeneratingRpm(TurbineModelPreset preset, TurbineRotorPhysics rp, double windMps)
    {
        if (windMps < preset.CutInWindSpeedMps)
        {
            return 0.0;
        }
        double norm = Math.Clamp((windMps - preset.CutInWindSpeedMps) / Math.Max(0.5, preset.RatedWindSpeedMps - preset.CutInWindSpeedMps), 0.0, 1.0);
        return rp.MinOperatingRpm + (Math.Sqrt(norm) * (rp.RatedRotorRpm - rp.MinOperatingRpm));
    }

    private static double ComputeSteadyPitchDeg(TurbineModelPreset preset, double windMps)
    {
        if (windMps <= preset.RatedWindSpeedMps)
        {
            return 1.5;
        }
        double excess = windMps - preset.RatedWindSpeedMps;
        // Authentic Region 3 pitch regulation: climbs roughly nonlinearly from ~1.5° at rated to ~24-28° at cut-out
        return Math.Clamp(1.5 + (2.35 * Math.Pow(excess, 0.88)), 1.5, 30.0);
    }

    private static double ComputeSpinUpPitchTargetDeg(TurbineModelPreset preset, TurbineRotorPhysics rp, double currentRpm, double windMps)
    {
        if (windMps < preset.CutInWindSpeedMps * 0.85)
        {
            return 80.0;
        }
        // Optimal start-up pitch opens from 88° toward 18° to grab initial aerodynamic lift, then fine-pitch 2° once spinning
        double rpmFrac = Math.Clamp(currentRpm / Math.Max(1.0, rp.MinOperatingRpm), 0.0, 1.0);
        return Math.Clamp(16.0 - (14.5 * rpmFrac), 1.5, 22.0);
    }

    private static double ComputeFreewheelEquilibriumRpm(
        TurbineModelPreset preset,
        TurbineRotorPhysics rp,
        double effWindMps,
        double airDensityKgM3)
    {
        if (effWindMps < 1.8)
        {
            return 0.0;
        }
        double windRatio = Math.Clamp((effWindMps - 1.5) / 14.0, 0.0, 1.4);
        double sizeScale = Math.Clamp(120.0 / Math.Max(45.0, preset.RotorDiameterM), 0.55, 1.35);
        double densityScale = Math.Sqrt(Math.Clamp(airDensityKgM3 / 1.225, 0.72, 1.25));
        return Math.Clamp(Math.Round((0.25 + (0.85 * windRatio)) * sizeScale * densityScale, 2), 0.2, Math.Min(1.5, rp.BrakeEngagementMaxRpm * 0.65));
    }

    private static double ComputeAlpha(
        TurbineModelPreset preset,
        TurbineRotorPhysics rp,
        double radiusM,
        double sweptAreaM2,
        double airDensityKgM3,
        double effWindMps,
        double effInertiaKgM2,
        double omega,
        double pitchDeg,
        SolverMode mode,
        bool breakerClosed,
        bool holdingBrake,
        double caliperRamp,
        double padWearPct,
        double brakeTempC,
        double bladeIcePct)
    {
        var (tAeroNm, tGenNm, tBrakeNm, tLossNm) = EvaluateTorquesNm(
            preset, rp, radiusM, sweptAreaM2, airDensityKgM3, effWindMps,
            omega, pitchDeg, mode, breakerClosed, holdingBrake, caliperRamp,
            padWearPct, brakeTempC, bladeIcePct);
        double netTorqueNm = tAeroNm - tGenNm - tBrakeNm - tLossNm;
        if (omega <= 1e-4 && netTorqueNm <= 0.0)
        {
            return 0.0;
        }
        return netTorqueNm / effInertiaKgM2;
    }

    private static (double AeroNm, double GenNm, double BrakeNm, double LossNm) EvaluateTorquesNm(
        TurbineModelPreset preset,
        TurbineRotorPhysics rp,
        double radiusM,
        double sweptAreaM2,
        double airDensityKgM3,
        double effWindMps,
        double omega,
        double pitchDeg,
        SolverMode mode,
        bool breakerClosed,
        bool holdingBrake,
        double caliperRamp,
        double padWearPct,
        double brakeTempC,
        double bladeIcePct)
    {
        double ratedOmega = rp.RatedAngularVelocityRadPerSec;
        double ratedTorqueNm = (preset.RatedPowerMw * 1_000_000.0) / Math.Max(0.1, ratedOmega);
        double iceAeroLoss = Math.Clamp(1.0 - (bladeIcePct * 0.0045), 0.65, 1.0);
        double vSafe = Math.Max(0.5, effWindMps);
        double tipSpeedRatio = (omega * radiusM) / vSafe;

        // 1. Aerodynamic torque (strict feather-before-deceleration + smooth negative drag past beta0)
        double beta0Deg = Math.Clamp(25.0 + (1.25 * Math.Min(tipSpeedRatio, 10.0)), 26.0, 39.0);
        double windPowerScale = 0.5 * airDensityKgM3 * sweptAreaM2 * vSafe * vSafe * vSafe * iceAeroLoss;
        double tAeroNm;

        double freewheelEqOmega = (pitchDeg >= 82.0 && !holdingBrake && mode == SolverMode.FreewheelIdle)
            ? RpmToRadPerSec(ComputeFreewheelEquilibriumRpm(preset, rp, effWindMps, airDensityKgM3))
            : -1.0;

        if (pitchDeg < beta0Deg)
        {
            // Driving lift region: modified Heier Cp(lambda, beta) smoothly anchored to rated torque
            double invLi = (1.0 / (Math.Max(0.8, tipSpeedRatio) + (0.08 * pitchDeg))) - (0.035 / (Math.Pow(pitchDeg, 3.0) + 1.0));
            double cpRaw = 0.5176 * ((116.0 * invLi) - (0.4 * pitchDeg) - 5.0) * Math.Exp(-21.0 * invLi);
            double cpClamped = Math.Clamp(cpRaw, 0.0, 0.48);
            double torqueFromCp = omega > 0.05
                ? (cpClamped * windPowerScale) / omega
                : 0.22 * (0.5 * airDensityKgM3 * sweptAreaM2 * radiusM * vSafe * vSafe) * Math.Clamp(1.0 - (pitchDeg / beta0Deg), 0.15, 1.0);

            // Smooth positive driving floor below beta0 so constant-wind rotors genuinely resist slowing until pitched past beta0
            double minLiftFrac = Math.Pow(Math.Clamp(1.0 - (pitchDeg / beta0Deg), 0.0, 1.0), 0.85);
            double liftFactor = Math.Clamp(effWindMps / Math.Max(1.0, preset.RatedWindSpeedMps), 0.0, 1.85);
            double steadyAnchorNm = ratedTorqueNm * Math.Min(2.25, liftFactor * liftFactor) * minLiftFrac * iceAeroLoss;
            double blend = pitchDeg < 18.0 ? 0.55 : 0.72;
            tAeroNm = (blend * steadyAnchorNm) + ((1.0 - blend) * Math.Min(torqueFromCp, ratedTorqueNm * 2.35));
        }
        else if (freewheelEqOmega >= 0.0 && omega <= Math.Max(freewheelEqOmega * 1.35, RpmToRadPerSec(1.8)))
        {
            // Windmilling equilibrium when feathered with brake open (0.3-1.2 RPM scaled by wind)
            double eqDragNm = ratedTorqueNm * 0.015;
            tAeroNm = freewheelEqOmega > 0.005
                ? eqDragNm * Math.Clamp(1.0 + ((freewheelEqOmega - omega) / freewheelEqOmega) * 2.2, -2.5, 3.0)
                : 0.0;
        }
        else
        {
            // Negative aerodynamic braking torque: rises steeply past beta0 toward feather (88°)
            double brakeProg = Math.Clamp((pitchDeg - beta0Deg) / Math.Max(1.0, 88.0 - beta0Deg), 0.0, 1.0);
            double omegaRatio = omega / Math.Max(0.1, ratedOmega);
            double windLoadRatio = Math.Clamp(effWindMps / Math.Max(1.0, preset.RatedWindSpeedMps), 0.25, 1.90);
            double densityScale = Math.Clamp(airDensityKgM3 / 1.225, 0.72, 1.25);
            double windResistance = 1.0 / (0.72 + (0.28 * windLoadRatio));

            double aeroBrakeMag = ratedTorqueNm * densityScale * windResistance
                                  * (0.30 + (0.70 * Math.Pow(brakeProg, 1.25)))
                                  * (0.22 + (0.78 * omegaRatio));
            tAeroNm = -aeroBrakeMag;
        }

        // 2. Generator counter-torque (smooth MPPT + rated power cap when breaker closed)
        double tGenNm = 0.0;
        if (breakerClosed && omega > 0.01)
        {
            double curveMw = preset.InterpolatePowerMw(effWindMps / Math.Max(0.25, 1.0));
            double ratedCapNm = (Math.Max(0.0, curveMw) * 1_000_000.0) / Math.Max(0.05, omega);
            if (mode == SolverMode.NormalSpinDown)
            {
                // Smoothly unload generator torque as blades pitch toward feather
                double unloadFrac = Math.Clamp(1.0 - (pitchDeg / 56.0), 0.0, 1.0);
                tGenNm = Math.Max(0.0, Math.Min(ratedTorqueNm, tAeroNm) * unloadFrac);
            }
            else if (mode == SolverMode.Generating)
            {
                double targetOmega = RpmToRadPerSec(ComputeTargetGeneratingRpm(preset, rp, effWindMps));
                double speedErr = omega - targetOmega;
                double kOpt = ratedTorqueNm / Math.Max(0.01, ratedOmega * ratedOmega);
                double mpptNm = kOpt * omega * omega;
                double trimNm = speedErr * ratedTorqueNm * 1.4;
                tGenNm = Math.Clamp(Math.Min(ratedCapNm * 1.05, mpptNm + trimNm), 0.0, ratedTorqueNm * 1.12);
            }
        }

        // 3. Drivetrain Coulomb + viscous friction loss
        double lossBaseNm = ratedTorqueNm * (preset.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 0.011 : 0.017);
        double tLossNm = omega > 0.001
            ? lossBaseNm * (0.35 + (0.65 * (omega / Math.Max(0.1, ratedOmega))))
            : 0.0;

        if (mode == SolverMode.Generating && breakerClosed && omega > 0.01)
        {
            double targetOmega = RpmToRadPerSec(ComputeTargetGeneratingRpm(preset, rp, effWindMps));
            if (omega >= targetOmega && tAeroNm > tGenNm + tLossNm)
            {
                double steadyPitchDeg = ComputeSteadyPitchDeg(preset, effWindMps);
                double pitchLagDeg = Math.Max(0.0, steadyPitchDeg - pitchDeg);
                double lagFrac = Math.Clamp((pitchLagDeg - 2.5) / 15.0, 0.0, 1.0);
                tAeroNm = (tGenNm + tLossNm) + ((tAeroNm - (tGenNm + tLossNm)) * lagFrac);
            }
        }

        // 4. Mechanical holding/emergency brake torque with wear & thermal fade (>220 C)
        double tBrakeNm = 0.0;
        if (holdingBrake && caliperRamp > 0.001 && omega > 0.0005)
        {
            double wearFactor = Math.Clamp((padWearPct - 20.0) / 80.0, 0.0, 1.0);
            double wearFade = 1.0 - (0.45 * wearFactor);
            double thermalFade = brakeTempC <= 220.0
                ? 1.0
                : Math.Clamp(1.0 - (((brakeTempC - 220.0) / 220.0) * 0.42), 0.52, 1.0);
            tBrakeNm = rp.MechanicalBrakeTorqueKnm * 1000.0 * caliperRamp * wearFade * thermalFade;
        }

        return (tAeroNm, tGenNm, tBrakeNm, tLossNm);
    }

    internal static RunMetrics ComputeMetrics(
        IReadOnlyList<TimeSeriesSample> samples,
        LabScenario scenario,
        TurbineRotorPhysics rp,
        double initialRpm,
        double initialPitchDeg,
        double initialKeMj,
        double brakeEnergyJ,
        double commandTriggerTime,
        double scadaTimeDilation)
    {
        double peakRpm = samples.Max(s => s.RotorRpm);
        double finalRpm = samples[^1].RotorRpm;
        double finalPitch = samples[^1].PitchDeg;
        double peakTemp = samples.Max(s => s.BrakeDiscTempC);
        double wearDelta = samples[^1].BrakePadWearPct - samples[0].BrakePadWearPct;

        double stopTimeSec = double.NaN;
        double syncTimeSec = double.NaN;
        bool unfeathered = false;
        bool decelBeforeFeather = false;

        bool isStopScenario = scenario.Commands.Any(c =>
            c.Kind is LabCommandKind.NormalPark or LabCommandKind.EmergencyStop or LabCommandKind.BreakerTripLoadRejection);
        bool isStartupScenario = scenario.Commands.Any(c => c.Kind == LabCommandKind.Startup);

        if (isStopScenario)
        {
            var stoppedSample = samples.FirstOrDefault(s => s.TimeSec >= commandTriggerTime && s.RotorRpm <= 0.05 && s.HoldingBrakeEngaged);
            if (stoppedSample is not null)
            {
                stopTimeSec = Math.Max(0.0, stoppedSample.TimeSec - commandTriggerTime);
            }

            // Un-feathering check: if started >= 85°, pitch must never drop below 84.5°
            if (initialPitchDeg >= 85.0)
            {
                unfeathered = samples.Any(s => s.PitchDeg < 84.5);
            }

            // Feather-before-deceleration check (steady wind normal park from generating):
            if (scenario.ScenarioId == "stop-nominal-11mps")
            {
                var earlyDrop = samples.FirstOrDefault(s =>
                    s.TimeSec >= commandTriggerTime
                    && s.PitchDeg < 22.0
                    && s.RotorRpm < initialRpm * 0.90);
                decelBeforeFeather = earlyDrop is not null;
            }
        }

        if (isStartupScenario)
        {
            var syncSample = samples.FirstOrDefault(s => s.TimeSec >= commandTriggerTime && s.BreakerClosed);
            if (syncSample is not null)
            {
                syncTimeSec = Math.Max(0.0, syncSample.TimeSec - commandTriggerTime);
            }
        }

        // Max per-tick jumps
        double maxPitchJumpPerTick = 0.0;
        double maxRpmJumpPerTick = 0.0;
        double tickWindowSec = 60.0 / Math.Max(0.1, scadaTimeDilation);
        for (int i = 1; i < samples.Count; i++)
        {
            double dt = Math.Max(0.1, samples[i].TimeSec - samples[i - 1].TimeSec);
            double scale = Math.Min(1.0, tickWindowSec / dt);
            double dPitch = Math.Abs(samples[i].PitchDeg - samples[i - 1].PitchDeg);
            double dRpm = Math.Abs(samples[i].RotorRpm - samples[i - 1].RotorRpm);
            if (dt >= 0.5)
            {
                maxPitchJumpPerTick = Math.Max(maxPitchJumpPerTick, dPitch * (tickWindowSec / dt));
                maxRpmJumpPerTick = Math.Max(maxRpmJumpPerTick, dRpm * (tickWindowSec / dt));
            }
            _ = scale;
        }

        return new RunMetrics(
            InitialRpm: Math.Round(initialRpm, 2),
            PeakRpm: Math.Round(peakRpm, 2),
            FinalRpm: Math.Round(finalRpm, 2),
            InitialPitchDeg: Math.Round(initialPitchDeg, 1),
            FinalPitchDeg: Math.Round(finalPitch, 1),
            StopTimeSec: double.IsNaN(stopTimeSec) ? -1.0 : Math.Round(stopTimeSec, 1),
            StopTimeTicks: double.IsNaN(stopTimeSec) ? -1.0 : Math.Round((stopTimeSec * scadaTimeDilation) / 60.0, 2),
            StartupSyncTimeSec: double.IsNaN(syncTimeSec) ? -1.0 : Math.Round(syncTimeSec, 1),
            StartupSyncTimeTicks: double.IsNaN(syncTimeSec) ? -1.0 : Math.Round((syncTimeSec * scadaTimeDilation) / 60.0, 2),
            PeakBrakeDiscTempC: Math.Round(peakTemp, 1),
            BrakePadWearDeltaPct: Math.Round(wearDelta, 2),
            MaxPitchJumpDegPerTick: Math.Round(maxPitchJumpPerTick, 1),
            MaxRpmJumpPerTick: Math.Round(maxRpmJumpPerTick, 2),
            InitialKineticEnergyMj: Math.Round(initialKeMj, 2),
            BrakeEnergyDissipatedMj: Math.Round(brakeEnergyJ / 1_000_000.0, 2),
            UnfeatheredFrom88Deg: unfeathered,
            DeceleratedBeforeFeather: decelBeforeFeather);
    }

    internal static IReadOnlyList<InvariantCheckResult> EvaluateInvariants(
        LabScenario scenario,
        TurbineRotorPhysics rp,
        IReadOnlyList<TimeSeriesSample> samples,
        RunMetrics metrics,
        double commandTriggerTime)
    {
        var checks = new List<InvariantCheckResult>();

        if (scenario.ScenarioId == "stop-already-stopped-0rpm")
        {
            checks.Add(new(
                "NoUnfeatheringFrom88Deg",
                !metrics.UnfeatheredFrom88Deg,
                "Pitch stays >= 84.5°",
                metrics.UnfeatheredFrom88Deg ? $"Dropped below 84.5°" : $"Min stayed >= 84.5°"));
            checks.Add(new(
                "ZeroRpmStopsInOneTick",
                metrics.StopTimeTicks is >= 0.0 and <= 1.05,
                "<= 1.0 tick",
                metrics.StopTimeTicks < 0 ? "Did not stop" : $"{metrics.StopTimeTicks:F2} ticks"));
        }

        if (scenario.ScenarioId == "stop-nominal-11mps")
        {
            checks.Add(new(
                "FeatherBeforeDecel",
                !metrics.DeceleratedBeforeFeather,
                "No >10% RPM drop while pitch < 22°",
                metrics.DeceleratedBeforeFeather ? "Slowed before feathering" : "Held speed until feathered"));
        }

        if (scenario.ScenarioId == "load-rejection-18mps")
        {
            bool surged = metrics.PeakRpm > metrics.InitialRpm + 0.05;
            bool caught = metrics.FinalRpm <= 0.25 || metrics.FinalRpm < metrics.PeakRpm * 0.5;
            checks.Add(new(
                "LoadRejectionSurgeCaught",
                surged && caught,
                $"Peak > {metrics.InitialRpm:F2} RPM & caught",
                $"Peak {metrics.PeakRpm:F2}, Final {metrics.FinalRpm:F2}"));
        }

        if (scenario.ScenarioId is "stop-nominal-11mps" or "stop-highwind-22mps" or "stop-curtailed-idle")
        {
            bool monoPitch = true;
            double prevP = -1.0;
            for (int i = 0; i < samples.Count; i++)
            {
                if (samples[i].TimeSec < commandTriggerTime) continue;
                if (prevP >= 0.0 && samples[i].PitchDeg + 0.1 < prevP)
                {
                    monoPitch = false;
                    break;
                }
                prevP = samples[i].PitchDeg;
            }
            checks.Add(new(
                "MonotonicPitchOnStop",
                monoPitch,
                "Pitch non-decreasing",
                monoPitch ? "Monotonic" : "Reversed during stop"));
        }

        bool finite = samples.All(s =>
            double.IsFinite(s.RotorRpm)
            && double.IsFinite(s.PitchDeg)
            && double.IsFinite(s.ActiveMw)
            && double.IsFinite(s.BrakeDiscTempC));
        checks.Add(new(
            "FiniteNumerics",
            finite,
            "Zero NaN/Infinity",
            finite ? "All finite" : "Non-finite value detected"));

        return checks;
    }

    private static double RpmToRadPerSec(double rpm) => rpm * (2.0 * Math.PI / 60.0);
    private static double RadPerSecToRpm(double radPerSec) => radPerSec * (60.0 / (2.0 * Math.PI));
}
