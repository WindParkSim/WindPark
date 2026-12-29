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
        var geared = CreateUnit(DrivetrainArchetype.GEARED_DFIG, rpm: 14.0);
        var dd = CreateUnit(DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS, rpm: 10.8);

        var (gearedPitch, _) = TurbineSubsystemsEngine.ComputeSpinDownStageTicks(geared, 11.0, 8, false, 1.225);
        var (ddPitch, _) = TurbineSubsystemsEngine.ComputeSpinDownStageTicks(dd, 11.0, 11, false, 1.225);
        Assert.True(ddPitch > gearedPitch);

        var (_, ddSync) = TurbineSubsystemsEngine.ComputeSpinUpStageTicks(8, 10.0, 1.225, 0.0, 0.0, DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS);
        var (_, gearedSync) = TurbineSubsystemsEngine.ComputeSpinUpStageTicks(8, 10.0, 1.225, 0.0, 0.0, DrivetrainArchetype.GEARED_DFIG);
        Assert.True(ddSync >= gearedSync);

        // Nonlinear feathering: higher pitch angle (~55°) produces steeper aerodynamic RPM drop than low pitch (~12°).
        var earlyUnit = CreateUnit(rpm: 14.0, pitchDeg: 8.0);
        var lateUnit = CreateUnit(rpm: 14.0, pitchDeg: 52.0);
        var (earlyPitch, earlyRpm, _) = TurbineSubsystemsEngine.ComputeAerodynamicFeatherStep(earlyUnit, 11.0, 1.225, 5, 4, false, true);
        var (latePitch, lateRpm, _) = TurbineSubsystemsEngine.ComputeAerodynamicFeatherStep(lateUnit, 11.0, 1.225, 5, 4, false, true);
        double earlyDrop = 14.0 - earlyRpm;
        double lateDrop = 14.0 - lateRpm;
        Assert.True(latePitch > earlyPitch);
        Assert.True(lateDrop > earlyDrop, $"Expected steeper RPM drop at high feather angle (lateDrop={lateDrop:F2} vs earlyDrop={earlyDrop:F2}).");
    }
}
