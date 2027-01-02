using System.Text.Json;
using WindPark.Adapters.Demo;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Presets;
using WindPark.Core.Store;
using WindPark.Headless.Playtester;
using Xunit;

namespace WindPark.Tests;

public sealed class CoreAndHeadlessGovernanceTests
{
    private static SimulationWorldState LoadNebraskaWorld()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        return MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
    }

    [Fact]
    public void CanonicalStateStore_GuardsNulls_AndCommitsImmutablePatchesAtomically()
    {
        Assert.Throws<ArgumentNullException>(() => new CanonicalStateStore(null!));

        var initial = LoadNebraskaWorld();
        var store = new CanonicalStateStore(initial);
        Assert.Same(initial, store.Snapshot);
        Assert.Throws<ArgumentNullException>(() => store.Commit(null!));

        store.Commit(w => w with { Tick = 42, PlantBessGrid = w.PlantBessGrid with { CashBalanceUsd = 123_456.0 } });

        Assert.Equal(42, store.Snapshot.Tick);
        Assert.Equal(123_456.0, store.Snapshot.PlantBessGrid.CashBalanceUsd);
        Assert.Equal(0, initial.Tick);
    }

    [Fact]
    public void PlaytestStateEvaluator_ResolvesCanonicalPaths_RejectsInvalidPaths_AndEvaluatesOperators()
    {
        var world = LoadNebraskaWorld();
        var snapshot = ScadaSnapshotProjector.Project(world, [], []);

        Assert.True(PlaytestStateEvaluator.TryResolvePath(snapshot, "tick", out var tickVal, out _));
        Assert.Equal(snapshot.Tick, tickVal);

        Assert.True(PlaytestStateEvaluator.TryResolvePath(snapshot, "weather.windspeedmps", out var windVal, out _));
        Assert.Equal(8.0, (double)windVal!, 3);

        Assert.True(PlaytestStateEvaluator.TryResolvePath(snapshot, "turbine[0].operationalstate", out var stateVal, out _));
        Assert.False(string.IsNullOrWhiteSpace(stateVal as string));

        Assert.False(PlaytestStateEvaluator.TryResolvePath(snapshot, "", out _, out var emptyErr));
        Assert.Contains("Empty", emptyErr, StringComparison.OrdinalIgnoreCase);

        Assert.False(PlaytestStateEvaluator.TryResolvePath(snapshot, "turbine[99].activepowermw", out _, out var rangeErr));
        Assert.Contains("out of range", rangeErr, StringComparison.OrdinalIgnoreCase);

        Assert.False(PlaytestStateEvaluator.TryResolvePath(snapshot, "turbine[abc].activepowermw", out _, out _));
        Assert.False(PlaytestStateEvaluator.TryResolvePath(snapshot, "unknown.path", out _, out _));

        using var doc = JsonDocument.Parse("""{"num": 5.0, "eq": 8.0, "str": "NOM"}""");
        var seen = new HashSet<string>(["TEST-100"], StringComparer.OrdinalIgnoreCase);

        Assert.True(PlaytestStateEvaluator.EvaluateAssertion(snapshot, seen, new PlaytestStep("assert", Path: "weather.windspeedmps", Op: "GT", Value: doc.RootElement.GetProperty("num"))).Passed);
        Assert.True(PlaytestStateEvaluator.EvaluateAssertion(snapshot, seen, new PlaytestStep("assert", Path: "weather.windspeedmps", Op: "EQ", Value: doc.RootElement.GetProperty("eq"))).Passed);
        Assert.True(PlaytestStateEvaluator.EvaluateAssertion(snapshot, seen, new PlaytestStep("assert", AlarmCode: "TEST-100", Op: "ALARM_SEEN")).Passed);
        Assert.False(PlaytestStateEvaluator.EvaluateAssertion(snapshot, seen, new PlaytestStep("assert", AlarmCode: "TEST-999", Op: "ALARM_ACTIVE")).Passed);
        Assert.True(PlaytestStateEvaluator.EvaluateAssertion(snapshot, seen, new PlaytestStep("assert", AlarmCode: "TEST-999", Op: "ALARM_NOT_ACTIVE")).Passed);
    }

    [Fact]
    public void PlaytestStateEvaluator_EnforcesChaosFirewall_AndDetectsNonFiniteValues()
    {
        var world = LoadNebraskaWorld();
        var clean = ScadaSnapshotProjector.Project(world, [], []);

        Assert.True(PlaytestStateEvaluator.CheckChaosFirewall(clean, out string fwErr));
        Assert.Empty(fwErr);
        Assert.True(PlaytestStateEvaluator.CheckNoNaNOrInfinity(clean, out string finErr));
        Assert.Empty(finErr);

        var corrupted = clean with
        {
            PlantBessGrid = clean.PlantBessGrid with { CashBalanceUsd = double.NaN }
        };
        Assert.False(PlaytestStateEvaluator.CheckNoNaNOrInfinity(corrupted, out string nanErr));
        Assert.Contains("Non-finite", nanErr, StringComparison.OrdinalIgnoreCase);

        var leaked = clean with
        {
            ActiveAlerts =
            [
                TestEventFactory.Create("leak-1", 1, EngineId.WEATHER_SITE, "SITE", "TEST", AlarmSeverity.WARNING,
                    EventVisibility.PLAYER_SCADA, "TEST-1", "bad chaosInternal token")
            ]
        };
        Assert.False(PlaytestStateEvaluator.CheckChaosFirewall(leaked, out string leakErr));
        Assert.Contains("chaosInternal", leakErr, StringComparison.Ordinal);
    }

    [Fact]
    public void DemoScenarioLoader_LoadsFiltersByIdOrTag_AndRejectsMissingOrNullJson()
    {
        string tempDir = Path.Combine(Path.GetTempPath(), "windpark-demo-loader-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(tempDir);
        try
        {
            string fileA = Path.Combine(tempDir, "a.json");
            string fileB = Path.Combine(tempDir, "b.json");
            string nullFile = Path.Combine(tempDir, "null.json");

            File.WriteAllText(fileA, """
                {
                  "schemaVersion": "0.1.0",
                  "scenarioId": "demo-alpha",
                  "displayName": "Alpha",
                  "description": "Alpha demo",
                  "mapId": "nebraska-great-plains",
                  "seed": 42,
                  "buildoutPreset": "STARTER",
                  "actions": [],
                  "tags": ["smoke", "wind"]
                }
                """);
            File.WriteAllText(fileB, """
                {
                  "schemaVersion": "0.1.0",
                  "scenarioId": "demo-beta",
                  "displayName": "Beta",
                  "description": "Beta demo",
                  "mapId": "texas-high-plains",
                  "seed": 99,
                  "buildoutPreset": "STARTER",
                  "actions": [],
                  "tags": ["bess"]
                }
                """);

            Assert.Equal(2, DemoScenarioLoader.LoadAll(tempDir).Count);
            Assert.Single(DemoScenarioLoader.LoadAll(tempDir, "demo-alpha"));
            Assert.Single(DemoScenarioLoader.LoadAll(tempDir, "bess"));
            Assert.Single(DemoScenarioLoader.LoadAll(fileA));

            Assert.Throws<FileNotFoundException>(() => DemoScenarioLoader.LoadAll(Path.Combine(tempDir, "missing-dir")));

            File.WriteAllText(nullFile, "null");
            Assert.Throws<InvalidDataException>(() => DemoScenarioLoader.LoadFile(nullFile));
        }
        finally
        {
            try { Directory.Delete(tempDir, recursive: true); } catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { /* temp cleanup */ }
        }
    }
}
