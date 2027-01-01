using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Deterministic headless verification of BL-070: Flexible Power Rating, Load-Optimised curves,
/// health-gated Power Boost Mode (> 100%), nonlinear thermal/wear trade-off, and automatic PLC backoff.
/// </summary>
public sealed class FlexiblePowerRatingAndBoostTests
{
    [Fact]
    public async Task PowerBoost_IncreasesOutputAndWear_AndRespectsModelCapabilityBounds()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        // Place TUR-001 as mega-onshore-7p5mw (max 110% boost) and TUR-002 as compact-starter-0p85mw (max 100% no boost)
        var t0 = world.TurbineFleet.Turbines[0] with
        {
            ModelId = "mega-onshore-7p5mw",
            RatedPowerMw = 7.5,
            OverallHealthPct = 98.0,
            Telemetry = TurbineComponentTelemetry.Default with { GearboxOilLevelPct = 95.0, GearboxVibrationMmS = 1.1 }
        };
        var t1 = world.TurbineFleet.Turbines[1] with
        {
            ModelId = "compact-starter-0p85mw",
            RatedPowerMw = 0.85,
            OverallHealthPct = 98.0,
            Telemetry = TurbineComponentTelemetry.Default with { GearboxOilLevelPct = 95.0, GearboxVibrationMmS = 1.1 }
        };
        var customWorld = world with
        {
            WeatherSite = world.WeatherSite with { FreeStreamWindSpeedMps = 13.0, AmbientTempC = 16.0 },
            TurbineFleet = world.TurbineFleet with { Turbines = [t0, t1] }
        };

        var orch = new SimulationOrchestrator(
            70001UL,
            1,
            customWorld,
            new ISimulationEngine[]
            {
                new WeatherSiteEngine(),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels)
            },
            enforceWallClockWatchdog: false);

        // Baseline at 100%
        await orch.StepTickAsync();
        var baseT0 = orch.CurrentState.TurbineFleet.Turbines[0];
        double baseMw = baseT0.ActivePowerMw;
        double baseWear = baseT0.WearRateMultiplier;
        double baseOilTemp = baseT0.SafeTelemetry.GearboxOilTempC;

        // Command 110% Boost on both units
        orch.EnqueueCommand(new CommandEnvelope("boost-0", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, t0.TurbineId, CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string> { ["derateCapPct"] = "110" }));
        orch.EnqueueCommand(new CommandEnvelope("boost-1", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, t1.TurbineId, CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string> { ["derateCapPct"] = "110" }));

        for (int i = 0; i < 10; i++)
        {
            await orch.StepTickAsync();
        }

        var boostedT0 = orch.CurrentState.TurbineFleet.Turbines[0];
        var clampedT1 = orch.CurrentState.TurbineFleet.Turbines[1];

        Assert.Equal(110.0, boostedT0.DerateCapPct);
        Assert.True(boostedT0.ActivePowerMw > baseMw + 0.4, $"Expected boosted MW > {baseMw}, got {boostedT0.ActivePowerMw}");
        Assert.True(boostedT0.WearRateMultiplier > baseWear * 1.5, $"Expected nonlinear boost wear > 1.5x base ({baseWear}), got {boostedT0.WearRateMultiplier}");
        Assert.True(boostedT0.SafeTelemetry.GearboxOilTempC > baseOilTemp + 4.0);

        // Compact starter cannot boost above 100%
        Assert.Equal(100.0, clampedT1.DerateCapPct);
    }

    [Fact]
    public async Task PowerBoost_AutoBacksOffWhenHealthDropsBelowProtectionThreshold()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        var degradedBoosted = world.TurbineFleet.Turbines[0] with
        {
            ModelId = "mega-onshore-7p5mw",
            RatedPowerMw = 7.5,
            DerateCapPct = 110.0,
            OverallHealthPct = 70.0, // Below 75% protection floor!
            RemoteFleetControl = false
        };
        var customWorld = world with
        {
            WeatherSite = world.WeatherSite with { FreeStreamWindSpeedMps = 12.0, AmbientTempC = 18.0 },
            TurbineFleet = world.TurbineFleet with { Turbines = [degradedBoosted] }
        };

        var orch = new SimulationOrchestrator(
            70002UL,
            1,
            customWorld,
            new ISimulationEngine[]
            {
                new WeatherSiteEngine(),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels)
            },
            enforceWallClockWatchdog: false);

        var report = await orch.StepTickAsync();
        var after = orch.CurrentState.TurbineFleet.Turbines[0];

        Assert.Equal(100.0, after.DerateCapPct);
        Assert.True(after.BoostAutoBackoffActive);
        Assert.Contains(report.EmittedEvents, e => e.AlarmCode == "PWR-206");
    }
}
