using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class Wave2BessBlackStartTests
{
    [Fact]
    public async Task BessEmsAutoArbitrage_ChargesBelowThresholdAndDischargesAboveThresholdWithReserveFloor()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        // Start at midday low-demand hour (13:00 -> lower price) with 55% SoC
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.0);
        world = world with { WeatherSite = world.WeatherSite with { MinuteOfDay = 780 } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
        ];

        await using var orch = new SimulationOrchestrator(50101UL, 10, world, engines, enforceWallClockWatchdog: false);

        // Enable unified Auto mode and EMS Arbitrage rules with wide charge threshold so current spot price triggers charging.
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-mode-auto", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE,
            new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.AUTO_PLANT_BALANCE) }));
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-ems-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_EMS_RULES,
            new Dictionary<string, string>
            {
                ["autoArbitrageEnabled"] = "true",
                ["chargeBelowUsdPerMwh"] = "95",
                ["dischargeAboveUsdPerMwh"] = "120",
                ["reserveSocFloorPct"] = "25"
            }));

        double startSoc = world.PlantBessGrid.BessSocPct;
        for (int i = 0; i < 6; i++)
        {
            await orch.StepTickAsync();
        }

        Assert.Equal(BessPcsMode.AUTO_PLANT_BALANCE, orch.CurrentState.PlantBessGrid.BessPcsMode);
        Assert.Equal(BessAutoBalanceSubState.CHARGING, orch.CurrentState.PlantBessGrid.AutoBalanceSubState);
        Assert.True(orch.CurrentState.PlantBessGrid.BessSocPct > startSoc, "Expected EMS Auto-Arbitrage to charge BESS below threshold");

        // Now lower discharge threshold below current spot price -> switches automatically to discharging!
        double chargedSoc = orch.CurrentState.PlantBessGrid.BessSocPct;
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-ems-2", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_EMS_RULES,
            new Dictionary<string, string>
            {
                ["autoArbitrageEnabled"] = "true",
                ["chargeBelowUsdPerMwh"] = "10",
                ["dischargeAboveUsdPerMwh"] = "20",
                ["reserveSocFloorPct"] = "25"
            }));

        for (int i = 0; i < 6; i++)
        {
            await orch.StepTickAsync();
        }

        Assert.Equal(BessPcsMode.AUTO_PLANT_BALANCE, orch.CurrentState.PlantBessGrid.BessPcsMode);
        Assert.Equal(BessAutoBalanceSubState.DISCHARGING, orch.CurrentState.PlantBessGrid.AutoBalanceSubState);
        Assert.True(orch.CurrentState.PlantBessGrid.BessSocPct < chargedSoc, "Expected EMS Auto-Arbitrage to discharge BESS above threshold");
    }

    [Fact]
    public async Task BessHvacFault_EscalatesToThermalLockout_OffGas_AndContainerFire()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "utah-redrock-canyon");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        // Set serviced GEN-001 preconditions so this black-start transfer test verifies aux bus sequencing rather than CA neglect.
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                DieselHoursSinceLastService = 0.0,
                DieselLastTestDay = 1,
                DieselStarterBatteryVoltageV = DispatchPricingPolicy.DieselStarterBatteryNominalV
            },
            DomainInternal = world.SafeDomainInternal with
            {
                PlantBessGrid = PlantBessGridInternalState.Default
            }
        };
        double initialSoh = world.PlantBessGrid.BessSohPct;

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
        ];

        await using var orch = new SimulationOrchestrator(50102UL, 5, world, engines, enforceWallClockWatchdog: false);

        // Actively cycle BESS while ignoring the HVAC chiller fault to exercise full Phase 1 -> 2 -> 3 thermal runaway escalation
        // (whereas setting PCS to IDLE in Phase 1 stabilizes safely per Issue #53).
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-bess-cycle", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.SET_BESS_PCS_MODE,
            new Dictionary<string, string> { ["mode"] = nameof(BessPcsMode.CHARGE_ARBITRAGE) }));
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-hvac-fault", 0, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            new Dictionary<string, string> { ["action"] = "TOGGLE_BESS_HVAC_FAULT" }));

        var allAlarms = new List<string>();
        for (int i = 0; i < 40; i++)
        {
            var r = await orch.StepTickAsync();
            allAlarms.AddRange(r.EmittedEvents.Where(e => e.AlarmCode is not null).Select(e => e.AlarmCode!));
        }

        var plant = orch.CurrentState.PlantBessGrid;
        Assert.True(plant.BessHvacFaulted);
        Assert.True(plant.BessThermalLockoutActive);
        Assert.True(plant.BessOffGasDetected);
        Assert.True(plant.BessSohPct < initialSoh, "Expected thermal runaway to degrade BESS SoH");
        Assert.Contains("BESS-301", allAlarms);
        Assert.Contains("BESS-401", allAlarms);
        Assert.Contains("FIRE-402", allAlarms);
    }

    [Fact]
    public async Task GridBlackout_AuxBusTransfer_AndSequentialRampIn_RecoverCleanly()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        // Set serviced GEN-001 preconditions so this black-start transfer test verifies aux bus sequencing rather than CA neglect.
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                DieselHoursSinceLastService = 0.0,
                DieselLastTestDay = 1,
                DieselStarterBatteryVoltageV = DispatchPricingPolicy.DieselStarterBatteryNominalV
            },
            DomainInternal = world.SafeDomainInternal with
            {
                PlantBessGrid = PlantBessGridInternalState.Default
            }
        };

        // Verify California's 3 starter feeders (FDR-001..FDR-003) are dynamically created!
        Assert.Contains(world.PlantBessGrid.ElectricalAssets!, a => a.AssetId == "FDR-003");

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
        ];

        await using var orch = new SimulationOrchestrator(50103UL, 5, world, engines, enforceWallClockWatchdog: false);

        // 1. Force 138kV utility blackout -> falls back to UPS_BATTERY
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-bo", 0, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            new Dictionary<string, string> { ["action"] = "FORCE_GRID_BLACKOUT" }));
        await orch.StepTickAsync();

        Assert.True(orch.CurrentState.PlantBessGrid.UtilityBlackoutActive);
        Assert.Equal(AuxBusSource.UPS_BATTERY, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.Equal(0.0, orch.CurrentState.PlantBessGrid.PoiExportMw);

        // 2. Switch Aux Bus to BACKUP_DIESEL_GENERATOR -> burns diesel fuel instead of draining UPS
        double fuelBefore = orch.CurrentState.PlantBessGrid.DieselFuelReservePct;
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-aux-dsl", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.SET_AUX_BLACK_START_SOURCE,
            new Dictionary<string, string> { ["source"] = nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) }));
        for (int i = 0; i < 6; i++) await orch.StepTickAsync();

        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.True(orch.CurrentState.PlantBessGrid.DieselFuelReservePct < fuelBefore);

        // 3. Utility restores grid -> restore ATS to GRID_STATION_SERVICE directly; PPC automatically limits POI ramp rate (BL-109).
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-grid-ok", orch.CurrentState.Tick, CommandIssuer.DEBUG_TOOLS, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE,
            new Dictionary<string, string> { ["action"] = "RESTORE_GRID" }));
        await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-aux-grid", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.SET_AUX_BLACK_START_SOURCE,
            new Dictionary<string, string> { ["source"] = nameof(AuxBusSource.GRID_STATION_SERVICE) }));
        for (int i = 0; i < 12; i++) await orch.StepTickAsync();

        Assert.False(orch.CurrentState.PlantBessGrid.SequentialRampInActive);
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, orch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.Equal(0, orch.CurrentState.PlantBessGrid.RampRateViolationCount);
    }

    [Fact]
    public async Task BessChargeMode_ReachingFullCapacity_AutoSwitchesToIdleAndRaisesInformationalAlarmOnce()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.0);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                BessSocPct = 98.5,
                BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile)
        ];

        await using var orch = new SimulationOrchestrator(50104UL, 10, world, engines, enforceWallClockWatchdog: false);

        var allEvents = new List<EventEnvelope>();
        for (int i = 0; i < 6; i++)
        {
            var r = await orch.StepTickAsync();
            allEvents.AddRange(r.EmittedEvents);
        }

        Assert.Equal(100.0, orch.CurrentState.PlantBessGrid.BessSocPct);
        Assert.Equal(BessPcsMode.IDLE, orch.CurrentState.PlantBessGrid.BessPcsMode);

        var fullChargeAlarm = Assert.Single(allEvents, e => e.EventType == "BESS_CHARGE_COMPLETE_AUTO_IDLE");
        Assert.Equal(EventChannel.NOTICE, fullChargeAlarm.Channel);
        Assert.Equal(EventVisibility.PLAYER_SCADA, fullChargeAlarm.Visibility);
        Assert.Equal("BES-001", fullChargeAlarm.TargetEntityId);
        string fullChargeText = WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(fullChargeAlarm);
        Assert.Contains("Fully charged", fullChargeText, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Idle", fullChargeText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("BES-001-PLC-PCS", fullChargeAlarm.Metadata?["controllerModuleId"]);
    }
}
