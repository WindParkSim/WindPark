using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Core.Presets;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Verifies BL-069 capability-driven turbine models, capability-filtered 4-tier OT/SCADA sensors,
/// and upgrade delta discovery across all 14 OEM turbine presets.
/// </summary>
public sealed class TurbineModelCapabilitiesTests
{
    [Fact]
    public void All14TurbineModels_DeclareValidDifferentiatedCapabilities()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        Assert.Equal(14, bundle.TurbineModels.Count);

        foreach (var model in bundle.TurbineModels.Values)
        {
            Assert.NotNull(model.Capabilities);
            var caps = model.EffectiveCapabilities;
            Assert.InRange(caps.FlexibleRatingMinPct, 40.0, 100.0);
            Assert.InRange(caps.FlexibleRatingMaxBoostPct, 100.0, 115.0);
            Assert.True(caps.AmbientTempMinC < caps.AmbientDerateStartC && caps.AmbientDerateStartC < caps.AmbientTempMaxC);
            Assert.NotEmpty(caps.BuildCapabilityBadges());

            if (model.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
            {
                Assert.False(caps.HasOilDebrisMonitor);
            }
        }

        // Compact starter (V52) is passive vent, no heaters, no HWRT, no STATCOM, no oil debris, no yaw battery
        var v52 = bundle.TurbineModels["compact-starter-0p85mw"].EffectiveCapabilities;
        Assert.Equal(NacelleCoolingType.PASSIVE_VENT, v52.NacelleCoolingType);
        Assert.False(v52.HasBladeHeaterSystem);
        Assert.False(v52.HighWindRideThroughSupported);
        Assert.Equal(ReactivePowerCapability.NONE, v52.ReactivePowerCapability);
        Assert.False(v52.HasOilDebrisMonitor);
        Assert.False(v52.HasYawBackupBattery);

        // Mega-Class onshore (V172-7.5) has full modern capabilities
        var v172 = bundle.TurbineModels["mega-onshore-7p5mw"].EffectiveCapabilities;
        Assert.Equal(NacelleCoolingType.ACTIVE_HVAC_CHILLER, v172.NacelleCoolingType);
        Assert.True(v172.HasBladeHeaterSystem);
        Assert.True(v172.HighWindRideThroughSupported);
        Assert.Equal(ReactivePowerCapability.STOPPED_ROTOR_STATCOM, v172.ReactivePowerCapability);
        Assert.True(v172.HasOilDebrisMonitor);
        Assert.True(v172.HasYawBackupBattery);
        Assert.Equal(110.0, v172.FlexibleRatingMaxBoostPct);
    }

    [Fact]
    public void CapabilityDrivenSensors_OmitGhostSensorsForPassiveAndDirectDriveModels()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");

        var v52 = bundle.TurbineModels["compact-starter-0p85mw"];
        var v52Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-099", v52.Archetype, 1, v52.EffectiveCapabilities);
        Assert.DoesNotContain(v52Sensors, s => s.SensorId.EndsWith("-AIR-FILT", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(v52Sensors, s => s.SensorId.EndsWith("-OIL-DEBRIS", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(v52Sensors, s => s.SensorId.EndsWith("-HTR-HRS", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(v52Sensors, s => s.SensorId.EndsWith("-HVAC-HRS", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(v52Sensors, s => s.SensorId.EndsWith("-CONV-MVAR", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(v52Sensors, s => s.SensorId.EndsWith("-YAW-BATT", StringComparison.OrdinalIgnoreCase));

        var v172 = bundle.TurbineModels["mega-onshore-7p5mw"];
        var v172Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-099", v172.Archetype, 1, v172.EffectiveCapabilities);
        Assert.Contains(v172Sensors, s => s.SensorId.EndsWith("-AIR-FILT", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(v172Sensors, s => s.SensorId.EndsWith("-OIL-DEBRIS", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(v172Sensors, s => s.SensorId.EndsWith("-HTR-HRS", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(v172Sensors, s => s.SensorId.EndsWith("-HVAC-HRS", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(v172Sensors, s => s.SensorId.EndsWith("-CONV-MVAR", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(v172Sensors, s => s.SensorId.EndsWith("-YAW-BATT", StringComparison.OrdinalIgnoreCase));
        Assert.True(v172Sensors.Count > v52Sensors.Count);

        var dd6 = bundle.TurbineModels["direct-drive-6mw"];
        var dd6Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-098", dd6.Archetype, 1, dd6.EffectiveCapabilities);
        Assert.DoesNotContain(dd6Sensors, s => s.SensorId.EndsWith("-OIL-DEBRIS", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(dd6Sensors, s => s.SensorId.EndsWith("-AIR-FILT", StringComparison.OrdinalIgnoreCase));

        // Upgrade delta summary from V52 -> V172 clearly reports unlocked capabilities and sensor count gain
        string delta = v172.EffectiveCapabilities.BuildUpgradeDeltaSummary(
            v52.EffectiveCapabilities,
            v52Sensors.Count,
            v172Sensors.Count);
        Assert.Contains("Active HVAC Chiller", delta);
        Assert.Contains("HWRT", delta);
        Assert.Contains("WindFREE", delta);
        Assert.Contains("Boost 110%", delta);
        Assert.Contains($"+{v172Sensors.Count - v52Sensors.Count} OT sensors", delta);
    }
}
