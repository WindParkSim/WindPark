using System.Text.Json.Nodes;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class DieselGenBreakerAndLotoTests
{
    private static SimulationOrchestrator CreateScenario(
        AuxBusSource auxBusSource = AuxBusSource.GRID_STATION_SERVICE,
        bool utilityBlackout = false,
        bool subClosed = true,
        bool genClosed = true,
        bool genLoto = false,
        double dieselLifespanPct = 100.0,
        double dieselHealthPct = 100.0,
        double dieselServiceHours = 0.0,
        bool dieselLocked = false,
        double dieselStarterBattV = 26.4,
        double cashUsd = 10_000_000.0,
        int minutesPerTick = 60)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 6.0);

        var assets = (world.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets())
            .Select(a => a.AssetId switch
            {
                "SUB-001" => a with { BreakerClosed = subClosed, LotoLocked = false, Faulted = false, FireActive = false, EmergencyLockout = false },
                "GEN-001" => a with { BreakerClosed = genClosed, LotoLocked = genLoto, Faulted = false, FireActive = false, EmergencyLockout = false },
                _ => a with { BreakerClosed = true, LotoLocked = false, Faulted = false, FireActive = false, EmergencyLockout = false }
            })
            .ToList();

        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                CashBalanceUsd = cashUsd,
                UtilityBlackoutActive = utilityBlackout,
                AuxBusSource = auxBusSource,
                DieselFuelReservePct = 100.0,
                DieselHoursSinceLastService = dieselServiceHours,
                DieselFailedToStartLocked = dieselLocked,
                DieselStarterBatteryVoltageV = dieselStarterBattV,
                ElectricalAssets = assets
            },
            DomainInternal = world.SafeDomainInternal with
            {
                PlantBessGrid = new PlantBessGridInternalState(
                    DieselHealthPct: dieselHealthPct,
                    DieselLifespanPct: dieselLifespanPct)
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];

        return new SimulationOrchestrator(74117UL, minutesPerTick, world, engines, enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task Gen001_BreakerOpenAndLoto_BlocksManualAndAtsStart_AndOpeningBreakerStopsRunningDiesel()
    {
        // 1. Open GEN-001 tie breaker -> manual diesel start blocked with AUX-204 without latching mechanical fault
        await using var orch = CreateScenario(minutesPerTick: 1);
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-open-gen", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();

        var gen = Assert.Single(orch.CurrentState.PlantBessGrid.ElectricalAssets!, a => a.AssetId == "GEN-001");
        Assert.False(gen.BreakerClosed);

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-start-gen-iso", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.SET_AUX_BLACK_START_SOURCE,
            new Dictionary<string, string> { ["source"] = nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) }));
        var blockedTick = await orch.StepTickAsync();

        Assert.NotEqual(AuxBusSource.BACKUP_DIESEL_GENERATOR, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.False(orch.CurrentState.PlantBessGrid.DieselFailedToStartLocked);
        Assert.Contains(blockedTick.EmittedEvents, e => e.AlarmCode == "AUX-204" && e.EventType == "DIESEL_GEN_START_BLOCKED_ISOLATED");

        // 2. Engage GEN-001 LOTO -> blackout UPS depletion ATS transfer is blocked by GEN-001 LOTO
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-loto-gen", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        gen = Assert.Single(orch.CurrentState.PlantBessGrid.ElectricalAssets!, a => a.AssetId == "GEN-001");
        Assert.True(gen.LotoLocked);

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-blk", orch.CurrentState.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" }));
        var blackoutEvents = new List<EventEnvelope>();
        for (int i = 0; i < 20; i++)
        {
            var r = await orch.StepTickAsync();
            blackoutEvents.AddRange(r.EmittedEvents);
        }
        Assert.Contains(blackoutEvents, e => e.AlarmCode == "AUX-204");
        Assert.Equal(AuxBusSource.DE_ENERGIZED, orch.CurrentState.PlantBessGrid.AuxBusSource);

        // 3. Running diesel: LOTO rejected while breaker closed; opening GEN-001 shuts down running diesel cleanly
        await using var runOrch = CreateScenario(auxBusSource: AuxBusSource.BACKUP_DIESEL_GENERATOR, minutesPerTick: 1);
        runOrch.EnqueueCommand(new CommandEnvelope(
            "cmd-loto-while-run", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        var lotoRejectTick = await runOrch.StepTickAsync();
        Assert.Contains(lotoRejectTick.EmittedEvents, e => e.AlarmCode == "LOTO-202");

        runOrch.EnqueueCommand(new CommandEnvelope(
            "cmd-open-while-run", runOrch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await runOrch.StepTickAsync();
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, runOrch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.Equal(0, runOrch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.DieselRunState);
    }

    [Fact]
    public async Task InfBlackstartDieselUpgrade_EnforcesGenLotoGate_HoldsUntilLockedOut_ThenCompletes()
    {
        var spec = UpgradeCatalog.Find("INF_BLACKSTART_DIESEL_UPG");
        Assert.NotNull(spec);
        Assert.Equal(UpgradeLotoGateKind.GEN_LOTO, spec!.LotoGateKind);

        await using var orch = CreateScenario(minutesPerTick: 60);

        // Order INF_BLACKSTART_DIESEL_UPG while GEN-001 breaker is closed -> project held on GEN_LOTO
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-order-gen-upg", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GEN-001",
            CommandType.ORDER_PLANT_UPGRADE,
            new Dictionary<string, string> { ["upgradeId"] = "INF_BLACKSTART_DIESEL_UPG" }));
        await orch.StepTickAsync();

        var activeProj = Assert.Single(orch.CurrentState.WorkEmergency.ActivePlantUpgrades!, p => p.UpgradeId == "INF_BLACKSTART_DIESEL_UPG");
        Assert.Equal(UpgradeLotoGateKind.GEN_LOTO, activeProj.LotoGateKind);
        Assert.Contains("GEN-001", activeProj.GateBlockedReason ?? string.Empty);
        int initialTicks = activeProj.TicksRemaining;

        // Open GEN-001 breaker without LOTO -> still held!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-open-gen", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        activeProj = Assert.Single(orch.CurrentState.WorkEmergency.ActivePlantUpgrades!, p => p.UpgradeId == "INF_BLACKSTART_DIESEL_UPG");
        Assert.Equal(initialTicks, activeProj.TicksRemaining);

        // Engage GEN-001 Electrical LOTO -> gate clears and upgrade completes!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-loto-gen", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        for (int i = 0; i < 45; i++)
        {
            await orch.StepTickAsync();
            if (orch.CurrentState.PlantBessGrid.HasPlantUpgrade("INF_BLACKSTART_DIESEL_UPG"))
            {
                break;
            }
        }

        Assert.True(orch.CurrentState.PlantBessGrid.HasPlantUpgrade("INF_BLACKSTART_DIESEL_UPG"));
        Assert.Empty(orch.CurrentState.WorkEmergency.ActivePlantUpgrades!);
    }

    [Fact]
    public async Task DieselGenMajorOverhaul_RequiresGenLoto_AndRestoresExhaustedLifespanAndHealth()
    {
        await using var orch = CreateScenario(
            dieselLifespanPct: 0.0,
            dieselHealthPct: 12.0,
            dieselServiceHours: 720.0,
            dieselLocked: true,
            dieselStarterBattV: 19.5,
            minutesPerTick: 60);

        // Dispatch pw-diesel-gen-overhaul targeting GEN-001 -> must wait for GEN-001 LOTO
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-gen-overhaul", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GEN-001",
            CommandType.BOOK_INSPECTION_SERVICE,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-diesel-gen-overhaul",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        await orch.StepTickAsync();
        await orch.StepTickAsync();

        var wo = Assert.Single(orch.CurrentState.WorkEmergency.WorkOrders!, w => w.TemplateId == "pw-diesel-gen-overhaul");
        Assert.True(wo.RequiresLoto);
        Assert.Equal(LotoScope.ELECTRICAL_ASSET, wo.LotoScope);
        Assert.NotEqual(WorkOrderStatus.COMPLETED, wo.Status);
        Assert.Equal(0.0, orch.CurrentState.SafeDomainInternal.SafePlantBessGrid.DieselLifespanPct);

        // Isolate + engage Electrical LOTO on GEN-001 -> overhaul proceeds and restores full lifespan/health/battery
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-open-gen", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-loto-gen", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));

        EventEnvelope? overhaulDone = null;
        for (int i = 0; i < 16 && overhaulDone is null; i++)
        {
            var r = await orch.StepTickAsync();
            overhaulDone = r.EmittedEvents.FirstOrDefault(e => e.EventType == "DIESEL_GEN_OVERHAUL_COMPLETED");
        }

        Assert.NotNull(overhaulDone);
        Assert.Equal("AUX-106", overhaulDone!.AlarmCode);
        Assert.Equal(100.0, orch.CurrentState.SafeDomainInternal.SafePlantBessGrid.DieselLifespanPct);
        Assert.Equal(100.0, orch.CurrentState.SafeDomainInternal.SafePlantBessGrid.DieselHealthPct);
        Assert.Equal(0.0, orch.CurrentState.PlantBessGrid.DieselHoursSinceLastService);
        Assert.False(orch.CurrentState.PlantBessGrid.DieselFailedToStartLocked);
        Assert.True(orch.CurrentState.PlantBessGrid.DieselStarterBatteryVoltageV >= 26.0);
    }

    [Fact]
    public void SaveGameMigrator_BackfillsGen001ElectricalAsset_ForLegacyCommissionedSaves()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        var withoutGen = world.PlantBessGrid.ElectricalAssets!
            .Where(static a => !string.Equals(a.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase))
            .ToList();

        var doc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "legacy-no-gen001-test",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-01-01T00:00:00Z",
            MasterSeed: bundle.Map.DefaultSeed,
            CurrentTick: 0,
            State: world with { PlantBessGrid = world.PlantBessGrid with { ElectricalAssets = withoutGen } },
            HistorianSummary: new SaveHistorianSummary(120, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: 1);

        string json = SaveGameSerializer.Serialize(doc);
        var loaded = SaveGameSerializer.Deserialize(json);

        var gen = Assert.Single(loaded.State.PlantBessGrid.ElectricalAssets!, a => a.AssetId == "GEN-001");
        Assert.True(gen.BreakerClosed);
        Assert.False(gen.LotoLocked);
    }
}
