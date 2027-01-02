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

        // 2. Engage GEN-001 LOTO (3-tick verification) -> blackout UPS depletion ATS transfer is blocked by GEN-001 LOTO
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-loto-gen", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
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
        Assert.Equal(AuxBusSource.UPS_BATTERY, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.True(orch.CurrentState.PlantBessGrid.UpsChargePct > 80.0, $"Expected healthy UPS to continue riding through while GEN-001 is in LOTO, got {orch.CurrentState.PlantBessGrid.UpsChargePct:F1}%.");

        // Continuing through natural UPS depletion (18%/hr) transitions to DE_ENERGIZED once battery hits 0%
        for (int i = 0; i < 360 && orch.CurrentState.PlantBessGrid.AuxBusSource != AuxBusSource.DE_ENERGIZED; i++)
        {
            await orch.StepTickAsync();
        }
        Assert.Equal(AuxBusSource.DE_ENERGIZED, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.True(orch.CurrentState.PlantBessGrid.UpsChargePct <= 0.1, $"Expected UPS depleted (<= 0.1%), got {orch.CurrentState.PlantBessGrid.UpsChargePct:F2}%.");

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
        for (int i = 0; i < 24 && overhaulDone is null; i++)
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

    private static SimulationOrchestrator CreateNevadaDarkBlackoutScenario(
        double dieselFuelPct,
        double dieselStarterBattV,
        bool dieselLocked,
        int minutesPerTick = 1)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var world = ScenarioBuildoutHelper.CreateScaledWorld(
            bundle,
            new ScenarioBuildoutOptions(TargetTurbineCount: 0, TargetSubstationTier: 1));

        // Force zero plant crews (Nevada greenfield), utility blackout, 0% UPS, AUX-403 DE_ENERGIZED,
        // and EVERY switchyard breaker (including GEN-001) OPEN and in Electrical LOTO.
        var nonPlantRoster = (world.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>())
            .Where(static c => c.ResourceType != DispatchResourceType.PLANT_WORKFORCE)
            .ToList();
        var allOpenLoto = new List<ElectricalAssetState>
        {
            new("SUB-001", "Central Switchyard & Main Substation", "34.5 kV → 138 kV", "POI Main HV Breaker", BreakerClosed: false, LotoLocked: true),
            new("ATS-001", "Automatic Transfer Switch", "480 V AC / 125 V DC", "Station Aux Bus Tie", BreakerClosed: true, LotoLocked: false),
            new("GEN-001", "Backup Diesel Generator Tie Breaker", "480 V / 34.5 kV Aux", "1.5 MW Black-Start Genset", BreakerClosed: false, LotoLocked: true),
            new("FDR-001", "MV Collector Feeder A", "34.5 kV AC", "FDR-001", BreakerClosed: false, LotoLocked: true),
            new("FDR-002", "MV Collector Feeder B", "34.5 kV AC", "FDR-002", BreakerClosed: false, LotoLocked: true)
        };

        world = world with
        {
            WorkEmergency = world.WorkEmergency with
            {
                CrewRoster = nonPlantRoster
            },
            PlantBessGrid = world.PlantBessGrid with
            {
                CashBalanceUsd = 10_000_000.0,
                SubstationTier = 1,
                IsAtsBuilt = true,
                IsDieselBuilt = true,
                IsUpsBuilt = true,
                UpsOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                DieselOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY,
                AtsTransferMode = AtsTransferMode.AUTO,
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.DE_ENERGIZED,
                UpsChargePct = 0.0,
                UpsOutputVoltageV = 0.0,
                AtsBusVoltageV = 0.0,
                DieselFuelReservePct = dieselFuelPct,
                DieselStarterBatteryVoltageV = dieselStarterBattV,
                DieselFailedToStartLocked = dieselLocked,
                ElectricalAssets = allOpenLoto
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];

        return new SimulationOrchestrator(74127UL, minutesPerTick, world, engines, enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task TotalDarkBlackout_AllAssetsLoto_ZeroUps_ZeroCrews_RecoversViaLocalGen001AndOemContractorService()
    {
        // Scenario A: Healthy fueled GEN-001 in LOTO, UPS 0%, AUX-403 DE_ENERGIZED, 0 plant crews.
        await using var orchA = CreateNevadaDarkBlackoutScenario(
            dieselFuelPct: 80.0,
            dieselStarterBattV: 26.4,
            dieselLocked: false,
            minutesPerTick: 1);
        Assert.DoesNotContain(orchA.CurrentState.WorkEmergency.CrewRoster ?? [], c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);

        // 1. Feeder breaker close remains blocked (LOTO-203 while locked, then AUX-403 once unlocked at 0 V dead-bus).
        orchA.EnqueueCommand(new CommandEnvelope(
            "blk-fdr1-loto", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-001",
            CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        var rFdrLoto = await orchA.StepTickAsync();
        Assert.Contains(rFdrLoto.EmittedEvents, e => e.AlarmCode == "LOTO-203" && e.TargetEntityId == "FDR-001");
        orchA.EnqueueCommand(new CommandEnvelope(
            "rm-loto-fdr1", orchA.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-001",
            CommandType.REMOVE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        await orchA.StepTickAsync();
        await orchA.StepTickAsync();
        await orchA.StepTickAsync();
        orchA.EnqueueCommand(new CommandEnvelope(
            "blk-fdr1", orchA.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "FDR-001",
            CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        var rFdr = await orchA.StepTickAsync();
        Assert.Contains(rFdr.EmittedEvents, e => e.AlarmCode == "AUX-208" && e.TargetEntityId == "FDR-001");
        Assert.False(orchA.CurrentState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "FDR-001").BreakerClosed);

        // 2. Virtual SCADA LOTO removal on GEN-001 succeeds at 0 V control power (3-tick verification).
        orchA.EnqueueCommand(new CommandEnvelope(
            "rm-loto-gen", orchA.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.REMOVE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        await orchA.StepTickAsync();
        await orchA.StepTickAsync();
        var rRmLoto = await orchA.StepTickAsync();
        Assert.Contains(rRmLoto.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "ELECTRICAL_LOTO_REMOVED" && e.TargetEntityId == "GEN-001");
        var genA = orchA.CurrentState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "GEN-001");
        Assert.False(genA.LotoLocked);
        Assert.False(genA.BreakerClosed);

        // 3. BL-133: Warm up GEN-001 with breaker OPEN via Start / Run until GEN-001-OUT-V reaches 480 V AC, then close GEN-001!
        var startEvents = new List<EventEnvelope>();
        orchA.EnqueueCommand(new CommandEnvelope(
            "start-run-gen", orchA.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.SET_AUX_UNIT_MODE, new Dictionary<string, string> { ["mode"] = "START_RUN" }));
        for (int i = 0; i < 4; i++)
        {
            var r = await orchA.StepTickAsync();
            startEvents.AddRange(r.EmittedEvents);
        }
        Assert.Equal(480.0, orchA.CurrentState.PlantBessGrid.DieselOutputVoltageV, 1);

        orchA.EnqueueCommand(new CommandEnvelope(
            "close-gen", orchA.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        var rCloseGen = await orchA.StepTickAsync();
        startEvents.AddRange(rCloseGen.EmittedEvents);
        Assert.Contains(rCloseGen.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "ELECTRICAL_ASSET_RESTORED" && e.TargetEntityId == "GEN-001");
        Assert.True(orchA.CurrentState.PlantBessGrid.ElectricalAssets!.Single(a => a.AssetId == "GEN-001").BreakerClosed);

        // 4. Confirm Station Aux Bus energized via BACKUP_DIESEL_GENERATOR (AUX-102), recharging UPS.
        orchA.EnqueueCommand(new CommandEnvelope(
            "start-gen", orchA.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.SET_AUX_BLACK_START_SOURCE, new Dictionary<string, string> { ["source"] = nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) }));
        for (int i = 0; i < 4; i++)
        {
            var r = await orchA.StepTickAsync();
            startEvents.AddRange(r.EmittedEvents);
        }
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, orchA.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.Contains(startEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "STATION_AUX_RESTORED");
        Assert.True(orchA.CurrentState.PlantBessGrid.UpsChargePct > 0.0);

        // Scenario B: 0 plant crews, 0% UPS, 0% fuel, depleted 24 V battery (19.5 V) + start lockout active.
        await using var orchB = CreateNevadaDarkBlackoutScenario(
            dieselFuelPct: 0.0,
            dieselStarterBattV: 19.5,
            dieselLocked: true,
            minutesPerTick: 60);
        Assert.DoesNotContain(orchB.CurrentState.WorkEmergency.CrewRoster ?? [], c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);

        // Remove GEN-001 LOTO at 0 V (breaker closes automatically after OEM service + refuel or manually once 480 V).
        orchB.EnqueueCommand(new CommandEnvelope(
            "rm-loto-b", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
            CommandType.REMOVE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        await orchB.StepTickAsync();

        // Dispatch External Contractor Bulk Fuel Delivery and OEM Diesel Field Service / Jump-Start (0 plant crews).
        orchB.EnqueueCommand(new CommandEnvelope(
            "wo-fuel-b", orchB.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GEN-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "ec-diesel-fuel-delivery",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        orchB.EnqueueCommand(new CommandEnvelope(
            "wo-oem-svc-b", orchB.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GEN-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "ec-diesel-gen-service",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        var eventsB = new List<EventEnvelope>();
        bool startedAfterService = false;
        for (int i = 0; i < 22; i++)
        {
            var r = await orchB.StepTickAsync();
            eventsB.AddRange(r.EmittedEvents);
            var p = orchB.CurrentState.PlantBessGrid;
            if (!startedAfterService && p.DieselFuelReservePct >= 99.0 && !p.DieselFailedToStartLocked && p.DieselStarterBatteryVoltageV >= 25.0)
            {
                startedAfterService = true;
                orchB.EnqueueCommand(new CommandEnvelope(
                    "start-gen-b", orchB.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
                    CommandType.SET_AUX_UNIT_MODE, new Dictionary<string, string> { ["mode"] = "START_RUN" }));
            }
            if (p.DieselOutputVoltageV >= 400.0 && !p.ElectricalAssets!.Single(a => a.AssetId == "GEN-001").BreakerClosed)
            {
                orchB.EnqueueCommand(new CommandEnvelope(
                    "close-gen-b", orchB.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "GEN-001",
                    CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
            }
            if (p.ElectricalAssets!.Single(a => a.AssetId == "GEN-001").BreakerClosed && p.AuxBusSource == AuxBusSource.DE_ENERGIZED)
            {
                orchB.EnqueueCommand(new CommandEnvelope(
                    "aux-gen-b", orchB.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
                    CommandType.SET_AUX_BLACK_START_SOURCE, new Dictionary<string, string> { ["source"] = nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) }));
            }
            if (p.AuxBusSource == AuxBusSource.BACKUP_DIESEL_GENERATOR
                && p.DieselFuelReservePct >= 99.0
                && !p.DieselFailedToStartLocked)
            {
                break;
            }
        }

        Assert.Contains(eventsB, e => e.AlarmCode == "AUX-108");
        Assert.Contains(eventsB, e => e.AlarmCode == "AUX-106");
        Assert.Contains(eventsB, e => e.Channel == EventChannel.NOTICE && e.EventType == "STATION_AUX_RESTORED");
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, orchB.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.True(orchB.CurrentState.PlantBessGrid.DieselFuelReservePct >= 99.0);
        Assert.False(orchB.CurrentState.PlantBessGrid.DieselFailedToStartLocked);
        Assert.True(orchB.CurrentState.PlantBessGrid.DieselStarterBatteryVoltageV >= DispatchPricingPolicy.DieselStarterBatteryNominalV - 0.1);
    }
}
