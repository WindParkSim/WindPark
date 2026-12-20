using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.PlantBessGrid;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

public sealed class LegacyPostureMigrationTests
{
    private static SaveGameDocument MakeSaveWithPosture(
        PlantPosture posture,
        bool plantEmergencyActive = false,
        PlantPosture? targetPosture = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                PlantPosture = posture,
                TargetPlantPosture = targetPosture,
                PlantEmergencyActive = plantEmergencyActive,
                PlantEmergencyHoldMinutesRemaining = plantEmergencyActive ? 12 : 0
            }
        };

        return new SaveGameDocument(
            SchemaVersion: "0.4.0",
            SaveId: "slot-1",
            MapId: bundle.Map.MapId,
            SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
            MasterSeed: 4242UL,
            CurrentTick: 10,
            State: world,
            HistorianSummary: new SaveHistorianSummary(60, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: 1,
            SessionBuffers: SaveGameMigrator.CreateEmptySessionBuffers());
    }

    [Theory]
    [InlineData(PlantPosture.STORM_HIGH_WIND_SAFE_MODE)]
    [InlineData(PlantPosture.CURTAILMENT_GRID_HOLD)]
    [InlineData(PlantPosture.EMERGENCY_PLANT_TRIP)]
    public void SaveGameMigrator_NormalizesLegacyStuckPostures_ToNormalAutoDispatch(PlantPosture legacyPosture)
    {
        var doc = MakeSaveWithPosture(legacyPosture, plantEmergencyActive: false, targetPosture: legacyPosture);
        var migrated = SaveGameMigrator.MigrateToCurrent(doc);

        Assert.Equal(PlantPosture.NORMAL_AUTO_DISPATCH, migrated.State.PlantBessGrid.PlantPosture);
        Assert.Null(migrated.State.PlantBessGrid.TargetPlantPosture);
        Assert.Equal(0, migrated.State.PlantBessGrid.PostureTransitionTicksRemaining);
    }

    [Fact]
    public void SaveGameMigrator_PreservesEmergencyPlantTrip_WhenBl076PlantEmergencyIsActive()
    {
        var doc = MakeSaveWithPosture(PlantPosture.EMERGENCY_PLANT_TRIP, plantEmergencyActive: true);
        var migrated = SaveGameMigrator.MigrateToCurrent(doc);

        Assert.True(migrated.State.PlantBessGrid.PlantEmergencyActive);
        Assert.Equal(PlantPosture.EMERGENCY_PLANT_TRIP, migrated.State.PlantBessGrid.PlantPosture);
    }

    [Fact]
    public async Task DebugForceGridBlackout_DoesNotTrapPlantInEmergencyPlantTrip()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);

        await using var orch = new SimulationOrchestrator(
            masterSeed: 67001UL,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: [new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)],
            enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "dbg-blk", 0, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" }));
        await orch.StepTickAsync();

        Assert.True(orch.CurrentState.PlantBessGrid.UtilityBlackoutActive);
        Assert.Equal(PlantPosture.NORMAL_AUTO_DISPATCH, orch.CurrentState.PlantBessGrid.PlantPosture);
    }
}
