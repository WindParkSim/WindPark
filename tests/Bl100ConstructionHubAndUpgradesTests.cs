using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-100 deterministic headless tests covering the 52-item data-driven UpgradeCatalog,
/// parallel Plant/Infrastructure/HQ upgrades, SUB-001-POI-DLR 4-tier OT sensor registration
/// and COMMS_LOSS cascading, batch turbine retrofits (max 1 active retrofit per turbine),
/// Chaos Visibility Firewall compliance, and legacy SaveGameMigrator safety.
/// </summary>
public sealed class Bl100ConstructionHubAndUpgradesTests
{
    [Fact]
    public void UpgradeCatalog_LoadsAllItems_WithUniqueIdsAndOnshoreOffshoreParity()
    {
        var items = UpgradeCatalog.All;
        Assert.True(items.Count >= 64, $"Expected >= 64 UpgradeCatalog items, got {items.Count}.");
        Assert.Equal(items.Count, items.Select(static i => i.Id).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.Equal(items.Count, items.Select(static i => i.Code).Distinct(StringComparer.OrdinalIgnoreCase).Count());
        Assert.NotNull(UpgradeCatalog.Find("BAY_CREW_REC_WELLNESS"));
        Assert.NotNull(UpgradeCatalog.Find("BAY_TECH_TRAINING_CENTER"));

        // Verify all 15 turbine retrofits exist in both UpgradeCatalog and TurbineRetrofitCatalog.
        var catalogRetrofits = items.Where(static i => i.ScopeKind == UpgradeScopeKind.TURBINE_RETROFIT).ToList();
        Assert.Equal(15, catalogRetrofits.Count);
        Assert.Equal(15, TurbineRetrofitCatalog.All.Count);
        foreach (var r in catalogRetrofits)
        {
            Assert.NotNull(TurbineRetrofitCatalog.Find(r.Id));
        }

        // Verify offshore vs. onshore adaptive labels and applicability.
        var fencing = UpgradeCatalog.Find("SITE_REINFORCED_FENCING")!;
        Assert.True(fencing.IsApplicableToMap(SiteAccessMode.ONSHORE));
        Assert.True(fencing.IsApplicableToMap(SiteAccessMode.OFFSHORE));
        Assert.NotEqual(fencing.GetDisplayName(SiteAccessMode.ONSHORE), fencing.GetDisplayName(SiteAccessMode.OFFSHORE));

        var roadUpg = UpgradeCatalog.Find("SITE_ROAD_STABILIZATION")!;
        Assert.True(roadUpg.IsApplicableToMap(SiteAccessMode.ONSHORE));
        Assert.False(roadUpg.IsApplicableToMap(SiteAccessMode.OFFSHORE));

        // Verify strictly observable player-facing copy (zero hidden Chaos / sentiment leaks).
        string[] forbidden = ["chaosInternal", "trueRootCause", "pacingBudget", "sentiment", "community", "public image"];
        foreach (var item in items)
        {
            string combined = $"{item.Name} {item.OffshoreName} {item.Effect} {string.Join(' ', item.Perks)}";
            foreach (string token in forbidden)
            {
                Assert.DoesNotContain(token, combined, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public async Task PlantUpgrade_ParallelExecution_LotoGating_CommissioningAndPoiDlrSensorCascade()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var texas = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(texas, initialWindSpeedMps: 8.5);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                CashBalanceUsd = 20_000_000.0,
                SubstationTier = 2
            }
        };

        await using var orch = new SimulationOrchestrator(
            810001UL, 60, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: texas.Map),
                new TurbineSubsystemsEngine(turbineModels: texas.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: texas.Map, turbineModels: texas.TurbineModels),
                new PlantBessGridEngine(
                    economyProfile: texas.Map.EconomyProfile,
                    marketProfile: texas.Map.SafeMarketProfile,
                    mapMaxPads: texas.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        double baselineMaxExportMw = world.PlantBessGrid.MaxExportMw;

        // Order three parallel projects: SUB_TX_ONAF_COOLING (requires SUB_LOTO), INF_TX_LINE_UPRATE (POI uprate + DLR sensor), and HQ_CMO_OFFICE (no LOTO).
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-sub-onaf", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SUB-001",
            CommandType.ORDER_PLANT_UPGRADE, new Dictionary<string, string> { ["upgradeId"] = "SUB_TX_ONAF_COOLING" }));
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-tx-uprate", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "SUB-001",
            CommandType.ORDER_PLANT_UPGRADE, new Dictionary<string, string> { ["upgradeId"] = "INF_TX_LINE_UPRATE" }));
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-hq-cmo", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "ADM-001",
            CommandType.ORDER_PLANT_UPGRADE, new Dictionary<string, string> { ["upgradeId"] = "HQ_CMO_OFFICE" }));

        var r1 = await orch.StepTickAsync();
        Assert.Equal(3, r1.WorldState.WorkEmergency.SafeActivePlantUpgrades.Count);
        var onafProj = r1.WorldState.WorkEmergency.SafeActivePlantUpgrades.Single(p => p.UpgradeId == "SUB_TX_ONAF_COOLING");
        var hqProj = r1.WorldState.WorkEmergency.SafeActivePlantUpgrades.Single(p => p.UpgradeId == "HQ_CMO_OFFICE");

        // SUB_TX_ONAF_COOLING must be held on SUB-001 Breaker Open + LOTO while HQ_CMO_OFFICE advances without LOTO.
        Assert.NotNull(onafProj.GateBlockedReason);
        Assert.Null(hqProj.GateBlockedReason);

        // Open SUB-001 breaker and engage Electrical LOTO so SUB_TX_ONAF_COOLING proceeds cleanly.
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-sub-iso", r1.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        var rIso = await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-sub-loto", rIso.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));

        // Advance enough simulated hours (144 ticks * 60 min = 6 days) to commission all 3 parallel upgrades.
        var latest = rIso;
        for (int i = 0; i < 144; i++)
        {
            latest = await orch.StepTickAsync();
        }

        // Remove SUB-001 LOTO and re-close breaker so MaxExportMw reflects energized +15% POI export ceiling.
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-sub-unloto", latest.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.REMOVE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        latest = await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-sub-restore", latest.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.RESTORE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        latest = await orch.StepTickAsync();
        latest = await orch.StepTickAsync();

        var plant = latest.WorldState.PlantBessGrid;
        Assert.True(plant.HasPlantUpgrade("SUB_TX_ONAF_COOLING"));
        Assert.True(plant.HasPlantUpgrade("INF_TX_LINE_UPRATE"));
        Assert.True(plant.HasPlantUpgrade("HQ_CMO_OFFICE"));
        Assert.Empty(latest.WorldState.WorkEmergency.SafeActivePlantUpgrades);

        // Observable physics: +15% POI export ceiling and Tier-4 OT sensor SUB-001-POI-DLR registered under SUB-001-IED-POI.
        Assert.True(plant.MaxExportMw > baselineMaxExportMw * 1.10,
            $"Expected INF_TX_LINE_UPRATE to lift MaxExportMw above {baselineMaxExportMw * 1.10:F2}, got {plant.MaxExportMw:F2}.");

        var dlrSensor = (plant.SensorHealth ?? Array.Empty<SensorHealthRecord>())
            .SingleOrDefault(s => string.Equals(s.SensorId, "SUB-001-POI-DLR", StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(dlrSensor);
        Assert.Equal("SUB-001-IED-POI", dlrSensor!.ControllerModuleId);

        // Verify 1:1 OEM alert exists for SUB-001-POI-DLR and snapshot projection reflects COMMS_LOSS cascade when SUB-001-IED-POI faults.
        var dlrAlerts = SensorOemAlertCatalog.GetPredefinedAlertsForSensor(dlrSensor.SensorId);
        Assert.Single(dlrAlerts, a => a.AlarmCode == "GRID-215");

        var normalSnap = ScadaSnapshotProjector.Project(latest.WorldState, Array.Empty<EventEnvelope>(), latest.SupervisionRecords);
        var normalSensors = ScadaSensorStatusBuilder.BuildAllSensors(normalSnap);
        var projectedDlr = normalSensors.SingleOrDefault(s => s.SensorId == "SUB-001-POI-DLR");
        Assert.NotNull(projectedDlr);
        Assert.Equal("SUB-001-IED-POI", projectedDlr!.ControllerModuleId);

        // Fault parent Tier-3 controller SUB-001-IED-POI -> child sensor SUB-001-POI-DLR MUST cascade to COMMS_LOSS!
        var faultedHealth = normalSnap.SystemHealth
            .Select(m => string.Equals(m.ModuleId, "SUB-001-IED-POI", StringComparison.OrdinalIgnoreCase)
                ? m with { HealthState = SupervisionHealthState.COMMS_LOSS }
                : m)
            .ToList();
        var faultedSnap = normalSnap with { SystemHealth = faultedHealth };
        var faultedDlr = ScadaSensorStatusBuilder.BuildAllSensors(faultedSnap).Single(s => s.SensorId == "SUB-001-POI-DLR");
        Assert.Equal(ScadaSensorHealthLevel.COMMS_LOSS, faultedDlr.HealthLevel);
    }

    [Fact]
    public async Task BatchTurbineRetrofit_SpawnsMasterAndChildren_EnforcesOneActivePerTurbine_AndActivatesNewRetrofits()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var texas = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(texas, initialWindSpeedMps: 8.5);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with { CashBalanceUsd = 10_000_000.0, SubstationTier = 2 }
        };

        await using var orch = new SimulationOrchestrator(
            810002UL, 60, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: texas.Map),
                new TurbineSubsystemsEngine(turbineModels: texas.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: texas.Map, turbineModels: texas.TurbineModels),
                new PlantBessGridEngine(
                    economyProfile: texas.Map.EconomyProfile,
                    marketProfile: texas.Map.SafeMarketProfile,
                    mapMaxPads: texas.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        // Order AERO_VORTEX_GEN across TUR-001 and TUR-002 in a single batch command.
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-batch-vg", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.ORDER_TURBINE_RETROFIT,
            new Dictionary<string, string>
            {
                ["retrofitId"] = "AERO_VORTEX_GEN",
                ["targetUnitIds"] = "TUR-001,TUR-002"
            }));

        var r1 = await orch.StepTickAsync();
        var retrofitWos = r1.WorldState.WorkEmergency.WorkOrders!
            .Where(w => string.Equals(w.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase))
            .ToList();
        var master = Assert.Single(retrofitWos, w => w.IsMasterWorkOrder);
        var children = retrofitWos.Where(w => !w.IsMasterWorkOrder && w.ParentWorkOrderId == master.WorkOrderId).ToList();
        Assert.Equal(2, children.Count);
        Assert.Contains(children, c => c.TargetEntityId == "TUR-001");
        Assert.Contains(children, c => c.TargetEntityId == "TUR-002");

        // Attempt a second concurrent retrofit on busy TUR-001 -> must be rejected (max 1 active retrofit/turbine)!
        int countBefore = retrofitWos.Count;
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-dup-rtr", r1.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.ORDER_TURBINE_RETROFIT,
            new Dictionary<string, string> { ["retrofitId"] = "LIGHTNING_BRUSH_KIT" }));
        var r2 = await orch.StepTickAsync();
        int countAfter = r2.WorldState.WorkEmergency.WorkOrders!
            .Count(w => string.Equals(w.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(countBefore, countAfter);

        // Park TUR-001 and TUR-002 first, step until PARKED_BRAKED, then engage LOTO so their child WOs complete cleanly.
        foreach (string tid in new[] { "TUR-001", "TUR-002" })
        {
            orch.EnqueueCommand(new CommandEnvelope($"park-{tid}", r2.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        }
        var rParked = r2;
        for (int p = 0; p < 10; p++)
        {
            rParked = await orch.StepTickAsync();
            if (rParked.WorldState.TurbineFleet.Turbines
                .Where(t => t.TurbineId is "TUR-001" or "TUR-002")
                .All(t => t.ParkedByOperator && t.TransitionPhase == TurbineTransitionPhase.NONE))
            {
                break;
            }
        }
        foreach (string tid in new[] { "TUR-001", "TUR-002" })
        {
            orch.EnqueueCommand(new CommandEnvelope($"loto-{tid}", rParked.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, tid, CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        }

        var latest = rParked;
        for (int i = 0; i < 40; i++)
        {
            latest = await orch.StepTickAsync();
        }

        var t1 = latest.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        var t2 = latest.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-002");
        string diag = string.Join(" | ", latest.WorldState.WorkEmergency.WorkOrders!
            .Where(w => string.Equals(w.TemplateId, "ec-turbine-oem-retrofit", StringComparison.OrdinalIgnoreCase))
            .Select(w => $"{w.WorkOrderId}:{w.Status}:rem={w.RemainingWorkTicks}:crew={w.AssignedCrewId}:reason={w.StatusReasonCode}"));
        Assert.True(t1.HasRetrofit("AERO_VORTEX_GEN"), $"TUR-001 state={t1.OperationalState}, loto={t1.LotoLocked}, rpm={t1.SafeTelemetry.RotorRpm}, wos=[{diag}]");
        Assert.True(t2.HasRetrofit("AERO_VORTEX_GEN"), $"TUR-002 state={t2.OperationalState}, loto={t2.LotoLocked}, rpm={t2.SafeTelemetry.RotorRpm}, wos=[{diag}]");
        var finishedMaster = latest.WorldState.WorkEmergency.WorkOrders!.Single(w => w.WorkOrderId == master.WorkOrderId);
        Assert.Equal(WorkOrderStatus.COMPLETED, finishedMaster.Status);
    }

    [Fact]
    public void SaveGameMigrator_NormalizesLegacyNullUpgradeCollections()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var texas = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(texas, initialWindSpeedMps: 7.5);

        var legacyWorld = world with
        {
            PlantBessGrid = world.PlantBessGrid with { InstalledPlantUpgrades = null },
            WorkEmergency = world.WorkEmergency with { ActivePlantUpgrades = null }
        };

        var doc = new SaveGameDocument(
            SchemaVersion: "0.4.0",
            SaveId: "slot-legacy-bl100",
            MapId: texas.Map.MapId,
            SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
            MasterSeed: 12345UL,
            CurrentTick: 10,
            State: legacyWorld,
            HistorianSummary: new SaveHistorianSummary(60, 0),
            MapTitle: texas.Map.DisplayName,
            SimulatedMinutesPerTick: 1,
            SessionBuffers: SaveGameMigrator.CreateEmptySessionBuffers());

        var migrated = SaveGameMigrator.MigrateToCurrent(doc);
        Assert.NotNull(migrated.State.PlantBessGrid.InstalledPlantUpgrades);
        Assert.Empty(migrated.State.PlantBessGrid.InstalledPlantUpgrades!);
        Assert.NotNull(migrated.State.WorkEmergency.ActivePlantUpgrades);
        Assert.Empty(migrated.State.WorkEmergency.ActivePlantUpgrades!);
    }
}
