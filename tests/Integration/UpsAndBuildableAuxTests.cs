using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class UpsAndBuildableAuxTests
{
    private static async Task<SimulationSessionHost> CreateSessionAsync(string mapId, ulong seed = 94101UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5);
        var orch = new SimulationOrchestrator(
            seed, 1, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new PlantBessGridEngine(
                    economyProfile: bundle.Map.EconomyProfile,
                    marketProfile: bundle.Map.SafeMarketProfile,
                    mapMaxPads: bundle.Map.MaxPads),
                new WorkFleetEmergencyEngine(
                    turbineModels: bundle.TurbineModels,
                    activeMap: bundle.Map)
            ],
            enforceWallClockWatchdog: false);
        var session = new SimulationSessionHost($"Test-{mapId}", orch);
        await session.StepOnceAsync();
        return session;
    }

    private static bool Send(SimulationSessionHost session, CommandEnvelope cmd) =>
        session.SubmitCommand(cmd).IsValid;

    private static CommandEnvelope Cmd(CommandType type, string? target = null, Dictionary<string, string>? payload = null) =>
        new(
            CommandId: $"cmd-{Guid.NewGuid():N}",
            IssuedAtTick: 1,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: type is CommandType.ORDER_PLANT_UPGRADE
                or CommandType.ORDER_SUBSTATION_UPGRADE
                or CommandType.ORDER_NEW_TURBINE
                or CommandType.CREATE_WORK_ORDER
                ? EngineId.WORK_FLEET_EMERGENCY
                : EngineId.PLANT_BESS_GRID,
            TargetEntityId: target,
            CommandType: type,
            Payload: payload ?? new Dictionary<string, string>());

    [Fact]
    public async Task NevadaGreenfield_Tier0_HasZeroBreakersAndZeroOrphanSensorsOrControllers()
    {
        await using var session = await CreateSessionAsync("nevada-mojave-desert");
        var snap = session.CurrentSnapshot;

        Assert.Equal(0, snap.PlantBessGrid.SubstationTier);
        Assert.False(snap.PlantBessGrid.IsUpsBuilt);
        Assert.False(snap.PlantBessGrid.IsAtsBuilt);
        Assert.False(snap.PlantBessGrid.IsDieselBuilt);
        Assert.Empty(snap.PlantBessGrid.ElectricalAssets ?? Array.Empty<ElectricalAssetState>());

        var sensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);
        Assert.DoesNotContain(sensors, s => s.HostEntityId is "SUB-001" or "BES-001" or "UPS-001" or "ATS-001" or "GEN-001" or "FDR-001" or "FDR-002");

        var ctrlIds = snap.SystemHealth.Select(h => h.ModuleId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.DoesNotContain("UPS-001-PLC", ctrlIds);
        Assert.DoesNotContain("ATS-001-PLC", ctrlIds);
        Assert.DoesNotContain("GEN-001-RTU-AUX", ctrlIds);
        Assert.DoesNotContain("SUB-001-RTU-AUX", ctrlIds);
    }

    [Fact]
    public async Task Bl133_UpsFirstEnergizationChain_LightsSubstationAndRechargesOnAutoStandby()
    {
        await using var session = await CreateSessionAsync("nevada-mojave-desert");
        Assert.True(Send(session, Cmd(CommandType.ORDER_PLANT_UPGRADE, "UPS-001", new() { ["upgradeId"] = "BUILD_UPS_001" })));
        Assert.True(Send(session, Cmd(CommandType.ORDER_PLANT_UPGRADE, "ATS-001", new() { ["upgradeId"] = "BUILD_ATS_001" })));
        Assert.True(Send(session, Cmd(CommandType.ORDER_SUBSTATION_UPGRADE, "SUB-001", new() { ["targetTier"] = "1" })));

        // Advance until all three greenfield projects commission and substation demobilization clears (max ~450 ticks).
        for (int i = 0; i < 450; i++)
        {
            await session.StepOnceAsync();
            var p = session.CurrentSnapshot.PlantBessGrid;
            if (p.IsUpsBuilt && p.IsAtsBuilt && p.SubstationTier >= 1 && session.CurrentSnapshot.WorkEmergency.ActiveSubstationUpgrade is null) break;
        }

        var snap = session.CurrentSnapshot;
        var plant = snap.PlantBessGrid;
        Assert.True(plant.IsUpsBuilt);
        Assert.True(plant.IsAtsBuilt);
        Assert.False(plant.IsDieselBuilt);
        Assert.Equal(42.0, plant.UpsChargePct, 1);
        Assert.Equal(AuxUnitOperatingMode.IDLE_OFF, plant.UpsOperatingMode);
        Assert.Equal(0.0, plant.UpsOutputVoltageV, 1);

        // Substation Tier 1 creates ONLY SUB-001 (no FDR-001, FDR-002, or GEN-001).
        var ids = (plant.ElectricalAssets ?? Array.Empty<ElectricalAssetState>()).Select(a => a.AssetId).ToHashSet(StringComparer.OrdinalIgnoreCase);
        Assert.Contains("SUB-001", ids);
        Assert.Contains("UPS-001", ids);
        Assert.Contains("ATS-001", ids);
        Assert.DoesNotContain("FDR-001", ids);
        Assert.DoesNotContain("FDR-002", ids);
        Assert.DoesNotContain("GEN-001", ids);

        // Closing SUB-001 at 0 V control power MUST be blocked (no stopgap!).
        Assert.True(Send(session, Cmd(CommandType.REMOVE_ELECTRICAL_LOTO, "SUB-001")));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.RESTORE_ELECTRICAL_ASSET, "SUB-001")));
        await session.StepOnceAsync();
        Assert.False(session.CurrentSnapshot.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "SUB-001").BreakerClosed);

        // Energize UPS-001 -> ATS-001 -> SUB-001!
        Assert.True(Send(session, Cmd(CommandType.REMOVE_ELECTRICAL_LOTO, "UPS-001")));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.SET_AUX_UNIT_MODE, "UPS-001", new() { ["mode"] = "START_RUN" })));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.Equal(125.0, session.CurrentSnapshot.PlantBessGrid.UpsOutputVoltageV, 1);

        Assert.True(Send(session, Cmd(CommandType.RESTORE_ELECTRICAL_ASSET, "UPS-001")));
        await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.REMOVE_ELECTRICAL_LOTO, "ATS-001")));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.RESTORE_ELECTRICAL_ASSET, "ATS-001")));
        await session.StepOnceAsync();
        Assert.Equal(AuxBusSource.UPS_BATTERY, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
        Assert.Equal(125.0, session.CurrentSnapshot.PlantBessGrid.AtsBusVoltageV, 1);

        // Now ATS-001-BUS-V is live so SUB-001 closes cleanly!
        Assert.True(Send(session, Cmd(CommandType.RESTORE_ELECTRICAL_ASSET, "SUB-001")));
        await session.StepOnceAsync();
        Assert.True(session.CurrentSnapshot.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "SUB-001").BreakerClosed);
        await session.StepOnceAsync();
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);

        // Switch UPS back to AUTO_STANDBY to float-charge.
        double socBefore = session.CurrentSnapshot.PlantBessGrid.UpsChargePct;
        Assert.True(Send(session, Cmd(CommandType.SET_AUX_UNIT_MODE, "UPS-001", new() { ["mode"] = "AUTO_STANDBY" })));
        for (int i = 0; i < 6; i++) await session.StepOnceAsync();
        Assert.True(session.CurrentSnapshot.PlantBessGrid.UpsChargePct > socBefore);
    }

    [Fact]
    public async Task Bl120_UpsIsolation_BlocksRideThroughAndUnlocksUpgradeGate()
    {
        await using var session = await CreateSessionAsync("nebraska-great-plains");

        // Order INF_STATION_UPS_UPGRADE — must be HELD waiting on UPS_LOTO.
        Assert.True(Send(session, Cmd(CommandType.ORDER_PLANT_UPGRADE, "UPS-001", new() { ["upgradeId"] = "INF_STATION_UPS_UPGRADE" })));
        await session.StepOnceAsync();
        var upg = session.CurrentSnapshot.WorkEmergency.SafeActivePlantUpgrades.First(u => u.UpgradeId == "INF_STATION_UPS_UPGRADE");
        Assert.Equal(UpgradeLotoGateKind.UPS_LOTO, upg.LotoGateKind);
        Assert.NotNull(upg.GateBlockedReason);

        // Open UPS-001 and engage LOTO -> upgrade gate clears!
        Assert.True(Send(session, Cmd(CommandType.ISOLATE_ELECTRICAL_ASSET, "UPS-001")));
        await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.ENGAGE_ELECTRICAL_LOTO, "UPS-001")));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        var upgUnlocked = session.CurrentSnapshot.WorkEmergency.SafeActivePlantUpgrades.First(u => u.UpgradeId == "INF_STATION_UPS_UPGRADE");
        Assert.Null(upgUnlocked.GateBlockedReason);

        // With UPS-001 isolated in LOTO, forcing a grid blackout drops straight to DE_ENERGIZED (zero ride-through).
        Assert.True(Send(session, new CommandEnvelope(
            CommandId: $"dbg-{Guid.NewGuid():N}",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" })));
        await session.StepOnceAsync();
        Assert.Equal(AuxBusSource.DE_ENERGIZED, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
    }

    [Fact]
    public async Task DedicatedBesAux_BlocksClosingWhileBes001InLoto_AndFailSafeBlocksOnAtsSensorLoss()
    {
        await using var session = await CreateSessionAsync("nebraska-great-plains");

        // Open & LOTO BES-001 and BES-AUX -> attempting to close BES-AUX while BES-001 is LOTO'd MUST fail.
        Assert.True(Send(session, Cmd(CommandType.ISOLATE_ELECTRICAL_ASSET, "BES-001")));
        Assert.True(Send(session, Cmd(CommandType.ISOLATE_ELECTRICAL_ASSET, "BES-AUX")));
        await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.ENGAGE_ELECTRICAL_LOTO, "BES-001")));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.RESTORE_ELECTRICAL_ASSET, "BES-AUX")));
        await session.StepOnceAsync();
        Assert.False(session.CurrentSnapshot.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "BES-AUX").BreakerClosed);

        // Control-power evaluator returns SENSOR_FAULT when ATS-001-BUS-V is in hardware fault.
        var faultedPlant = session.CurrentSnapshot.PlantBessGrid with
        {
            SensorHealth =
            [
                new SensorHealthRecord("ATS-001-BUS-V", "ATS-001", "Electrical", "ATS Output Bus Voltage", 0, 365, 1,
                    HardwareFaultActive: true, ComponentKey: "station-ats", ControllerModuleId: "ATS-001-PLC")
            ]
        };
        var cp = BreakerControlPowerEvaluator.Evaluate("SUB-001", faultedPlant);
        Assert.Equal(BreakerControlPowerState.SENSOR_FAULT, cp.State);
    }

    [Fact]
    public async Task Bl133_DieselFirstEnergizationChain_RefuelsWithZeroCrews_WarmsUpOpenBreaker_AndEnergizesAts()
    {
        await using var session = await CreateSessionAsync("nevada-mojave-desert");
        Assert.True(Send(session, Cmd(CommandType.ORDER_PLANT_UPGRADE, "GEN-001", new() { ["upgradeId"] = "BUILD_GEN_001" })));
        Assert.True(Send(session, Cmd(CommandType.ORDER_PLANT_UPGRADE, "ATS-001", new() { ["upgradeId"] = "BUILD_ATS_001" })));

        for (int i = 0; i < 420; i++)
        {
            await session.StepOnceAsync();
            var p = session.CurrentSnapshot.PlantBessGrid;
            if (p.IsDieselBuilt && p.IsAtsBuilt) break;
        }

        var initialGen = session.CurrentSnapshot.PlantBessGrid;
        Assert.True(initialGen.IsDieselBuilt);
        Assert.True(initialGen.IsAtsBuilt);
        Assert.Equal(0.0, initialGen.DieselFuelReservePct, 1);
        Assert.Equal(AuxUnitOperatingMode.IDLE_OFF, initialGen.DieselOperatingMode);
        Assert.Equal(0.0, initialGen.DieselOutputVoltageV, 1);

        // Zero-crew External Contractor bulk diesel delivery refuels GEN-001 to 100%.
        Assert.True(Send(session, Cmd(CommandType.CREATE_WORK_ORDER, "GEN-001", new()
        {
            ["templateId"] = "ec-diesel-fuel-delivery",
            ["resourceType"] = nameof(DispatchResourceType.EXTERNAL_CONTRACTOR),
            ["targetSubsystem"] = nameof(WorkOrderSubsystem.MV_FEEDER_SUBSTATION),
            ["workType"] = nameof(WorkOrderType.PREVENTIVE)
        })));
        for (int i = 0; i < 200; i++)
        {
            await session.StepOnceAsync();
            if (session.CurrentSnapshot.PlantBessGrid.DieselFuelReservePct >= 99.0) break;
        }
        Assert.True(session.CurrentSnapshot.PlantBessGrid.DieselFuelReservePct >= 99.0);

        // Remove GEN-001 LOTO at 0 V, then command manual Start / Run with breaker OPEN (warm-up allowed).
        Assert.True(Send(session, Cmd(CommandType.REMOVE_ELECTRICAL_LOTO, "GEN-001")));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.SET_AUX_UNIT_MODE, "GEN-001", new() { ["mode"] = "START_RUN" })));
        await session.StepOnceAsync();
        Assert.False(session.CurrentSnapshot.PlantBessGrid.ElectricalAssets!.First(a => a.AssetId == "GEN-001").BreakerClosed);
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.Equal(480.0, session.CurrentSnapshot.PlantBessGrid.DieselOutputVoltageV, 1);

        // Close GEN-001 -> remove LOTO & close ATS-001 -> Aux Bus energized by BACKUP_DIESEL_GENERATOR.
        Assert.True(Send(session, Cmd(CommandType.RESTORE_ELECTRICAL_ASSET, "GEN-001")));
        await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.REMOVE_ELECTRICAL_LOTO, "ATS-001")));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.RESTORE_ELECTRICAL_ASSET, "ATS-001")));
        await session.StepOnceAsync();
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
        Assert.Equal(480.0, session.CurrentSnapshot.PlantBessGrid.AtsBusVoltageV, 1);
    }

    [Fact]
    public async Task AtsTransferMode_ManualUpsDieselBessAndAuto_TransfersAndHoldsAuxBusSource()
    {
        await using var session = await CreateSessionAsync("nebraska-great-plains");

        // Ensure UPS is live at 125 V DC and BESS SoC > 10%.
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
        Assert.True(session.CurrentSnapshot.PlantBessGrid.UpsOutputVoltageV >= 100.0);

        // MANUAL_UPS switches AuxBusSource to UPS_BATTERY and HOLDS it even though Grid is online!
        Assert.True(Send(session, Cmd(CommandType.SET_ATS_TRANSFER_MODE, "ATS-001", new() { ["mode"] = "MANUAL_UPS" })));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.Equal(AtsTransferMode.MANUAL_UPS, session.CurrentSnapshot.PlantBessGrid.AtsTransferMode);
        Assert.Equal(AuxBusSource.UPS_BATTERY, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
        Assert.Equal(125.0, session.CurrentSnapshot.PlantBessGrid.AtsBusVoltageV, 1);

        // MANUAL_OFF de-energizes ATS bus cleanly.
        Assert.True(Send(session, Cmd(CommandType.SET_ATS_TRANSFER_MODE, "ATS-001", new() { ["mode"] = "MANUAL_OFF" })));
        await session.StepOnceAsync();
        Assert.Equal(AtsTransferMode.MANUAL_OFF, session.CurrentSnapshot.PlantBessGrid.AtsTransferMode);
        Assert.Equal(AuxBusSource.DE_ENERGIZED, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
        Assert.Equal(0.0, session.CurrentSnapshot.PlantBessGrid.AtsBusVoltageV, 1);

        // AUTO re-energizes from live Grid station service.
        Assert.True(Send(session, Cmd(CommandType.SET_ATS_TRANSFER_MODE, "ATS-001", new() { ["mode"] = "AUTO" })));
        await session.StepOnceAsync();
        Assert.Equal(AtsTransferMode.AUTO, session.CurrentSnapshot.PlantBessGrid.AtsTransferMode);
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
        Assert.Equal(480.0, session.CurrentSnapshot.PlantBessGrid.AtsBusVoltageV, 1);

        // MANUAL_BESS requires BESS to be in ISLANDED_BLACK_START mode first!
        Assert.True(Send(session, Cmd(CommandType.SET_ATS_TRANSFER_MODE, "ATS-001", new() { ["mode"] = "MANUAL_BESS" })));
        await session.StepOnceAsync();
        Assert.NotEqual(AtsTransferMode.MANUAL_BESS, session.CurrentSnapshot.PlantBessGrid.AtsTransferMode);

        // Engage BESS ISLANDED_BLACK_START while ATS is AUTO on live grid -> Grid stays active (priority #1).
        Assert.True(Send(session, Cmd(CommandType.SET_BESS_PCS_MODE, "BES-001", new() { ["mode"] = "ISLANDED_BLACK_START" })));
        await session.StepOnceAsync();
        Assert.Equal(BessPcsMode.ISLANDED_BLACK_START, session.CurrentSnapshot.PlantBessGrid.BessPcsMode);
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);

        // Now MANUAL_BESS switches to BESS_ISLANDED_PCS and holds it!
        Assert.True(Send(session, Cmd(CommandType.SET_ATS_TRANSFER_MODE, "ATS-001", new() { ["mode"] = "MANUAL_BESS" })));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.Equal(AtsTransferMode.MANUAL_BESS, session.CurrentSnapshot.PlantBessGrid.AtsTransferMode);
        Assert.Equal(AuxBusSource.BESS_ISLANDED_PCS, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
        Assert.Equal(480.0, session.CurrentSnapshot.PlantBessGrid.AtsBusVoltageV, 1);

        // Switching to MANUAL_GRID while BESS is in ISLANDED_BLACK_START works cleanly!
        Assert.True(Send(session, Cmd(CommandType.SET_ATS_TRANSFER_MODE, "ATS-001", new() { ["mode"] = "MANUAL_GRID" })));
        await session.StepOnceAsync();
        Assert.Equal(AtsTransferMode.MANUAL_GRID, session.CurrentSnapshot.PlantBessGrid.AtsTransferMode);
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
        Assert.Equal(BessPcsMode.ISLANDED_BLACK_START, session.CurrentSnapshot.PlantBessGrid.BessPcsMode);
    }

    [Fact]
    public async Task UnbuiltBess_RejectsWorkOrder_AndNeverFiresThermalRunawayAlarms()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5);
        var greenfieldWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with { AmbientTempC = 44.0 },
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                SubstationTier = 0,
                BessCapacityMwh = 0.0,
                IsDieselBuilt = false,
                IsUpsBuilt = false,
                IsAtsBuilt = false,
                ElectricalAssets = []
            }
        };

        var orch = new SimulationOrchestrator(
            94901UL, 1, greenfieldWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new PlantBessGridEngine(
                    economyProfile: bundle.Map.EconomyProfile,
                    marketProfile: bundle.Map.SafeMarketProfile,
                    mapMaxPads: bundle.Map.MaxPads),
                new WorkFleetEmergencyEngine(
                    turbineModels: bundle.TurbineModels,
                    activeMap: bundle.Map)
            ],
            enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost("Nevada-Greenfield-Unbuilt-Bess", orch);
        await session.StepOnceAsync();

        // 1. Dispatching a work order to unbuilt BES-001 MUST be rejected with WO-202 and create zero work orders.
        Assert.True(Send(session, new CommandEnvelope(
            CommandId: "wo-unbuilt-bess",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "BES-001",
            CommandType: CommandType.CREATE_WORK_ORDER,
            Payload: new Dictionary<string, string>
            {
                ["templateId"] = "ec-bess-oem-service",
                ["dispatchPriority"] = "NORMAL"
            })));
        await session.StepOnceAsync();
        Assert.Empty(session.CurrentSnapshot.WorkEmergency.WorkOrders ?? []);
        Assert.Contains(session.CurrentSnapshot.ActiveAlerts, static a =>
            a.EventType == "WORK_ORDER_REJECTED" && a.AlarmCode == "WO-202" && a.TargetEntityId == "BES-001");

        // 2. Attempting to trigger BESS HVAC fault via Debug Tools on unbuilt BESS must never emit BESS-201/301/401 or FIRE-402.
        Send(session, new CommandEnvelope(
            CommandId: "dbg-bess-hvac-unbuilt",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "BES-001",
            CommandType: CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "TOGGLE_BESS_HVAC_FAULT" }));

        for (int i = 0; i < 120; i++)
        {
            await session.StepOnceAsync();
        }

        var after = session.CurrentSnapshot;
        Assert.False(after.PlantBessGrid.BessHvacFaulted);
        Assert.DoesNotContain(after.ActiveAlerts, static a =>
            a.AlarmCode is "BESS-201" or "BESS-301" or "BESS-401" or "FIRE-402");

        // 3. Directly feeding INTERNAL_EVENT_EFFECT (bess-thermal-runaway-cascade) into PlantBessGridEngine
        //    must still emit zero BESS-201/301/401/FIRE-402 events and leave BessHvacFaulted false.
        var directEngine = new PlantBessGridEngine(
            economyProfile: bundle.Map.EconomyProfile,
            marketProfile: bundle.Map.SafeMarketProfile,
            mapMaxPads: bundle.Map.MaxPads);
        var injectedEvent = TestEventFactory.Create(
            EventId: "int-bess-runaway-test",
            Tick: greenfieldWorld.Tick + 1,
            SourceEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: "BES-001",
            EventType: "INTERNAL_EVENT_EFFECT",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Test injected bess-thermal-runaway-cascade on unbuilt BESS.",
            Metadata: new Dictionary<string, string> { ["eventId"] = "bess-thermal-runaway-cascade" });
        var tickOut = await directEngine.ExecuteTickAsync(
            new EngineTickInput(
                Tick: greenfieldWorld.Tick + 1,
                SimulatedMinutesPerTick: 1,
                ReadOnlyWorld: greenfieldWorld,
                Commands: [],
                IncomingEvents: [injectedEvent],
                Rng: new DeterministicRng(94901UL, "PLANT_BESS_GRID", greenfieldWorld.Tick + 1)),
            CancellationToken.None);
        var patchedWorld = tickOut.StatePatch!(greenfieldWorld);
        Assert.False(patchedWorld.PlantBessGrid.BessHvacFaulted);
        Assert.DoesNotContain(tickOut.EmittedEvents, static e =>
            e.AlarmCode is "BESS-201" or "BESS-301" or "BESS-401" or "FIRE-402");
    }

    [Fact]
    public async Task NevadaGreenfield_ClosingUpsAndAtsWithUnfueledDiesel_Keeps125VControlPowerAndAllowsClosingSubstation()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5);
        var builtWorld = baseWorld with
        {
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                SubstationTier = 1,
                BessCapacityMwh = 0.0,
                IsUpsBuilt = true,
                IsAtsBuilt = true,
                IsDieselBuilt = true,
                UpsChargePct = 42.0,
                UpsOperatingMode = AuxUnitOperatingMode.IDLE_OFF,
                UpsOutputVoltageV = 0.0,
                AtsTransferMode = AtsTransferMode.AUTO,
                AtsBusVoltageV = 0.0,
                DieselFuelReservePct = 0.0,
                DieselOperatingMode = AuxUnitOperatingMode.IDLE_OFF,
                DieselOutputVoltageV = 0.0,
                AuxBusSource = AuxBusSource.DE_ENERGIZED,
                UtilityBlackoutActive = false,
                ElectricalAssets =
                [
                    new ElectricalAssetState("SUB-001", "Central Switchyard & 138 kV Main Substation", "138 kV / 34.5 kV", "Main Step-Up Transformer", BreakerClosed: false, LotoLocked: true),
                    new ElectricalAssetState("UPS-001", "Station Emergency UPS", "125 V DC", "DC Bank & Charger", BreakerClosed: false, LotoLocked: true),
                    new ElectricalAssetState("ATS-001", "Automatic Transfer Switch", "480 V AC / 125 V DC", "Station Aux Bus Tie", BreakerClosed: false, LotoLocked: true),
                    new ElectricalAssetState("GEN-001", "Backup Diesel Generator Tie Breaker", "480 V / 34.5 kV Aux", "1.5 MW Black-Start Genset", BreakerClosed: false, LotoLocked: true)
                ]
            }
        };

        var orch = new SimulationOrchestrator(
            94902UL, 1, builtWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new PlantBessGridEngine(
                    economyProfile: bundle.Map.EconomyProfile,
                    marketProfile: bundle.Map.SafeMarketProfile,
                    mapMaxPads: bundle.Map.MaxPads),
                new WorkFleetEmergencyEngine(
                    turbineModels: bundle.TurbineModels,
                    activeMap: bundle.Map)
            ],
            enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost("Nevada-UPS-ATS-Unfueled-Diesel", orch);
        await session.StepOnceAsync();

        // Remove LOTO from UPS-001 and ATS-001, then start UPS-001 so it reaches 125 V DC.
        Assert.True(Send(session, Cmd(CommandType.REMOVE_ELECTRICAL_LOTO, "UPS-001")));
        Assert.True(Send(session, Cmd(CommandType.REMOVE_ELECTRICAL_LOTO, "ATS-001")));
        Assert.True(Send(session, Cmd(CommandType.SET_AUX_UNIT_MODE, "UPS-001", new Dictionary<string, string> { ["mode"] = nameof(AuxUnitOperatingMode.AUTO_STANDBY) })));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.Equal(125.0, session.CurrentSnapshot.PlantBessGrid.UpsOutputVoltageV, 1);

        // Close UPS-001 and ATS-001 breakers with unfueled GEN-001 present, then advance 5 ticks.
        Assert.True(Send(session, Cmd(CommandType.CLOSE_ELECTRICAL_BREAKER, "UPS-001")));
        await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.CLOSE_ELECTRICAL_BREAKER, "ATS-001")));
        for (int i = 0; i < 5; i++)
        {
            await session.StepOnceAsync();
        }

        // UPS must stay energized at 125 V DC (>40% SoC) and NOT collapse to 0 V when unfueled GEN-001 fails ATS auto-start.
        var midPlant = session.CurrentSnapshot.PlantBessGrid;
        Assert.True(midPlant.UpsChargePct > 40.0, $"Expected UPS SoC > 40%, got {midPlant.UpsChargePct:F2}%.");
        Assert.Equal(125.0, midPlant.UpsOutputVoltageV, 1);
        Assert.Equal(AuxBusSource.UPS_BATTERY, midPlant.AuxBusSource);
        Assert.Equal(125.0, midPlant.AtsBusVoltageV, 1);
        Assert.Equal(BreakerControlPowerState.ENERGIZED, BreakerControlPowerEvaluator.Evaluate("UPS-001", midPlant).State);
        Assert.Equal(BreakerControlPowerState.ENERGIZED, BreakerControlPowerEvaluator.Evaluate("ATS-001", midPlant).State);
        Assert.Equal(BreakerControlPowerState.ENERGIZED, BreakerControlPowerEvaluator.Evaluate("SUB-001", midPlant).State);

        // Removing LOTO and closing SUB-001 succeeds, transfers aux bus to 480 V grid, and begins recharging UPS-001.
        Assert.True(Send(session, Cmd(CommandType.REMOVE_ELECTRICAL_LOTO, "SUB-001")));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.CLOSE_ELECTRICAL_BREAKER, "SUB-001")));
        await session.StepOnceAsync();
        double socAfterGrid = session.CurrentSnapshot.PlantBessGrid.UpsChargePct;
        await session.StepOnceAsync();

        var finalPlant = session.CurrentSnapshot.PlantBessGrid;
        Assert.True(finalPlant.ElectricalAssets!.Single(a => a.AssetId == "SUB-001").BreakerClosed);
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, finalPlant.AuxBusSource);
        Assert.Equal(480.0, finalPlant.AtsBusVoltageV, 1);
        Assert.True(finalPlant.UpsChargePct > socAfterGrid, $"Expected UPS recharging on grid power ({socAfterGrid:F2}% -> {finalPlant.UpsChargePct:F2}%).");
    }

    [Fact]
    public async Task ManualDieselAndUpsStartRun_WithAtsAutoAndLiveGrid_KeepGridFeedingAtsAndEnergizeStandbyFeeds()
    {
        await using var session = await CreateSessionAsync("nebraska-great-plains");

        // Ensure nominal grid power, ATS on AUTO, UPS on AUTO_STANDBY, and lower starter battery slightly to verify alternator charge.
        Assert.Equal(AtsTransferMode.AUTO, session.CurrentSnapshot.PlantBessGrid.AtsTransferMode);
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
        Assert.Equal(AuxUnitOperatingMode.AUTO_STANDBY, session.CurrentSnapshot.PlantBessGrid.UpsOperatingMode);
        Assert.True(session.CurrentSnapshot.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "GEN-001").BreakerClosed);

        double battBefore = session.CurrentSnapshot.PlantBessGrid.DieselStarterBatteryVoltageV;
        double fuelBefore = session.CurrentSnapshot.PlantBessGrid.DieselFuelReservePct;

        // 1. Manually set GEN-001 to START_RUN while ATS is AUTO and grid is live.
        Assert.True(Send(session, Cmd(CommandType.SET_AUX_UNIT_MODE, "GEN-001", new() { ["mode"] = nameof(AuxUnitOperatingMode.START_RUN) })));
        for (int i = 0; i < 6; i++)
        {
            await session.StepOnceAsync();
        }

        var afterGen = session.CurrentSnapshot.PlantBessGrid;
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, afterGen.AuxBusSource);
        Assert.Equal(AuxUnitOperatingMode.START_RUN, afterGen.DieselOperatingMode);
        Assert.Equal(0, afterGen.DieselSpoolUpTicksRemaining);
        Assert.Equal(480.0, afterGen.DieselOutputVoltageV, 1);
        Assert.Equal(1, afterGen.SafeSubstationTelemetry.DieselRunState);
        Assert.Equal(20.0, afterGen.SafeSubstationTelemetry.DieselActivePowerKw, 1);
        Assert.Equal(DispatchPricingPolicy.DieselRatedSynchronousRpm, afterGen.SafeSubstationTelemetry.DieselRpm, 1);
        Assert.True(afterGen.DieselFuelReservePct < fuelBefore, "Expected unloaded manual START_RUN to burn light idle fuel.");
        Assert.True(afterGen.DieselStarterBatteryVoltageV > battBefore - DispatchPricingPolicy.DieselStarterBatteryCrankDropV,
            $"Expected alternator to charge starter battery during manual START_RUN (start={battBefore:F2}V, now={afterGen.DieselStarterBatteryVoltageV:F2}V).");
        Assert.Equal(AuxUnitOperatingMode.AUTO_STANDBY, afterGen.UpsOperatingMode);

        // 2. Manually set UPS-001 to START_RUN while ATS is AUTO and grid is live -> grid still feeds ATS, UPS stays energized at 125 V DC with 1.0%/hr trickle draw.
        double upsBefore = afterGen.UpsChargePct;
        Assert.True(Send(session, Cmd(CommandType.SET_AUX_UNIT_MODE, "UPS-001", new() { ["mode"] = nameof(AuxUnitOperatingMode.START_RUN) })));
        for (int i = 0; i < 6; i++)
        {
            await session.StepOnceAsync();
        }

        var afterUps = session.CurrentSnapshot.PlantBessGrid;
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, afterUps.AuxBusSource);
        Assert.Equal(AuxUnitOperatingMode.START_RUN, afterUps.UpsOperatingMode);
        Assert.Equal(0, afterUps.UpsEnergizeTicksRemaining);
        Assert.Equal(125.0, afterUps.UpsOutputVoltageV, 1);
        Assert.True(afterUps.UpsChargePct < upsBefore, $"Expected UPS START_RUN standby trickle draw ({upsBefore:F2}% -> {afterUps.UpsChargePct:F2}%).");
    }

    [Fact]
    public async Task AtsAutoPriority_GridThenBessThenDieselThenUps_AndMatchingStandbyVsActiveDraws()
    {
        await using var session = await CreateSessionAsync("nebraska-great-plains");

        // Stage all 4 feeds healthy/energized: Grid (#1), BESS ISLANDED_BLACK_START (#2), Diesel START_RUN (#3), UPS START_RUN (#4).
        Assert.True(Send(session, Cmd(CommandType.SET_BESS_PCS_MODE, "BES-001", new() { ["mode"] = nameof(BessPcsMode.ISLANDED_BLACK_START) })));
        Assert.True(Send(session, Cmd(CommandType.SET_AUX_UNIT_MODE, "GEN-001", new() { ["mode"] = nameof(AuxUnitOperatingMode.START_RUN) })));
        Assert.True(Send(session, Cmd(CommandType.SET_AUX_UNIT_MODE, "UPS-001", new() { ["mode"] = nameof(AuxUnitOperatingMode.START_RUN) })));
        for (int i = 0; i < 5; i++)
        {
            await session.StepOnceAsync();
        }

        // #1 Grid active; BESS draws 0.02 MW standby trickle; Diesel draws 20 kW no-load.
        var p1 = session.CurrentSnapshot.PlantBessGrid;
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, p1.AuxBusSource);
        Assert.Equal(480.0, p1.DieselOutputVoltageV, 1);
        Assert.Equal(20.0, p1.SafeSubstationTelemetry.DieselActivePowerKw, 1);
        double bessMwStandby = Math.Abs(p1.SafeSubstationTelemetry.BessBankDcCurrentA * p1.SafeSubstationTelemetry.BessBankDcVoltageV) / 1_000_000.0;
        Assert.InRange(bessMwStandby, 0.015, 0.025);

        // Lose Grid -> ATS AUTO selects #2 BESS (0.35 MW active aux load).
        Assert.True(Send(session, new CommandEnvelope(
            CommandId: $"dbg-blk-{Guid.NewGuid():N}",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" })));
        await session.StepOnceAsync();
        var p2 = session.CurrentSnapshot.PlantBessGrid;
        Assert.Equal(AuxBusSource.BESS_ISLANDED_PCS, p2.AuxBusSource);
        double bessMwActive = Math.Abs(p2.SafeSubstationTelemetry.BessBankDcCurrentA * p2.SafeSubstationTelemetry.BessBankDcVoltageV) / 1_000_000.0;
        double expectedBessMw = p2.StationAuxLoadKw / 1000.0;
        Assert.InRange(bessMwActive, expectedBessMw - 0.01, expectedBessMw + 0.01);

        // Switch BESS out of ISLANDED_BLACK_START while ATS is AUTO -> cleanly falls over to #3 Diesel matching live StationAuxLoadKw.
        Assert.True(Send(session, Cmd(CommandType.SET_BESS_PCS_MODE, "BES-001", new() { ["mode"] = nameof(BessPcsMode.IDLE) })));
        await session.StepOnceAsync();
        var p3 = session.CurrentSnapshot.PlantBessGrid;
        Assert.Equal(BessPcsMode.IDLE, p3.BessPcsMode);
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, p3.AuxBusSource);
        Assert.Equal(p3.StationAuxLoadKw, p3.SafeSubstationTelemetry.DieselActivePowerKw, 1);

        // Turn Diesel to IDLE_OFF -> falls over to #4 UPS (125 V DC).
        Assert.True(Send(session, Cmd(CommandType.SET_AUX_UNIT_MODE, "GEN-001", new() { ["mode"] = nameof(AuxUnitOperatingMode.IDLE_OFF) })));
        await session.StepOnceAsync();
        await session.StepOnceAsync();
        Assert.Equal(AuxBusSource.UPS_BATTERY, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
        Assert.Equal(125.0, session.CurrentSnapshot.PlantBessGrid.AtsBusVoltageV, 1);

        // Restore Grid -> ATS AUTO returns to #1 Grid!
        Assert.True(Send(session, new CommandEnvelope(
            CommandId: $"dbg-rst-{Guid.NewGuid():N}",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "RESTORE_GRID" })));
        await session.StepOnceAsync();
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
    }

    [Fact]
    public async Task CentralizedAtsAuxLoad_AddsUpsFloatCharge_CapsDieselBessHeadroom_AndBessInternalChargeSelectorPrefersSubstation()
    {
        await using var session = await CreateSessionAsync("nebraska-great-plains");

        // 1. Nominal grid + UPS at 100% -> dynamic StationAuxLoadKw aggregates control-house baseline + energized turbine cabinets + BESS thermal loop.
        await session.StepOnceAsync();
        Assert.Equal(100.0, session.CurrentSnapshot.PlantBessGrid.UpsChargePct, 1);
        double baselineKw = session.CurrentSnapshot.PlantBessGrid.StationAuxLoadKw;
        double baselineBessLoopKw = session.CurrentSnapshot.PlantBessGrid.BessThermalLoopLoadKw;
        double baselineNonBessKw = baselineKw - baselineBessLoopKw;
        Assert.True(baselineNonBessKw >= DispatchPricingPolicy.StationAuxControlHouseBaseKw,
            $"Expected dynamic aux load >= control-house baseline ({DispatchPricingPolicy.StationAuxControlHouseBaseKw} kW), got {baselineNonBessKw:F1} kW.");

        // 2. Discharge UPS briefly via MANUAL_UPS so it falls below 99.5%, then return to Grid -> +25 kW float-charge load!
        Assert.True(Send(session, Cmd(CommandType.SET_ATS_TRANSFER_MODE, "ATS-001", new() { ["mode"] = nameof(AtsTransferMode.MANUAL_UPS) })));
        for (int i = 0; i < 4; i++) await session.StepOnceAsync();
        Assert.True(session.CurrentSnapshot.PlantBessGrid.UpsChargePct < 99.5);
        Assert.True(Send(session, Cmd(CommandType.SET_ATS_TRANSFER_MODE, "ATS-001", new() { ["mode"] = nameof(AtsTransferMode.MANUAL_GRID) })));
        await session.StepOnceAsync();
        double floatNonBessKw = session.CurrentSnapshot.PlantBessGrid.StationAuxLoadKw - session.CurrentSnapshot.PlantBessGrid.BessThermalLoopLoadKw;
        Assert.Equal(baselineNonBessKw + DispatchPricingPolicy.UpsFloatChargeLoadKw, floatNonBessKw, 1);

        // 3. MANUAL_OFF -> DE_ENERGIZED -> StationAuxLoadKw == 0 kW!
        Assert.True(Send(session, Cmd(CommandType.SET_ATS_TRANSFER_MODE, "ATS-001", new() { ["mode"] = nameof(AtsTransferMode.MANUAL_OFF) })));
        await session.StepOnceAsync();
        Assert.Equal(AuxBusSource.DE_ENERGIZED, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);
        Assert.Equal(0.0, session.CurrentSnapshot.PlantBessGrid.StationAuxLoadKw, 1);

        // 4. BESS internal charge auto-selector: MANUAL_DIESEL on LIVE GRID + CHARGE_ARBITRAGE charges from Substation (0 kW extra on Diesel!).
        Assert.True(Send(session, Cmd(CommandType.SET_AUX_UNIT_MODE, "GEN-001", new() { ["mode"] = nameof(AuxUnitOperatingMode.START_RUN) })));
        for (int i = 0; i < 4; i++) await session.StepOnceAsync();
        Assert.True(Send(session, Cmd(CommandType.SET_ATS_TRANSFER_MODE, "ATS-001", new() { ["mode"] = nameof(AtsTransferMode.MANUAL_DIESEL) })));
        await session.StepOnceAsync();
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, session.CurrentSnapshot.PlantBessGrid.AuxBusSource);

        // Confirm live-grid Diesel serves only dynamic station aux load (zero BESS-charging draw on Diesel).
        Assert.True(Send(session, Cmd(CommandType.SET_BESS_PCS_MODE, "BES-001", new() { ["mode"] = nameof(BessPcsMode.CHARGE_ARBITRAGE) })));
        await session.StepOnceAsync();
        var liveGridDiesel = session.CurrentSnapshot.PlantBessGrid;
        Assert.True(liveGridDiesel.StationAuxLoadKw >= DispatchPricingPolicy.StationAuxControlHouseBaseKw);
        Assert.Equal(liveGridDiesel.StationAuxLoadKw, liveGridDiesel.SafeSubstationTelemetry.DieselActivePowerKw, 1);

        // 5. Force Grid blackout -> internal BESS charge auto-selector seamlessly switches to Diesel (total load capped at 1,500 kW)!
        Assert.True(Send(session, new CommandEnvelope(
            CommandId: $"dbg-blk2-{Guid.NewGuid():N}",
            IssuedAtTick: session.CurrentSnapshot.Tick,
            Issuer: CommandIssuer.DEBUG_TOOLS,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            Payload: new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" })));
        await session.StepOnceAsync();
        var blkDiesel = session.CurrentSnapshot.PlantBessGrid;
        Assert.Equal(1500.0, blkDiesel.SafeSubstationTelemetry.DieselActivePowerKw, 1);
    }
}
