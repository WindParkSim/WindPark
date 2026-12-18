using System.Text.Json;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-028 deterministic tests verifying Avian/Bat Smart Curtailment (AUTO_SMART),
/// fail-open behavior when MET-001-AVIAN-RDR is faulted, delayed grounds wildlife carcass discovery
/// (WILD-301 fine + sharp hidden PublicSentimentScore erosion), and strict Chaos Visibility Firewall.
/// </summary>
public sealed class Wave3WildlifeCurtailmentAndSentimentTests
{
    [Fact]
    public async Task WildlifeAutoSmartCurtailment_ProtectsWhenRadarHealthy_FailsOpenWhenRadarFaulted_AndTriggersDelayedDiscoveryFine()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);

        // 1. Healthy Avian Radar + AUTO_SMART policy during peak migratory window -> turbines curtail cleanly, ZERO hidden strikes!
        var smartWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                WildlifeCurtailmentPolicy = WildlifeCurtailmentPolicy.AUTO_SMART,
                AvianFlockActivityRatio = 0.85
            }
        };

        await using (var orchSmart = new SimulationOrchestrator(
            75028UL, 10, smartWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false))
        {
            var r1 = await orchSmart.StepTickAsync();
            Assert.True(r1.WorldState.WeatherSite.WildlifeCurtailmentActive);
            Assert.All(r1.WorldState.TurbineFleet.Turbines, t =>
            {
                if (!t.LotoLocked && t.OperationalState != TurbineOperationalState.FAULT_TRIP)
                {
                    Assert.Equal(TurbineOperationalState.CURTAILMENT, t.OperationalState);
                    Assert.Equal(0.0, t.ActivePowerMw);
                }
            });

            var strikesProp = r1.WorldState.ChaosInternal.HiddenProperties?
                .FirstOrDefault(p => p.PropertyKey == "undiscovered_wildlife_strikes");
            Assert.True(strikesProp is null || strikesProp.NumericValue == 0.0, "Zero strikes should occur under active Smart Curtailment");
        }

        // 2. Fault MET-001-AVIAN-RDR -> AUTO_SMART silently FAILS OPEN! Turbines spin uncurtailed,
        //    accumulating hidden strikes (NOT announced immediately!) -> delayed grounds audit surfaces WILD-301 & drops hidden PublicSentimentScore!
        var wxSensors = SensorCatalog.EnsureAllWeatherSensors(baseWorld.WeatherSite.SensorHealth, 1);
        int radarIdx = wxSensors.FindIndex(s => s.SensorId == "MET-001-AVIAN-RDR");
        Assert.True(radarIdx >= 0);
        wxSensors[radarIdx] = wxSensors[radarIdx] with { HardwareFaultActive = true };

        var failOpenWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                WildlifeCurtailmentPolicy = WildlifeCurtailmentPolicy.AUTO_SMART,
                AvianFlockActivityRatio = 0.90,
                SensorHealth = wxSensors
            }
        };

        await using var orchFailOpen = new SimulationOrchestrator(
            750281UL, 30, failOpenWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        double startSentiment = orchFailOpen.CurrentState.ChaosInternal.PublicSentimentScore;
        var allEvents = new List<EventEnvelope>();

        // Keep migratory flock active for several ticks so uncurtailed rotors hit latent strikes without immediate WILD-301!
        var rFirst = await orchFailOpen.StepTickAsync();
        allEvents.AddRange(rFirst.EmittedEvents);
        Assert.False(rFirst.WorldState.WeatherSite.WildlifeCurtailmentActive, "Faulted Avian Radar must cause AUTO_SMART to fail open!");
        Assert.Contains(rFirst.WorldState.TurbineFleet.Turbines, t => t.ActivePowerMw > 0.1);
        Assert.DoesNotContain(rFirst.EmittedEvents, e => e.AlarmCode == "WILD-301");

        // Advance ~60 ticks (30 simulated hours) so the 24-hour delayed grounds discovery timer fires WILD-301!
        for (int i = 0; i < 60; i++)
        {
            if (i < 5)
            {
                // Keep migratory corridor elevated early if it decayed slightly
                orchFailOpen.EnqueueCommand(new CommandEnvelope(
                    $"dbg-wild-{i}", orchFailOpen.CurrentState.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.WEATHER_SITE, "MET-001",
                    CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "WILDLIFE_PEAK" }));
            }
            var tickOut = await orchFailOpen.StepTickAsync();
            allEvents.AddRange(tickOut.EmittedEvents);
            if (allEvents.Any(e => e.AlarmCode == "WILD-301")) break;
        }

        Assert.Contains(allEvents, e => e.AlarmCode == "WILD-301" && e.EventType == "WILDLIFE_PROTECTED_SPECIES_FINE");
        Assert.True(orchFailOpen.CurrentState.ChaosInternal.PublicSentimentScore < startSentiment - 8.0,
            $"Expected delayed protected-species discovery to sharply erode hidden PublicSentimentScore (was {startSentiment}, now {orchFailOpen.CurrentState.ChaosInternal.PublicSentimentScore})");

        // Confirm strict Chaos Visibility Firewall: zero wildlife strike hidden properties or sentiment leak into ScadaSnapshot!
        var snap = ScadaSnapshotProjector.Project(orchFailOpen.CurrentState, [], [], []);
        string snapJson = JsonSerializer.Serialize(snap);
        Assert.DoesNotContain("undiscovered_wildlife_strikes", snapJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("PublicSentimentScore", snapJson, StringComparison.OrdinalIgnoreCase);
    }
}
