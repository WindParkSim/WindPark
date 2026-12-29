using WindPark.Core.Presets;
using WindPark.Headless.Playtester;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class CatalogPlaytestProcedureTests
{
    public static IEnumerable<object[]> DiscoveredProcedures()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        string repoRoot = Directory.GetParent(dataDir)?.FullName ?? Environment.CurrentDirectory;
        string manifestPath = PlaytestManifestLoader.LocateDefaultManifestPath(repoRoot);
        var manifest = PlaytestManifestLoader.Load(manifestPath);

        foreach (var proc in manifest.Procedures)
        {
            yield return [proc.ProcedureId, manifestPath];
        }
    }

    [Theory]
    [MemberData(nameof(DiscoveredProcedures))]
    public async Task CatalogProcedure_PassesDeterministically_WithFirewallAndFiniteChecks(
        string procedureId,
        string manifestPath)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        string repoRoot = Directory.GetParent(dataDir)?.FullName ?? Environment.CurrentDirectory;
        var manifest = PlaytestManifestLoader.Load(manifestPath);
        var proc = manifest.Procedures.Single(p => p.ProcedureId == procedureId);

        var run1 = await PlaytestProcedureRunner.RunAsync(proc, dataDir, repoRoot);
        Assert.True(run1.Passed, PlaytestProcedureRunner.FormatSummaryReport([run1]));
        Assert.True(run1.ChaosFirewallIntact);
        Assert.True(run1.NoNaNOrInfinity);

        var run2 = await PlaytestProcedureRunner.RunAsync(proc, dataDir, repoRoot);
        Assert.Equal(run1.FinalTick, run2.FinalTick);
        Assert.Equal(run1.AlarmsSeen, run2.AlarmsSeen);
        Assert.Equal(run1.ActiveAlarmCount, run2.ActiveAlarmCount);
        Assert.Equal(run1.CompletedWorkOrders, run2.CompletedWorkOrders);
    }

    [Fact]
    public async Task PlaytestRunner_DetectsInjectedBehavioralRegression()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        string repoRoot = Directory.GetParent(dataDir)?.FullName ?? Environment.CurrentDirectory;
        var broken = new PlaytestProcedure(
            SpecType: "EVENT",
            SpecId: "regional-grid-blackout",
            ProcedureId: "synthetic-failing-regression",
            Description: "Intentionally asserts blackout is false right after triggering regional-grid-blackout.",
            Setup: new PlaytestSetup("nebraska-great-plains", 14499, MinutesPerTick: 1, InitialWindMps: 9.0),
            Steps:
            [
                new PlaytestStep(Kind: "TRIGGER_SELF", Immediate: true),
                new PlaytestStep(Kind: "RUN_TICKS", Ticks: 2),
                new PlaytestStep(
                    Kind: "ASSERT",
                    Path: "substation.utilityBlackoutActive",
                    Op: "EQ",
                    Value: System.Text.Json.JsonSerializer.SerializeToElement(false),
                    Message: "Injected regression: utility blackout should remain false")
            ]);

        var result = await PlaytestProcedureRunner.RunAsync(broken, dataDir, repoRoot);
        Assert.False(result.Passed);
        Assert.Contains(result.Failures, f => f.Contains("Injected regression", StringComparison.Ordinal));
    }

    [Fact]
    public async Task PlaytestRunner_SupportsIsolatedSaveFixture_WithoutTouchingAppData()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        string repoRoot = Directory.GetParent(dataDir)?.FullName ?? Environment.CurrentDirectory;
        string tempPath = Path.Combine(Path.GetTempPath(), $"windpark-playtest-{Guid.NewGuid():N}.save.json");
        try
        {
            var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
            var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5);
            var doc = new SaveGameDocument(
                SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
                SaveId: "playtest-fixture",
                MapId: bundle.Map.MapId,
                SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
                MasterSeed: 14488UL,
                CurrentTick: world.Tick,
                State: world,
                HistorianSummary: new SaveHistorianSummary(0, 0),
                MapTitle: bundle.Map.DisplayName,
                SimulatedMinutesPerTick: bundle.Map.SimulatedMinutesPerTick);

            await File.WriteAllTextAsync(tempPath, SaveGameSerializer.Serialize(doc));

            var proc = new PlaytestProcedure(
                SpecType: "EVENT",
                SpecId: "regional-grid-blackout",
                ProcedureId: "fixture-load-smoke",
                Description: "Loads an isolated save fixture and verifies blackout triggers cleanly.",
                Setup: new PlaytestSetup("texas-high-plains", 14488UL, MinutesPerTick: 1, SaveFixture: tempPath),
                Steps:
                [
                    new PlaytestStep(Kind: "TRIGGER_SELF", Immediate: true),
                    new PlaytestStep(Kind: "RUN_UNTIL", AlarmCode: "GRID-401", AlarmEverSeen: true, MaxTicks: 5),
                    new PlaytestStep(
                        Kind: "ASSERT",
                        Path: "substation.utilityBlackoutActive",
                        Op: "EQ",
                        Value: System.Text.Json.JsonSerializer.SerializeToElement(true))
                ]);

            var result = await PlaytestProcedureRunner.RunAsync(proc, dataDir, repoRoot);
            Assert.True(result.Passed, PlaytestProcedureRunner.FormatSummaryReport([result]));
            Assert.True(result.ChaosFirewallIntact);
        }
        finally
        {
            if (File.Exists(tempPath))
            {
                File.Delete(tempPath);
            }
        }
    }
}
