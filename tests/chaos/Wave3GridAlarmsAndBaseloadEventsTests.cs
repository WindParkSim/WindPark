using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests.Chaos;

/// <summary>
/// BL-048 deterministic tests verifying Grid Controller demand-cycle transition alarms (SUB-001-IED-POI)
/// and durable Markdown-backed conventional baseload outage capacity-request Events
/// (Nuclear, Hydro, Coal/Natural Gas Peaker).
/// </summary>
public sealed class Wave3GridAlarmsAndBaseloadEventsTests
{
    [Fact]
    public async Task BaseloadOutageEvents_LoadWithRegionalWeights_BoostDemandAndPrice_AndEmitTrackedGrid209()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var vaBundle = MapPresetLoader.LoadMap(dataDir, "virginia-atlantic-offshore");
        var caBundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");

        vaBundle.Events.TryGetValue("nuclear-baseload-scram-capacity-call", out var nuclearEv);
        caBundle.Events.TryGetValue("hydro-spillway-maintenance-capacity-call", out var hydroEv);
        vaBundle.Events.TryGetValue("thermal-peaker-forced-outage-surge", out var thermalEv);

        Assert.NotNull(nuclearEv);
        Assert.NotNull(hydroEv);
        Assert.NotNull(thermalEv);
        Assert.True(nuclearEv!.MapWeightOverrides!["virginia-atlantic-offshore"] > nuclearEv.MapWeightOverrides["utah-redrock-canyon"]);
        Assert.True(hydroEv!.MapWeightOverrides!["california-coastal-basin"] > hydroEv.MapWeightOverrides["nebraska-great-plains"]);

        // Force guaranteed trigger on nuclear-baseload-scram-capacity-call via high daily prob copy in ChaosEngine!
        var forcedNuclear = nuclearEv with
        {
            Triggers = nuclearEv.Triggers.Select(t => t with { BaseDailyProbability = 120.0 }).ToList()
        };

        var worldBaseline = MapPresetLoader.CreateInitialWorld(vaBundle, initialWindSpeedMps: 10.5);
        worldBaseline = worldBaseline with { WeatherSite = worldBaseline.WeatherSite with { DayNumber = 120, MinuteOfDay = 960 } };

        await using var orchBase = new SimulationOrchestrator(
            70201UL, 30, worldBaseline,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: vaBundle.Map),
                new TurbineSubsystemsEngine(turbineModels: vaBundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: vaBundle.Map.EconomyProfile, marketProfile: vaBundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        await using var orchNuclear = new SimulationOrchestrator(
            70201UL, 30, worldBaseline,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [forcedNuclear], map: vaBundle.Map),
                new TurbineSubsystemsEngine(turbineModels: vaBundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: vaBundle.Map.EconomyProfile, marketProfile: vaBundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        var emittedEvents = new List<EventEnvelope>();
        for (int i = 0; i < 4; i++)
        {
            await orchBase.StepTickAsync();
            var tickOut = await orchNuclear.StepTickAsync();
            emittedEvents.AddRange(tickOut.EmittedEvents);
        }

        var grid209 = emittedEvents.FirstOrDefault(e => e.AlarmCode == "GRID-209");
        Assert.NotNull(grid209);
        Assert.Equal(AlarmSeverity.ADVISORY, grid209!.Severity);
        Assert.Equal("SUB-001-IED-POI", grid209.Metadata!["controllerModuleId"]);
        Assert.True(orchNuclear.CurrentState.PlantBessGrid.BaseloadCapacityBoostMw >= 17.9);
        Assert.True(orchNuclear.CurrentState.PlantBessGrid.GridDemandMw > orchBase.CurrentState.PlantBessGrid.GridDemandMw + 15.0,
            $"Expected nuclear outage demand boost ({orchNuclear.CurrentState.PlantBessGrid.GridDemandMw:F1} vs {orchBase.CurrentState.PlantBessGrid.GridDemandMw:F1} MW)");
        Assert.True(orchNuclear.CurrentState.PlantBessGrid.SpotPriceUsdPerMwh > orchBase.CurrentState.PlantBessGrid.SpotPriceUsdPerMwh * 1.35,
            "Expected elevated spot LMP during nuclear baseload capacity call");
    }

    [Fact]
    public async Task GridController_EmitsEdgeTriggeredDiurnalAndCurtailmentAlarms_AttributedToPoiIed()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        // Start at 22:00 (1320 min) and sweep 24 hours in 60-min ticks so we cross both overnight negative trough & evening peak!
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);
        world = world with { WeatherSite = world.WeatherSite with { DayNumber = 100, MinuteOfDay = 1320 } };

        await using var orch = new SimulationOrchestrator(
            70209UL, 60, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        var allEvents = new List<EventEnvelope>();
        for (int hour = 0; hour < 24; hour++)
        {
            if (hour == 8)
            {
                orch.EnqueueCommand(new CommandEnvelope(
                    "cmd-agc-on", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
                    CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
                    new Dictionary<string, string> { ["action"] = "SET_AGC_CURTAILMENT_CAP", ["value"] = "4.0" }));
            }
            else if (hour == 10)
            {
                orch.EnqueueCommand(new CommandEnvelope(
                    "cmd-agc-off", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
                    CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
                    new Dictionary<string, string> { ["action"] = "SET_AGC_CURTAILMENT_CAP", ["value"] = "CLEAR" }));
            }
            else if (hour == 12)
            {
                orch.EnqueueCommand(new CommandEnvelope(
                    "cmd-tx-on", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
                    CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
                    new Dictionary<string, string> { ["action"] = "SET_TRANSMISSION_CONGESTION_CAP", ["value"] = "5.0" }));
            }

            var res = await orch.StepTickAsync();
            allEvents.AddRange(res.EmittedEvents);
        }

        var trough = allEvents.Where(e => e.AlarmCode == "GRID-110").ToList();
        var peak = allEvents.Where(e => e.AlarmCode == "GRID-111").ToList();
        var agcOn = allEvents.Where(e => e.AlarmCode == "GRID-206").ToList();
        var agcOff = allEvents.Where(e => e.AlarmCode == "GRID-112").ToList();
        var txCong = allEvents.Where(e => e.AlarmCode == "GRID-207").ToList();

        Assert.InRange(trough.Count, 1, 2); // Edge-triggered (<= 2 if crossing $5 then $0), zero per-tick spam!
        Assert.Single(peak);
        Assert.Single(agcOn);
        Assert.Single(agcOff);
        Assert.Single(txCong);

        // Strict 4-tier OT/SCADA attribution check on every grid controller alarm.
        foreach (var ev in trough.Concat(peak).Concat(agcOn).Concat(agcOff).Concat(txCong))
        {
            Assert.NotNull(ev.Metadata);
            Assert.Equal("SUB-001-IED-POI", ev.Metadata!["controllerModuleId"]);
        }
    }
}
