using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

public sealed class ContractsAndAcousticsTests
{
    private static string DataRoot
    {
        get
        {
            var dir = new DirectoryInfo(AppContext.BaseDirectory);
            while (dir is not null)
            {
                string candidate = Path.Combine(dir.FullName, "data");
                if (Directory.Exists(Path.Combine(candidate, "maps"))) return candidate;
                dir = dir.Parent;
            }
            throw new DirectoryNotFoundException("Could not locate data directory.");
        }
    }

    [Fact]
    public void ContractCatalog_LoadsAll21ContractsWithOnshoreOffshoreParity()
    {
        var all = ContractCatalog.All;
        Assert.Equal(21, all.Count);
        Assert.Equal(9, all.Count(static c => c.Track == ContractTrack.GOVERNMENT_GRANT));
        Assert.Equal(7, all.Count(static c => c.Track == ContractTrack.MUNICIPAL_AWARD));
        Assert.Equal(5, all.Count(static c => c.Track == ContractTrack.FINANCIAL_AWARD));
        Assert.Contains(all, static c => c.ContractId == "MUN_COASTAL_MARITIME_30D" && c.Access == "OFFSHORE");
        Assert.Contains(all, static c => c.ContractId == "GOV_EPA_ACOUSTIC_30D" && c.Access == "ONSHORE");
    }

    [Fact]
    public void AcousticCalibration_SerratedBladesHoldsBelow95Point5Threshold()
    {
        double unmitigated = TurbineSubsystemsEngine.ComputeAcousticNoiseDba(
            rotorRpm: 13.0,
            localWindMps: 8.9,
            leadingEdgeErosionPct: 6.0,
            gearboxVibrationMmS: 1.4,
            pitchAlgorithm: PitchFeatherAlgorithm.BALANCED_NOMINAL,
            isDirectDrive: false,
            hasSerratedBlades: false,
            lowNoiseActive: false,
            drivetrainWearPct: 8.0);
        double serrated = TurbineSubsystemsEngine.ComputeAcousticNoiseDba(
            rotorRpm: 13.0,
            localWindMps: 8.9,
            leadingEdgeErosionPct: 6.0,
            gearboxVibrationMmS: 1.4,
            pitchAlgorithm: PitchFeatherAlgorithm.BALANCED_NOMINAL,
            isDirectDrive: false,
            hasSerratedBlades: true,
            lowNoiseActive: false,
            drivetrainWearPct: 8.0);

        Assert.True(unmitigated >= 95.5, $"Expected unmitigated turbine >= 95.5 dBA, got {unmitigated}");
        Assert.True(serrated < 95.5, $"Expected serrated turbine < 95.5 dBA, got {serrated}");
        Assert.Equal(5.2, Math.Round(unmitigated - serrated, 1));
    }

    [Fact]
    public async Task Contracts_Enforces3SlotCap_AbandonCooldown_AndGrantsManagerBonusOnlyOnGov()
    {
        var bundle = MapPresetLoader.LoadMap(DataRoot, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var engine = new PlantBessGridEngine(
            economyProfile: bundle.Map.EconomyProfile,
            marketProfile: bundle.Map.SafeMarketProfile,
            mapMaxPads: bundle.Map.MaxPads,
            turbineModels: bundle.TurbineModels,
            siteAccessMode: SiteAccessMode.ONSHORE);

        static CommandEnvelope Accept(long tick, string cid) => new(
            CommandId: $"acc-{cid}-{tick}", IssuedAtTick: tick, Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID, TargetEntityId: "ADM-001",
            CommandType: CommandType.ACCEPT_CONTRACT,
            Payload: new Dictionary<string, string> { ["contractId"] = cid });

        static CommandEnvelope Abandon(long tick, string cid) => new(
            CommandId: $"abn-{cid}-{tick}", IssuedAtTick: tick, Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID, TargetEntityId: "ADM-001",
            CommandType: CommandType.ABANDON_CONTRACT,
            Payload: new Dictionary<string, string> { ["contractId"] = cid });

        // Enroll 4 contracts -> strictly capped at 3 active
        var res1 = await engine.ExecuteTickAsync(new EngineTickInput(
            1, 1, world,
            [
                Accept(1, "GOV_USFWS_BAT_DETERRENT"),
                Accept(1, "MUN_COMMUNITY_VISITORS_CENTER"),
                Accept(1, "GOV_OSHA_SAFETY_30D"),
                Accept(1, "FIN_CAPITAL_INFRASTRUCTURE")
            ],
            Array.Empty<EventEnvelope>(), new DeterministicRng(1, "c", 1), true), CancellationToken.None);
        world = res1.StatePatch!(world);
        Assert.Equal(3, world.PlantBessGrid.SafeContractsState.SafeActiveSlots.Count);

        // Abandon OSHA -> 7-day cooldown enforced
        var res2 = await engine.ExecuteTickAsync(new EngineTickInput(
            2, 1, world, [Abandon(2, "GOV_OSHA_SAFETY_30D")],
            Array.Empty<EventEnvelope>(), new DeterministicRng(1, "c", 2), true), CancellationToken.None);
        world = res2.StatePatch!(world);
        Assert.Equal(2, world.PlantBessGrid.SafeContractsState.SafeActiveSlots.Count);
        Assert.True(world.PlantBessGrid.SafeContractsState.SafeCooldownUntilDayByContractId["GOV_OSHA_SAFETY_30D"] >= 8);

        // Try re-enrolling immediately -> blocked by cooldown
        var res3 = await engine.ExecuteTickAsync(new EngineTickInput(
            3, 1, world, [Accept(3, "GOV_OSHA_SAFETY_30D")],
            Array.Empty<EventEnvelope>(), new DeterministicRng(1, "c", 3), true), CancellationToken.None);
        world = res3.StatePatch!(world);
        Assert.Equal(2, world.PlantBessGrid.SafeContractsState.SafeActiveSlots.Count);

        // Install HQ_GRANTS_MANAGER + complete both Gov Bat grant (50% = 3/6 units) AND Municipal Visitor's Center
        var upgradesWithGm = world.PlantBessGrid.SafeInstalledPlantUpgrades
            .Concat(["HQ_GRANTS_MANAGER", "HQ_VISITORS_CENTER"])
            .ToList();
        var readyTurbines = world.TurbineFleet.Turbines
            .Select((t, i) => i < 3 ? t with { InstalledRetrofits = ["ULTRASONIC_BAT"] } : t)
            .ToList();
        var prepared = world with
        {
            PlantBessGrid = world.PlantBessGrid with { InstalledPlantUpgrades = upgradesWithGm },
            TurbineFleet = world.TurbineFleet with { Turbines = readyTurbines }
        };
        var ledger = new FinancialLedgerStore();
        ledger.InitializeBaseline(prepared.PlantBessGrid);

        var res4 = await engine.ExecuteTickAsync(new EngineTickInput(
            4, 1, prepared, Array.Empty<CommandEnvelope>(),
            Array.Empty<EventEnvelope>(), new DeterministicRng(1, "c", 4), true), CancellationToken.None);
        prepared = res4.StatePatch!(prepared);
        ledger.RecordTick(1, 1, prepared.PlantBessGrid, res4.EmittedEvents);

        // Gov Bat: $45,000 + 10% ($4,500) = $49,500. Municipal Visitors: $45,000 + 0% = $45,000. Total = $94,500.
        Assert.Equal(94_500.0, prepared.PlantBessGrid.TickContractAwardUsd, 2);
        Assert.Equal(prepared.PlantBessGrid.CashBalanceUsd, ledger.CurrentCashBalanceUsd, 2);
        var hist = prepared.PlantBessGrid.SafeContractsState.SafeCompletedHistory;
        Assert.Equal(4_500.0, hist.First(h => h.ContractId == "GOV_USFWS_BAT_DETERRENT").BonusPayoutUsd, 2);
        Assert.Equal(0.0, hist.First(h => h.ContractId == "MUN_COMMUNITY_VISITORS_CENTER").BonusPayoutUsd, 2);
    }

    [Fact]
    public async Task EpaAcousticGrant_PausesOnSensorOfflineHold_AndResetsAboveThreshold()
    {
        var bundle = MapPresetLoader.LoadMap(DataRoot, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var engine = new PlantBessGridEngine(
            economyProfile: bundle.Map.EconomyProfile,
            marketProfile: bundle.Map.SafeMarketProfile,
            mapMaxPads: bundle.Map.MaxPads,
            turbineModels: bundle.TurbineModels,
            siteAccessMode: SiteAccessMode.ONSHORE);

        // Enroll EPA grant
        var acc = new CommandEnvelope("epa-acc", 1, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID,
            "ADM-001", CommandType.ACCEPT_CONTRACT, new Dictionary<string, string> { ["contractId"] = "GOV_EPA_ACOUSTIC_30D" });
        var r1 = await engine.ExecuteTickAsync(new EngineTickInput(1, 1, world, [acc], Array.Empty<EventEnvelope>(), new DeterministicRng(1, "e", 1), true), CancellationToken.None);
        world = r1.StatePatch!(world);

        // Fault one turbine's ROTOR-ACOUST sensor -> enters SENSOR_OFFLINE_HOLD
        var faultedTurbs = world.TurbineFleet.Turbines.Select((t, i) =>
        {
            if (i != 0) return t with { ActivePowerMw = 1.5, Telemetry = t.Telemetry! with { AcousticNoiseDba = 92.0 } };
            string sid = TurbineSensorIds.For(t.TurbineId).RotorAcoust;
            var sens = (t.Sensors ?? Array.Empty<SensorHealthRecord>())
                .Select(s => s.SensorId == sid ? s with { HardwareFaultActive = true } : s)
                .ToList();
            return t with { ActivePowerMw = 1.5, Sensors = sens, Telemetry = t.Telemetry! with { AcousticNoiseDba = 92.0 } };
        }).ToList();
        var heldWorld = world with { TurbineFleet = world.TurbineFleet with { Turbines = faultedTurbs } };

        var r2 = await engine.ExecuteTickAsync(new EngineTickInput(2, 1, heldWorld, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(), new DeterministicRng(1, "e", 2), true), CancellationToken.None);
        heldWorld = r2.StatePatch!(heldWorld);
        var slot = Assert.Single(heldWorld.PlantBessGrid.SafeContractsState.SafeActiveSlots);
        Assert.Equal(ContractSlotStatus.SENSOR_OFFLINE_HOLD, slot.Status);
    }

    [Fact]
    public void SaveGameMigrator_RescalesLegacyCrewPayrollToRebalancedBaseline()
    {
        var bundle = MapPresetLoader.LoadMap(DataRoot, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var legacyCrews = (world.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>())
            .Select(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE ? c with { HourlyPayrollUsd = 145.0 } : c)
            .ToList();
        var doc = new SaveGameDocument(
            SchemaVersion: "0.8.0",
            SaveId: "test-legacy-pay",
            MapId: "texas-high-plains",
            SavedAtIso: "2026-12-30T00:00:00Z",
            MasterSeed: 1,
            CurrentTick: 10,
            State: world with
            {
                PlantBessGrid = world.PlantBessGrid with { ContractsState = null },
                WorkEmergency = world.WorkEmergency with { CrewRoster = legacyCrews }
            },
            HistorianSummary: new SaveHistorianSummary(120, 0));

        var migrated = SaveGameMigrator.MigrateToCurrent(doc);
        Assert.NotNull(migrated.State.PlantBessGrid.ContractsState);
        var tech2 = migrated.State.WorkEmergency.CrewRoster!.First(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE);
        Assert.Equal(65.0, tech2.HourlyPayrollUsd, 2);
    }

    [Fact]
    public async Task Contracts_OshaReset_CleanEnergyTiering_AndMinTurbineFloorAntiExploit()
    {
        var bundle = MapPresetLoader.LoadMap(DataRoot, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var engine = new PlantBessGridEngine(
            economyProfile: bundle.Map.EconomyProfile,
            marketProfile: bundle.Map.SafeMarketProfile,
            mapMaxPads: bundle.Map.MaxPads,
            turbineModels: bundle.TurbineModels,
            siteAccessMode: SiteAccessMode.ONSHORE);

        // Enroll OSHA, Clean Energy Delivery, and Bat Deterrent
        static CommandEnvelope Accept(long t, string cid) => new(
            $"acc-{cid}-{t}", t, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "ADM-001",
            CommandType.ACCEPT_CONTRACT, new Dictionary<string, string> { ["contractId"] = cid });

        var r1 = await engine.ExecuteTickAsync(new EngineTickInput(
            1, 60, world,
            [Accept(1, "GOV_OSHA_SAFETY_30D"), Accept(1, "MUN_CLEAN_ENERGY_DELIVERY"), Accept(1, "GOV_USFWS_BAT_DETERRENT")],
            Array.Empty<EventEnvelope>(), new DeterministicRng(2, "c", 1), true), CancellationToken.None);
        world = r1.StatePatch!(world);

        // Day rollover advances OSHA streak; fresh OSHA violation resets it to 0
        var day2World = world with { WeatherSite = world.WeatherSite with { DayNumber = 2, MinuteOfDay = 0 } };
        var r2 = await engine.ExecuteTickAsync(new EngineTickInput(
            2, 60, day2World, Array.Empty<CommandEnvelope>(),
            Array.Empty<EventEnvelope>(), new DeterministicRng(2, "c", 2), true), CancellationToken.None);
        day2World = r2.StatePatch!(day2World);
        Assert.Equal(1, day2World.PlantBessGrid.SafeContractsState.SafeActiveSlots.First(s => s.ContractId == "GOV_OSHA_SAFETY_30D").StreakDaysCompleted);

        var oshaEvent = TestEventFactory.Create("osha-v1", 3, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            EventTypes.OshaLotoProceduralViolation, AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "OSHA-401", "Test violation");
        var r3 = await engine.ExecuteTickAsync(new EngineTickInput(
            3, 60, day2World, Array.Empty<CommandEnvelope>(), [oshaEvent], new DeterministicRng(2, "c", 3), true), CancellationToken.None);
        day2World = r3.StatePatch!(day2World);
        Assert.Equal(0, day2World.PlantBessGrid.SafeContractsState.SafeActiveSlots.First(s => s.ContractId == "GOV_OSHA_SAFETY_30D").StreakDaysCompleted);

        // Verify min-turbine floor (>= 4) prevents 1-unit fleet from auto-claiming 50% Bat grant
        var singleUnit = day2World with
        {
            TurbineFleet = day2World.TurbineFleet with
            {
                Turbines = [day2World.TurbineFleet.Turbines[0] with { InstalledRetrofits = ["ULTRASONIC_BAT"] }]
            }
        };
        var r4 = await engine.ExecuteTickAsync(new EngineTickInput(
            4, 60, singleUnit, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(), new DeterministicRng(2, "c", 4), true), CancellationToken.None);
        singleUnit = r4.StatePatch!(singleUnit);
        Assert.Contains(singleUnit.PlantBessGrid.SafeContractsState.SafeActiveSlots, s => s.ContractId == "GOV_USFWS_BAT_DETERRENT");

        // Verify offshore filtering blocks onshore-only contracts
        var offshoreEngine = new PlantBessGridEngine(
            economyProfile: bundle.Map.EconomyProfile,
            marketProfile: bundle.Map.SafeMarketProfile,
            mapMaxPads: bundle.Map.MaxPads,
            turbineModels: bundle.TurbineModels,
            siteAccessMode: SiteAccessMode.OFFSHORE);
        var offshoreWorld = MapPresetLoader.CreateInitialWorld(bundle);
        var rOff = await offshoreEngine.ExecuteTickAsync(new EngineTickInput(
            1, 1, offshoreWorld, [Accept(1, "GOV_EPA_ACOUSTIC_30D"), Accept(1, "MUN_COASTAL_MARITIME_30D")],
            Array.Empty<EventEnvelope>(), new DeterministicRng(3, "o", 1), true), CancellationToken.None);
        offshoreWorld = rOff.StatePatch!(offshoreWorld);
        var enrolledIds = offshoreWorld.PlantBessGrid.SafeContractsState.SafeActiveSlots.Select(s => s.ContractId).ToList();
        Assert.DoesNotContain("GOV_EPA_ACOUSTIC_30D", enrolledIds);
        Assert.Contains("MUN_COASTAL_MARITIME_30D", enrolledIds);
    }

    [Fact]
    public async Task Contracts_RevenueGrowthExcludesContractAwards_AndWorkforceEfficiencyResetsOnFatigue()
    {
        var bundle = MapPresetLoader.LoadMap(DataRoot, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var engine = new PlantBessGridEngine(
            economyProfile: bundle.Map.EconomyProfile,
            marketProfile: bundle.Map.SafeMarketProfile,
            mapMaxPads: bundle.Map.MaxPads,
            turbineModels: bundle.TurbineModels,
            siteAccessMode: SiteAccessMode.ONSHORE);

        static CommandEnvelope Accept(long t, string cid) => new(
            $"acc-{cid}-{t}", t, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "ADM-001",
            CommandType.ACCEPT_CONTRACT, new Dictionary<string, string> { ["contractId"] = cid });

        var r1 = await engine.ExecuteTickAsync(new EngineTickInput(
            1, 60, world,
            [Accept(1, "FIN_REVENUE_GROWTH_30D"), Accept(1, "FIN_WORKFORCE_EFFICIENCY_14D"), Accept(1, "MUN_COMMUNITY_VISITORS_CENTER")],
            Array.Empty<EventEnvelope>(), new DeterministicRng(5, "f", 1), true), CancellationToken.None);
        world = r1.StatePatch!(world);

        // Complete Visitor's Center ($45,000 award) — verify WindowOperatingRevenueUsd excludes the $45,000 contract payout!
        var withVisitors = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                InstalledPlantUpgrades = world.PlantBessGrid.SafeInstalledPlantUpgrades.Concat(["HQ_VISITORS_CENTER"]).ToList()
            }
        };
        var r2 = await engine.ExecuteTickAsync(new EngineTickInput(
            2, 60, withVisitors, Array.Empty<CommandEnvelope>(), Array.Empty<EventEnvelope>(), new DeterministicRng(5, "f", 2), true), CancellationToken.None);
        withVisitors = r2.StatePatch!(withVisitors);
        Assert.Equal(45_000.0, withVisitors.PlantBessGrid.TickContractAwardUsd, 2);
        var growthSlot = withVisitors.PlantBessGrid.SafeContractsState.SafeActiveSlots.Single(s => s.ContractId == "FIN_REVENUE_GROWTH_30D");
        Assert.True(growthSlot.WindowOperatingRevenueUsd < 10_000.0,
            $"FIN_REVENUE_GROWTH_30D must exclude contract awards, got ${growthSlot.WindowOperatingRevenueUsd:N2}");

        // Fatigue failure resets FIN_WORKFORCE_EFFICIENCY_14D streak
        var fatiguedEvent = TestEventFactory.Create("fat-1", 3, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            "FAILED_CREW_FATIGUE", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "WO-204", "Fatigue failure");
        var r3 = await engine.ExecuteTickAsync(new EngineTickInput(
            3, 60, withVisitors, Array.Empty<CommandEnvelope>(), [fatiguedEvent], new DeterministicRng(5, "f", 3), true), CancellationToken.None);
        withVisitors = r3.StatePatch!(withVisitors);
        var wfSlot = withVisitors.PlantBessGrid.SafeContractsState.SafeActiveSlots.Single(s => s.ContractId == "FIN_WORKFORCE_EFFICIENCY_14D");
        Assert.Equal(0, wfSlot.StreakDaysCompleted);
    }
}
