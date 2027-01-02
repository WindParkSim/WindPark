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

public sealed class BessConstructionAndDegradationTests
{
    [Fact]
    public void AllSevenMaps_DefineMapSpecificSequentialBessExpansionSlots_AndInitialStarterRacks()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var expectedMaps = new (string MapId, int ExpectedStarters, int MinTotalSlots)[]
        {
            ("nebraska-great-plains", 4, 15),
            ("nevada-mojave-desert", 0, 13),
            ("california-coastal-basin", 6, 8),
            ("michigan-upper-peninsula", 5, 11),
            ("colorado-front-range", 4, 10),
            ("utah-redrock-canyon", 5, 8),
            ("virginia-atlantic-offshore", 4, 10)
        };

        foreach (var (mapId, expectedStarters, minSlots) in expectedMaps)
        {
            var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
            var slots = bundle.Map.SafeBessExpansionSlots;
            Assert.True(slots.Count >= minSlots, $"{mapId}: expected >= {minSlots} BESS slots, got {slots.Count}");

            for (int i = 0; i < slots.Count; i++)
            {
                Assert.Equal(i + 1, slots[i].SlotIndex);
                Assert.Equal($"BES-{101 + i}", slots[i].RackId);
                Assert.True(slots[i].NominalCapacityKwh >= 1000.0);
                Assert.True(slots[i].NominalPowerMw > 0.0);
            }

            var world = MapPresetLoader.CreateInitialWorld(bundle);
            var starterRacks = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
            Assert.Equal(expectedStarters, starterRacks.Count);

            if (mapId == "california-coastal-basin")
            {
                // California legacy fleet starts with aged BESS racks (< 85% health) and capacity fade already reflected.
                Assert.All(starterRacks, r =>
                {
                    Assert.InRange(r.CellHealthPct, 55.0, 85.0);
                    Assert.True(r.EquivalentChargeCycles > 300.0);
                    Assert.True(r.EffectiveCapacityKwh < r.NominalCapacityKwh);
                });
            }
        }
    }

    [Fact]
    public async Task BessRackConstruction_Requires45PctStorageSocAndBes001Loto_SpawnsMasterAndPhaseOrders_AndTakesThreeDays()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                CashBalanceUsd = 10_000_000.0,
                BessSocPct = 70.0, // Above 45% storage charge gate!
                SubstationTier = 2
            }
        };

        await using var orch = new SimulationOrchestrator(
            82001UL, 60, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels, bessModels: bundle.SafeBessModels),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        // Order next BESS rack (BES-105)
        orch.EnqueueCommand(new CommandEnvelope(
            "ord-bess-105", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
            CommandType.ORDER_NEW_BESS_RACK, new Dictionary<string, string>()));
        await orch.StepTickAsync();

        // Master + 2 linked phase children exist, and build is HELD on both SoC > 45% and BES-001 LOTO.
        var orders = orch.CurrentState.WorkEmergency.WorkOrders!;
        var master = Assert.Single(orders, o => o.WorkOrderId == "BESS-BUILD-05" && o.IsMasterWorkOrder);
        var phase1 = Assert.Single(orders, o => o.WorkOrderId == "BESS-BUILD-05-P1");
        var phase2 = Assert.Single(orders, o => o.WorkOrderId == "BESS-BUILD-05-P2");
        Assert.Equal(WorkOrderStatus.WAITING_OFFLINE_WINDOW, master.Status);
        Assert.Equal(WorkOrderStatus.WAITING_OFFLINE_WINDOW, phase1.Status);
        Assert.Equal(WorkOrderStatus.QUEUED, phase2.Status);

        // Engage BES-001 + dedicated BES-AUX Isolation + LOTO while SoC is STILL 70% (> 45%) -> build MUST remain held!
        orch.EnqueueCommand(new CommandEnvelope("iso-1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("iso-aux-1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope("loto-1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("loto-aux-1", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        await orch.StepTickAsync();

        var heldProj = orch.CurrentState.WorkEmergency.ActiveBessConstructionProject;
        Assert.NotNull(heldProj);
        Assert.Equal(BessConstructionProjectRecord.DefaultBuildTicks, heldProj!.TicksRemaining);
        Assert.Contains("45%", heldProj.GateBlockedReason ?? string.Empty);

        // Discharge BESS to 44% storage charge -> BOTH gates now cleared -> build advances across 3 days (4,320 min)!
        orch.EnqueueCommand(new CommandEnvelope("soc-44", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "SET_BESS_SOC", ["value"] = "44" }));
        await orch.StepTickAsync();
        await orch.StepTickAsync();

        var activeProj = orch.CurrentState.WorkEmergency.ActiveBessConstructionProject;
        Assert.NotNull(activeProj);
        Assert.True(activeProj!.TicksRemaining < BessConstructionProjectRecord.DefaultBuildTicks);
        Assert.Null(activeProj.GateBlockedReason);

        // Advance remaining ~72 hours (73 ticks @ 60 min/tick) -> BES-105 commissioned!
        for (int i = 0; i < 74; i++)
        {
            await orch.StepTickAsync();
        }

        Assert.Null(orch.CurrentState.WorkEmergency.ActiveBessConstructionProject);
        var racks = orch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        Assert.Equal(5, racks.Count);
        var rack5 = Assert.Single(racks, r => r.RackId == "BES-105");
        Assert.Equal(4000.0, rack5.NominalCapacityKwh, 1);
        Assert.Equal(4000.0, rack5.EffectiveCapacityKwh, 1);
        Assert.Equal(100.0, rack5.CellHealthPct, 1);
        Assert.Equal(racks.Sum(static r => r.EffectiveCapacityKwh), orch.CurrentState.PlantBessGrid.SystemCapacityKwh, 1);
        Assert.True(orch.CurrentState.PlantBessGrid.SystemCapacityKwh > 19_900.0);
        Assert.All(orch.CurrentState.WorkEmergency.WorkOrders!.Where(o => o.WorkOrderId.StartsWith("BESS-BUILD-05")),
            o => Assert.Equal(WorkOrderStatus.COMPLETED, o.Status));
    }

    [Fact]
    public async Task ThermalInrushAging_ShortLowDeltaTPulseIncursZeroWear_SustainedWarmChargeDegrades_HotChargeAccelerates()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");

        // 1. Short 3-minute charge pulse (1 min/tick) -> RackTempC stays < RestingBaseline + 3.5°C -> ZERO cycles & ZERO health loss!
        var shortWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 12.0);
        shortWorld = shortWorld with
        {
            PlantBessGrid = shortWorld.PlantBessGrid with
            {
                BessSocPct = 30.0,
                BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE
            }
        };
        var beforeShortRacks = shortWorld.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.ToList();
        await using (var shortOrch = new SimulationOrchestrator(
            82002UL, 1, shortWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false))
        {
            for (int i = 0; i < 3; i++)
            {
                await shortOrch.StepTickAsync();
            }

            var racks = shortOrch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
            for (int i = 0; i < racks.Count; i++)
            {
                var r = racks[i];
                var b = beforeShortRacks[i];
                Assert.True(r.ChargeCurrentA > 100.0, "Expected rack to actively draw charging current");
                Assert.True((r.RackTempC - r.RestingBaselineTempC) < BessRackTelemetry.ThermalWearDeltaThresholdC,
                    $"Expected short pulse deltaT < {BessRackTelemetry.ThermalWearDeltaThresholdC}°C, got {r.RackTempC - r.RestingBaselineTempC:F2}°C");
                Assert.Equal(b.EquivalentChargeCycles, r.EquivalentChargeCycles, 4);
                Assert.Equal(b.CellHealthPct, r.CellHealthPct, 4);
            }
        }

        // 2. Sustained warm charging (normal cooling) vs Hot/HVAC-faulted charging -> normal wears, hot accelerates faster!
        async Task<(double CyclesAdded, double HealthDropPct, double EffCapKwh)> RunSustainedChargeAsync(bool hvacFaulted)
        {
            var w = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 12.0);
            var initialR0 = w.PlantBessGrid.SafeSubstationTelemetry.SafeRacks[0];
            w = w with
            {
                PlantBessGrid = w.PlantBessGrid with
                {
                    BessSocPct = 10.0,
                    BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                    BessHvacFaulted = hvacFaulted,
                    BessRackTempC = hvacFaulted ? 35.0 : 22.0
                }
            };
            await using var o = new SimulationOrchestrator(
                82003UL, 15, w,
                [
                    new WeatherSiteEngine(enableDynamicRainFronts: false),
                    new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                    new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
                ],
                enforceWallClockWatchdog: false);

            for (int i = 0; i < 8; i++) // 2 hours sustained charging
            {
                await o.StepTickAsync();
            }
            var r0 = o.CurrentState.PlantBessGrid.SafeSubstationTelemetry.SafeRacks[0];
            return (r0.EquivalentChargeCycles - initialR0.EquivalentChargeCycles, initialR0.CellHealthPct - r0.CellHealthPct, r0.EffectiveCapacityKwh);
        }

        var normal = await RunSustainedChargeAsync(hvacFaulted: false);
        var hot = await RunSustainedChargeAsync(hvacFaulted: true);

        Assert.True(normal.CyclesAdded > 0.1, $"Expected sustained warm charge to count cycles, got {normal.CyclesAdded}");
        Assert.True(normal.HealthDropPct > 0.0, "Expected sustained warm charge to degrade cell health");
        Assert.True(normal.EffCapKwh < 4000.0, "Expected usable capacity to fade smoothly with cell health");
        Assert.True(hot.CyclesAdded > normal.CyclesAdded * 1.4, $"Expected hot HVAC-impaired charge ({hot.CyclesAdded:F3} cyc) to accelerate wear over normal ({normal.CyclesAdded:F3} cyc)");
        Assert.True(hot.HealthDropPct > normal.HealthDropPct);
    }

    [Fact]
    public async Task BessRackDegradation_RaisesWarnAt20Pct_AutoIsolatesAtEol_AndCellRefreshAt50PctCostRestoresFullHealth()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 12.0);
        var baseRacks = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.ToList();

        // Set BES-101 to 20.02% health (about to cross <= 20% WARN), and BES-102 to 0.02% health (about to cross 0% EOL)!
        double capexRack1 = baseRacks[0].InitialCapexUsd;
        double capexRack2 = baseRacks[1].InitialCapexUsd;
        baseRacks[0] = baseRacks[0] with
        {
            RackSocPct = 20.0,
            CellHealthPct = 20.02,
            EquivalentChargeCycles = 1599.6,
            EffectiveCapacityKwh = BessRackTelemetry.ComputeEffectiveCapacityKwh(baseRacks[0].NominalCapacityKwh, 20.02),
            StoredEnergyKwh = BessRackTelemetry.ComputeEffectiveCapacityKwh(baseRacks[0].NominalCapacityKwh, 20.02) * 0.20,
            RackTempC = 32.0
        };
        baseRacks[1] = baseRacks[1] with
        {
            RackSocPct = 20.0,
            CellHealthPct = 0.02,
            EquivalentChargeCycles = 1999.6,
            EffectiveCapacityKwh = BessRackTelemetry.ComputeEffectiveCapacityKwh(baseRacks[1].NominalCapacityKwh, 0.02),
            StoredEnergyKwh = BessRackTelemetry.ComputeEffectiveCapacityKwh(baseRacks[1].NominalCapacityKwh, 0.02) * 0.20,
            RackTempC = 32.0
        };

        // Verify exact 20% max capacity fade formula at 0% health
        Assert.Equal(3200.0, BessRackTelemetry.ComputeEffectiveCapacityKwh(4000.0, 0.0), 1);

        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                CashBalanceUsd = 5_000_000.0,
                BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                BessSubstationTelemetry = world.PlantBessGrid.SafeSubstationTelemetry with { BessRacks = baseRacks }
            }
        };

        await using var orch = new SimulationOrchestrator(
            82004UL, 30, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels, bessModels: bundle.SafeBessModels),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile, mapMaxPads: bundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);

        var alarms = new List<EventEnvelope>();
        for (int i = 0; i < 4; i++)
        {
            var rep = await orch.StepTickAsync();
            alarms.AddRange(rep.EmittedEvents);
        }

        // BES-101 crossed <= 20% -> BESS-208 WARN raised; BES-102 crossed 0% -> BESS-408 CRITICAL + IsEolIsolated = true!
        Assert.Contains(alarms, e => e.AlarmCode == "BESS-208" && e.TargetEntityId == "BES-101" && e.Severity == AlarmSeverity.WARNING);
        Assert.Contains(alarms, e => e.AlarmCode == "BESS-408" && e.TargetEntityId == "BES-102" && e.Severity == AlarmSeverity.CRITICAL);

        var racksAfterEol = orch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        var rack2Eol = racksAfterEol.Single(r => r.RackId == "BES-102");
        Assert.True(rack2Eol.IsEolIsolated);
        Assert.Equal(3.0, orch.CurrentState.PlantBessGrid.BessRatedPowerMw, 2); // Only 3 active racks (BES-102 isolated offline!)

        // Isolate BES-001 + BES-AUX and engage dual LOTO, then dispatch ec-bess-rack-cell-refresh on BES-102 (racks already <= 45% SoC)!
        orch.EnqueueCommand(new CommandEnvelope("iso-rfrh", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("iso-aux-rfrh", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        orch.EnqueueCommand(new CommandEnvelope("loto-rfrh", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope("loto-aux-rfrh", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();

        // Ensure BES-102 SoC is <= 45% before dispatching refresh
        orch.EnqueueCommand(new CommandEnvelope("soc-rfrh", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001",
            CommandType.DEBUG_GRID_ECONOMY_OVERRIDE, new Dictionary<string, string> { ["action"] = "SET_BESS_SOC", ["value"] = "35" }));
        await orch.StepTickAsync();

        double expectedRefreshCost = ExpansionPricingPolicy.ComputeBessRackCellRefreshCostUsd(capexRack2);
        Assert.Equal(Math.Max(ExpansionPricingPolicy.BessCellRefreshMinCostUsd, Math.Round(capexRack2 * 0.50, 0)), expectedRefreshCost, 1);

        orch.EnqueueCommand(new CommandEnvelope(
            "disp-rfrh-102", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-102",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "ec-bess-rack-cell-refresh",
                ["dispatchPriority"] = "EMERGENCY"
            }));

        var refreshEvents = new List<EventEnvelope>();
        for (int i = 0; i < 360; i++)
        {
            var rep = await orch.StepTickAsync();
            refreshEvents.AddRange(rep.EmittedEvents);
            if (orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.TemplateId == "ec-bess-rack-cell-refresh").Status == WorkOrderStatus.COMPLETED)
            {
                break;
            }
        }

        var refreshWo = Assert.Single(orch.CurrentState.WorkEmergency.WorkOrders!, o => o.TemplateId == "ec-bess-rack-cell-refresh");
        Assert.Equal(WorkOrderStatus.COMPLETED, refreshWo.Status);
        Assert.Equal(expectedRefreshCost, refreshWo.EstimatedCostUsd, 1);
        Assert.Contains(refreshEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "BESS_RACK_CELLS_RESTORED" && e.TargetEntityId == "BES-102");

        var rack2Refreshed = orch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.Single(r => r.RackId == "BES-102");
        Assert.False(rack2Refreshed.IsEolIsolated);
        Assert.Equal(100.0, rack2Refreshed.CellHealthPct, 1);
        Assert.Equal(0.0, rack2Refreshed.EquivalentChargeCycles, 1);
        Assert.Equal(4000.0, rack2Refreshed.EffectiveCapacityKwh, 1);
        Assert.Equal(4.0, orch.CurrentState.PlantBessGrid.BessRatedPowerMw, 2); // All 4 racks back online!
        Assert.All(orch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.SafeRacks, r =>
            Assert.Equal(BessRackTelemetry.ConstructionMaxSocPct, r.RackSocPct, 1));
    }

    [Fact]
    public async Task SingleValueBessSensors_ScaleDynamicallyWithCommissionedRacks_ZeroOnGreenfieldNevada()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();

        // 1. Greenfield Nevada Tier 0 -> 0 BES-1XX rack sensors and 0 BES-1XX-IO-CELL controllers!
        var nvBundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var nvWorld = MapPresetLoader.CreateInitialWorld(nvBundle);
        await using var nvOrch = new SimulationOrchestrator(
            82005UL, 60, nvWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: nvBundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new PlantBessGridEngine(economyProfile: nvBundle.Map.EconomyProfile, marketProfile: nvBundle.Map.SafeMarketProfile, mapMaxPads: nvBundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);
        await using var nvSession = new WindPark.Adapters.Session.SimulationSessionHost("Nevada Test", nvOrch);
        var nvSnap = await nvSession.StepOnceAsync();
        var nvSensors = WindPark.Adapters.SnapshotProjector.ScadaSensorStatusBuilder.BuildAllSensors(nvSnap);
        Assert.DoesNotContain(nvSensors, s => s.SensorId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase));
        Assert.DoesNotContain(nvSnap.SystemHealth, h => h.ModuleId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase));

        // 2. Nebraska starts with 4 racks (48 rack sensors), then commissioning BES-105 adds BES-105-IO-CELL + 12 BES-105-* sensors!
        var neBundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var neWorld = MapPresetLoader.CreateInitialWorld(neBundle);
        neWorld = neWorld with
        {
            PlantBessGrid = neWorld.PlantBessGrid with
            {
                CashBalanceUsd = 10_000_000.0,
                BessSocPct = 40.0
            }
        };
        await using var neOrch = new SimulationOrchestrator(
            82006UL, 60, neWorld,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new TurbineSubsystemsEngine(turbineModels: neBundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(activeMap: neBundle.Map, turbineModels: neBundle.TurbineModels),
                new PlantBessGridEngine(economyProfile: neBundle.Map.EconomyProfile, marketProfile: neBundle.Map.SafeMarketProfile, mapMaxPads: neBundle.Map.MaxPads)
            ],
            enforceWallClockWatchdog: false);
        await using var neSession = new WindPark.Adapters.Session.SimulationSessionHost("Nebraska Test", neOrch);

        neSession.SubmitCommand(new CommandEnvelope("iso-s5", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        neSession.SubmitCommand(new CommandEnvelope("iso-aux-s5", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.ISOLATE_ELECTRICAL_ASSET, new Dictionary<string, string>()));
        await neSession.StepOnceAsync();
        neSession.SubmitCommand(new CommandEnvelope("loto-s5", neSession.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-001", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        neSession.SubmitCommand(new CommandEnvelope("loto-aux-s5", neSession.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "BES-AUX", CommandType.ENGAGE_ELECTRICAL_LOTO, new Dictionary<string, string>()));
        neSession.SubmitCommand(new CommandEnvelope("ord-s5", neSession.CurrentSnapshot.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001", CommandType.ORDER_NEW_BESS_RACK, new Dictionary<string, string>()));
        var neSnap = neSession.CurrentSnapshot;
        for (int i = 0; i < 76; i++)
        {
            neSnap = await neSession.StepOnceAsync();
        }

        var neSensors = WindPark.Adapters.SnapshotProjector.ScadaSensorStatusBuilder.BuildAllSensors(neSnap);
        Assert.Contains(neSnap.SystemHealth, h => h.ModuleId == "BES-105-IO-CELL");
        string[] suffixes = ["VOLT", "TEMP", "STORED", "CAP", "CHG-A", "DIS-A", "INV-TMP", "CHGR-TMP", "CELL-HLTH", "CELL-DV", "CYCLES", "COOL-FLW"];
        foreach (string sfx in suffixes)
        {
            var s = Assert.Single(neSensors, x => x.SensorId == $"BES-105-{sfx}");
            Assert.Equal("BES-105-IO-CELL", s.ControllerModuleId);
            Assert.Equal("BES-105 BESS Rack #5", s.LocationDisplay);
        }
        Assert.Equal(60, neSensors.Count(s => s.SensorId.StartsWith("BES-1", StringComparison.OrdinalIgnoreCase)));
    }
}
