using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;

namespace WindPark.Engines.TurbineSubsystems;

internal enum RotorOperatingMode
{
    Generating,
    FreewheelIdle,
    NormalSpinDown,
    EmergencyStop,
    LoadRejection,
    ProtectiveCutOut,
    SpinUp,
    ParkedBraked
}

internal readonly record struct RotorStepInput(
    TurbineModelPreset? Preset,
    DrivetrainArchetype Archetype,
    double RotorDiameterM,
    double RatedPowerMw,
    double CurrentRpm,
    double CurrentPitchDeg,
    double CurrentBrakeDiscTempC,
    double CurrentBrakePadWearPct,
    double WindSpeedMps,
    double AirDensityKgM3,
    double AmbientTempC,
    double YawErrorDeg,
    double BladeIcePct,
    double LeadingEdgeErosionPct,
    double PitchReservePct,
    double PitchBearingWearPct,
    double DerateFactor,
    double AlgoPitchBiasDeg,
    double HwrtPitchExtraDeg,
    bool BreakerClosed,
    bool HoldingBrakeEngaged,
    RotorOperatingMode Mode,
    int StepMinutes);

internal readonly record struct RotorStepOutput(
    double NextRpm,
    double NextGeneratorRpm,
    double NextPitchDeg,
    double NextActiveMw,
    double NextBrakeDiscTempC,
    double NextBrakePadWearPct,
    double PeakRpmDuringStep,
    double BrakeEnergyDissipatedMj,
    bool NextBreakerClosed,
    bool NextHoldingBrakeEngaged,
    bool ReachedStopped,
    bool ReachedSyncReady);

/// <summary>
/// Zero-allocation, reduced-order RK2 rotational and aero-thermal integrator calibrated directly
/// against <c>tools/turbine-physics-lab</c> (<c>0.1 s</c> reference solver, BL-182).
/// Runs 12 stack-only substeps per 1-minute simulation tick with strict per-model physical bounds.
/// </summary>
internal static class TurbineRotorDynamics
{
    public const double ScadaTimeDilation = 5.5;
    public const int SubStepsPerMinute = 12;
    private const double PhysicalSecondsPerTick = 60.0 / ScadaTimeDilation;
    public const double DiscCoolRatePerSec = 0.0045;

    public static TurbineRotorPhysics ResolvePhysics(
        TurbineUnitState turbine,
        IReadOnlyDictionary<string, TurbineModelPreset>? models)
    {
        if (models is not null && models.TryGetValue(turbine.ModelId, out var preset))
        {
            return preset.EffectiveRotorPhysics;
        }
        return TurbineRotorPhysics.ComputeFallback(turbine.RotorDiameterM, turbine.RatedPowerMw, turbine.Archetype);
    }

    public static TurbineRotorPhysics ResolvePhysics(
        TurbineModelPreset? preset,
        double rotorDiameterM,
        double ratedPowerMw,
        DrivetrainArchetype archetype) =>
        preset is not null
            ? preset.EffectiveRotorPhysics
            : TurbineRotorPhysics.ComputeFallback(rotorDiameterM, ratedPowerMw, archetype);

    public static double ComputePitchSlewFactor(double pitchReservePct, double pitchBearingWearPct, double bladeIcePct)
    {
        double reserveFactor = pitchReservePct >= 75.0
            ? 1.0
            : Math.Clamp(0.35 + (0.65 * (pitchReservePct / 75.0)), 0.30, 1.0);
        double bearingFactor = pitchBearingWearPct <= 40.0
            ? 1.0
            : Math.Clamp(1.0 - (((pitchBearingWearPct - 40.0) / 60.0) * 0.32), 0.68, 1.0);
        double iceFactor = Math.Clamp(1.0 - ((Math.Clamp(bladeIcePct, 0.0, 100.0) / 100.0) * 0.28), 0.72, 1.0);
        return reserveFactor * bearingFactor * iceFactor;
    }

    public static double ComputeFreewheelEquilibriumRpm(
        TurbineRotorPhysics rp,
        double rotorDiameterM,
        double effWindMps,
        double airDensityKgM3)
    {
        if (effWindMps < 1.8)
        {
            return 0.0;
        }
        double windRatio = Math.Clamp((effWindMps - 1.5) / 14.0, 0.0, 1.4);
        double sizeScale = Math.Clamp(120.0 / Math.Max(45.0, rotorDiameterM), 0.55, 1.35);
        double densityScale = Math.Sqrt(Math.Clamp(airDensityKgM3 / 1.225, 0.72, 1.25));
        return Math.Clamp(
            Math.Round((0.25 + (0.85 * windRatio)) * sizeScale * densityScale, 2),
            0.2,
            Math.Min(1.5, rp.BrakeEngagementMaxRpm * 0.65));
    }

    public static double ComputeTargetGeneratingRpm(
        TurbineModelPreset? preset,
        TurbineRotorPhysics rp,
        double windMps)
    {
        double cutIn = preset?.CutInWindSpeedMps ?? 3.0;
        double ratedWind = preset?.RatedWindSpeedMps ?? 11.5;
        if (windMps < cutIn)
        {
            return 0.0;
        }
        double norm = Math.Clamp((windMps - cutIn) / Math.Max(0.5, ratedWind - cutIn), 0.0, 1.0);
        return rp.MinOperatingRpm + (Math.Sqrt(norm) * (rp.RatedRotorRpm - rp.MinOperatingRpm));
    }

    public static double ComputeSteadyPitchDeg(
        TurbineModelPreset? preset,
        double windMps,
        double derateFactor = 1.0,
        double algoPitchBiasDeg = 0.0,
        double hwrtPitchExtraDeg = 0.0)
    {
        double ratedWind = preset?.RatedWindSpeedMps ?? 11.5;
        double basePitch = windMps <= ratedWind
            ? 1.5 + (Math.Max(0.0, 1.0 - derateFactor) * 14.0)
            : Math.Clamp(1.5 + (2.35 * Math.Pow(windMps - ratedWind, 0.88)), 1.5, 30.0);
        return Math.Clamp(basePitch + algoPitchBiasDeg + hwrtPitchExtraDeg, 0.0, 72.0);
    }

    public static double ComputeSpinUpPitchTargetDeg(
        TurbineModelPreset? preset,
        TurbineRotorPhysics rp,
        double currentRpm,
        double windMps)
    {
        double cutIn = preset?.CutInWindSpeedMps ?? 3.0;
        if (windMps < cutIn * 0.85)
        {
            return 80.0;
        }
        double rpmFrac = Math.Clamp(currentRpm / Math.Max(1.0, rp.MinOperatingRpm), 0.0, 1.0);
        return Math.Clamp(16.0 - (14.5 * rpmFrac), 1.5, 22.0);
    }

    public static RotorStepOutput StepRotorTick(in RotorStepInput input)
    {
        var rp = ResolvePhysics(input.Preset, input.RotorDiameterM, input.RatedPowerMw, input.Archetype);
        double diameterM = Math.Max(10.0, input.RotorDiameterM);
        double radiusM = diameterM * 0.5;
        double sweptAreaM2 = Math.PI * radiusM * radiusM;
        double icePct = Math.Clamp(input.BladeIcePct, 0.0, 100.0);
        double effInertiaKgM2 = rp.RotorInertiaKgM2 * (1.0 + (0.35 * icePct / 100.0));
        double densityKgM3 = input.AirDensityKgM3 > 0.5 ? Math.Clamp(input.AirDensityKgM3, 0.70, 1.55) : 1.225;
        double yawCos = Math.Max(0.0, Math.Cos(Math.Abs(input.YawErrorDeg) * (Math.PI / 180.0)));
        double effWindMps = Math.Max(0.0, input.WindSpeedMps) * yawCos;
        double pitchSlewFactor = ComputePitchSlewFactor(input.PitchReservePct, input.PitchBearingWearPct, icePct);
        double leeAeroLoss = input.LeadingEdgeErosionPct <= 35.0
            ? 1.0
            : Math.Clamp(1.0 - ((input.LeadingEdgeErosionPct - 35.0) * 0.0018), 0.88, 1.0);
        double ratedOmega = rp.RatedAngularVelocityRadPerSec;
        double ratedKeJ = Math.Max(1.0, 0.5 * rp.RotorInertiaKgM2 * ratedOmega * ratedOmega);

        double omega = RpmToRadPerSec(Math.Max(0.0, input.CurrentRpm));
        double pitchDeg = Math.Clamp(input.CurrentPitchDeg, 0.0, 88.0);
        double brakeTempC = input.CurrentBrakeDiscTempC;
        double padWearPct = Math.Clamp(input.CurrentBrakePadWearPct, 0.0, 100.0);
        bool breakerClosed = input.BreakerClosed;
        bool holdingBrake = input.HoldingBrakeEngaged;
        double caliperRamp = holdingBrake ? 1.0 : 0.0;
        double peakRpm = Math.Max(0.0, input.CurrentRpm);
        double totalBrakeEnergyJ = 0.0;
        bool reachedStopped = false;
        bool reachedSyncReady = false;
        double emergencyElapsedSec = holdingBrake ? 2.5 : 0.0;

        int stepMinutes = Math.Max(1, input.StepMinutes);
        int subSteps = SubStepsPerMinute * stepMinutes;
        double dtSec = PhysicalSecondsPerTick / SubStepsPerMinute;
        RotorOperatingMode mode = input.Mode;
        bool startedAsEmergencyStop = input.Mode == RotorOperatingMode.EmergencyStop;

        // Fast-path: already parked at standstill & 88 deg feather.
        if (mode is RotorOperatingMode.ParkedBraked or RotorOperatingMode.NormalSpinDown or RotorOperatingMode.EmergencyStop
            && omega <= RpmToRadPerSec(0.15)
            && pitchDeg >= 85.0
            && !breakerClosed)
        {
            double coolAlpha = Math.Clamp(1.0 - Math.Pow(1.0 - (DiscCoolRatePerSec * PhysicalSecondsPerTick), stepMinutes), 0.0, 0.85);
            double targetTemp = input.AmbientTempC + 2.0;
            double coldFloor = Math.Min(brakeTempC, targetTemp);
            double nextTemp = brakeTempC <= targetTemp ? brakeTempC : brakeTempC - ((brakeTempC - targetTemp) * coolAlpha);
            return new RotorStepOutput(
                NextRpm: 0.0,
                NextGeneratorRpm: 0.0,
                NextPitchDeg: 88.0,
                NextActiveMw: 0.0,
                NextBrakeDiscTempC: Math.Round(Math.Max(coldFloor, nextTemp), 1),
                NextBrakePadWearPct: Math.Round(padWearPct, 2),
                PeakRpmDuringStep: Math.Round(peakRpm, 2),
                BrakeEnergyDissipatedMj: 0.0,
                NextBreakerClosed: false,
                NextHoldingBrakeEngaged: true,
                ReachedStopped: true,
                ReachedSyncReady: false);
        }

        double lastGenTorqueNm = 0.0;
        double cutIn = input.Preset?.CutInWindSpeedMps ?? 3.0;

        for (int s = 0; s < subSteps; s++)
        {
            double currentRpm = RadPerSecToRpm(omega);
            bool useEmergencyPitch = startedAsEmergencyStop || mode is RotorOperatingMode.EmergencyStop or RotorOperatingMode.LoadRejection or RotorOperatingMode.ProtectiveCutOut;
            double maxPitchSlew = (useEmergencyPitch ? rp.EmergencyPitchSlewDegPerSec : rp.NormalPitchSlewDegPerSec) * pitchSlewFactor;

            double targetPitchDeg = mode switch
            {
                RotorOperatingMode.ParkedBraked => 88.0,
                RotorOperatingMode.NormalSpinDown => 88.0,
                RotorOperatingMode.EmergencyStop => 88.0,
                RotorOperatingMode.LoadRejection => 88.0,
                RotorOperatingMode.ProtectiveCutOut => 84.0,
                RotorOperatingMode.FreewheelIdle => 84.0,
                RotorOperatingMode.SpinUp => ComputeSpinUpPitchTargetDeg(input.Preset, rp, currentRpm, input.WindSpeedMps),
                _ => ComputeSteadyPitchDeg(input.Preset, input.WindSpeedMps, input.DerateFactor, input.AlgoPitchBiasDeg, input.HwrtPitchExtraDeg)
            };

            if (mode is RotorOperatingMode.NormalSpinDown or RotorOperatingMode.EmergencyStop or RotorOperatingMode.LoadRejection or RotorOperatingMode.ProtectiveCutOut or RotorOperatingMode.ParkedBraked)
            {
                targetPitchDeg = Math.Max(pitchDeg, targetPitchDeg);
            }

            double pitchDelta = targetPitchDeg - pitchDeg;
            double maxDelta = maxPitchSlew * dtSec;
            double nextPitchDeg = Math.Abs(pitchDelta) <= maxDelta
                ? targetPitchDeg
                : pitchDeg + (Math.Sign(pitchDelta) * maxDelta);
            nextPitchDeg = Math.Clamp(nextPitchDeg, 0.0, 88.0);
            double midPitchDeg = 0.5 * (pitchDeg + nextPitchDeg);

            if (mode == RotorOperatingMode.EmergencyStop)
            {
                emergencyElapsedSec += dtSec;
                if (emergencyElapsedSec >= 0.8 && omega > 0.01)
                {
                    holdingBrake = true;
                    caliperRamp = Math.Min(1.0, caliperRamp + (dtSec / 1.5));
                }
            }
            else if (mode == RotorOperatingMode.NormalSpinDown)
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
            else if (mode == RotorOperatingMode.LoadRejection)
            {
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
            else if (mode == RotorOperatingMode.ParkedBraked)
            {
                holdingBrake = true;
                caliperRamp = 1.0;
            }
            else
            {
                holdingBrake = false;
                caliperRamp = 0.0;
            }

            EvaluateTorquesNm(
                input.Preset, input.Archetype, input.RatedPowerMw, rp,
                radiusM, sweptAreaM2, diameterM, densityKgM3, effWindMps,
                omega, pitchDeg, mode, breakerClosed, holdingBrake, caliperRamp,
                padWearPct, brakeTempC, icePct, leeAeroLoss, input.DerateFactor,
                out double tAero1, out double tGen1, out double tBrake1, out double tLoss1);
            lastGenTorqueNm = tGen1;

            double net1 = tAero1 - tGen1 - tBrake1 - tLoss1;
            double k1 = (omega <= 1e-4 && net1 <= 0.0) ? 0.0 : (net1 / effInertiaKgM2);
            double eulerMid = omega + (0.5 * dtSec * k1);
            double preStepKeJ = 0.5 * effInertiaKgM2 * omega * omega;
            double nextOmega;
            if (eulerMid <= 0.0)
            {
                nextOmega = 0.0;
            }
            else
            {
                EvaluateTorquesNm(
                    input.Preset, input.Archetype, input.RatedPowerMw, rp,
                    radiusM, sweptAreaM2, diameterM, densityKgM3, effWindMps,
                    eulerMid, midPitchDeg, mode, breakerClosed, holdingBrake, caliperRamp,
                    padWearPct, brakeTempC, icePct, leeAeroLoss, input.DerateFactor,
                    out double tAero2, out double tGen2, out double tBrake2, out double tLoss2);
                double net2 = tAero2 - tGen2 - tBrake2 - tLoss2;
                double k2 = (eulerMid <= 1e-4 && net2 <= 0.0) ? 0.0 : (net2 / effInertiaKgM2);
                nextOmega = Math.Max(0.0, omega + (dtSec * k2));
                if (nextOmega < 0.006 && k1 < 0.0)
                {
                    nextOmega = 0.0;
                }
            }

            // Cap brake thermal energy at actual dissipated KE plus ongoing aerodynamic work on arrest substeps.
            double avgOmega = 0.5 * (omega + nextOmega);
            double rawBrakePowerW = tBrake1 * avgOmega;
            double stepBrakeEnergyJ = rawBrakePowerW * dtSec;
            double aeroWorkJ = Math.Max(0.0, tAero1 * avgOmega * dtSec);
            double maxDissipatedJ = preStepKeJ + aeroWorkJ;
            if (nextOmega <= 0.0 && stepBrakeEnergyJ > maxDissipatedJ)
            {
                stepBrakeEnergyJ = maxDissipatedJ;
            }
            if (stepBrakeEnergyJ > 0.0)
            {
                totalBrakeEnergyJ += stepBrakeEnergyJ;
                double energyFrac = stepBrakeEnergyJ / ratedKeJ;
                double wearHeatMult = brakeTempC > 220.0 ? 1.85 : (brakeTempC > 150.0 ? 1.3 : 1.0);
                padWearPct = Math.Min(100.0, padWearPct + (energyFrac * 18.0 * wearHeatMult));
            }

            double dT = (stepBrakeEnergyJ / (rp.BrakeThermalCapacityKjPerC * 1000.0))
                        - (DiscCoolRatePerSec * (brakeTempC - input.AmbientTempC) * dtSec);
            double coldFloor = Math.Min(brakeTempC, input.AmbientTempC + 2.0);
            brakeTempC = Math.Max(coldFloor, brakeTempC + dT);

            double nextRpm = RadPerSecToRpm(nextOmega);
            if (nextRpm > peakRpm)
            {
                peakRpm = nextRpm;
            }

            if (mode == RotorOperatingMode.NormalSpinDown)
            {
                if (breakerClosed && (pitchDeg >= 52.0 || (tAero1 <= 0.0 && nextRpm <= rp.MinOperatingRpm * 0.72)))
                {
                    breakerClosed = false;
                }
                if (holdingBrake && nextRpm <= 0.05 && nextPitchDeg >= 86.0)
                {
                    nextOmega = 0.0;
                    nextPitchDeg = 88.0;
                    breakerClosed = false;
                    reachedStopped = true;
                    mode = RotorOperatingMode.ParkedBraked;
                }
            }
            else if (mode == RotorOperatingMode.EmergencyStop)
            {
                if (holdingBrake && nextRpm <= 0.05)
                {
                    nextOmega = 0.0;
                    reachedStopped = true;
                    mode = RotorOperatingMode.ParkedBraked;
                }
            }
            else if (mode == RotorOperatingMode.LoadRejection)
            {
                if (holdingBrake && nextRpm <= 0.05 && nextPitchDeg >= 86.0)
                {
                    nextOmega = 0.0;
                    nextPitchDeg = 88.0;
                    reachedStopped = true;
                    mode = RotorOperatingMode.ParkedBraked;
                }
            }
            else if (mode == RotorOperatingMode.ProtectiveCutOut)
            {
                if (breakerClosed && (pitchDeg >= 52.0 || (tAero1 <= 0.0 && nextRpm <= rp.MinOperatingRpm * 0.72)))
                {
                    breakerClosed = false;
                }
            }
            else if (mode == RotorOperatingMode.SpinUp)
            {
                if (nextRpm >= rp.MinOperatingRpm * 0.90 && input.WindSpeedMps >= cutIn)
                {
                    reachedSyncReady = true;
                    breakerClosed = true;
                    mode = RotorOperatingMode.Generating;
                }
            }
            else if (mode == RotorOperatingMode.ParkedBraked)
            {
                nextOmega = 0.0;
                reachedStopped = true;
            }

            omega = Math.Clamp(nextOmega, 0.0, RpmToRadPerSec(rp.MaxOverspeedRpm * 1.45));
            pitchDeg = nextPitchDeg;
        }

        double finalRpm = Math.Round(RadPerSecToRpm(omega), 2);
        if (reachedStopped || (mode == RotorOperatingMode.ParkedBraked && finalRpm <= 0.05))
        {
            finalRpm = 0.0;
            if (!startedAsEmergencyStop)
            {
                pitchDeg = 88.0;
            }
        }
        double finalGenRpm = finalRpm <= 0.01 ? 0.0 : Math.Round(finalRpm * rp.GearboxRatio, 0);
        double finalActiveMw = breakerClosed && finalRpm > 0.05
            ? Math.Round(Math.Max(0.0, (lastGenTorqueNm * omega) / 1_000_000.0), 3)
            : 0.0;

        return new RotorStepOutput(
            NextRpm: finalRpm,
            NextGeneratorRpm: finalGenRpm,
            NextPitchDeg: Math.Round(pitchDeg, 1),
            NextActiveMw: finalActiveMw,
            NextBrakeDiscTempC: Math.Round(brakeTempC, 1),
            NextBrakePadWearPct: Math.Round(padWearPct, 2),
            PeakRpmDuringStep: Math.Round(peakRpm, 2),
            BrakeEnergyDissipatedMj: Math.Round(totalBrakeEnergyJ / 1_000_000.0, 3),
            NextBreakerClosed: breakerClosed,
            NextHoldingBrakeEngaged: holdingBrake,
            ReachedStopped: reachedStopped,
            ReachedSyncReady: reachedSyncReady);
    }

    public static (int PitchTicks, int BrakeTicks) EstimateSpinDownTicks(
        TurbineUnitState turbine,
        IReadOnlyDictionary<string, TurbineModelPreset>? models,
        double localWindMps,
        double airDensityKgM3,
        bool isEmergencyBraking,
        int stepMinutes = 1,
        double ambientTempC = 18.0,
        double pitchBearingWearPct = 10.0)
    {
        var tel = turbine.SafeTelemetry;
        double currentRpm = Math.Max(0.0, tel.RotorRpm);
        if (currentRpm <= 0.15 && tel.PitchAngleDeg >= 85.0)
        {
            return (0, 1);
        }

        TurbineModelPreset? preset = null;
        if (models is not null)
        {
            models.TryGetValue(turbine.ModelId, out preset);
        }
        var rp = ResolvePhysics(preset, turbine.RotorDiameterM, turbine.RatedPowerMw, turbine.Archetype);

        // Lightweight scalar coarse-step rollout (no record copies, 2 substeps/min vs 12 RK2) matching curve physics (BL-199).
        const int coarseSubSteps = 2;
        int safeStepMin = Math.Max(1, stepMinutes);
        double dtSec = PhysicalSecondsPerTick / coarseSubSteps;
        double diameterM = Math.Max(10.0, turbine.RotorDiameterM);
        double radiusM = diameterM * 0.5;
        double sweptAreaM2 = Math.PI * radiusM * radiusM;
        double icePct = Math.Clamp(turbine.BladeIceAccumulationPct, 0.0, 100.0);
        double effInertiaKgM2 = rp.RotorInertiaKgM2 * (1.0 + (0.35 * icePct / 100.0));
        double densityKgM3 = airDensityKgM3 > 0.5 ? Math.Clamp(airDensityKgM3, 0.70, 1.55) : 1.225;
        double yawCos = Math.Max(0.0, Math.Cos(Math.Abs(tel.YawErrorDeg) * (Math.PI / 180.0)));
        double effWindMps = Math.Max(0.0, localWindMps) * yawCos;
        double pitchSlewFactor = ComputePitchSlewFactor(tel.PitchReservePct, pitchBearingWearPct, icePct);
        double leeAeroLoss = tel.LeadingEdgeErosionPct <= 35.0
            ? 1.0
            : Math.Clamp(1.0 - ((tel.LeadingEdgeErosionPct - 35.0) * 0.0018), 0.88, 1.0);
        double derateFactor = turbine.DerateCapPct / 100.0;
        double maxPitchSlew = (isEmergencyBraking ? rp.EmergencyPitchSlewDegPerSec : rp.NormalPitchSlewDegPerSec) * pitchSlewFactor;
        double ratedKeJ = Math.Max(1.0, 0.5 * rp.RotorInertiaKgM2 * rp.RatedAngularVelocityRadPerSec * rp.RatedAngularVelocityRadPerSec);

        double omega = RpmToRadPerSec(currentRpm);
        double pitchDeg = Math.Clamp(tel.PitchAngleDeg, 0.0, 88.0);
        double brakeTempC = tel.BrakeDiscTempC;
        double padWearPct = Math.Clamp(tel.BrakePadWearPct, 0.0, 100.0);
        bool breaker = turbine.BreakerClosed;
        bool holdingBrake = tel.HoldingBrakeEngaged;
        double caliperRamp = holdingBrake ? 1.0 : 0.0;
        double emergencyElapsedSec = holdingBrake ? 2.5 : 0.0;
        var mode = isEmergencyBraking ? RotorOperatingMode.EmergencyStop : RotorOperatingMode.NormalSpinDown;
        int pitchTicks = 0;
        int brakeTicks = 0;
        bool reachedStopped = false;

        for (int t = 0; t < 24 && !reachedStopped; t++)
        {
            for (int s = 0; s < coarseSubSteps * safeStepMin; s++)
            {
                double rpmNow = RadPerSecToRpm(omega);
                double maxDelta = maxPitchSlew * dtSec;
                double nextPitchDeg = Math.Min(88.0, pitchDeg + maxDelta);

                if (isEmergencyBraking)
                {
                    emergencyElapsedSec += dtSec;
                    if (emergencyElapsedSec >= 0.8 && omega > 0.01)
                    {
                        holdingBrake = true;
                        caliperRamp = Math.Min(1.0, caliperRamp + (dtSec / 1.5));
                    }
                }
                else if (rpmNow <= rp.BrakeEngagementMaxRpm && pitchDeg >= 70.0)
                {
                    holdingBrake = true;
                    caliperRamp = Math.Min(1.0, caliperRamp + (dtSec / 2.2));
                }

                EvaluateTorquesNm(
                    preset, turbine.Archetype, turbine.RatedPowerMw, rp,
                    radiusM, sweptAreaM2, diameterM, densityKgM3, effWindMps,
                    omega, 0.5 * (pitchDeg + nextPitchDeg), mode, breaker, holdingBrake, caliperRamp,
                    padWearPct, brakeTempC, icePct, leeAeroLoss, derateFactor,
                    out double tAero, out double tGen, out double tBrake, out double tLoss);

                double net = tAero - tGen - tBrake - tLoss;
                double preStepKeJ = 0.5 * effInertiaKgM2 * omega * omega;
                double nextOmega = (omega <= 1e-4 && net <= 0.0) ? 0.0 : Math.Max(0.0, omega + ((net / effInertiaKgM2) * dtSec));
                if (nextOmega < 0.006 && net < 0.0) nextOmega = 0.0;

                double avgOmega = 0.5 * (omega + nextOmega);
                double stepBrakeEnergyJ = tBrake * avgOmega * dtSec;
                double maxDissipatedJ = preStepKeJ + Math.Max(0.0, tAero * avgOmega * dtSec);
                if (nextOmega <= 0.0 && stepBrakeEnergyJ > maxDissipatedJ) stepBrakeEnergyJ = maxDissipatedJ;
                if (stepBrakeEnergyJ > 0.0)
                {
                    double wearHeatMult = brakeTempC > 220.0 ? 1.85 : (brakeTempC > 150.0 ? 1.3 : 1.0);
                    padWearPct = Math.Min(100.0, padWearPct + ((stepBrakeEnergyJ / ratedKeJ) * 18.0 * wearHeatMult));
                }
                double dT = (stepBrakeEnergyJ / (rp.BrakeThermalCapacityKjPerC * 1000.0))
                            - (DiscCoolRatePerSec * (brakeTempC - ambientTempC) * dtSec);
                brakeTempC = Math.Max(Math.Min(brakeTempC, ambientTempC + 2.0), brakeTempC + dT);

                double nextRpm = RadPerSecToRpm(nextOmega);
                if (!isEmergencyBraking)
                {
                    if (breaker && (pitchDeg >= 52.0 || (tAero <= 0.0 && nextRpm <= rp.MinOperatingRpm * 0.72)))
                    {
                        breaker = false;
                    }
                    if (holdingBrake && nextRpm <= 0.05 && nextPitchDeg >= 86.0)
                    {
                        reachedStopped = true;
                        break;
                    }
                }
                else if (holdingBrake && nextRpm <= 0.05)
                {
                    reachedStopped = true;
                    break;
                }

                omega = Math.Clamp(nextOmega, 0.0, RpmToRadPerSec(rp.MaxOverspeedRpm * 1.45));
                pitchDeg = nextPitchDeg;
            }

            if (holdingBrake) brakeTicks++;
            else pitchTicks++;
        }

        if (brakeTicks == 0)
        {
            brakeTicks = 1;
        }
        return (Math.Max(0, pitchTicks), brakeTicks);
    }

    public static (int ReleaseTicks, int SyncTicks) EstimateSpinUpTicks(
        TurbineUnitState turbine,
        IReadOnlyDictionary<string, TurbineModelPreset>? models,
        double localWindMps,
        double airDensityKgM3,
        int stepMinutes = 1,
        double ambientTempC = 18.0,
        double pitchBearingWearPct = 10.0)
    {
        var tel = turbine.SafeTelemetry;
        TurbineModelPreset? preset = null;
        if (models is not null)
        {
            models.TryGetValue(turbine.ModelId, out preset);
        }
        var rp = ResolvePhysics(preset, turbine.RotorDiameterM, turbine.RatedPowerMw, turbine.Archetype);

        // Lightweight scalar coarse-step rollout (no record copies, 2 substeps/min) using actual ambient/bearing inputs (BL-199).
        const int coarseSubSteps = 2;
        int safeStepMin = Math.Max(1, stepMinutes);
        double dtSec = PhysicalSecondsPerTick / coarseSubSteps;
        double diameterM = Math.Max(10.0, turbine.RotorDiameterM);
        double radiusM = diameterM * 0.5;
        double sweptAreaM2 = Math.PI * radiusM * radiusM;
        double icePct = Math.Clamp(turbine.BladeIceAccumulationPct, 0.0, 100.0);
        double effInertiaKgM2 = rp.RotorInertiaKgM2 * (1.0 + (0.35 * icePct / 100.0));
        double densityKgM3 = airDensityKgM3 > 0.5 ? Math.Clamp(airDensityKgM3, 0.70, 1.55) : 1.225;
        double cutIn = preset?.CutInWindSpeedMps ?? 3.0;
        double rawWindMps = Math.Max(localWindMps, cutIn + 1.0);
        double yawCos = Math.Max(0.0, Math.Cos(Math.Abs(tel.YawErrorDeg) * (Math.PI / 180.0)));
        double effWindMps = Math.Max(0.0, rawWindMps) * yawCos;
        double pitchSlewFactor = ComputePitchSlewFactor(tel.PitchReservePct, pitchBearingWearPct, icePct);
        double leeAeroLoss = tel.LeadingEdgeErosionPct <= 35.0
            ? 1.0
            : Math.Clamp(1.0 - ((tel.LeadingEdgeErosionPct - 35.0) * 0.0018), 0.88, 1.0);
        double maxPitchSlew = rp.NormalPitchSlewDegPerSec * pitchSlewFactor;
        double derateFactor = turbine.DerateCapPct / 100.0;
        double syncOmega = RpmToRadPerSec(rp.MinOperatingRpm * 0.90);

        double omega = RpmToRadPerSec(Math.Max(0.0, tel.RotorRpm));
        double pitchDeg = Math.Clamp(tel.PitchAngleDeg, 0.0, 88.0);
        double brakeTempC = Math.Max(ambientTempC, tel.BrakeDiscTempC);
        int totalTicks = 0;

        for (int t = 0; t < 16; t++)
        {
            totalTicks++;
            bool reachedSync = false;
            for (int s = 0; s < coarseSubSteps * safeStepMin; s++)
            {
                double currentRpm = RadPerSecToRpm(omega);
                double targetPitch = ComputeSpinUpPitchTargetDeg(preset, rp, currentRpm, rawWindMps);
                double pitchDelta = targetPitch - pitchDeg;
                double maxDelta = maxPitchSlew * dtSec;
                double nextPitchDeg = Math.Abs(pitchDelta) <= maxDelta
                    ? targetPitch
                    : pitchDeg + (Math.Sign(pitchDelta) * maxDelta);
                nextPitchDeg = Math.Clamp(nextPitchDeg, 0.0, 88.0);

                EvaluateTorquesNm(
                    preset, turbine.Archetype, turbine.RatedPowerMw, rp,
                    radiusM, sweptAreaM2, diameterM, densityKgM3, effWindMps,
                    omega, 0.5 * (pitchDeg + nextPitchDeg), RotorOperatingMode.SpinUp,
                    breakerClosed: false, holdingBrake: false, caliperRamp: 0.0,
                    tel.BrakePadWearPct, brakeTempC, icePct, leeAeroLoss, derateFactor,
                    out double tAero, out double tGen, out double tBrake, out double tLoss);

                double net = tAero - tGen - tBrake - tLoss;
                omega = Math.Clamp(omega + ((net / effInertiaKgM2) * dtSec), 0.0, RpmToRadPerSec(rp.MaxOverspeedRpm * 1.45));
                pitchDeg = nextPitchDeg;
                if (omega >= syncOmega)
                {
                    reachedSync = true;
                    break;
                }
            }
            if (reachedSync)
            {
                break;
            }
        }

        int releaseTicks = totalTicks >= 5 ? 2 : 1;
        int syncTicks = Math.Max(1, totalTicks - releaseTicks);
        return (releaseTicks, syncTicks);
    }

    /// <summary>
    /// Hard per-model physical upper bounds guaranteeing that blades, rotor RPM, generator RPM,
    /// and nacelle heading never jump by physically impossible amounts across mode transitions (BL-182).
    /// </summary>
    public static TurbineComponentTelemetry ApplyPhysicalTransitionBounds(
        TurbineComponentTelemetry prevTel,
        TurbineComponentTelemetry nextTel,
        TurbineRotorPhysics rp,
        bool isEmergency,
        int stepMinutes)
    {
        double physSec = PhysicalSecondsPerTick * Math.Max(1, stepMinutes);
        double maxPitchDelta = (isEmergency ? rp.EmergencyPitchSlewDegPerSec : rp.NormalPitchSlewDegPerSec) * physSec * 1.15;
        double boundedPitch = Math.Clamp(
            nextTel.PitchAngleDeg,
            Math.Max(0.0, prevTel.PitchAngleDeg - maxPitchDelta),
            Math.Min(88.0, prevTel.PitchAngleDeg + maxPitchDelta));

        double maxRpmDelta = Math.Max(
            isEmergency ? 4.0 : 2.2,
            rp.RatedRotorRpm * (isEmergency ? 1.15 : 0.72) * Math.Max(1, stepMinutes));
        double boundedRpm = Math.Clamp(
            nextTel.RotorRpm,
            Math.Max(0.0, prevTel.RotorRpm - maxRpmDelta),
            Math.Min(rp.MaxOverspeedRpm * 1.45, prevTel.RotorRpm + maxRpmDelta));

        double boundedGenRpm = (boundedRpm <= 0.01 || nextTel.GeneratorRpm <= 0.01)
            ? 0.0
            : Math.Round(boundedRpm * rp.GearboxRatio, 0);

        // Yaw tracking runs in simulated-minute seconds (matching TurbineUnitState.YawSlewRateDegPerMin), not SCADA-dilated physSec.
        double maxYawDelta = Math.Max(TurbineUnitState.YawSlewRateDegPerMin, rp.MaxYawSlewDegPerSec * 60.0) * 1.15 * Math.Max(1, stepMinutes);
        double rawYawDiff = ((nextTel.YawAngleDeg - prevTel.YawAngleDeg + 540.0) % 360.0) - 180.0;
        double boundedYaw = prevTel.YawAngleDeg;
        if (Math.Abs(rawYawDiff) <= maxYawDelta)
        {
            boundedYaw = nextTel.YawAngleDeg;
        }
        else
        {
            double clamped = (prevTel.YawAngleDeg + (Math.Sign(rawYawDiff) * maxYawDelta)) % 360.0;
            boundedYaw = clamped < 0.0 ? clamped + 360.0 : clamped;
        }

        return nextTel with
        {
            PitchAngleDeg = Math.Round(boundedPitch, 1),
            RotorRpm = Math.Round(boundedRpm, 2),
            GeneratorRpm = boundedGenRpm,
            YawAngleDeg = Math.Round(boundedYaw, 1)
        };
    }

    internal static void EvaluateTorquesNm(
        TurbineModelPreset? preset,
        DrivetrainArchetype archetype,
        double ratedPowerMw,
        TurbineRotorPhysics rp,
        double radiusM,
        double sweptAreaM2,
        double rotorDiameterM,
        double airDensityKgM3,
        double effWindMps,
        double omega,
        double pitchDeg,
        RotorOperatingMode mode,
        bool breakerClosed,
        bool holdingBrake,
        double caliperRamp,
        double padWearPct,
        double brakeTempC,
        double bladeIcePct,
        double leeAeroLoss,
        double derateFactor,
        out double tAeroNm,
        out double tGenNm,
        out double tBrakeNm,
        out double tLossNm)
    {
        double ratedWind = preset?.RatedWindSpeedMps ?? 11.5;
        double ratedOmega = rp.RatedAngularVelocityRadPerSec;
        double ratedTorqueNm = (Math.Max(0.1, ratedPowerMw) * 1_000_000.0) / Math.Max(0.1, ratedOmega);
        double iceAeroLoss = Math.Clamp(1.0 - (bladeIcePct * 0.0045), 0.65, 1.0) * leeAeroLoss;
        double vSafe = Math.Max(0.5, effWindMps);
        double tipSpeedRatio = (omega * radiusM) / vSafe;

        double beta0Deg = Math.Clamp(25.0 + (1.25 * Math.Min(tipSpeedRatio, 10.0)), 26.0, 39.0);
        double windPowerScale = 0.5 * airDensityKgM3 * sweptAreaM2 * vSafe * vSafe * vSafe * iceAeroLoss;

        double freewheelEqOmega = (pitchDeg >= 82.0 && !holdingBrake && mode is RotorOperatingMode.FreewheelIdle or RotorOperatingMode.ProtectiveCutOut)
            ? RpmToRadPerSec(ComputeFreewheelEquilibriumRpm(rp, rotorDiameterM, effWindMps, airDensityKgM3))
            : -1.0;

        if (pitchDeg < beta0Deg)
        {
            double invLi = (1.0 / (Math.Max(0.8, tipSpeedRatio) + (0.08 * pitchDeg))) - (0.035 / (Math.Pow(pitchDeg, 3.0) + 1.0));
            double cpRaw = 0.5176 * ((116.0 * invLi) - (0.4 * pitchDeg) - 5.0) * Math.Exp(-21.0 * invLi);
            double cpClamped = Math.Clamp(cpRaw, 0.0, 0.48);
            double torqueFromCp = omega > 0.05
                ? (cpClamped * windPowerScale) / omega
                : 0.22 * (0.5 * airDensityKgM3 * sweptAreaM2 * radiusM * vSafe * vSafe) * Math.Clamp(1.0 - (pitchDeg / beta0Deg), 0.15, 1.0);

            double minLiftFrac = Math.Pow(Math.Clamp(1.0 - (pitchDeg / beta0Deg), 0.0, 1.0), 0.85);
            double liftFactor = Math.Clamp(effWindMps / Math.Max(1.0, ratedWind), 0.0, 1.85);
            double steadyAnchorNm = ratedTorqueNm * Math.Min(2.25, liftFactor * liftFactor) * minLiftFrac * iceAeroLoss;
            double blend = pitchDeg < 18.0 ? 0.55 : 0.72;
            tAeroNm = (blend * steadyAnchorNm) + ((1.0 - blend) * Math.Min(torqueFromCp, ratedTorqueNm * 2.35));
        }
        else if (freewheelEqOmega >= 0.0 && omega <= Math.Max(freewheelEqOmega * 1.35, RpmToRadPerSec(1.8)))
        {
            double eqDragNm = ratedTorqueNm * 0.015;
            tAeroNm = freewheelEqOmega > 0.005
                ? eqDragNm * Math.Clamp(1.0 + (((freewheelEqOmega - omega) / freewheelEqOmega) * 2.2), -2.5, 3.0)
                : 0.0;
        }
        else
        {
            double brakeProg = Math.Clamp((pitchDeg - beta0Deg) / Math.Max(1.0, 88.0 - beta0Deg), 0.0, 1.0);
            double omegaRatio = omega / Math.Max(0.1, ratedOmega);
            double windLoadRatio = Math.Clamp(effWindMps / Math.Max(1.0, ratedWind), 0.25, 1.90);
            double densityScale = Math.Clamp(airDensityKgM3 / 1.225, 0.72, 1.25);
            double windResistance = 1.0 / (0.72 + (0.28 * windLoadRatio));

            double aeroBrakeMag = ratedTorqueNm * densityScale * windResistance
                                  * (0.30 + (0.70 * Math.Pow(brakeProg, 1.25)))
                                  * (0.22 + (0.78 * omegaRatio));
            tAeroNm = -aeroBrakeMag;
        }

        tGenNm = 0.0;
        if (breakerClosed && omega > 0.01)
        {
            double curveMw = preset is not null
                ? preset.InterpolatePowerMw(effWindMps)
                : Math.Clamp((effWindMps - 3.0) / 8.5, 0.0, 1.0) * ratedPowerMw;
            double ratedCapNm = (Math.Max(0.0, curveMw * Math.Clamp(derateFactor, 0.0, 1.15)) * 1_000_000.0) / Math.Max(0.05, omega);
            if (mode is RotorOperatingMode.NormalSpinDown or RotorOperatingMode.ProtectiveCutOut)
            {
                double unloadFrac = Math.Clamp(1.0 - (pitchDeg / 56.0), 0.0, 1.0);
                tGenNm = Math.Max(0.0, Math.Min(ratedTorqueNm, tAeroNm) * unloadFrac);
            }
            else if (mode == RotorOperatingMode.Generating)
            {
                // Grid-connected Region-3 pitch/torque governor tracks targetOmega tightly even during thermal derates.
                double targetOmega = RpmToRadPerSec(ComputeTargetGeneratingRpm(preset, rp, effWindMps));
                double speedErr = omega - targetOmega;
                double kOpt = ratedTorqueNm / Math.Max(0.01, ratedOmega * ratedOmega);
                double mpptNm = kOpt * omega * omega;
                double trimNm = speedErr * ratedTorqueNm * 1.4;
                tGenNm = Math.Clamp(Math.Min(ratedCapNm * 1.05, mpptNm + trimNm), 0.0, ratedTorqueNm * Math.Max(1.05, derateFactor));
            }
        }

        double lossBaseNm = ratedTorqueNm * (archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS ? 0.011 : 0.017);
        tLossNm = omega > 0.001
            ? lossBaseNm * (0.35 + (0.65 * (omega / Math.Max(0.1, ratedOmega))))
            : 0.0;

        if (mode == RotorOperatingMode.Generating && breakerClosed && omega > 0.01)
        {
            double targetOmega = RpmToRadPerSec(ComputeTargetGeneratingRpm(preset, rp, effWindMps));
            if (omega >= targetOmega && tAeroNm > tGenNm + tLossNm)
            {
                double steadyPitchDeg = ComputeSteadyPitchDeg(preset, effWindMps, derateFactor);
                double pitchLagDeg = Math.Max(0.0, steadyPitchDeg - pitchDeg);
                double lagFrac = Math.Clamp((pitchLagDeg - 2.5) / 15.0, 0.0, 1.0);
                tAeroNm = (tGenNm + tLossNm) + ((tAeroNm - (tGenNm + tLossNm)) * lagFrac);
            }
        }

        tBrakeNm = 0.0;
        if (holdingBrake && caliperRamp > 0.001 && omega > 0.0005)
        {
            double wearFactor = Math.Clamp((padWearPct - 20.0) / 80.0, 0.0, 1.0);
            double wearFade = 1.0 - (0.45 * wearFactor);
            double thermalFade = brakeTempC <= 220.0
                ? 1.0
                : Math.Clamp(1.0 - (((brakeTempC - 220.0) / 220.0) * 0.42), 0.52, 1.0);
            tBrakeNm = rp.MechanicalBrakeTorqueKnm * 1000.0 * caliperRamp * wearFade * thermalFade;
        }
    }

    internal static double RpmToRadPerSec(double rpm) => rpm * (2.0 * Math.PI / 60.0);
    internal static double RadPerSecToRpm(double radPerSec) => radPerSec * (60.0 / (2.0 * Math.PI));
}
