using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Chaos;

/// <summary>
/// Deterministic regression tests for BL-056:
/// - Map-specific Chaos Event &amp; Wrench hold periods across all 8 US-state maps (Texas 7d, Virginia 3d, Nevada 10d, others 0d),
/// - Explicit DEBUG_TRIGGER_EVENT / DEBUG_TRIGGER_WRENCH bypass during hold periods,
/// - California Coastal Basin deterministic non-catastrophic Day-1 opening challenge across seeds,
/// - SaveGameMigrator backward compatibility for saves past Day 1,
/// - Zero ScadaSnapshot / Hidden Chaos Visibility Firewall leakage.
/// </summary>
public sealed class MapChaosHoldAndDayOneTests
{
    [Fact]
    public void AllEightMaps_DeclareExpectedChaosHoldDays_AndCaliforniaDayOneTrigger()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var maps = MapPresetLoader.DiscoverAllMaps(dataDir).ToDictionary(m => m.MapId, StringComparer.OrdinalIgnoreCase);

        Assert.Equal(8, maps.Count);
        Assert.Equal(7, maps["texas-high-plains"].ChaosHoldDays);
        Assert.Equal(3, maps["virginia-atlantic-offshore"].ChaosHoldDays);
        Assert.Equal(0, maps["california-coastal-basin"].ChaosHoldDays);
        Assert.Equal(0, maps["nebraska-great-plains"].ChaosHoldDays);
        Assert.Equal(10, maps["nevada-mojave-desert"].ChaosHoldDays);
        Assert.Equal(0, maps["michigan-upper-peninsula"].ChaosHoldDays);
        Assert.Equal(0, maps["utah-redrock-canyon"].ChaosHoldDays);
        Assert.Equal(0, maps["colorado-front-range"].ChaosHoldDays);

        var caDay1 = maps["california-coastal-basin"].DayOneTrigger;
        Assert.NotNull(caDay1);
        Assert.True(caDay1!.Enabled);
        Assert.True(caDay1.ExcludeCatastrophic);
        Assert.InRange(caDay1.EarliestHour, 6, 12);
        Assert.InRange(caDay1.LatestHour, caDay1.EarliestHour, 18);

        foreach (var kvp in maps.Where(m => !string.Equals(m.Key, "california-coastal-basin", StringComparison.OrdinalIgnoreCase)))
        {
            Assert.True(kvp.Value.DayOneTrigger is null || !kvp.Value.DayOneTrigger.Enabled);
        }
    }

    [Fact]
    public async Task TexasSevenDayHold_SuppressesAutonomousChaos_ThenResumesOnDay8()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");

        var boostedEvent = bundle.Events["yaw-brake-drag-heat-cascade"] with
        {
            Triggers = [bundle.Events["yaw-brake-drag-heat-cascade"].Triggers[0] with { BaseDailyProbability = 150.0 }]
        };
        var boostedWrench = bundle.Wrenches["converter-igbt-gate-transient"] with
        {
            Trigger = bundle.Wrenches["converter-igbt-gate-transient"].Trigger with { BaseDailyProbability = 150.0 }
        };

        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        await using var orch = CreateOrchestrator(
            seed: 56001UL,
            minutesPerTick: 60,
            world: world,
            bundle: bundle,
            events: [boostedEvent],
            wrenches: [boostedWrench]);

        var holdEvents = new List<EventEnvelope>();
        // Advance through Days 1..7 (162 hours = 6.75 days from Day 1 06:00 -> Day 7 24:00).
        while (orch.CurrentState.WeatherSite.DayNumber <= 7)
        {
            var r = await orch.StepTickAsync();
            if (r.WorldState.WeatherSite.DayNumber <= 7)
            {
                holdEvents.AddRange(r.EmittedEvents);
            }
            else
            {
                // Entered Day 8! Verify autonomous firing resumes immediately on Day 8.
                Assert.Contains(r.EmittedEvents, e => e.EventType is "CHAOS_EVENT_TRIGGERED" or "CHAOS_WRENCH_TRIGGERED");
                break;
            }
        }

        Assert.DoesNotContain(holdEvents, e => e.EventType is "CHAOS_EVENT_TRIGGERED" or "CHAOS_WRENCH_TRIGGERED");
    }

    [Fact]
    public async Task VirginiaThreeDayHold_AndNebraskaZeroDayHold_BehaveAsConfigured()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var vaBundle = MapPresetLoader.LoadMap(dataDir, "virginia-atlantic-offshore");
        var neBundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");

        var boostedWrench = neBundle.Wrenches["converter-igbt-gate-transient"] with
        {
            Trigger = neBundle.Wrenches["converter-igbt-gate-transient"].Trigger with { BaseDailyProbability = 150.0 }
        };

        // Virginia: suppressed through Day 3, fires on Day 4.
        await using var vaOrch = CreateOrchestrator(
            seed: 56002UL,
            minutesPerTick: 60,
            world: MapPresetLoader.CreateInitialWorld(vaBundle, initialWindSpeedMps: 10.0),
            bundle: vaBundle,
            events: [],
            wrenches: [boostedWrench]);

        var vaHoldEvents = new List<EventEnvelope>();
        bool vaFiredDay4 = false;
        for (int i = 0; i < 80; i++)
        {
            var r = await vaOrch.StepTickAsync();
            if (r.WorldState.WeatherSite.DayNumber <= 3)
            {
                vaHoldEvents.AddRange(r.EmittedEvents);
            }
            else if (r.EmittedEvents.Any(e => e.EventType == "CHAOS_WRENCH_TRIGGERED"))
            {
                vaFiredDay4 = true;
                break;
            }
        }

        Assert.DoesNotContain(vaHoldEvents, e => e.EventType == "CHAOS_WRENCH_TRIGGERED");
        Assert.True(vaFiredDay4, "Expected Virginia autonomous Chaos to resume on Day 4 after 3-day hold.");

        // Nebraska: 0-day hold -> fires immediately on Day 1!
        await using var neOrch = CreateOrchestrator(
            seed: 56002UL,
            minutesPerTick: 60,
            world: MapPresetLoader.CreateInitialWorld(neBundle, initialWindSpeedMps: 9.5),
            bundle: neBundle,
            events: [],
            wrenches: [boostedWrench]);

        bool neFiredDay1 = false;
        for (int i = 0; i < 6; i++)
        {
            var r = await neOrch.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.EventType == "CHAOS_WRENCH_TRIGGERED"))
            {
                neFiredDay1 = true;
                break;
            }
        }

        Assert.True(neFiredDay1, "Expected Nebraska (0-day hold) to allow autonomous Chaos on Day 1.");
    }

    [Fact]
    public async Task DebugTriggerEventAndWrench_BypassTexasSevenDayHold()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);

        await using var orch = CreateOrchestrator(
            seed: 56003UL,
            minutesPerTick: 10,
            world: world,
            bundle: bundle,
            events: bundle.Events.Values,
            wrenches: bundle.Wrenches.Values);

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "dbg-ev-1",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "TUR-001",
            CommandType: CommandType.DEBUG_TRIGGER_EVENT,
            Payload: new Dictionary<string, string> { ["eventId"] = "yaw-brake-drag-heat-cascade" }));

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "dbg-wr-1",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "TUR-002",
            CommandType: CommandType.DEBUG_TRIGGER_WRENCH,
            Payload: new Dictionary<string, string> { ["wrenchId"] = "converter-igbt-gate-transient" }));

        var report = await orch.StepTickAsync();

        Assert.Equal(1, report.WorldState.WeatherSite.DayNumber);
        Assert.Contains(report.EmittedEvents, e => e.EventType == "CHAOS_EVENT_TRIGGERED" && e.Metadata?["eventId"] == "yaw-brake-drag-heat-cascade");
        Assert.Contains(report.EmittedEvents, e => e.EventType == "CHAOS_WRENCH_TRIGGERED" && e.Metadata?["wrenchId"] == "converter-igbt-gate-transient");
    }

    [Theory]
    [InlineData(56101UL)]
    [InlineData(56202UL)]
    [InlineData(56303UL)]
    [InlineData(56404UL)]
    public async Task CaliforniaDayOneChallenge_DeterministicallyFiresOneNonCatastrophicEventOrWrench(ulong seed)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);

        await using var orch = CreateOrchestrator(
            seed: seed,
            minutesPerTick: 15,
            world: world,
            bundle: bundle,
            events: bundle.Events.Values,
            wrenches: bundle.Wrenches.Values);

        EventEnvelope? day1Event = null;
        EventEnvelope? day1Wrench = null;
        int? firedMinute = null;

        // Step through Day 1 (06:00 -> 18:00 = 48 ticks at 15 min/tick).
        for (int i = 0; i < 48; i++)
        {
            var r = await orch.StepTickAsync();
            foreach (var ev in r.EmittedEvents)
            {
                if (ev.EventType == "CHAOS_EVENT_TRIGGERED" && ev.Metadata?.GetValueOrDefault("triggerSource") == "DAY_ONE_CHALLENGE")
                {
                    day1Event = ev;
                    firedMinute = r.WorldState.WeatherSite.MinuteOfDay;
                }
                else if (ev.EventType == "CHAOS_WRENCH_TRIGGERED" && r.WorldState.ChaosInternal.DayOneTriggerFired && day1Wrench is null && day1Event is null)
                {
                    day1Wrench = ev;
                    firedMinute = r.WorldState.WeatherSite.MinuteOfDay;
                }
            }
        }

        Assert.True(orch.CurrentState.ChaosInternal.DayOneTriggerFired, $"Seed {seed}: expected California Day-1 trigger to fire.");
        Assert.NotNull(orch.CurrentState.ChaosInternal.DayOneTargetMinuteOfDay);
        Assert.InRange(orch.CurrentState.ChaosInternal.DayOneTargetMinuteOfDay!.Value, 8 * 60, 14 * 60);
        Assert.True(day1Event is not null || day1Wrench is not null, $"Seed {seed}: expected either a Day-1 Event or Wrench emission.");
        Assert.NotNull(firedMinute);

        if (day1Event is not null)
        {
            string eventId = day1Event.Metadata!["eventId"];
            var spec = bundle.Events[eventId];
            Assert.True(ChaosEngine.IsNonCatastrophicDayOneEvent(spec),
                $"Seed {seed}: Day-1 California event '{eventId}' must be non-catastrophic (severity={spec.SurfaceSymptom.Severity}, stress={spec.StressWeight}).");
        }

        // Verify strict Chaos Visibility Firewall on ScadaSnapshot!
        var snapshot = ScadaSnapshotProjector.Project(orch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());
        string json = System.Text.Json.JsonSerializer.Serialize(snapshot);
        Assert.DoesNotContain("DayOneTrigger", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("ChaosHoldDays", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("DayOneTargetMinute", json, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void SaveGameMigrator_MarksDayOneTriggerFired_ForMigratedSavesPastDayOne()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var day5World = world with
        {
            WeatherSite = world.WeatherSite with { DayNumber = 5 },
            ChaosInternal = world.ChaosInternal with { DayOneTriggerFired = false }
        };

        var doc = new SaveGameDocument(
            SchemaVersion: "0.4.0",
            SaveId: "mig-test",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-12-19T00:00:00Z",
            MasterSeed: 12345UL,
            CurrentTick: 6000,
            State: day5World,
            HistorianSummary: new SaveHistorianSummary(60, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: 1);

        var migrated = SaveGameMigrator.MigrateToCurrent(doc);
        Assert.True(migrated.State.ChaosInternal.DayOneTriggerFired);
    }

    private static SimulationOrchestrator CreateOrchestrator(
        ulong seed,
        int minutesPerTick,
        SimulationWorldState world,
        LoadedMapBundle bundle,
        IEnumerable<EventDefinition> events,
        IEnumerable<WrenchDefinition> wrenches)
    {
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: events, wrenches: wrenches, map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];

        return new SimulationOrchestrator(seed, minutesPerTick, world, engines, enforceWallClockWatchdog: false);
    }
}
