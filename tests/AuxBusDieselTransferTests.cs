using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.PlantBessGrid;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Deterministic end-to-end regression tests for Station Auxiliary Black-Start Bus transfers:
/// Backup Diesel start alarm + spool-up + synchronization, sustained diesel operation while grid
/// is online, diesel BESS charging during islanded/open-substation operation, rejection when grid
/// path is open, and clean return to Grid Station Service shutting down the diesel generator.
/// </summary>
public sealed class AuxBusDieselTransferTests
{
    private static SimulationOrchestrator CreateOrchestrator(ulong seed = 102901UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var engine = new PlantBessGridEngine(
            economyProfile: bundle.Map.EconomyProfile,
            marketProfile: bundle.Map.SafeMarketProfile);
        return new SimulationOrchestrator(seed, 1, world, [engine], enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task BackupDieselTransfer_SpoolsUpWithAlarm_StaysOnline_ChargesBess_AndStopsCleanlyOnGridReturn()
    {
        var orch = CreateOrchestrator();

        // 1. Order manual transfer to BACKUP_DIESEL_GENERATOR while 138 kV utility grid is online.
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-aux-dsl-1",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_AUX_BLACK_START_SOURCE,
            Payload: new Dictionary<string, string> { ["source"] = AuxBusSource.BACKUP_DIESEL_GENERATOR.ToString() }));

        var tick1 = await orch.StepTickAsync();
        Assert.Contains(tick1.EmittedEvents, e => e.AlarmCode == "AUX-103" && e.EventType == "DIESEL_GEN_STARTING");
        Assert.Equal(3, tick1.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, tick1.WorldState.PlantBessGrid.AuxBusSource);
        Assert.Equal(1, tick1.WorldState.PlantBessGrid.SafeSubstationTelemetry.DieselRunState);

        var snap1 = ScadaSnapshotProjector.Project(tick1.WorldState, tick1.EmittedEvents, tick1.SupervisionRecords);
        Assert.Contains(snap1.ActiveActuators ?? [], a =>
            a.ActionBtnTag == "ACTION_BTN:AUX:SOURCE:BACKUP_DIESEL_GENERATOR"
            && a.ProgressState == ActuatorProgressState.EXECUTING);

        // 2. Advance through remaining 3 simulated minutes of spool-up -> connects on tick 4.
        var tick2 = await orch.StepTickAsync();
        Assert.Equal(2, tick2.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);
        var tick3 = await orch.StepTickAsync();
        Assert.Equal(1, tick3.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);

        var syncTick = await orch.StepTickAsync();
        Assert.Equal(0, syncTick.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, syncTick.WorldState.PlantBessGrid.AuxBusSource);
        Assert.Contains(syncTick.EmittedEvents, e => e.AlarmCode == "AUX-101" && e.EventType == "AUX_BUS_SOURCE_CHANGED");
        Assert.Contains(syncTick.EmittedEvents, e =>
            e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null
            && e.Metadata.TryGetValue("progressState", out var ps)
            && ps == ActuatorProgressState.COMPLETED.ToString());

        // 3. Subsequent ticks MUST stay on BACKUP_DIESEL_GENERATOR (never clobbered back to GRID_STATION_SERVICE) and burn fuel.
        double fuelAfterSync = syncTick.WorldState.PlantBessGrid.DieselFuelReservePct;
        await orch.StepTickAsync();
        var holdTick = await orch.StepTickAsync();
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, holdTick.WorldState.PlantBessGrid.AuxBusSource);
        Assert.True(holdTick.WorldState.PlantBessGrid.DieselFuelReservePct < fuelAfterSync);
        Assert.Equal(1, holdTick.WorldState.PlantBessGrid.SafeSubstationTelemetry.DieselRunState);

        // 4. Open SUB-001 breaker (islanded) and set BESS to CHARGE_ARBITRAGE -> diesel surplus charges BESS!
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-iso-sub",
            IssuedAtTick: holdTick.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.ISOLATE_ELECTRICAL_ASSET,
            Payload: new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-bess-chg",
            IssuedAtTick: holdTick.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "BES-001",
            CommandType: CommandType.SET_BESS_PCS_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = BessPcsMode.CHARGE_ARBITRAGE.ToString() }));
        var isoTick = await orch.StepTickAsync();

        double socBeforeDieselCharge = isoTick.WorldState.PlantBessGrid.BessSocPct;
        var chargeTick = isoTick;
        for (int i = 0; i < 10; i++)
        {
            chargeTick = await orch.StepTickAsync();
        }
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, chargeTick.WorldState.PlantBessGrid.AuxBusSource);
        Assert.True(chargeTick.WorldState.PlantBessGrid.BessSocPct > socBeforeDieselCharge,
            $"Expected diesel generator surplus to charge BESS while islanded (before={socBeforeDieselCharge:F2}%, after={chargeTick.WorldState.PlantBessGrid.BessSocPct:F2}%).");

        // 5. While SUB-001 is open, transferring back to GRID_STATION_SERVICE is cleanly rejected with AUX-203 + REJECTED receipt.
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-aux-grid-blocked",
            IssuedAtTick: chargeTick.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_AUX_BLACK_START_SOURCE,
            Payload: new Dictionary<string, string> { ["source"] = AuxBusSource.GRID_STATION_SERVICE.ToString() }));
        var blockedTick = await orch.StepTickAsync();
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, blockedTick.WorldState.PlantBessGrid.AuxBusSource);
        Assert.Contains(blockedTick.EmittedEvents, e => e.AlarmCode == "AUX-203");
        Assert.Contains(blockedTick.EmittedEvents, e =>
            e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null
            && e.Metadata.TryGetValue("progressState", out var ps)
            && ps == ActuatorProgressState.REJECTED.ToString());

        // 6. Restore SUB-001 breaker, then transfer back to GRID_STATION_SERVICE -> stops diesel and switches cleanly!
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-restore-sub",
            IssuedAtTick: blockedTick.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.RESTORE_ELECTRICAL_ASSET,
            Payload: new Dictionary<string, string>()));
        var restoredTick = await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-aux-grid-ok",
            IssuedAtTick: restoredTick.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_AUX_BLACK_START_SOURCE,
            Payload: new Dictionary<string, string> { ["source"] = AuxBusSource.GRID_STATION_SERVICE.ToString() }));
        var returnTick = await orch.StepTickAsync();
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, returnTick.WorldState.PlantBessGrid.AuxBusSource);
        Assert.Equal(0, returnTick.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);
        Assert.Equal(0, returnTick.WorldState.PlantBessGrid.SafeSubstationTelemetry.DieselRunState);
        Assert.Contains(returnTick.EmittedEvents, e =>
            e.AlarmCode == "AUX-101"
            && e.Summary.Contains("Backup diesel generator shut down", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task GridStationServiceTransfer_DuringDieselSpoolUp_CancelsSpoolUpAndStopsDiesel()
    {
        var orch = CreateOrchestrator(102902UL);

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-dsl-start",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_AUX_BLACK_START_SOURCE,
            Payload: new Dictionary<string, string> { ["source"] = AuxBusSource.BACKUP_DIESEL_GENERATOR.ToString() }));
        var tick1 = await orch.StepTickAsync();
        Assert.Equal(3, tick1.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);

        // Operator switches back to Grid Station Service before spool-up finishes.
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-grid-cancel-dsl",
            IssuedAtTick: tick1.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_AUX_BLACK_START_SOURCE,
            Payload: new Dictionary<string, string> { ["source"] = AuxBusSource.GRID_STATION_SERVICE.ToString() }));
        var tick2 = await orch.StepTickAsync();

        Assert.Equal(0, tick2.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, tick2.WorldState.PlantBessGrid.AuxBusSource);
        Assert.Equal(0, tick2.WorldState.PlantBessGrid.SafeSubstationTelemetry.DieselRunState);
    }
}
