using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.Chaos;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class NwsWeatherQueueAndForecastTests
{
    [Fact]
    public async Task InternalWeatherQueue_Spans7DaysDeterministically_AndIsStrictlyStrippedFromScadaSnapshot()
    {
        var initialA = TestWorldFactory.Create() with
        {
            WeatherSite = TestWorldFactory.Create().WeatherSite with { MapId = "nebraska-great-plains" }
        };
        var initialB = TestWorldFactory.Create() with
        {
            WeatherSite = TestWorldFactory.Create().WeatherSite with { MapId = "nebraska-great-plains" }
        };

        await using var orchA = new SimulationOrchestrator(77019UL, 1, initialA, [new WeatherSiteEngine(enableDynamicRainFronts: true)], enforceWallClockWatchdog: false);
        await using var orchB = new SimulationOrchestrator(77019UL, 1, initialB, [new WeatherSiteEngine(enableDynamicRainFronts: true)], enforceWallClockWatchdog: false);

        var repA = await orchA.StepTickAsync();
        var repB = await orchB.StepTickAsync();

        var qA = repA.WorldState.SafeDomainInternal.SafeWeather.InternalWeatherQueue;
        var qB = repB.WorldState.SafeDomainInternal.SafeWeather.InternalWeatherQueue;

        Assert.NotNull(qA);
        Assert.NotNull(qB);
        Assert.NotEmpty(qA!);
        // Horizon spans at least 7 simulated days (10,080 minutes).
        Assert.True(qA!.Max(e => e.EndTick) >= repA.Tick + WeatherSiteEngine.WeatherQueueHorizonTicks);
        // Deterministic across identical seeds.
        Assert.Equal(qA!.Count, qB!.Count);
        for (int i = 0; i < qA.Count; i++)
        {
            Assert.Equal(qA[i].EntryId, qB[i].EntryId);
            Assert.Equal(qA[i].HazardKind, qB[i].HazardKind);
            Assert.Equal(qA[i].StartTick, qB[i].StartTick);
            Assert.Equal(qA[i].EndTick, qB[i].EndTick);
        }

        // Strict compile-time visibility firewall: InternalWeatherQueue is structurally absent from ScadaSnapshot!
        var snapshot = ScadaSnapshotProjector.Project(repA.WorldState, repA.EmittedEvents, repA.SupervisionRecords);
        Assert.DoesNotContain("internalWeatherQueue", System.Text.Json.JsonSerializer.Serialize(snapshot), StringComparison.OrdinalIgnoreCase);
        Assert.InRange(snapshot.WeatherSite.RelativeHumidityPct, 8.0, 100.0);
        Assert.InRange(snapshot.WeatherSite.CloudCoverPct, 0.0, 100.0);
    }

    [Fact]
    public async Task MajorStormInQueue_AutoRaises72HrWatch_24HrAdvisory_AndArrivalCriticalWarning_AllUnder360Chars()
    {
        var wxEngine = new WeatherSiteEngine(enableDynamicRainFronts: false);
        var world = TestWorldFactory.Create() with
        {
            WeatherSite = TestWorldFactory.Create().WeatherSite with
            {
                MapId = "nebraska-great-plains",
                DayNumber = 1,
                MinuteOfDay = 480
            }
        };

        var rootRng = new DeterministicRng(91024UL, "weather-test", 1);

        // Tick 1: Push a Tornado major storm 72 hours (4,320 min) ahead onto the hidden queue.
        var pushEvent = TestEventFactory.Create(
            EventId: "int-wxq-push-tornado-test",
            Tick: 0,
            SourceEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: "MET-001",
            EventType: "INTERNAL_WEATHER_QUEUE_PUSH",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Test tornado storm push.",
            Metadata: new Dictionary<string, string>
            {
                ["entryId"] = "wxq-test-tornado-1",
                ["sourceId"] = "test-tornado",
                ["hazardKind"] = nameof(NwsWeatherHazardKind.TORNADO),
                ["isMajorStorm"] = "true",
                ["leadTicks"] = "4320",
                ["durationTicks"] = "180",
                ["peakWindMps"] = "25.0",
                ["peakGustMps"] = "34.0",
                ["peakPrecipMmph"] = "15.0",
                ["tempDeltaC"] = "-4.0",
                ["humidityPct"] = "88.0",
                ["cloudCoverPct"] = "98.0"
            });

        // 1. T-72h (tick 1, StartTick = 4321): MUST immediately auto-raise WX-210 WARNING with WATCH!
        var outWatch = await wxEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, world, [], [pushEvent], rootRng.DeriveSubstream("t1")),
            CancellationToken.None);
        world = outWatch.StatePatch!(world);

        var watchAlarm = Assert.Single(outWatch.EmittedEvents, e => e.AlarmCode == "WX-210");
        Assert.Equal(AlarmSeverity.WARNING, watchAlarm.Severity);
        Assert.Equal(EventVisibility.PLAYER_SCADA, watchAlarm.Visibility);
        string watchText = WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(watchAlarm);
        Assert.Contains("TORNADO WATCH", watchText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("OAX", watchText, StringComparison.Ordinal);
        Assert.True(watchText.Length <= NwsWeatherBulletinFormatter.MaxBulletinLength);
        Assert.DoesNotContain(outWatch.EmittedEvents, e => e.AlarmCode is "WX-211" or "WX-410");

        // 2. T-24h (tick 2881, StartTick - tick == 1440): MUST auto-raise WX-211 WARNING with ADVISORY!
        var outAdv = await wxEngine.ExecuteTickAsync(
            new EngineTickInput(2881, 1, world, [], [], rootRng.DeriveSubstream("t2881")),
            CancellationToken.None);
        world = outAdv.StatePatch!(world);

        var advAlarm = Assert.Single(outAdv.EmittedEvents, e => e.AlarmCode == "WX-211");
        Assert.Equal(AlarmSeverity.WARNING, advAlarm.Severity);
        Assert.Equal(EventVisibility.PLAYER_SCADA, advAlarm.Visibility);
        string advText = WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(advAlarm);
        Assert.Contains("ADVISORY", advText, StringComparison.OrdinalIgnoreCase);
        Assert.True(advText.Length <= NwsWeatherBulletinFormatter.MaxBulletinLength);
        Assert.DoesNotContain(outAdv.EmittedEvents, e => e.AlarmCode is "WX-210" or "WX-410");

        // 3. T-0h Arrival (tick 4321 == StartTick): MUST auto-raise WX-410 CRITICAL with WARNING and apply storm conditions!
        var outWarn = await wxEngine.ExecuteTickAsync(
            new EngineTickInput(4321, 1, world, [], [], rootRng.DeriveSubstream("t4321")),
            CancellationToken.None);
        world = outWarn.StatePatch!(world);

        var warnAlarm = Assert.Single(outWarn.EmittedEvents, e => e.AlarmCode == "WX-410");
        Assert.Equal(AlarmSeverity.CRITICAL, warnAlarm.Severity);
        Assert.Equal(EventVisibility.PLAYER_SCADA, warnAlarm.Visibility);
        string warnText = WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(warnAlarm);
        Assert.Contains("TORNADO WARNING", warnText, StringComparison.OrdinalIgnoreCase);
        Assert.True(warnText.Length <= NwsWeatherBulletinFormatter.MaxBulletinLength);
        Assert.False(world.WeatherSite.CraneMobilizationAllowed);
        Assert.True(world.WeatherSite.GustWindSpeedMps >= 34.0);
    }

    [Fact]
    public void NwsFormatter_AllMajorStormKindsAndMaps_StrictlyEnforce360CharStandardAndGlossaryTerms()
    {
        string[] maps =
        [
            "nebraska-great-plains",
            "california-coastal-basin",
            "nevada-mojave-desert",
            "michigan-upper-peninsula",
            "virginia-atlantic-offshore",
            "utah-redrock-canyon",
            "colorado-front-range"
        ];

        var majorKinds = Enum.GetValues<NwsWeatherHazardKind>()
            .Where(NwsWeatherBulletinFormatter.IsMajorStormKind)
            .ToArray();

        Assert.True(majorKinds.Length >= 9);

        foreach (string mapId in maps)
        {
            var (wfo, _, _) = NwsWeatherBulletinFormatter.ResolveWfo(mapId);
            foreach (var kind in majorKinds)
            {
                var entry = new ScheduledWeatherQueueEntry(
                    EntryId: $"test-{kind}",
                    HazardKind: kind,
                    SourceEventOrWrenchId: null,
                    IsMajorStorm: true,
                    StartTick: 5000,
                    EndTick: 5240,
                    PeakWindMps: 24.0,
                    PeakGustMps: 33.0,
                    PeakPrecipMmph: 16.0,
                    TempDeltaC: kind == NwsWeatherHazardKind.EXCESSIVE_HEAT_WAVE ? 20.0 : -6.0,
                    HumidityPct: 82.0,
                    CloudCoverPct: 95.0);

                foreach (var tier in Enum.GetValues<NwsAlertTier>())
                {
                    string text = NwsWeatherBulletinFormatter.FormatSevereBulletin(mapId, entry, tier, 680, 1, 720, 18.0);
                    Assert.False(string.IsNullOrWhiteSpace(text));
                    Assert.True(text.Length <= NwsWeatherBulletinFormatter.MaxBulletinLength,
                        $"Bulletin exceeded 360 chars ({text.Length}) for {mapId}/{kind}/{tier}: {text}");
                    Assert.Contains($"NWS {wfo}", text, StringComparison.Ordinal);
                    Assert.Contains(tier.ToString(), text, StringComparison.OrdinalIgnoreCase);
                }
            }
        }
    }

    [Fact]
    public async Task ChaosEngine_WeatherDependentEventAndWrench_PushOntoInternalWeatherQueue()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");

        var baseEvent = bundle.Events["derecho-squall-line"];
        var weatherEvent = baseEvent with
        {
            EngineReadiness = "SHIPPED_READY",
            Triggers = [new EventTriggerSpec("AMBIENT_PROBABILITY", "SYNOPTIC_DERECHO", 100_000.0, string.Empty, "Guaranteed trigger for test.")]
        };

        var baseWrench = bundle.Wrenches["passing-convective-thunderstorm"];
        var weatherWrench = baseWrench with
        {
            EngineReadiness = "SHIPPED_READY",
            Trigger = baseWrench.Trigger with { BaseDailyProbability = 100_000.0 }
        };

        var chaos = new ChaosEngine(events: [weatherEvent], wrenches: [weatherWrench]);
        var baseWorld = TestWorldFactory.Create();
        var world = baseWorld with
        {
            ChaosInternal = baseWorld.ChaosInternal with { MaxAllowedStressScore = 20.0 }
        };
        var rng = new DeterministicRng(55001UL, "chaos-test", 10);

        var output = await chaos.ExecuteTickAsync(new EngineTickInput(10, 1, world, [], [], rng), CancellationToken.None);

        var pushes = output.EmittedEvents.Where(e => e.EventType == "INTERNAL_WEATHER_QUEUE_PUSH").ToList();
        Assert.Equal(2, pushes.Count);
        Assert.All(pushes, p => Assert.Equal(EventVisibility.INTERNAL_BUS_ONLY, p.Visibility));
        Assert.Contains(pushes, p => p.Metadata?["sourceId"] == "derecho-squall-line" && p.Metadata["hazardKind"] == nameof(NwsWeatherHazardKind.SEVERE_THUNDERSTORM));
        Assert.Contains(pushes, p => p.Metadata?["sourceId"] == "passing-convective-thunderstorm" && p.Metadata["leadTicks"] == "4320");
        Assert.DoesNotContain(output.EmittedEvents, e => e.Visibility == EventVisibility.PLAYER_SCADA);
    }

    [Fact]
    public async Task PlantWideWeatherBureauDispatch_CompletesInSevereWeather_AndEmits360Char72HrForecastOnly()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var initial = MapPresetLoader.CreateInitialWorld(bundle);

        // Seed hidden 7-day queue with:
        // - A 36-hour upcoming SEVERE_THUNDERSTORM (MUST appear in 72h forecast!)
        // - A Day-6 (tick 8,640) TORNADO (MUST NOT leak into 72h forecast!)
        var seededQueue = new List<ScheduledWeatherQueueEntry>
        {
            new("wxq-36h-tstorm", NwsWeatherHazardKind.SEVERE_THUNDERSTORM, "test-36h", true, 2160, 2340, 22.0, 29.0, 14.0, -3.0, 86.0, 96.0, WatchIssued: true),
            new("wxq-d6-tornado", NwsWeatherHazardKind.TORNADO, "test-d6", true, 8640, 8820, 26.0, 36.0, 16.0, -4.0, 90.0, 99.0)
        };
        initial = initial with
        {
            WeatherSite = initial.WeatherSite with
            {
                PrecipitationMmph = 15.0 // Heavy storm active — bureau phone call MUST still succeed!
            },
            DomainInternal = initial.SafeDomainInternal with
            {
                Weather = initial.SafeDomainInternal.SafeWeather with { InternalWeatherQueue = seededQueue }
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new WorkFleetEmergencyEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(88101UL, 1, initial, engines, enforceWallClockWatchdog: false);

        orchestrator.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-wx-bureau-1",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "SITE-WIDE",
            CommandType: CommandType.BOOK_INSPECTION_SERVICE,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "pw-nws-weather-forecast-briefing",
                ["targetTier"] = nameof(DispatchTargetTier.PLANT_WIDE),
                ["responderGroup"] = nameof(DispatchResponderGroup.PLANT_WORKFORCE),
                ["jobActionType"] = nameof(DispatchJobActionType.SURV),
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL)
            }));

        EventEnvelope? forecastAlarm = null;
        SimulationWorldState latestWorld = initial;
        for (int i = 0; i < 20; i++)
        {
            var rep = await orchestrator.StepTickAsync();
            latestWorld = rep.WorldState;
            var snap = ScadaSnapshotProjector.Project(rep.WorldState, rep.EmittedEvents, rep.SupervisionRecords);
            Assert.DoesNotContain("wxq-d6-tornado", System.Text.Json.JsonSerializer.Serialize(snap), StringComparison.OrdinalIgnoreCase);

            forecastAlarm = rep.EmittedEvents.FirstOrDefault(e => e.AlarmCode == "WX-105");
            if (forecastAlarm is not null)
            {
                break;
            }
        }

        Assert.NotNull(forecastAlarm);
        Assert.Equal(EventChannel.MESSAGE, forecastAlarm!.Channel);
        Assert.Equal(EventVisibility.PLAYER_SCADA, forecastAlarm.Visibility);
        Assert.Equal("NWS_72HR_FORECAST_BRIEFING", forecastAlarm.EventType);
        string fcstText = WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(forecastAlarm);
        Assert.True(fcstText.Length <= NwsWeatherBulletinFormatter.MaxBulletinLength,
            $"72h forecast exceeded 360 chars ({fcstText.Length}): {fcstText}");
        Assert.Contains("NWS OAX 72-HR BRIEFING", fcstText, StringComparison.Ordinal);
        Assert.Contains("SEVERE T-STORM/QLCS", fcstText, StringComparison.Ordinal);
        // Day-6 Tornado is outside the 72h horizon and MUST NOT be leaked!
        Assert.DoesNotContain("TORNADO", fcstText, StringComparison.OrdinalIgnoreCase);

        // Must execute as a single SITE-WIDE ticket (zero child spam).
        var orders = latestWorld.WorkEmergency.WorkOrders;
        Assert.NotNull(orders);
        Assert.Single(orders!);
        Assert.Equal(WorkOrderStatus.COMPLETED, orders![0].Status);
        Assert.False(orders[0].IsMasterWorkOrder);
    }
}
