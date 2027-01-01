using WindPark.Contracts.Domains;
using WindPark.Core.Presets;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class PitchAerodynamicPhysicsTests
{
    private static TurbineUnitState CreateUnit(
        DrivetrainArchetype archetype = DrivetrainArchetype.GEARED_DFIG,
        double rpm = 14.5,
        double pitchDeg = 6.0,
        double icePct = 0.0,
        double yawErrDeg = 0.0,
        double activeMw = 2.8)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.0);
        var t = world.TurbineFleet.Turbines[0];
        return t with
        {
            Archetype = archetype,
            ActivePowerMw = activeMw,
            BladeIceAccumulationPct = icePct,
            Telemetry = t.SafeTelemetry with
            {
                RotorRpm = rpm,
                PitchAngleDeg = pitchDeg,
                YawErrorDeg = yawErrDeg,
                BrakePadWearPct = 10.0
            }
        };
    }

    [Fact]
    public void SpinDownStageTicks_ScalesWithRpmWindIcing_AndEmergencyHalvesDuration()
    {
        var cleanLow = CreateUnit(rpm: 6.0, icePct: 0.0);
        var icedHigh = CreateUnit(rpm: 15.0, icePct: 65.0);

        var (lowPitch, _) = TurbineSubsystemsEngine.ComputeSpinDownStageTicks(cleanLow, localWindMps: 7.0, nominalSpinDownTicks: 8, isEmergencyBraking: false, airDensityKgM3: 1.225);
        var (highPitch, highBrake) = TurbineSubsystemsEngine.ComputeSpinDownStageTicks(icedHigh, localWindMps: 18.0, nominalSpinDownTicks: 8, isEmergencyBraking: false, airDensityKgM3: 1.225);
        var (emergPitch, emergBrake) = TurbineSubsystemsEngine.ComputeSpinDownStageTicks(icedHigh, localWindMps: 18.0, nominalSpinDownTicks: 8, isEmergencyBraking: true, airDensityKgM3: 1.225);

        Assert.True(highPitch > lowPitch, $"Expected high RPM/wind/iced pitch ticks ({highPitch}) > low ({lowPitch}).");
        Assert.True(emergPitch + emergBrake < highPitch + highBrake, "Expected emergency braking to shorten total spin-down duration.");
    }

    [Fact]
    public void AirDensity_CouplesToAerodynamicSpinDownAndSpinUp()
    {
        var unit = CreateUnit(rpm: 14.5, icePct: 0.0);

        var (thinPitch, _) = TurbineSubsystemsEngine.ComputeSpinDownStageTicks(unit, localWindMps: 12.0, nominalSpinDownTicks: 10, isEmergencyBraking: false, airDensityKgM3: 0.92);
        var (densePitch, _) = TurbineSubsystemsEngine.ComputeSpinDownStageTicks(unit, localWindMps: 12.0, nominalSpinDownTicks: 10, isEmergencyBraking: false, airDensityKgM3: 1.38);
        Assert.True(densePitch <= thinPitch, $"Dense air ({densePitch}) should brake at least as fast as thin alpine air ({thinPitch}).");

        var (_, thinSync) = TurbineSubsystemsEngine.ComputeSpinUpStageTicks(8, localWindMps: 10.0, airDensityKgM3: 0.92, bladeIcePct: 0.0, yawErrorDeg: 0.0, archetype: DrivetrainArchetype.GEARED_DFIG);
        var (_, denseSync) = TurbineSubsystemsEngine.ComputeSpinUpStageTicks(8, localWindMps: 10.0, airDensityKgM3: 1.38, bladeIcePct: 0.0, yawErrorDeg: 0.0, archetype: DrivetrainArchetype.GEARED_DFIG);
        Assert.True(denseSync <= thinSync, $"Dense air ({denseSync}) should spin up at least as fast as thin air ({thinSync}).");
    }

    [Fact]
    public void DirectDriveInertia_TakesLongerThanGeared_AndAerodynamicFeatherIsNonlinear()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var models = MapPresetLoader.LoadMap(dataDir, "texas-high-plains").TurbineModels;
        var geared = CreateUnit(DrivetrainArchetype.GEARED_DFIG, rpm: 12.2) with { ModelId = "geared-dfig-3mw", RotorDiameterM = 127.0, RatedPowerMw = 3.0 };
        var dd = CreateUnit(DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS, rpm: 10.2) with { ModelId = "direct-drive-6mw", RotorDiameterM = 158.0, RatedPowerMw = 6.1 };

        var (gearedPitch, gearedBrake) = TurbineSubsystemsEngine.ComputeSpinDownStageTicks(geared, 11.0, 8, false, 1.225, models);
        var (ddPitch, ddBrake) = TurbineSubsystemsEngine.ComputeSpinDownStageTicks(dd, 11.0, 11, false, 1.225, models);
        Assert.True(ddPitch + ddBrake >= gearedPitch + gearedBrake, $"Expected DD 6.1 MW ({ddPitch}+{ddBrake}) >= Geared 3.0 MW ({gearedPitch}+{gearedBrake}).");

        var (_, ddSync) = TurbineSubsystemsEngine.ComputeSpinUpStageTicks(8, 10.0, 1.225, 0.0, 0.0, DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS);
        var (_, gearedSync) = TurbineSubsystemsEngine.ComputeSpinUpStageTicks(8, 10.0, 1.225, 0.0, 0.0, DrivetrainArchetype.GEARED_DFIG);
        Assert.True(ddSync >= gearedSync);

        // Nonlinear feathering (feather-before-deceleration): low pitch (~8°) holds speed under constant wind while high pitch (~52°) brakes sharply.
        var earlyUnit = CreateUnit(rpm: 12.2, pitchDeg: 8.0) with { ModelId = "geared-dfig-3mw", RotorDiameterM = 127.0, RatedPowerMw = 3.0 };
        var lateUnit = CreateUnit(rpm: 12.2, pitchDeg: 52.0) with { ModelId = "geared-dfig-3mw", RotorDiameterM = 127.0, RatedPowerMw = 3.0 };
        var (earlyPitch, earlyRpm, _) = TurbineSubsystemsEngine.ComputeAerodynamicFeatherStep(earlyUnit, 11.0, 1.225, 5, 4, false, true, models);
        var (latePitch, lateRpm, _) = TurbineSubsystemsEngine.ComputeAerodynamicFeatherStep(lateUnit, 11.0, 1.225, 5, 4, false, true, models);
        Assert.True(latePitch > earlyPitch);
        Assert.True(lateRpm < earlyRpm, $"Expected steeper RPM drop at high feather angle (lateRpm={lateRpm:F2} vs earlyRpm={earlyRpm:F2}).");
    }

    [Fact]
    public void StationaryAndCurtailedUnits_ParkRapidlyWithoutUnfeathering_Bl182()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var models = MapPresetLoader.LoadMap(dataDir, "texas-high-plains").TurbineModels;
        var mega = models["offshore-mega-18mw"];

        var stopped = CreateUnit(mega.Archetype, rpm: 0.0, pitchDeg: 88.0, activeMw: 0.0) with
        {
            ModelId = mega.ModelId,
            RotorDiameterM = mega.RotorDiameterM,
            RatedPowerMw = mega.RatedPowerMw
        };

        var (stopPitchTicks, stopBrakeTicks) = TurbineSubsystemsEngine.ComputeSpinDownStageTicks(stopped, 11.0, 18, false, 1.225, models);
        Assert.Equal(0, stopPitchTicks);
        Assert.Equal(1, stopBrakeTicks);

        var (nextPitch, nextRpm, nextMw) = TurbineSubsystemsEngine.ComputeAerodynamicFeatherStep(stopped, 11.0, 1.225, 1, 0, false, false, models);
        Assert.Equal(88.0, nextPitch);
        Assert.Equal(0.0, nextRpm);
        Assert.Equal(0.0, nextMw);

        var curtailed = stopped with
        {
            Telemetry = stopped.SafeTelemetry with { RotorRpm = 0.45, PitchAngleDeg = 84.0 }
        };
        var rated = stopped with
        {
            ActivePowerMw = mega.RatedPowerMw,
            BreakerClosed = true,
            Telemetry = stopped.SafeTelemetry with { RotorRpm = mega.EffectiveRotorPhysics.RatedRotorRpm, PitchAngleDeg = 2.0 }
        };

        var (curtP, curtB) = TurbineSubsystemsEngine.ComputeSpinDownStageTicks(curtailed, 9.0, 18, false, 1.225, models);
        var (ratedP, ratedB) = TurbineSubsystemsEngine.ComputeSpinDownStageTicks(rated, 11.0, 18, false, 1.225, models);
        Assert.True(curtP + curtB <= Math.Max(1, (int)Math.Ceiling((ratedP + ratedB) * 0.40)),
            $"Curtailed stop ({curtP + curtB}t) should be <= 40% of rated ({ratedP + ratedB}t).");
    }

    [Fact]
    public void PerModelRotorPhysics_ScalesRpmInertiaAndFreewheelIdleCorrectly_Bl182()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var models = MapPresetLoader.LoadMap(dataDir, "texas-high-plains").TurbineModels;
        var v52 = models["compact-starter-0p85mw"];
        var ge3 = models["geared-dfig-3mw"];
        var sg18 = models["offshore-mega-18mw"];

        Assert.True(v52.EffectiveRotorPhysics.RatedRotorRpm > ge3.EffectiveRotorPhysics.RatedRotorRpm);
        Assert.True(ge3.EffectiveRotorPhysics.RatedRotorRpm > sg18.EffectiveRotorPhysics.RatedRotorRpm);
        Assert.True(v52.EffectiveRotorPhysics.RotorInertiaKgM2 < ge3.EffectiveRotorPhysics.RotorInertiaKgM2);
        Assert.True(ge3.EffectiveRotorPhysics.RotorInertiaKgM2 < sg18.EffectiveRotorPhysics.RotorInertiaKgM2);

        // Freewheeling idle is 0.0 in dead calm (<1.8 m/s) and gently positive in wind.
        Assert.Equal(0.0, TurbineRotorDynamics.ComputeFreewheelEquilibriumRpm(ge3.EffectiveRotorPhysics, ge3.RotorDiameterM, 1.0, 1.225));
        double breezeIdle = TurbineRotorDynamics.ComputeFreewheelEquilibriumRpm(ge3.EffectiveRotorPhysics, ge3.RotorDiameterM, 6.0, 1.225);
        double galeIdle = TurbineRotorDynamics.ComputeFreewheelEquilibriumRpm(ge3.EffectiveRotorPhysics, ge3.RotorDiameterM, 16.0, 1.225);
        Assert.InRange(breezeIdle, 0.2, 1.2);
        Assert.True(galeIdle >= breezeIdle);
    }

    [Fact]
    public void ApplyPhysicalTransitionBounds_PreventsImpossibleSingleTickJumps_Bl182()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var models = MapPresetLoader.LoadMap(dataDir, "texas-high-plains").TurbineModels;
        var sg18 = models["offshore-mega-18mw"];
        var rp = sg18.EffectiveRotorPhysics;

        var prev = TurbineComponentTelemetry.Default with { PitchAngleDeg = 2.0, RotorRpm = 7.0, GeneratorRpm = 7.0, YawAngleDeg = 100.0 };
        var impossible = prev with { PitchAngleDeg = 88.0, RotorRpm = 0.0, GeneratorRpm = 0.0, YawAngleDeg = 270.0 };

        var bounded = TurbineRotorDynamics.ApplyPhysicalTransitionBounds(prev, impossible, rp, isEmergency: false, stepMinutes: 1);
        Assert.True(bounded.PitchAngleDeg < 88.0, "Normal 18 MW pitch must be slew-limited below 88° in 1 tick.");
        Assert.True(bounded.RotorRpm > 0.0, "18 MW rotor must not snap 7 -> 0 RPM in 1 normal tick.");
        Assert.Equal(0.0, bounded.GeneratorRpm);
        Assert.True(bounded.YawAngleDeg < 140.0, "Nacelle yaw must be slew-limited.");
    }

    [Fact]
    public void EmergencyStop_OnAlreadyStoppedUnit_CausesZeroBrakeFireAndMinimalHeat_Bl182()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var models = MapPresetLoader.LoadMap(dataDir, "texas-high-plains").TurbineModels;
        var sg18 = models["offshore-mega-18mw"];

        var step = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
            Preset: sg18,
            Archetype: sg18.Archetype,
            RotorDiameterM: sg18.RotorDiameterM,
            RatedPowerMw: sg18.RatedPowerMw,
            CurrentRpm: 0.0,
            CurrentPitchDeg: 88.0,
            CurrentBrakeDiscTempC: 20.0,
            CurrentBrakePadWearPct: 10.0,
            WindSpeedMps: 22.0,
            AirDensityKgM3: 1.225,
            AmbientTempC: 18.0,
            YawErrorDeg: 0.0,
            BladeIcePct: 0.0,
            LeadingEdgeErosionPct: 0.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 0.0,
            DerateFactor: 0.0,
            AlgoPitchBiasDeg: 0.0,
            HwrtPitchExtraDeg: 0.0,
            BreakerClosed: false,
            HoldingBrakeEngaged: true,
            Mode: RotorOperatingMode.EmergencyStop,
            StepMinutes: 1));

        Assert.True(step.ReachedStopped);
        Assert.Equal(0.0, step.NextRpm);
        Assert.Equal(88.0, step.NextPitchDeg);
        Assert.Equal(0.0, step.BrakeEnergyDissipatedMj);
        Assert.Equal(10.0, step.NextBrakePadWearPct);
        Assert.True(step.NextBrakeDiscTempC <= 22.0);
    }
}
