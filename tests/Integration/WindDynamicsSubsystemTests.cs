using System.Text.Json;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.WeatherSite;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class WindDynamicsSubsystemTests
{
    private static async Task<SimulationOrchestrator> CreateOrchestratorAsync(ulong seed = 13601UL, int minutesPerTick = 5)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        var engines = new ISimulationEngine[] { new WeatherSiteEngine(enableDynamicRainFronts: true) };
        return new SimulationOrchestrator(seed, minutesPerTick, world, engines, enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task DebugSetWindStyle_PrevailingToThermalLullUsesSCurve_AndSquallRaisesGustSpread()
    {
        await using var lullOrch = await CreateOrchestratorAsync(13601UL, minutesPerTick: 5);
        lullOrch.EnqueueCommand(new CommandEnvelope(
            "dbg-lull", 0, CommandIssuer.DEBUG_TOOLS, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WIND_STYLE,
            new Dictionary<string, string> { ["style"] = nameof(WindStyleKind.THERMAL_LULL), ["durationTicks"] = "60" }));

        await lullOrch.StepTickAsync();
        double earlyLullWind = lullOrch.CurrentState.WeatherSite.FreeStreamWindSpeedMps;
        for (int i = 0; i < 12; i++)
        {
            await lullOrch.StepTickAsync();
        }
        double lateLullWind = lullOrch.CurrentState.WeatherSite.FreeStreamWindSpeedMps;
        Assert.True(lateLullWind < earlyLullWind, $"Expected S-curve deceleration into thermal lull (early={earlyLullWind:F2}, late={lateLullWind:F2}).");
        Assert.Equal(WindStyleKind.THERMAL_LULL, lullOrch.CurrentState.SafeDomainInternal.SafeWeather.SafeWindDynamics.CurrentStyle);

        await using var squallOrch = await CreateOrchestratorAsync(13601UL, minutesPerTick: 2);
        squallOrch.EnqueueCommand(new CommandEnvelope(
            "dbg-squall", 0, CommandIssuer.DEBUG_TOOLS, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WIND_STYLE,
            new Dictionary<string, string> { ["style"] = nameof(WindStyleKind.SQUALL_GUST_FRONT), ["durationTicks"] = "20" }));
        for (int i = 0; i < 10; i++)
        {
            await squallOrch.StepTickAsync();
        }

        double squallWind = squallOrch.CurrentState.WeatherSite.FreeStreamWindSpeedMps;
        double squallSpread = squallOrch.CurrentState.WeatherSite.GustWindSpeedMps - squallWind;
        Assert.True(squallWind > lateLullWind + 4.0, $"Expected squall wind ({squallWind:F2}) well above thermal lull ({lateLullWind:F2}).");
        Assert.True(squallSpread >= 1.5, $"Expected elevated gust spread during squall front, got {squallSpread:F2} m/s.");
    }

    [Fact]
    public async Task WindDynamics_DeterministicReplay_MatchesAcrossTwoIdenticalSeeds()
    {
        await using var orchA = await CreateOrchestratorAsync(13607UL, minutesPerTick: 10);
        await using var orchB = await CreateOrchestratorAsync(13607UL, minutesPerTick: 10);

        for (int i = 0; i < 72; i++)
        {
            var rA = await orchA.StepTickAsync();
            var rB = await orchB.StepTickAsync();
            Assert.Equal(rA.WorldState.WeatherSite.FreeStreamWindSpeedMps, rB.WorldState.WeatherSite.FreeStreamWindSpeedMps);
            Assert.Equal(rA.WorldState.WeatherSite.GustWindSpeedMps, rB.WorldState.WeatherSite.GustWindSpeedMps);
            Assert.Equal(rA.WorldState.WeatherSite.WindDirectionDeg, rB.WorldState.WeatherSite.WindDirectionDeg);
            Assert.Equal(rA.WorldState.SafeDomainInternal.SafeWeather.SafeWindDynamics, rB.WorldState.SafeDomainInternal.SafeWeather.SafeWindDynamics);
        }
    }

    [Fact]
    public async Task ChaosShiftRequest_TransitionsWindDynamics_WhileStayingHiddenFromScadaSnapshot()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        var engine = new WeatherSiteEngine(enableDynamicRainFronts: true);

        var shiftEvent = TestEventFactory.Create(
            EventId: "int-wx-shift-test",
            Tick: 1,
            SourceEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: "MET-001",
            EventType: "INTERNAL_WEATHER_SHIFT_REQUEST",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Unified weather shift test",
            Metadata: new Dictionary<string, string>
            {
                ["sourceId"] = "sudden-wind-direction-veer",
                ["hazardKind"] = nameof(NwsWeatherHazardKind.HIGH_WIND_GALE),
                ["leadTicks"] = "0",
                ["durationTicks"] = "60",
                ["peakWindMps"] = "15.5",
                ["peakGustMps"] = "21.0",
                ["windStyle"] = nameof(WindStyleKind.SYNOPTIC_FRONT),
                ["transitionProfile"] = nameof(WindTransitionProfile.VEER_ROTATION)
            });

        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(
                Tick: 1,
                SimulatedMinutesPerTick: 1,
                ReadOnlyWorld: world,
                Commands: [],
                IncomingEvents: [shiftEvent],
                Rng: new WindPark.Core.Rng.DeterministicRng(13609UL, "WEATHER_SITE", 1)),
            CancellationToken.None);

        var nextWorld = output.StatePatch!(world);
        Assert.Equal(WindStyleKind.SYNOPTIC_FRONT, nextWorld.SafeDomainInternal.SafeWeather.SafeWindDynamics.TargetStyle);
        Assert.Equal(WindTransitionProfile.VEER_ROTATION, nextWorld.SafeDomainInternal.SafeWeather.SafeWindDynamics.TransitionProfile);

        // Chaos Visibility Firewall: zero internal wind-style fields in ScadaSnapshot JSON.
        var snapshot = ScadaSnapshotProjector.Project(nextWorld, output.EmittedEvents, []);
        string json = JsonSerializer.Serialize(snapshot);
        Assert.DoesNotContain("windDynamics", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("SYNOPTIC_FRONT", json, StringComparison.Ordinal);
        Assert.DoesNotContain("VEER_ROTATION", json, StringComparison.Ordinal);
    }

    [Fact]
    public void LegacySaveWithoutWindDynamics_MigratesCleanlyToDefault()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        world = world with
        {
            DomainInternal = world.SafeDomainInternal with
            {
                Weather = world.SafeDomainInternal.SafeWeather with { WindDynamics = null }
            }
        };

        var doc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "legacy-wind-dyn",
            MapId: bundle.Map.MapId,
            SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
            MasterSeed: 13610UL,
            CurrentTick: world.Tick,
            State: world,
            HistorianSummary: new SaveHistorianSummary(0, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick);

        var migrated = SaveGameSerializer.Deserialize(SaveGameSerializer.Serialize(doc));
        Assert.NotNull(migrated.State.DomainInternal?.Weather?.WindDynamics);
        Assert.Equal(WindStyleKind.SMOOTH_PREVAILING, migrated.State.DomainInternal!.Weather!.WindDynamics!.CurrentStyle);
    }
}
