using WindPark.Adapters.Presets;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-030 deterministic tests verifying intentional yaw-offset wake steering (-15°..+15°),
/// cosine-squared upstream trade-off vs. deflected downstream wake cone recovery, automatic and
/// operator-commanded down-tower cable untwist cycles (YAW_CABLE_UNTWIST), yaw twist hang fault
/// recovery (YAW-301), and FeatheringProfileStore yaw-offset persistence.
/// </summary>
public sealed class Wave3YawUntwistAndWakeSteeringTests
{
    [Fact]
    public async Task YawOffsetWakeSteering_DeflectsDownwindWakeCone_ReducesUpstreamByCosSq_AndSavesInProfiles()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);

        // Place TUR-001 directly upwind of TUR-002 along wind from 270° (west -> blowing east, +X) at 420 m spacing!
        var twoTurbines = world.TurbineFleet.Turbines.Take(2).ToList();
        twoTurbines[0] = twoTurbines[0] with { Position = new Point2D(0.0, 0.0), WakeSteeringOffsetDeg = 0.0 };
        twoTurbines[1] = twoTurbines[1] with { Position = new Point2D(420.0, 0.0), WakeSteeringOffsetDeg = 0.0 };

        var alignedWorld = world with
        {
            WeatherSite = world.WeatherSite with
            {
                FreeStreamWindSpeedMps = 9.0,
                WindDirectionDeg = 270.0,
                PrevailingWindCorridorDeg = 270.0
            },
            TurbineFleet = world.TurbineFleet with { Turbines = twoTurbines }
        };

        var wxEngine = new WeatherSiteEngine(enableDynamicRainFronts: false);
        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        // 1. Baseline 0° yaw offset: TUR-002 sits dead center in TUR-001's wake!
        var wx0 = await wxEngine.ExecuteTickAsync(
            new EngineTickInput(1, 5, alignedWorld, [], [], new DeterministicRng(75030UL, "weather-site", 1)),
            CancellationToken.None);
        var w0 = wx0.StatePatch!(alignedWorld);
        double deficitBaseline = w0.WeatherSite.TurbineWindSamples["TUR-002"].WakeDeficitRatio;
        Assert.True(deficitBaseline >= 0.15, $"Expected heavy direct wake deficit on aligned downwind unit, got {deficitBaseline}");

        var tur0 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 5, w0, [], [], new DeterministicRng(75030UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        var s0 = tur0.StatePatch!(w0);
        double upstreamMw0 = s0.TurbineFleet.Turbines[0].ActivePowerMw;
        double downwindMw0 = s0.TurbineFleet.Turbines[1].ActivePowerMw;

        // 2. Command +15° wake steering on TUR-001 (slews to +15° over 2 ticks)!
        var steerCmd = new CommandEnvelope(
            "cmd-steer-15", 2, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.SET_WAKE_STEERING_OFFSET, new Dictionary<string, string> { ["offsetDeg"] = "15" });
        var turSteer = await turEngine.ExecuteTickAsync(
            new EngineTickInput(2, 5, s0, [steerCmd], [], new DeterministicRng(75030UL, "turbine-subsystems", 2)),
            CancellationToken.None);
        var sSteer = turSteer.StatePatch!(s0);
        var turSteer2 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(3, 5, sSteer, [], [], new DeterministicRng(75030UL, "turbine-subsystems", 3)),
            CancellationToken.None);
        sSteer = turSteer2.StatePatch!(sSteer);
        Assert.Equal(15.0, sSteer.TurbineFleet.Turbines[0].WakeSteeringOffsetDeg);

        // Recompute wake field at the EXACT same wind conditions (9.0 m/s @ 270°) with TUR-001 steered +15°!
        var steeredAtSameWind = alignedWorld with
        {
            TurbineFleet = sSteer.TurbineFleet
        };
        var wxSteer = await wxEngine.ExecuteTickAsync(
            new EngineTickInput(1, 5, steeredAtSameWind, [], [], new DeterministicRng(75030UL, "weather-site", 1)),
            CancellationToken.None);
        var wSteer = wxSteer.StatePatch!(steeredAtSameWind);
        double deficitSteered = wSteer.WeatherSite.TurbineWindSamples["TUR-002"].WakeDeficitRatio;

        var turSteeredOut = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 5, wSteer, [], [], new DeterministicRng(75030UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        var sFinal = turSteeredOut.StatePatch!(wSteer);
        double upstreamMwSteered = sFinal.TurbineFleet.Turbines[0].ActivePowerMw;
        double downwindMwSteered = sFinal.TurbineFleet.Turbines[1].ActivePowerMw;

        Assert.True(deficitSteered < deficitBaseline,
            $"Expected +15° yaw steering to deflect wake cone & reduce downwind deficit ({deficitBaseline} -> {deficitSteered})");
        Assert.True(upstreamMwSteered < upstreamMw0,
            $"Expected cos²(15°) upstream trade-off ({upstreamMw0} MW -> {upstreamMwSteered} MW)");
        Assert.True(downwindMwSteered > downwindMw0,
            $"Expected downwind turbine output to rise once wake deflected ({downwindMw0} MW -> {downwindMwSteered} MW)");

        // 3. Verify FeatheringProfileStore persists & recalls TurbineYawOffsetsDeg alongside TurbineAlgorithms!
        string tempPath = Path.Combine(Path.GetTempPath(), $"wp-yaw-profile-{Guid.NewGuid():N}.json");
        try
        {
            var store = new FeatheringProfileStore(tempPath);
            store.SaveProfile(
                "West Wake Steer",
                "BL-030 test profile",
                new Dictionary<string, PitchFeatherAlgorithm> { ["TUR-001"] = PitchFeatherAlgorithm.LEADING_LOW_WIND_BOOST },
                new Dictionary<string, double> { ["TUR-001"] = 15.0, ["TUR-002"] = 0.0 });

            var reloaded = new FeatheringProfileStore(tempPath).Find("West Wake Steer");
            Assert.NotNull(reloaded);
            Assert.NotNull(reloaded!.TurbineYawOffsetsDeg);
            Assert.Equal(15.0, reloaded.TurbineYawOffsetsDeg!["TUR-001"]);
        }
        finally
        {
            if (File.Exists(tempPath)) File.Delete(tempPath);
        }
    }

    [Fact]
    public async Task CableTwistHangWrenchAndProactiveUntwist_UnwindCablesCleanlyToZeroAndResumeGeneration()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        // 1. Inject yaw-cable-twist-limit-hang wrench -> trips unit with YAW-301 & CableTwistTurns >= 2.85!
        var twistHangWrench = new EventEnvelope(
            EventId: "wrench-yaw-hang",
            Tick: 1,
            SourceEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: "TUR-001",
            EventType: "INTERNAL_WRENCH_EFFECT",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Yaw cable twist limit switch hang",
            Metadata: new Dictionary<string, string>
            {
                ["wrenchId"] = "yaw-cable-twist-limit-hang",
                ["category"] = "MECHANICAL_ELECTRICAL_GLITCHES",
                ["alarmCode"] = "YAW-301"
            });

        var out1 = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 5, world, [], [twistHangWrench], new DeterministicRng(75039UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        world = out1.StatePatch!(world);
        var tHung = world.TurbineFleet.Turbines[0];
        Assert.True(tHung.YawTwistHangFault);
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, tHung.OperationalState);
        Assert.True(Math.Abs(tHung.SafeTelemetry.CableTwistTurns) >= 2.8);
        Assert.Contains(out1.EmittedEvents, e => e.AlarmCode == "YAW-301" && e.TargetEntityId == "TUR-001");

        // 2. Operator issues COMMAND_YAW_UNTWIST -> clears hang fault, enters YAW_CABLE_UNTWIST, unwinds to 0.00 turns & resumes!
        var untwistCmd = new CommandEnvelope(
            "cmd-untwist-1", 2, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_YAW_UNTWIST, new Dictionary<string, string>());
        var out2 = await engine.ExecuteTickAsync(
            new EngineTickInput(2, 5, world, [untwistCmd], [], new DeterministicRng(75039UL, "turbine-subsystems", 2)),
            CancellationToken.None);
        world = out2.StatePatch!(world);
        Assert.False(world.TurbineFleet.Turbines[0].YawTwistHangFault);
        Assert.Equal(TurbineOperationalState.YAW_CABLE_UNTWIST, world.TurbineFleet.Turbines[0].OperationalState);
        Assert.Contains(out2.EmittedEvents, e => e.AlarmCode == "YAW-103");

        var events = new List<EventEnvelope>(out2.EmittedEvents);
        for (int t = 3; t <= 6; t++)
        {
            var outStep = await engine.ExecuteTickAsync(
                new EngineTickInput(t, 5, world, [], [], new DeterministicRng(75039UL, "turbine-subsystems", t)),
                CancellationToken.None);
            world = outStep.StatePatch!(world);
            events.AddRange(outStep.EmittedEvents);
        }

        var tUnwound = world.TurbineFleet.Turbines[0];
        Assert.Equal(0, tUnwound.YawUntwistTicksRemaining);
        Assert.True(Math.Abs(tUnwound.SafeTelemetry.CableTwistTurns) < 0.15, $"Expected cables unwound near 0.0, got {tUnwound.SafeTelemetry.CableTwistTurns}");
        Assert.True(tUnwound.BreakerClosed);
        Assert.Contains(events, e => e.AlarmCode == "YAW-104" && e.TargetEntityId == "TUR-001");
    }
}
