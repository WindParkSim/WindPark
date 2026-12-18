using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using Xunit;

namespace WindPark.Tests;

public sealed class WakeGeometryAndTurbineStatesTests
{
    [Fact]
    public void WakeConeGeometry_TriggersImpactWhenTouchingOrVeryClose_AndZeroWhenClearlyOutside()
    {
        var baseWorld = TestWorldFactory.Create();
        var upstream = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "t-up",
            Position = new Point2D(0.0, 0.0),
            RotorDiameterM = 127.0,
            PitchAlgorithm = PitchFeatherAlgorithm.BALANCED_NOMINAL
        };

        // Wind from 270 deg (West -> blows purely East: downX = +1, downY = 0, perpX = 0, perpY = +1).
        var cone = WakeConeGeometry.ComputeCone(upstream);
        double along = 480.0;
        double halfW = cone.HalfWidthAt(along);
        double margin = WakeConeGeometry.GetTargetProximityMarginM(upstream);

        // 1. Target right on the cone boundary (touching)
        var touching = upstream with { TurbineId = "t-touch", Position = new Point2D(along, halfW) };
        double touchDeficit = WakeConeGeometry.EvaluateWakeDeficit(upstream, touching, 1.0, 0.0, 0.0, 1.0);
        Assert.True(touchDeficit > 0.05, $"Expected touching wake cone to trigger wake impact (got {touchDeficit:F3}).");

        // 2. Target very close to touching the cone boundary (inside near-touch proximity margin)
        var nearTouch = upstream with { TurbineId = "t-near", Position = new Point2D(along, halfW + (margin * 0.75)) };
        double nearDeficit = WakeConeGeometry.EvaluateWakeDeficit(upstream, nearTouch, 1.0, 0.0, 0.0, 1.0);
        Assert.True(nearDeficit > 0.02, $"Expected near-touching wake cone to trigger wake impact (got {nearDeficit:F3}).");

        // 3. Target clearly outside cone + proximity margin -> zero wake impact
        var outside = upstream with { TurbineId = "t-out", Position = new Point2D(along, halfW + margin + 25.0) };
        double outDeficit = WakeConeGeometry.EvaluateWakeDeficit(upstream, outside, 1.0, 0.0, 0.0, 1.0);
        Assert.Equal(0.0, outDeficit);
    }

    [Fact]
    public async Task AggressiveOverboost_CastsDeeperWakeReachingTwoDownstreamTurbines()
    {
        // Recreate Row A spacing from plains-baseline-starter: (0,0) -> (480,120) -> (960,240), aligned with wind ~256 deg!
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        baseWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                FreeStreamWindSpeedMps = 10.0,
                WindDirectionDeg = 256.0,
                PrevailingWindCorridorDeg = 256.0
            }
        };

        var t1 = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-001",
            Position = new Point2D(0.0, 0.0),
            RotorDiameterM = 127.0,
            PitchAlgorithm = PitchFeatherAlgorithm.BALANCED_NOMINAL
        };
        // Park TUR-002 so ONLY TUR-001 is casting a wake, proving TUR-001's aggressive cone reaches all the way to TUR-003 (2 turbines deep)!
        var t2Parked = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-002",
            Position = new Point2D(480.0, 120.0),
            RotorDiameterM = 127.0,
            ParkedByOperator = true,
            BreakerClosed = false
        };
        var t3 = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-003",
            Position = new Point2D(960.0, 240.0),
            RotorDiameterM = 127.0,
            PitchAlgorithm = PitchFeatherAlgorithm.BALANCED_NOMINAL
        };

        var initial = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [t1, t2Parked, t3] } };
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // Under BALANCED_NOMINAL, TUR-001 hits TUR-002 (1st downstream) but does NOT reach TUR-003 (2nd downstream at 990m).
        var rNom = await orch.StepTickAsync();
        Assert.True(rNom.WorldState.WeatherSite.TurbineWindSamples["TUR-002"].WakeDeficitRatio > 0.15);
        Assert.Equal(0.0, rNom.WorldState.WeatherSite.TurbineWindSamples["TUR-003"].WakeDeficitRatio);

        // Switch TUR-001 to AGGRESSIVE_MAX_OUTPUT -> allow 2-tick pitch slew + 1 tick wake evaluation.
        orch.EnqueueCommand(new CommandEnvelope(
            "agg-t1", rNom.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.SET_TURBINE_PITCH_ALGORITHM,
            new Dictionary<string, string> { ["algorithm"] = nameof(PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT) }));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        var rAgg = await orch.StepTickAsync();

        double wakeT2 = rAgg.WorldState.WeatherSite.TurbineWindSamples["TUR-002"].WakeDeficitRatio;
        double wakeT3 = rAgg.WorldState.WeatherSite.TurbineWindSamples["TUR-003"].WakeDeficitRatio;
        Assert.True(wakeT2 > 0.25, $"Expected heavy aggressive wake on 1st downstream turbine TUR-002 (got {wakeT2:F3}).");
        Assert.True(wakeT3 > 0.10, $"Expected deep aggressive wake cone from TUR-001 to reach 2nd downstream turbine TUR-003 (got {wakeT3:F3}).");
    }

    [Fact]
    public async Task TurbineStates_UseRenamedLabels_AndConservativeAlgorithmDoesNotTriggerDeratedState()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var unit = baseWorld.TurbineFleet.Turbines[0] with { TurbineId = "TUR-001", RatedPowerMw = 3.0 };

        // 1. Moderate wind (8.0 m/s) -> NOMINAL
        var modWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with { FreeStreamWindSpeedMps = 8.0 },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [unit] }
        };
        await using (var orch = new SimulationOrchestrator(
            101UL, 1, modWorld,
            [new WeatherSiteEngine(enableDynamicRainFronts: false), new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)],
            enforceWallClockWatchdog: false))
        {
            var r1 = await orch.StepTickAsync();
            var t1 = r1.WorldState.TurbineFleet.Turbines[0];
            Assert.Equal(TurbineOperationalState.NOMINAL, t1.OperationalState);
            double nominalMw = t1.ActivePowerMw;
            double nominalWear = t1.WearRateMultiplier;

            // Switch to CONSERVATIVE_LOW_WEAR -> after 2-tick slew, state MUST remain NOMINAL (NOT DERATED!), while power & wear drop!
            orch.EnqueueCommand(new CommandEnvelope(
                "cons", r1.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
                CommandType.SET_TURBINE_PITCH_ALGORITHM,
                new Dictionary<string, string> { ["algorithm"] = nameof(PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR) }));
            await orch.StepTickAsync();
            var rCons = await orch.StepTickAsync();
            var tCons = rCons.WorldState.TurbineFleet.Turbines[0];
            Assert.Equal(PitchFeatherAlgorithm.CONSERVATIVE_LOW_WEAR, tCons.PitchAlgorithm);
            Assert.Equal(TurbineOperationalState.NOMINAL, tCons.OperationalState);
            Assert.True(tCons.ActivePowerMw < nominalMw * 0.85, "Conservative algorithm should still reduce output.");
            Assert.True(tCons.WearRateMultiplier < nominalWear * 0.75, "Conservative algorithm should still reduce wear.");

            // Explicit operator derate command (70%) -> MUST transition to DERATED!
            orch.EnqueueCommand(new CommandEnvelope(
                "derate", rCons.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
                CommandType.SET_TURBINE_DERATE_CAP,
                new Dictionary<string, string> { ["derateCapPct"] = "70" }));
            var rDerate = await orch.StepTickAsync();
            Assert.Equal(TurbineOperationalState.DERATED, rDerate.WorldState.TurbineFleet.Turbines[0].OperationalState);
        }

        // 2. Rated wind (13.0 m/s) -> POWER_MAX
        var ratedWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with { FreeStreamWindSpeedMps = 13.0 },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [unit] }
        };
        await using (var orch = new SimulationOrchestrator(
            102UL, 1, ratedWorld,
            [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)],
            enforceWallClockWatchdog: false))
        {
            var r = await orch.StepTickAsync();
            Assert.Equal(TurbineOperationalState.POWER_MAX, r.WorldState.TurbineFleet.Turbines[0].OperationalState);
        }

        // 3. Calm wind below cut-in (1.5 m/s) -> STANDBY
        var calmWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with { FreeStreamWindSpeedMps = 1.5 },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [unit] }
        };
        await using (var orch = new SimulationOrchestrator(
            103UL, 1, calmWorld,
            [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)],
            enforceWallClockWatchdog: false))
        {
            var r = await orch.StepTickAsync();
            Assert.Equal(TurbineOperationalState.STANDBY, r.WorldState.TurbineFleet.Turbines[0].OperationalState);
        }

        // 4. Severe gale wind above cut-out (26.0 m/s) -> HIGH_WIND_WARN
        var galeWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with { FreeStreamWindSpeedMps = 26.0 },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [unit] }
        };
        await using (var orch = new SimulationOrchestrator(
            104UL, 1, galeWorld,
            [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)],
            enforceWallClockWatchdog: false))
        {
            var r = await orch.StepTickAsync();
            Assert.Equal(TurbineOperationalState.HIGH_WIND_WARN, r.WorldState.TurbineFleet.Turbines[0].OperationalState);
        }
    }
}
