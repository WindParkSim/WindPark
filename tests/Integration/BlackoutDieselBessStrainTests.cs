using System.Text.Json.Nodes;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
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

public sealed class BlackoutDieselBessStrainTests
{
    private static async Task<(PlantBessGridState PublicState, PlantBessGridInternalState InternalState)> RunDieselScenarioAsync(
        BessPcsMode bessMode,
        int hours,
        double initialBessSocPct = 30.0,
        IReadOnlyList<string>? installedUpgrades = null,
        double initialDieselLifespanPct = 100.0,
        double bessRatedPowerMw = 10.0)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 0.0);

        // Zero turbine wind & park turbines so BESS charging draws strictly from the 1.15 MW backup diesel surplus.
        var parkedTurbines = world.TurbineFleet.Turbines
            .Select(t => t with { OperationalState = TurbineOperationalState.LOTO_MAINTENANCE, LotoLocked = true, BreakerClosed = false, ParkedByOperator = true, ActivePowerMw = 0.0 })
            .ToList();
        var blackoutAssets = (world.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets())
            .Select(a => a.AssetId == "SUB-001"
                ? a with { BreakerClosed = false, LotoLocked = false, Faulted = false, FireActive = false, EmergencyLockout = false }
                : a with { BreakerClosed = true, LotoLocked = false, Faulted = false, FireActive = false, EmergencyLockout = false })
            .ToList();

        var baseSubTel = world.PlantBessGrid.SafeSubstationTelemetry;
        var scaledRacks = baseSubTel.SafeRacks.Count > 0 && bessRatedPowerMw < 10.0
            ? new List<BessRackTelemetry>
            {
                baseSubTel.SafeRacks[0] with
                {
                    NominalPowerMw = bessRatedPowerMw,
                    NominalCapacityKwh = 40_000.0,
                    EffectiveCapacityKwh = 40_000.0,
                    StoredEnergyKwh = 40_000.0 * (initialBessSocPct / 100.0),
                    RackSocPct = initialBessSocPct
                }
            }
            : baseSubTel.BessRacks;

        world = world with
        {
            TurbineFleet = world.TurbineFleet with { Turbines = parkedTurbines },
            PlantBessGrid = world.PlantBessGrid with
            {
                UtilityBlackoutActive = true,
                AuxBusSource = AuxBusSource.BACKUP_DIESEL_GENERATOR,
                BessPcsMode = bessMode,
                BessSocPct = initialBessSocPct,
                BessCapacityMwh = 40.0,
                BessRatedPowerMw = bessRatedPowerMw,
                BessSubstationTelemetry = baseSubTel with { BessRacks = scaledRacks },
                DieselFuelReservePct = 100.0,
                DieselHoursSinceLastService = 0.0,
                ElectricalAssets = blackoutAssets,
                InstalledPlantUpgrades = installedUpgrades ?? Array.Empty<string>()
            },
            DomainInternal = world.SafeDomainInternal with
            {
                PlantBessGrid = new PlantBessGridInternalState(
                    DieselHealthPct: 100.0,
                    DieselLifespanPct: initialDieselLifespanPct)
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];

        await using var orch = new SimulationOrchestrator(74104UL, 60, world, engines, enforceWallClockWatchdog: false);
        for (int h = 0; h < hours; h++)
        {
            await orch.StepTickAsync();
        }

        return (orch.CurrentState.PlantBessGrid, orch.CurrentState.SafeDomainInternal.SafePlantBessGrid);
    }

    [Fact]
    public async Task BlackoutDieselChargingBess_ScalesFuelBurnTo3x_ServiceWearTo4x_LifespanWearTo6x_AndMitigates40PctWithPrimeRatedUpgrade()
    {
        const int hours = 10;

        // 1. Baseline: Backup diesel serving station aux only (BESS IDLE -> 0.0 MW BESS charge draw)
        var (idleState, idleInt) = await RunDieselScenarioAsync(BessPcsMode.IDLE, hours);
        double baseFuelBurnPct = 100.0 - idleState.DieselFuelReservePct;
        double baseServiceHrs = idleState.DieselHoursSinceLastService;
        double baseLifespanDrop = 100.0 - idleInt.DieselLifespanPct;
        double baseHealthDrop = 100.0 - idleInt.DieselHealthPct;

        Assert.InRange(baseFuelBurnPct, 2.75, 2.85);   // 10 hr * 0.28 %/hr = 2.80%
        Assert.InRange(baseServiceHrs, 9.95, 10.05);   // 10 hr * 1x = 10.0 hr
        Assert.InRange(baseLifespanDrop, 0.19, 0.21);  // 10 / 5000 * 100 = 0.20%

        // 2. Full BESS charge load (1.15 MW surplus from backup diesel): 3x fuel burn, 4x service wear, 6x permanent lifespan wear
        var (chargingState, chargingInt) = await RunDieselScenarioAsync(BessPcsMode.CHARGE_ARBITRAGE, hours);
        double chargeFuelBurnPct = 100.0 - chargingState.DieselFuelReservePct;
        double chargeServiceHrs = chargingState.DieselHoursSinceLastService;
        double chargeLifespanDrop = 100.0 - chargingInt.DieselLifespanPct;
        double chargeHealthDrop = 100.0 - chargingInt.DieselHealthPct;

        Assert.True(chargingState.BessSocPct > 30.0, "Expected backup diesel surplus to charge BESS during utility blackout.");
        Assert.InRange(chargeFuelBurnPct / baseFuelBurnPct, 2.95, 3.05);
        Assert.InRange(chargeServiceHrs / baseServiceHrs, 3.95, 4.05);
        Assert.InRange(chargeHealthDrop / baseHealthDrop, 3.95, 4.05);
        Assert.InRange(chargeLifespanDrop / baseLifespanDrop, 5.95, 6.05);
        Assert.True(
            chargingState.SafeSubstationTelemetry.DieselTempC > idleState.SafeSubstationTelemetry.DieselTempC + 5.0,
            $"Expected elevated diesel coolant temperature under full BESS charge load (charging={chargingState.SafeSubstationTelemetry.DieselTempC:F1}C vs idle={idleState.SafeSubstationTelemetry.DieselTempC:F1}C).");

        // 3. Prime-Rated Black-Start Diesel (INF_BLACKSTART_DIESEL_UPG): cuts extra BESS-charging fuel & wear penalties by 40%
        //    Fuel: 1 + (2 * 0.6) = 2.2x; Service wear: 1 + (3 * 0.6) = 2.8x; Lifespan wear: 1 + (5 * 0.6) = 4.0x
        var (upgradedState, upgradedInt) = await RunDieselScenarioAsync(
            BessPcsMode.CHARGE_ARBITRAGE,
            hours,
            installedUpgrades: ["INF_BLACKSTART_DIESEL_UPG"]);
        double upgFuelBurnPct = 100.0 - upgradedState.DieselFuelReservePct;
        double upgServiceHrs = upgradedState.DieselHoursSinceLastService;
        double upgLifespanDrop = 100.0 - upgradedInt.DieselLifespanPct;

        Assert.InRange(upgFuelBurnPct / baseFuelBurnPct, 2.15, 2.25);
        Assert.InRange(upgServiceHrs / baseServiceHrs, 2.75, 2.85);
        Assert.InRange(upgLifespanDrop / baseLifespanDrop, 3.95, 4.05);

        // 4. Smooth partial-load scaling (50% of live dynamic diesel surplus -> 2.0x fuel burn, 2.5x service wear, 3.5x lifespan wear)
        double dynamicSurplusMw = (DispatchPricingPolicy.DieselRatedPowerKw - idleState.StationAuxLoadKw) / 1000.0;
        var (halfLoadState, halfLoadInt) = await RunDieselScenarioAsync(
            BessPcsMode.CHARGE_ARBITRAGE,
            hours,
            bessRatedPowerMw: dynamicSurplusMw * 0.5);
        double halfFuelBurnPct = 100.0 - halfLoadState.DieselFuelReservePct;
        double halfServiceHrs = halfLoadState.DieselHoursSinceLastService;
        double halfLifespanDrop = 100.0 - halfLoadInt.DieselLifespanPct;

        Assert.InRange(halfFuelBurnPct / baseFuelBurnPct, 1.95, 2.05);
        Assert.InRange(halfServiceHrs / baseServiceHrs, 2.45, 2.55);
        Assert.InRange(halfLifespanDrop / baseLifespanDrop, 3.45, 3.55);
    }

    [Fact]
    public async Task PermanentCumulativeDieselLifespan_SurvivesRoutineService_LocksOutAtZero_AndResetsOnMajorOverhaul()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 0.0);

        // Start with permanent lifespan at 65%, routine service overdue -> routine service resets service interval but preserves permanent 65% lifespan
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                DieselFuelReservePct = 90.0,
                DieselHoursSinceLastService = 400.0,
                AuxBusSource = AuxBusSource.GRID_STATION_SERVICE
            },
            DomainInternal = world.SafeDomainInternal with
            {
                PlantBessGrid = new PlantBessGridInternalState(
                    DieselHealthPct: 44.44,
                    DieselLifespanPct: 65.0)
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];

        await using var orch = new SimulationOrchestrator(74105UL, 60, world, engines, enforceWallClockWatchdog: false);

        // Routine service resets 720h service interval & health to 100%, while permanent lifespan stays 65.0%
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-dsl-svc-routine", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GEN-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-diesel-gen-service",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));

        EventEnvelope? routineSvcEvent = null;
        for (int i = 0; i < 8 && routineSvcEvent is null; i++)
        {
            var r = await orch.StepTickAsync();
            routineSvcEvent = r.EmittedEvents.FirstOrDefault(e => e.AlarmCode == "AUX-106");
        }
        Assert.NotNull(routineSvcEvent);
        Assert.Equal(0.0, orch.CurrentState.PlantBessGrid.DieselHoursSinceLastService);
        Assert.Equal(100.0, orch.CurrentState.SafeDomainInternal.SafePlantBessGrid.DieselHealthPct);
        Assert.Equal(65.0, orch.CurrentState.SafeDomainInternal.SafePlantBessGrid.DieselLifespanPct);

        // Inspection report reveals permanent Engine Lifespan alongside Health & Service Interval
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-dsl-insp", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GEN-001",
            CommandType.BOOK_INSPECTION_SERVICE,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-diesel-gen-inspect",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        EventEnvelope? inspEvent = null;
        for (int i = 0; i < 8 && inspEvent is null; i++)
        {
            var r = await orch.StepTickAsync();
            inspEvent = r.EmittedEvents.FirstOrDefault(e => e.AlarmCode == "AUX-105");
        }
        Assert.NotNull(inspEvent);
        Assert.Contains("Lifespan 65.0%", WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(inspEvent!));

        // Exhausted engine lifespan (0.05% remaining under full BESS charge load) locks out generator with AUX-404
        var (nearEndState, nearEndInt) = await RunDieselScenarioAsync(BessPcsMode.CHARGE_ARBITRAGE, hours: 1, initialDieselLifespanPct: 0.05);
        Assert.Equal(0.0, nearEndInt.DieselLifespanPct);
        Assert.True(nearEndState.DieselFailedToStartLocked);
        Assert.Equal(AuxBusSource.DE_ENERGIZED, nearEndState.AuxBusSource);
    }

    [Fact]
    public void SaveGameMigrator_BackfillsDieselLifespanPctCleanly_ForLegacySaves()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        var doc = new SaveGameDocument(
            SchemaVersion: "0.4.0",
            SaveId: "legacy-diesel-test",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-01-01T00:00:00Z",
            MasterSeed: bundle.Map.DefaultSeed,
            CurrentTick: 0,
            State: world,
            HistorianSummary: new SaveHistorianSummary(120, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: 1);

        // Strip domainInternal & dieselLifespanPct from serialized JSON to simulate a pre-BL-104 0.4.0 save slot
        string json = SaveGameSerializer.Serialize(doc);
        var root = JsonNode.Parse(json)!.AsObject();
        var stateObj = root["state"]!.AsObject();
        stateObj.Remove("domainInternal");
        stateObj["plantBessGrid"]!.AsObject().Remove("dieselLifespanPct");

        var migrated = SaveGameSerializer.Deserialize(root.ToJsonString());
        Assert.Equal(100.0, migrated.State.SafeDomainInternal.SafePlantBessGrid.DieselLifespanPct);
    }
}
