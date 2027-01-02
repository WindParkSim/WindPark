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
        Assert.Contains(tick1.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "DIESEL_GEN_STARTING");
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
        Assert.Contains(syncTick.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "AUX_BUS_SOURCE_CHANGED");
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
            e.Channel == EventChannel.NOTICE
            && e.EventType == "AUX_BUS_SOURCE_CHANGED"
            && WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(e).Contains("Backup diesel generator shut down", StringComparison.OrdinalIgnoreCase));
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

    [Fact]
    public async Task SwitchingToBessIslandedPcs_StopsDieselGenerator_BlocksSelfCharging_AndExitsBlackStartOnDieselReturn()
    {
        var orch = CreateOrchestrator(102903UL);

        // 1. Start backup diesel and finish 3-min spool-up so diesel is online.
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-dsl-on",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_AUX_BLACK_START_SOURCE,
            Payload: new Dictionary<string, string> { ["source"] = AuxBusSource.BACKUP_DIESEL_GENERATOR.ToString() }));
        var syncTick = await orch.StepTickAsync();
        for (int i = 0; i < 3; i++)
        {
            syncTick = await orch.StepTickAsync();
        }

        // 2. Switch Aux Bus to BESS Islanded PCS -> MUST stop diesel immediately and set BESS to ISLANDED_BLACK_START.
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-aux-bess",
            IssuedAtTick: syncTick.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_AUX_BLACK_START_SOURCE,
            Payload: new Dictionary<string, string> { ["source"] = AuxBusSource.BESS_ISLANDED_PCS.ToString() }));
        var bessAuxTick = await orch.StepTickAsync();
        Assert.Equal(AuxBusSource.BESS_ISLANDED_PCS, bessAuxTick.WorldState.PlantBessGrid.AuxBusSource);
        Assert.Equal(BessPcsMode.ISLANDED_BLACK_START, bessAuxTick.WorldState.PlantBessGrid.BessPcsMode);
        Assert.Equal(0, bessAuxTick.WorldState.PlantBessGrid.DieselSpoolUpTicksRemaining);
        Assert.Equal(0, bessAuxTick.WorldState.PlantBessGrid.DieselTestRunTicksRemaining);
        Assert.Equal(0, bessAuxTick.WorldState.PlantBessGrid.SafeSubstationTelemetry.DieselRunState);
        Assert.Contains(bessAuxTick.EmittedEvents, e =>
            e.Channel == EventChannel.NOTICE
            && e.EventType == "AUX_BUS_SOURCE_CHANGED"
            && WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(e).Contains("Backup diesel generator shut down", StringComparison.OrdinalIgnoreCase));

        // 3. Attempting to switch BESS to CHARGE_ARBITRAGE while energizing the aux bus MUST be rejected (no self-charging).
        double socBeforeBlockedCharge = bessAuxTick.WorldState.PlantBessGrid.BessSocPct;
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-bess-self-chg",
            IssuedAtTick: bessAuxTick.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "BES-001",
            CommandType: CommandType.SET_BESS_PCS_MODE,
            Payload: new Dictionary<string, string> { ["mode"] = BessPcsMode.CHARGE_ARBITRAGE.ToString() }));
        var blockedTick = await orch.StepTickAsync();
        Assert.Equal(BessPcsMode.ISLANDED_BLACK_START, blockedTick.WorldState.PlantBessGrid.BessPcsMode);
        Assert.Equal(AuxBusSource.BESS_ISLANDED_PCS, blockedTick.WorldState.PlantBessGrid.AuxBusSource);
        Assert.True(blockedTick.WorldState.PlantBessGrid.BessSocPct <= socBeforeBlockedCharge);
        Assert.Contains(blockedTick.EmittedEvents, e => e.AlarmCode == "BESS-202");
        Assert.Contains(blockedTick.EmittedEvents, e =>
            e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null
            && e.Metadata.TryGetValue("progressState", out var ps)
            && ps == ActuatorProgressState.REJECTED.ToString());

        // 4. Switching back to Backup Diesel exits ISLANDED_BLACK_START back to IDLE once diesel synchronizes.
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-dsl-back",
            IssuedAtTick: blockedTick.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_AUX_BLACK_START_SOURCE,
            Payload: new Dictionary<string, string> { ["source"] = AuxBusSource.BACKUP_DIESEL_GENERATOR.ToString() }));
        var finalTick = blockedTick;
        for (int i = 0; i < 4; i++)
        {
            finalTick = await orch.StepTickAsync();
        }
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, finalTick.WorldState.PlantBessGrid.AuxBusSource);
        Assert.Equal(BessPcsMode.IDLE, finalTick.WorldState.PlantBessGrid.BessPcsMode);
        Assert.Equal(1, finalTick.WorldState.PlantBessGrid.SafeSubstationTelemetry.DieselRunState);
    }

    [Fact]
    public async Task SequentialRampIn_EmitsRejectedReceiptWhenSubOpen_AndCompletedReceiptWithAlignedTargetWhenFinished()
    {
        var orch = CreateOrchestrator(102904UL);

        // 1. Open SUB-001 -> START_SEQUENTIAL_RAMP_IN must reject cleanly with GRID-204 and REJECTED receipt.
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-iso-sub-ramp",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.ISOLATE_ELECTRICAL_ASSET,
            Payload: new Dictionary<string, string>()));
        var isoTick = await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-ramp-blocked",
            IssuedAtTick: isoTick.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.START_SEQUENTIAL_RAMP_IN,
            Payload: new Dictionary<string, string>()));
        var blockedTick = await orch.StepTickAsync();
        Assert.False(blockedTick.WorldState.PlantBessGrid.SequentialRampInActive);
        Assert.Contains(blockedTick.EmittedEvents, e => e.AlarmCode == "GRID-204");
        Assert.Contains(blockedTick.EmittedEvents, e =>
            e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.Metadata is not null
            && e.Metadata.TryGetValue("actionBtnTag", out var tag)
            && tag == "ACTION_BTN:PLANT:SEQUENTIAL_RAMP_IN"
            && e.Metadata.TryGetValue("progressState", out var ps)
            && ps == ActuatorProgressState.REJECTED.ToString());

        // 2. Restore SUB-001, start diesel spool-up, then trigger Sequential Ramp-In -> stops diesel, runs 10-min staged export, emits COMPLETED receipt.
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-rest-sub-ramp",
            IssuedAtTick: blockedTick.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.RESTORE_ELECTRICAL_ASSET,
            Payload: new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-dsl-before-ramp",
            IssuedAtTick: blockedTick.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_AUX_BLACK_START_SOURCE,
            Payload: new Dictionary<string, string> { ["source"] = AuxBusSource.BACKUP_DIESEL_GENERATOR.ToString() }));
        var prepTick = await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-ramp-ok",
            IssuedAtTick: prepTick.WorldState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.START_SEQUENTIAL_RAMP_IN,
            Payload: new Dictionary<string, string>()));
        var startTick = await orch.StepTickAsync();
        Assert.True(startTick.WorldState.PlantBessGrid.SequentialRampInActive);
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, startTick.WorldState.PlantBessGrid.AuxBusSource);
        Assert.Equal(0, startTick.WorldState.PlantBessGrid.SafeSubstationTelemetry.DieselRunState);
        Assert.Contains(startTick.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "SEQUENTIAL_RAMP_IN_STARTED");

        var activeSnap = ScadaSnapshotProjector.Project(startTick.WorldState, startTick.EmittedEvents, startTick.SupervisionRecords);
        Assert.Contains(activeSnap.ActiveActuators ?? [], a =>
            a.ActionBtnTag == "ACTION_BTN:PLANT:SEQUENTIAL_RAMP_IN"
            && a.TargetEntityId == "SUB-001"
            && a.ProgressState == ActuatorProgressState.EXECUTING);

        var doneTick = startTick;
        for (int i = 0; i < 10 && doneTick.WorldState.PlantBessGrid.SequentialRampInActive; i++)
        {
            doneTick = await orch.StepTickAsync();
        }
        Assert.False(doneTick.WorldState.PlantBessGrid.SequentialRampInActive);
        Assert.Contains(doneTick.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "SEQUENTIAL_RAMP_IN_COMPLETED");
        Assert.Contains(doneTick.EmittedEvents, e =>
            e.EventType == ActionButtonCatalog.ActuatorReceiptEventType
            && e.TargetEntityId == "SUB-001"
            && e.Metadata is not null
            && e.Metadata.TryGetValue("actionBtnTag", out var tag)
            && tag == "ACTION_BTN:PLANT:SEQUENTIAL_RAMP_IN"
            && e.Metadata.TryGetValue("progressState", out var ps)
            && ps == ActuatorProgressState.COMPLETED.ToString());
    }
}
