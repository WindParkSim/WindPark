using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class BackupDieselGeneratorTests
{
    [Fact]
    public void AllMaps_HaveUniqueStartingDieselFuelLevels_IncludingCalifornia25AndTexas82()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var mapIds = new[]
        {
            "california-coastal-basin",
            "texas-high-plains",
            "nebraska-great-plains",
            "virginia-atlantic-offshore",
            "colorado-front-range",
            "michigan-upper-peninsula",
            "nevada-mojave-desert",
            "utah-redrock-canyon"
        };

        var seenFuelLevels = new Dictionary<double, string>();
        foreach (string id in mapIds)
        {
            var bundle = MapPresetLoader.LoadMap(dataDir, id);
            var world = MapPresetLoader.CreateInitialWorld(bundle);
            double fuel = world.PlantBessGrid.DieselFuelReservePct;
            if (!world.PlantBessGrid.IsDieselBuilt)
            {
                Assert.Equal(0.0, fuel);
                continue;
            }
            Assert.InRange(fuel, 1.0, 100.0);
            Assert.False(seenFuelLevels.ContainsKey(fuel), $"Map '{id}' duplicates starting diesel fuel {fuel}% with '{seenFuelLevels.GetValueOrDefault(fuel)}'.");
            seenFuelLevels[fuel] = id;

            if (id == "california-coastal-basin") Assert.Equal(25.0, fuel);
            if (id == "texas-high-plains") Assert.Equal(82.0, fuel);
        }

        // Dynamic bulk fuel pricing scales proportionally by gallons needed (California 7,500 gal vs Texas 1,800 gal)
        var (caGal, caCost) = DispatchPricingPolicy.ComputeDieselRefuelPricing(25.0);
        var (txGal, txCost) = DispatchPricingPolicy.ComputeDieselRefuelPricing(82.0);
        Assert.Equal(7500.0, caGal);
        Assert.Equal(1800.0, txGal);
        Assert.True(caCost > txCost * 3.0, $"Expected California refill (${caCost:N0}) >> Texas refill (${txCost:N0}).");
    }

    [Fact]
    public async Task FiveSingleValueDieselSensors_ReportLiveTelemetry_AndFuelLastsAtLeast14Days()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                DieselFuelReservePct = 100.0,
                DieselHoursSinceLastService = 0.0,
                DieselLastTestDay = 1,
                DieselStarterBatteryVoltageV = DispatchPricingPolicy.DieselStarterBatteryNominalV,
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR
            },
            DomainInternal = world.SafeDomainInternal with
            {
                PlantBessGrid = PlantBessGridInternalState.Default
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];

        // Simulate 14 full days (336 hours) at 60 min/tick
        await using var orch = new SimulationOrchestrator(71001UL, 60, world, engines, enforceWallClockWatchdog: false);
        TickExecutionReport? lastRep = null;
        for (int h = 0; h < 336; h++)
        {
            lastRep = await orch.StepTickAsync();
        }

        var plant = orch.CurrentState.PlantBessGrid;
        var plantInternal = orch.CurrentState.SafeDomainInternal.SafePlantBessGrid;
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, plant.AuxBusSource);
        Assert.True(plant.DieselFuelReservePct > 5.0, $"Expected > 5% fuel left after 14 full days (got {plant.DieselFuelReservePct:F2}%).");
        Assert.True(plant.DieselHoursSinceLastService >= 335.9);
        Assert.True(plantInternal.DieselHealthPct < 60.0 && plantInternal.DieselHealthPct > 45.0);

        var snap = ScadaSnapshotProjector.Project(lastRep!.WorldState, lastRep.EmittedEvents, lastRep.SupervisionRecords);
        var sensors = ScadaSensorStatusBuilder.BuildAllSensors(snap)
            .Where(s => s.ComponentKey == "diesel-gen" && s.HostEntityId == "GEN-001")
            .ToDictionary(s => s.SensorId, StringComparer.OrdinalIgnoreCase);

        Assert.True(sensors.ContainsKey("GEN-001-AUX-DSL"));
        Assert.True(sensors.ContainsKey("GEN-001-DSL-TEMP"));
        Assert.True(sensors.ContainsKey("GEN-001-DSL-OILP"));
        Assert.True(sensors.ContainsKey("GEN-001-DSL-RUN"));
        Assert.True(sensors.ContainsKey("GEN-001-DSL-HRS"));

        Assert.Equal(1.0, sensors["GEN-001-DSL-RUN"].CurrentNumericValue);
        Assert.True(sensors["GEN-001-DSL-TEMP"].CurrentNumericValue > 70.0);
        Assert.True(sensors["GEN-001-DSL-OILP"].CurrentNumericValue > 2.0);
        Assert.True(sensors["GEN-001-DSL-HRS"].CurrentNumericValue >= 340.0);
        Assert.All(
            new[] { "GEN-001-AUX-DSL", "GEN-001-DSL-TEMP", "GEN-001-DSL-OILP", "GEN-001-DSL-RUN", "GEN-001-DSL-HRS" },
            sid => Assert.Equal("GEN-001-RTU-AUX", sensors[sid].ControllerModuleId));
    }

    [Fact]
    public async Task DieselWorkOrders_InspectTestRefuelAndService_WorkAndRecoverDeEnergizedBlackout()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        // Start in utility blackout on nearly empty diesel tank (with serviced GEN-001) so it depletes into immediate DE_ENERGIZED lockout!
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                DieselFuelReservePct = 0.20,
                DieselHoursSinceLastService = 0.0,
                DieselLastTestDay = 1,
                DieselStarterBatteryVoltageV = DispatchPricingPolicy.DieselStarterBatteryNominalV,
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR
            },
            DomainInternal = world.SafeDomainInternal with
            {
                PlantBessGrid = PlantBessGridInternalState.Default
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];

        await using var orch = new SimulationOrchestrator(71002UL, 60, world, engines, enforceWallClockWatchdog: false);

        // 1. Step 1 hour -> diesel depletes to 0% -> immediate DE_ENERGIZED lockout (no UPS buffer) + AUX-403!
        var rDeplete = await orch.StepTickAsync();
        Assert.Equal(0.0, orch.CurrentState.PlantBessGrid.DieselFuelReservePct);
        Assert.Equal(AuxBusSource.DE_ENERGIZED, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.Contains(rDeplete.EmittedEvents, e => e.AlarmCode == "AUX-401");
        Assert.Contains(rDeplete.EmittedEvents, e => e.AlarmCode == "AUX-403");

        // 2. While DE_ENERGIZED, remote SCADA turbine & BESS commands are blocked (AUX-403)
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-blocked-bess", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE, new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.CHARGE_ARBITRAGE) }));
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-blocked-tur", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.SET_TURBINE_DERATE_CAP, new Dictionary<string, string> { ["derateCapPct"] = "70" }));
        var rBlocked = await orch.StepTickAsync();
        Assert.Contains(rBlocked.EmittedEvents, e => e.AlarmCode == "AUX-208" && e.SourceEngine == EngineId.PLANT_BESS_GRID);
        Assert.Contains(rBlocked.EmittedEvents, e => e.AlarmCode == "AUX-208" && e.SourceEngine == EngineId.TURBINE_SUBSYSTEMS);
        Assert.NotEqual(BessPcsMode.CHARGE_ARBITRAGE, orch.CurrentState.PlantBessGrid.BessPcsMode);

        // 3. Dispatch Bulk Diesel Fuel Delivery while DE_ENERGIZED -> completes, refills tank to 100%, and auto-restores Aux Bus!
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-refuel", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GEN-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "ec-diesel-fuel-delivery",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        bool sawRefuel = false;
        bool sawRestored = false;
        for (int i = 0; i < 8; i++)
        {
            var r = await orch.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.AlarmCode == "AUX-108")) sawRefuel = true;
            if (r.EmittedEvents.Any(e => e.Channel == EventChannel.NOTICE && e.EventType == "STATION_AUX_RESTORED")) sawRestored = true;
            if (sawRefuel && sawRestored) break;
        }
        Assert.True(sawRefuel, "Expected AUX-108 bulk diesel delivery confirmation.");
        Assert.True(sawRestored, "Expected AUX-102 station auxiliary power restoration after refueling.");
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.True(orch.CurrentState.PlantBessGrid.DieselFuelReservePct > 98.0);

        // 4. Restore utility grid, then run Inspection (AUX-105) & Load Test (AUX-107 burns fuel + updates test timestamp)
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-grid-ok", orch.CurrentState.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            new Dictionary<string, string> { ["action"] = "RESTORE_GRID" }));
        await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-dsl-insp", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GEN-001",
            CommandType.BOOK_INSPECTION_SERVICE,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-diesel-gen-inspect",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        EventEnvelope? inspReport = null;
        for (int i = 0; i < 8; i++)
        {
            var r = await orch.StepTickAsync();
            inspReport ??= r.EmittedEvents.FirstOrDefault(e => e.AlarmCode == "AUX-105");
            if (inspReport is not null) break;
        }
        Assert.NotNull(inspReport);
        string inspSummary = WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(inspReport!);
        Assert.Contains("Health", inspSummary);
        Assert.Contains("Service", inspSummary);
        Assert.Contains("Last Test", inspSummary);

        double fuelBeforeTest = orch.CurrentState.PlantBessGrid.DieselFuelReservePct;
        double hoursBeforeTest = orch.CurrentState.PlantBessGrid.DieselTotalRuntimeHours;
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-dsl-test", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GEN-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-diesel-gen-test",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        EventEnvelope? testEvent = null;
        for (int i = 0; i < 8; i++)
        {
            var r = await orch.StepTickAsync();
            testEvent ??= r.EmittedEvents.FirstOrDefault(e => e.AlarmCode == "AUX-107");
            if (testEvent is not null) break;
        }
        Assert.NotNull(testEvent);
        Assert.True(orch.CurrentState.PlantBessGrid.DieselFuelReservePct < fuelBeforeTest, "Expected diesel load test to consume fuel.");
        Assert.True(orch.CurrentState.PlantBessGrid.DieselTotalRuntimeHours >= hoursBeforeTest + 0.99);
    }

    [Fact]
    public async Task UntestedOver90Days_Has30PctFailToStartRisk_AndServiceClearsLockout()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");

        int failures = 0;
        const int trials = 60;
        ulong? failingSeed = null;

        for (ulong s = 1; s <= trials; s++)
        {
            var world = MapPresetLoader.CreateInitialWorld(bundle);
            world = world with
            {
                WeatherSite = world.WeatherSite with { DayNumber = 95 },
                PlantBessGrid = world.PlantBessGrid with
                {
                    DieselFuelReservePct = 80.0,
                    DieselLastTestDay = 1,
                    UtilityBlackoutActive = true,
                    AuxBusSource = AuxBusSource.UPS_BATTERY
                }
            };
            ISimulationEngine[] engines =
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ];
            await using var orch = new SimulationOrchestrator(88000UL + s, 5, world, engines, enforceWallClockWatchdog: false);
            orch.EnqueueCommand(new CommandEnvelope(
                "cmd-try-start", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
                CommandType.SET_AUX_BLACK_START_SOURCE,
                new Dictionary<string, string> { ["source"] = nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) }));
            await orch.StepTickAsync();

            if (orch.CurrentState.PlantBessGrid.DieselFailedToStartLocked)
            {
                failures++;
                failingSeed ??= 88000UL + s;
                Assert.Equal(AuxBusSource.DE_ENERGIZED, orch.CurrentState.PlantBessGrid.AuxBusSource);
            }
        }

        // Expect roughly 30% of 60 trials (~18 failures; wide deterministic sanity range 8..32)
        Assert.InRange(failures, 8, 32);
        Assert.NotNull(failingSeed);

        // Verify Diesel Service work order clears the failed-to-start lockout and brings generator back online!
        var recoveryWorld = MapPresetLoader.CreateInitialWorld(bundle);
        recoveryWorld = recoveryWorld with
        {
            WeatherSite = recoveryWorld.WeatherSite with { DayNumber = 95 },
            PlantBessGrid = recoveryWorld.PlantBessGrid with
            {
                DieselFuelReservePct = 80.0,
                DieselHoursSinceLastService = 720.0,
                DieselFailedToStartLocked = true,
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.DE_ENERGIZED
            },
            DomainInternal = recoveryWorld.SafeDomainInternal with
            {
                PlantBessGrid = recoveryWorld.SafeDomainInternal.SafePlantBessGrid with { DieselHealthPct = 0.0 }
            }
        };
        ISimulationEngine[] recoveryEngines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];
        await using var recOrch = new SimulationOrchestrator(failingSeed!.Value, 60, recoveryWorld, recoveryEngines, enforceWallClockWatchdog: false);
        recOrch.EnqueueCommand(new CommandEnvelope(
            "cmd-dsl-svc", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GEN-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-diesel-gen-service",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        bool sawServiced = false;
        for (int i = 0; i < 8; i++)
        {
            var r = await recOrch.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.AlarmCode == "AUX-106")) sawServiced = true;
            if (sawServiced) break;
        }

        Assert.True(sawServiced, "Expected AUX-106 diesel service completion event.");
        Assert.False(recOrch.CurrentState.PlantBessGrid.DieselFailedToStartLocked);
        Assert.True(recOrch.CurrentState.SafeDomainInternal.SafePlantBessGrid.DieselHealthPct >= 99.5);
        Assert.True(recOrch.CurrentState.PlantBessGrid.DieselHoursSinceLastService <= 1.0);
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, recOrch.CurrentState.PlantBessGrid.AuxBusSource);
    }
}
