using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Deterministic headless tests for BL-071: True Re-Cut-In Hysteresis and progressive High-Wind Ride-Through (HWRT).
/// </summary>
public sealed class HighWindRideThroughAndHysteresisTests
{
    [Fact]
    public async Task StandardCutOut_EnforcesReCutInHysteresisLatchUntilWindSubsides()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels);

        var t0 = world.TurbineFleet.Turbines[0] with
        {
            ModelId = "geared-dfig-3mw", // cutOut=25, reCutIn=20
            RatedPowerMw = 3.0,
            RemoteFleetControl = false,
            Telemetry = TurbineComponentTelemetry.Default with { PitchReservePct = 98.0 }
        };
        var state = world with { TurbineFleet = world.TurbineFleet with { Turbines = [t0] } };

        async Task<SimulationWorldState> StepAtWind(SimulationWorldState s, long tick, double windMps)
        {
            var ws = s.WeatherSite with
            {
                FreeStreamWindSpeedMps = windMps,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>
                {
                    [t0.TurbineId] = new(windMps, 0.0, 0.1, 0.0)
                }
            };
            var inputWorld = s with { Tick = tick, WeatherSite = ws };
            var output = await engine.ExecuteTickAsync(new EngineTickInput(
                Tick: tick,
                SimulatedMinutesPerTick: 1,
                ReadOnlyWorld: inputWorld,
                Commands: Array.Empty<CommandEnvelope>(),
                IncomingEvents: Array.Empty<EventEnvelope>(),
                Rng: new DeterministicRng(71001UL, "engine-turbine-subsystems", tick)), CancellationToken.None);
            return output.StatePatch is not null ? output.StatePatch(inputWorld) : inputWorld;
        }

        // 26.5 m/s -> cuts out and latches hysteresis
        state = await StepAtWind(state, 1, 26.5);
        var cut = state.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineOperationalState.HIGH_WIND_WARN, cut.OperationalState);
        Assert.True(cut.HighWindCutOutLatched);
        Assert.Equal(0.0, cut.ActivePowerMw);

        // 23.0 m/s (below 25 cutOut, above 20 reCutIn) -> stays latched in HIGH_WIND_WARN!
        state = await StepAtWind(state, 2, 23.0);
        var latched = state.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineOperationalState.HIGH_WIND_WARN, latched.OperationalState);
        Assert.True(latched.HighWindCutOutLatched);
        Assert.Equal(0.0, latched.ActivePowerMw);

        // 19.5 m/s (<= 20 reCutIn) -> releases latch and resumes power generation!
        state = await StepAtWind(state, 3, 19.5);
        var resumed = state.TurbineFleet.Turbines[0];
        Assert.False(resumed.HighWindCutOutLatched);
        Assert.True(resumed.ActivePowerMw > 2.5, $"Expected power generation after re-cut-in, got {resumed.ActivePowerMw}");
    }

    [Fact]
    public async Task HighWindRideThrough_TapersPowerSmoothlyOnCapableModel_AndBlocksUnsupportedModel()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        var hwrtUnit = world.TurbineFleet.Turbines[0] with
        {
            ModelId = "mega-onshore-7p5mw", // HWRT 25..32 m/s
            RatedPowerMw = 7.5,
            Telemetry = TurbineComponentTelemetry.Default with { PitchReservePct = 98.0 }
        };
        var stdUnit = world.TurbineFleet.Turbines[1] with
        {
            ModelId = "geared-dfig-3mw", // HWRT unsupported (cutOut 25 m/s)
            RatedPowerMw = 3.0,
            Telemetry = TurbineComponentTelemetry.Default with { PitchReservePct = 98.0 }
        };
        var customWorld = world with
        {
            WeatherSite = world.WeatherSite with
            {
                FreeStreamWindSpeedMps = 28.0,
                AmbientTempC = 16.0,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>
                {
                    [hwrtUnit.TurbineId] = new(28.0, 0.0, 0.14, 0.0),
                    [stdUnit.TurbineId] = new(28.0, 0.0, 0.14, 0.0)
                }
            },
            TurbineFleet = world.TurbineFleet with { Turbines = [hwrtUnit, stdUnit] }
        };

        var orch = new SimulationOrchestrator(
            71002UL,
            1,
            customWorld,
            new ISimulationEngine[]
            {
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels)
            },
            enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope("hwrt-0", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, hwrtUnit.TurbineId, CommandType.SET_TURBINE_HIGH_WIND_MODE, new Dictionary<string, string> { ["mode"] = "HIGH_WIND_RIDE_THROUGH" }));
        orch.EnqueueCommand(new CommandEnvelope("hwrt-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, stdUnit.TurbineId, CommandType.SET_TURBINE_HIGH_WIND_MODE, new Dictionary<string, string> { ["mode"] = "HIGH_WIND_RIDE_THROUGH" }));

        var report = await orch.StepTickAsync();
        var afterHwrt = orch.CurrentState.TurbineFleet.Turbines[0];
        var afterStd = orch.CurrentState.TurbineFleet.Turbines[1];

        Assert.True(afterHwrt.HwrtActive);
        Assert.False(afterHwrt.HighWindCutOutLatched);
        Assert.InRange(afterHwrt.ActivePowerMw, 1.5, 6.5);
        Assert.Contains(report.EmittedEvents, e => e.AlarmCode == "WIND-105");

        Assert.Equal(HighWindOperationMode.STANDARD_CUTOUT, afterStd.HighWindOperationMode);
        Assert.Equal(TurbineOperationalState.HIGH_WIND_WARN, afterStd.OperationalState);
        Assert.True(afterStd.HighWindCutOutLatched);
        Assert.Equal(0.0, afterStd.ActivePowerMw);
    }
}
