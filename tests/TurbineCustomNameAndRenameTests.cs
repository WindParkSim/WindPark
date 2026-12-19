using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Headless engine &amp; save-migration tests for BL-066 RENAME_TURBINE and CustomName persistence.
/// </summary>
public sealed class TurbineCustomNameAndRenameTests
{
    [Fact]
    public async Task RenameTurbineCommand_SanitizesPersistsAndMigratesCleanly()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var engines = new ISimulationEngine[]
        {
            new WeatherSiteEngine(),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels)
        };
        var orch = new SimulationOrchestrator(66101UL, 1, world, engines, enforceWallClockWatchdog: false);
        string tid = world.TurbineFleet.Turbines[0].TurbineId;

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-rename-1",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: tid,
            CommandType: CommandType.RENAME_TURBINE,
            Payload: new Dictionary<string, string> { ["customName"] = "  North Ridge\tLead Alpha  " }));

        await orch.StepTickAsync();
        var tick1 = orch.CurrentState;
        var renamed = tick1.TurbineFleet.Turbines.First(t => t.TurbineId == tid);
        Assert.Equal("North RidgeLead Alpha", renamed.CustomName);

        var doc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "slot-1",
            MapId: bundle.Map.MapId,
            SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
            MasterSeed: 66101UL,
            CurrentTick: tick1.Tick,
            State: tick1,
            HistorianSummary: new SaveHistorianSummary(1440, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: 1,
            SessionBuffers: SaveGameMigrator.CreateEmptySessionBuffers());

        var migrated = SaveGameMigrator.MigrateToCurrent(doc);
        Assert.Equal("North RidgeLead Alpha", migrated.State.TurbineFleet.Turbines.First(t => t.TurbineId == tid).CustomName);

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-rename-2",
            IssuedAtTick: tick1.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: tid,
            CommandType: CommandType.RENAME_TURBINE,
            Payload: new Dictionary<string, string> { ["customName"] = "   " }));

        await orch.StepTickAsync();
        Assert.Null(orch.CurrentState.TurbineFleet.Turbines.First(t => t.TurbineId == tid).CustomName);
    }
}
