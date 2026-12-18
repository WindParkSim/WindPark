using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-033 deterministic tests verifying onshore clear-sky sunrise/sunset shadow flicker envelopes,
/// Auto Shadow-Flicker Curtailment, annual 30-hour permit fine (FLICK-301) &amp; hidden sentiment drop,
/// strict OFFSHORE disablement (Virginia), and FAA/ICAO aviation beacon 48-hour grace window (AVIA-201 -> AVIA-401).
/// </summary>
public sealed class Wave4ShadowFlickerAndFaaBeaconsTests
{
    [Fact]
    public async Task OnshoreShadowFlicker_CurtailsWhenEnabled_FinesPast30HrWhenDisabled_AndIsDisabledOffshore()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var nebraska = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var virginia = MapPresetLoader.LoadMap(dataDir, "virginia-atlantic-offshore");

        // 1. Onshore clear sunrise (06:30 = minute 390) with Auto Shadow-Flicker Curtailment ON -> curtails cleanly!
        var baseOnshore = MapPresetLoader.CreateInitialWorld(nebraska, initialWindSpeedMps: 9.0, initialPrecipitationMmph: 0.0);
        var autoWorld = baseOnshore with
        {
            WeatherSite = baseOnshore.WeatherSite with
            {
                MinuteOfDay = 390,
                PrecipitationMmph = 0.0,
                ShadowFlickerCurtailmentEnabled = true
            }
        };

        await using (var orchAuto = new SimulationOrchestrator(
            750331UL, 10, autoWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: nebraska.Map),
                new TurbineSubsystemsEngine(turbineModels: nebraska.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: nebraska.Map.EconomyProfile, marketProfile: nebraska.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false))
        {
            var r = await orchAuto.StepTickAsync();
            Assert.True(r.WorldState.WeatherSite.ShadowFlickerWindowActive);
            Assert.Equal(0.0, r.WorldState.WeatherSite.AnnualShadowFlickerHours);
            Assert.All(r.WorldState.TurbineFleet.Turbines, t => Assert.Equal(TurbineOperationalState.CURTAILMENT, t.OperationalState));
        }

        // 2. Onshore clear sunrise with Auto Shadow-Flicker OFF & 29.8h already logged -> crosses 30.0h -> FLICK-301 fine + sentiment drop!
        var permitWorld = baseOnshore with
        {
            WeatherSite = baseOnshore.WeatherSite with
            {
                MinuteOfDay = 390,
                PrecipitationMmph = 0.0,
                ShadowFlickerCurtailmentEnabled = false,
                AnnualShadowFlickerHours = 29.8
            }
        };
        await using (var orchPermit = new SimulationOrchestrator(
            750332UL, 20, permitWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: nebraska.Map),
                new TurbineSubsystemsEngine(turbineModels: nebraska.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: nebraska.Map.EconomyProfile, marketProfile: nebraska.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false))
        {
            var r1 = await orchPermit.StepTickAsync();
            var r2 = await orchPermit.StepTickAsync();
            var r3 = await orchPermit.StepTickAsync();
            var allEv = r1.EmittedEvents.Concat(r2.EmittedEvents).Concat(r3.EmittedEvents).ToList();
            Assert.True(r3.WorldState.WeatherSite.AnnualShadowFlickerHours >= 30.0);
            Assert.Contains(allEv, e => e.AlarmCode == "FLICK-301" && e.EventType == "SHADOW_FLICKER_PERMIT_FINE");
            Assert.True(r3.WorldState.ChaosInternal.PublicSentimentScore < 100.0);
        }

        // 3. Offshore (Virginia) at exact same clear sunrise -> ShadowFlickerWindowActive MUST remain false!
        var offshoreBase = MapPresetLoader.CreateInitialWorld(virginia, initialWindSpeedMps: 9.0, initialPrecipitationMmph: 0.0);
        var offshoreSunrise = offshoreBase with
        {
            WeatherSite = offshoreBase.WeatherSite with { MinuteOfDay = 390, PrecipitationMmph = 0.0 }
        };
        var wxOff = new WeatherSiteEngine(enableDynamicRainFronts: false);
        var outOff = await wxOff.ExecuteTickAsync(
            new EngineTickInput(1, 10, offshoreSunrise, [], [], new DeterministicRng(750333UL, "weather-site", 1)),
            CancellationToken.None);
        Assert.False(outOff.StatePatch!(offshoreSunrise).WeatherSite.ShadowFlickerWindowActive);
    }

    [Fact]
    public async Task AviationBeaconBurnout_ZeroFineWithin48Hours_AndLeviesFaaAvia401FinePast48Hours()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5);
        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        // 1. Inject aviation-beacon-strobe-burnout wrench on TUR-001 -> AVIA-201 & starts 48h grace clock!
        var strobeWrench = new EventEnvelope(
            "wrench-avia-1", 1, EngineId.CHAOS_ENGINE, "TUR-001", "INTERNAL_WRENCH_EFFECT",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "FAA strobe burnout",
            new Dictionary<string, string>
            {
                ["wrenchId"] = "aviation-beacon-strobe-burnout",
                ["category"] = "SENSORS_TELEMETRY",
                ["alarmCode"] = "AVIA-201"
            });

        var out1 = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 60, world, [], [strobeWrench], new DeterministicRng(750334UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        world = out1.StatePatch!(world);
        var t1 = world.TurbineFleet.Turbines[0];
        Assert.Equal(1, t1.AviationBeaconFaultTick);
        Assert.False(t1.AviationBeaconFineLevied);
        Assert.Contains(out1.EmittedEvents, e => e.AlarmCode == "AVIA-201" && e.TargetEntityId == "TUR-001");

        // 2. At 24 hours elapsed (tick 25 @ 60 min/tick) -> still within 48h grace window, ZERO fine!
        var out24h = await engine.ExecuteTickAsync(
            new EngineTickInput(25, 60, world, [], [], new DeterministicRng(750334UL, "turbine-subsystems", 25)),
            CancellationToken.None);
        world = out24h.StatePatch!(world);
        Assert.False(world.TurbineFleet.Turbines[0].AviationBeaconFineLevied);
        Assert.DoesNotContain(out24h.EmittedEvents, e => e.AlarmCode == "AVIA-401");

        // 3. Past 48 hours elapsed (tick 50 @ 60 min/tick = 2940 min >= 2880 min) -> AVIA-401 $20,000 FAA fine!
        var out50h = await engine.ExecuteTickAsync(
            new EngineTickInput(50, 60, world, [], [], new DeterministicRng(750334UL, "turbine-subsystems", 50)),
            CancellationToken.None);
        world = out50h.StatePatch!(world);
        Assert.True(world.TurbineFleet.Turbines[0].AviationBeaconFineLevied);
        Assert.Contains(out50h.EmittedEvents, e => e.AlarmCode == "AVIA-401" && e.EventType == "FAA_AVIATION_BEACON_FINE");
    }

    [Fact]
    public async Task ShadowFlickerAndWildlifeCurtailment_SmoothPpcRampDownAndUp_NeverTriggersGrid208()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var california = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");

        // Start California (high-MW legacy onshore fleet > 15 MW) at clear sunrise (06:10 = min 370) at 1 min/tick!
        var baseWorld = MapPresetLoader.CreateInitialWorld(california, initialWindSpeedMps: 11.5, initialPrecipitationMmph: 0.0);
        var sunriseWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                MinuteOfDay = 370,
                PrecipitationMmph = 0.0,
                ShadowFlickerCurtailmentEnabled = false,
                WildlifeCurtailmentPolicy = WildlifeCurtailmentPolicy.MANUAL
            }
        };

        await using var orch = new SimulationOrchestrator(
            750339UL, 1, sunriseWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: california.Map),
                new TurbineSubsystemsEngine(turbineModels: california.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: california.Map.EconomyProfile, marketProfile: california.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        // Warm up 5 ticks past prev.Tick > 2 so POI export is steady & well above the 8 MW/min ramp cap
        var allEvents = new List<EventEnvelope>();
        for (int i = 0; i < 5; i++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);
        }

        double preCurtailExportMw = orch.CurrentState.PlantBessGrid.PoiExportMw;
        Assert.True(preCurtailExportMw > 10.0, $"Expected > 10 MW steady export before curtailment, got {preCurtailExportMw:F2} MW");

        // 1. Toggle Shadow Flicker Auto-Curtailment ON during active sunrise -> must smoothly ramp down to 0 MW with ZERO GRID-208!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-flick-on", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.WEATHER_SITE, "MET-001", CommandType.SET_CURTAILMENT_MODE,
            new Dictionary<string, string> { ["shadowFlickerEnabled"] = "true" }));

        var firstCurtailStep = await orch.StepTickAsync();
        allEvents.AddRange(firstCurtailStep.EmittedEvents);
        double after1MinFleetMw = firstCurtailStep.WorldState.TurbineFleet.Turbines.Sum(t => t.ActivePowerMw);
        Assert.True(after1MinFleetMw > 0.1 && after1MinFleetMw < preCurtailExportMw,
            $"Expected smooth multi-minute PPC ramp-down after 1 min, got {after1MinFleetMw:F2} MW (from {preCurtailExportMw:F2} MW)");

        for (int i = 0; i < 8; i++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);
        }

        Assert.Equal(0.0, orch.CurrentState.TurbineFleet.Turbines.Sum(t => t.ActivePowerMw), 2);
        Assert.All(orch.CurrentState.TurbineFleet.Turbines, t =>
        {
            if (!t.LotoLocked && t.OperationalState != TurbineOperationalState.FAULT_TRIP)
            {
                Assert.Equal(TurbineOperationalState.CURTAILMENT, t.OperationalState);
            }
        });

        // 2. Toggle Shadow Flicker OFF -> must smoothly ramp back up within POI ramp cap with ZERO GRID-208!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-flick-off", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR,
            EngineId.WEATHER_SITE, "MET-001", CommandType.SET_CURTAILMENT_MODE,
            new Dictionary<string, string> { ["shadowFlickerEnabled"] = "false" }));

        var firstResumeStep = await orch.StepTickAsync();
        allEvents.AddRange(firstResumeStep.EmittedEvents);
        double after1MinResumeMw = firstResumeStep.WorldState.TurbineFleet.Turbines.Sum(t => t.ActivePowerMw);
        Assert.True(after1MinResumeMw > 1.0 && after1MinResumeMw < preCurtailExportMw,
            $"Expected smooth multi-minute PPC ramp-up after 1 min, got {after1MinResumeMw:F2} MW");

        for (int i = 0; i < 8; i++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);
        }

        Assert.True(orch.CurrentState.TurbineFleet.Turbines.Sum(t => t.ActivePowerMw) > 10.0);
        Assert.DoesNotContain(allEvents, e => e.AlarmCode == "GRID-208");
        Assert.Equal(0, orch.CurrentState.PlantBessGrid.RampRateViolationCount);
    }
}
