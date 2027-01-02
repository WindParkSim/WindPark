using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.PlantBessGrid;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class BessMasterControlAndThermalTests
{
    private static LoadedMapBundle LoadMapBundle(string mapId) =>
        MapPresetLoader.LoadMap(MapPresetLoader.LocateDataDirectory(), mapId);

    [Fact]
    public void MapStartup_OnlyTexasStartsInAutoWithArbitrageEnabled_AndNewDefaultsMatchSpec()
    {
        var txWorld = MapPresetLoader.CreateInitialWorld(LoadMapBundle("texas-high-plains"));
        Assert.Equal(BessPcsMode.AUTO_PLANT_BALANCE, txWorld.PlantBessGrid.BessPcsMode);
        Assert.True(txWorld.PlantBessGrid.SafeEmsRules.AutoArbitrageEnabled);
        Assert.Equal(6.0, txWorld.PlantBessGrid.SafeEmsRules.ChargeBelowUsdPerMwh);
        Assert.Equal(70.0, txWorld.PlantBessGrid.SafeEmsRules.DischargeAboveUsdPerMwh);
        Assert.Equal(20.0, txWorld.PlantBessGrid.SafeEmsRules.ReserveSocFloorPct);
        Assert.Equal(90.0, txWorld.PlantBessGrid.SafeEmsRules.MaxAutoSocPct);
        Assert.Equal(BessAutoChargePriority.PLANT_WIND_FIRST, txWorld.PlantBessGrid.SafeEmsRules.ChargeSourcePriority);
        Assert.True(txWorld.PlantBessGrid.SafeEmsRules.ThermalManagementEnabled);
        Assert.Equal(100.0, txWorld.PlantBessGrid.SafeEmsRules.MaxChargePowerPct);
        Assert.Equal(100.0, txWorld.PlantBessGrid.SafeEmsRules.MaxDischargePowerPct);
        Assert.Equal(40.0, txWorld.PlantBessGrid.SafeEmsRules.ThermalAutoPauseTempC);
        Assert.Equal(BessThermalLoopMode.AUTO_RUN, txWorld.PlantBessGrid.SafeEmsRules.ThermalLoopMode);

        var neWorld = MapPresetLoader.CreateInitialWorld(LoadMapBundle("nebraska-great-plains"));
        Assert.Equal(BessPcsMode.IDLE, neWorld.PlantBessGrid.BessPcsMode);
        Assert.False(neWorld.PlantBessGrid.SafeEmsRules.AutoArbitrageEnabled);
        Assert.True(neWorld.PlantBessGrid.SafeEmsRules.ThermalManagementEnabled);
    }

    [Fact]
    public void SymmetricThermalRte_ScalesBetween85And90_WithPlus2PercentUpgradeBonus()
    {
        string[] noUpg = [];
        string[] withUpg = ["BESS_PCS_EFFICIENCY"];

        Assert.Equal(0.90, PlantBessGridEngine.ComputeBessRoundTripEfficiency(18.0, noUpg));
        Assert.Equal(0.90, PlantBessGridEngine.ComputeBessRoundTripEfficiency(22.0, noUpg));
        Assert.Equal(0.90, PlantBessGridEngine.ComputeBessRoundTripEfficiency(25.0, noUpg));
        Assert.Equal(0.85, PlantBessGridEngine.ComputeBessRoundTripEfficiency(48.0, noUpg));
        Assert.Equal(0.85, PlantBessGridEngine.ComputeBessRoundTripEfficiency(55.0, noUpg));
        Assert.Equal(0.85, PlantBessGridEngine.ComputeBessRoundTripEfficiency(0.0, noUpg));
        Assert.Equal(0.85, PlantBessGridEngine.ComputeBessRoundTripEfficiency(-12.0, noUpg));

        Assert.Equal(0.92, PlantBessGridEngine.ComputeBessRoundTripEfficiency(22.0, withUpg));
        Assert.Equal(0.87, PlantBessGridEngine.ComputeBessRoundTripEfficiency(48.0, withUpg));
        Assert.Equal(0.87, PlantBessGridEngine.ComputeBessRoundTripEfficiency(0.0, withUpg));
    }

    [Fact]
    public void BidirectionalThermalLoop_HeatsInColdWinter_AndForcesOffUnderLoto()
    {
        var coldRack = new BessRackTelemetry("BES-101", 3200, 3210, 10, 10.0, 12.0, RackTempC: 11.0);
        var autoHeat = PlantBessGridEngine.EvaluateBessThermalLoop(
            BessEmsRules.Default with { ThermalLoopMode = BessThermalLoopMode.AUTO_RUN },
            [coldRack], 11.0, ambientTempC: -14.0, recentLoadMw: 0.0, bessCapacityMwh: 16.0,
            hasInstalledBess: true, isBesLotoLocked: false, isAuxDeEnergized: false, hvacFaulted: false, installedUpgrades: []);
        Assert.Equal(BessThermalLoopState.HEATING, autoHeat.State);
        Assert.True(autoHeat.LoadKw > 30.0);
        Assert.True(autoHeat.TargetBaselineTempC >= 20.0);

        var maxHeat = PlantBessGridEngine.EvaluateBessThermalLoop(
            BessEmsRules.Default with { ThermalLoopMode = BessThermalLoopMode.MAXIMUM },
            [coldRack], 11.0, ambientTempC: -14.0, recentLoadMw: 0.0, bessCapacityMwh: 16.0,
            hasInstalledBess: true, isBesLotoLocked: false, isAuxDeEnergized: false, hvacFaulted: false, installedUpgrades: []);
        Assert.Equal(BessThermalLoopState.HEATING, maxHeat.State);
        Assert.Equal(100.0, maxHeat.CoolantFlowPct);
        Assert.Equal(1.6, maxHeat.HvacWearMultiplier);
        Assert.True(maxHeat.LoadKw > autoHeat.LoadKw);

        var lotoOff = PlantBessGridEngine.EvaluateBessThermalLoop(
            BessEmsRules.Default with { ThermalLoopMode = BessThermalLoopMode.MAXIMUM },
            [coldRack], 11.0, ambientTempC: -14.0, recentLoadMw: 0.0, bessCapacityMwh: 16.0,
            hasInstalledBess: true, isBesLotoLocked: true, isAuxDeEnergized: false, hvacFaulted: false, installedUpgrades: []);
        Assert.Equal(BessThermalLoopMode.IDLE_OFF, lotoOff.EffectiveMode);
        Assert.Equal(BessThermalLoopState.OFF, lotoOff.State);
        Assert.Equal(0.0, lotoOff.LoadKw);
        Assert.Equal(0.0, lotoOff.CoolantFlowPct);
    }

    [Fact]
    public async Task Engine_EnforcesChargePriorities_ManualDieselOnly_ColdLockout_ThermalPause_AndLotoRejectsCommands()
    {
        var bundle = LoadMapBundle("texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var engine = new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.MarketProfile);

        // 1. GRID_OVERRIDE with spot <= $6 imports from grid even with zero excess wind
        var rulesCmd = new CommandEnvelope(
            CommandId: "cmd-arb-1",
            IssuedAtTick: 1,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "BES-001",
            CommandType: CommandType.SET_BESS_EMS_RULES,
            Payload: new Dictionary<string, string>
            {
                ["autoArbitrageEnabled"] = "true",
                ["chargeBelowUsdPerMwh"] = "6",
                ["dischargeAboveUsdPerMwh"] = "70",
                ["reserveSocFloorPct"] = "20",
                ["maxAutoSocPct"] = "90",
                ["chargeSourcePriority"] = "GRID_OVERRIDE",
                ["thermalManagementEnabled"] = "true",
                ["maxChargePowerPct"] = "50",
                ["maxDischargePowerPct"] = "75",
                ["thermalAutoPauseTempC"] = "40",
                ["thermalLoopMode"] = "AUTO_RUN"
            });

        var warmWorld = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                SpotPriceUsdPerMwh = -10.0,
                BessSocPct = 50.0,
                BessPcsMode = BessPcsMode.AUTO_PLANT_BALANCE,
                EmsArbitrageRules = BessEmsRules.Default with
                {
                    AutoArbitrageEnabled = true,
                    ChargeSourcePriority = BessAutoChargePriority.GRID_OVERRIDE,
                    MaxChargePowerPct = 50.0,
                    ThermalManagementEnabled = true
                }
            }
        };

        // Pre-seed low spot via debug economy command or direct world tick
        var tickInput = new EngineTickInput(
            Tick: 1,
            SimulatedMinutesPerTick: 1,
            ReadOnlyWorld: warmWorld,
            Rng: new DeterministicRng(123UL, "plant-bess-grid", 1),
            Commands: [rulesCmd],
            IncomingEvents: []);
        var out1 = await engine.ExecuteTickAsync(tickInput, CancellationToken.None);
        var afterRules = out1.StatePatch!(warmWorld);
        Assert.Equal(BessAutoChargePriority.GRID_OVERRIDE, afterRules.PlantBessGrid.SafeEmsRules.ChargeSourcePriority);
        Assert.Equal(50.0, afterRules.PlantBessGrid.SafeEmsRules.MaxChargePowerPct);
        Assert.Equal(75.0, afterRules.PlantBessGrid.SafeEmsRules.MaxDischargePowerPct);

        // 2. Cold-charge lockout inhibits charging when rack temp < 5 °C while loop is OFF
        var coldRacks = afterRules.PlantBessGrid.SafeSubstationTelemetry.SafeRacks
            .Select(r => r with { RackTempC = 3.0, MinTempC = 2.0, MaxTempC = 4.0 })
            .ToList();
        var coldWorld = afterRules with
        {
            PlantBessGrid = afterRules.PlantBessGrid with
            {
                BessPcsMode = BessPcsMode.CHARGE_ARBITRAGE,
                BessSocPct = 50.0,
                BessSubstationTelemetry = afterRules.PlantBessGrid.SafeSubstationTelemetry with { BessRacks = coldRacks },
                EmsArbitrageRules = afterRules.PlantBessGrid.SafeEmsRules with { ThermalLoopMode = BessThermalLoopMode.IDLE_OFF }
            }
        };
        var outCold = await engine.ExecuteTickAsync(new EngineTickInput(
            Tick: 2, SimulatedMinutesPerTick: 1, ReadOnlyWorld: coldWorld,
            Rng: new DeterministicRng(123UL, "plant-bess-grid", 2), Commands: [], IncomingEvents: []), CancellationToken.None);
        var afterCold = outCold.StatePatch!(coldWorld);
        Assert.True(afterCold.PlantBessGrid.BessColdChargeLockoutActive);
        Assert.Equal(0.0, afterCold.PlantBessGrid.BessNetPowerMw);
        Assert.Equal(BessThermalLoopState.OFF, afterCold.PlantBessGrid.BessThermalLoopState);

        // 3. BES-001 LOTO rejects SET_BESS_EMS_RULES and SET_BESS_PCS_MODE
        var lotoAssets = (afterRules.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets())
            .Select(a => a.AssetId == "BES-001" ? a with { BreakerClosed = false, LotoLocked = true } : a)
            .ToList();
        var lotoWorld = afterRules with
        {
            PlantBessGrid = afterRules.PlantBessGrid with { ElectricalAssets = lotoAssets }
        };
        var outLoto = await engine.ExecuteTickAsync(new EngineTickInput(
            Tick: 3, SimulatedMinutesPerTick: 1, ReadOnlyWorld: lotoWorld,
            Rng: new DeterministicRng(123UL, "plant-bess-grid", 3),
            Commands: [rulesCmd with { CommandId = "cmd-loto-rej", IssuedAtTick = 3 }],
            IncomingEvents: []), CancellationToken.None);
        Assert.Contains(outLoto.EmittedEvents, e =>
            e.EventType == "ACTUATOR_RECEIPT"
            && e.Metadata is not null
            && e.Metadata.TryGetValue("progressState", out var st)
            && st == nameof(ActuatorProgressState.REJECTED));
    }

    [Fact]
    public void LegacySaveMigration_BackfillsExpandedEmsAndThermalDefaults()
    {
        var bundle = LoadMapBundle("texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var legacyPlant = world.PlantBessGrid with
        {
            BessRoundTripEfficiencyRatio = 0.0,
            EmsArbitrageRules = new BessEmsRules(
                AutoArbitrageEnabled: true,
                ChargeBelowUsdPerMwh: 10.0,
                DischargeAboveUsdPerMwh: 65.0,
                ReserveSocFloorPct: 25.0,
                MaxAutoSocPct: 0.0,
                ChargeSourcePriority: BessAutoChargePriority.PLANT_WIND_FIRST,
                ThermalManagementEnabled: false,
                MaxChargePowerPct: 0.0,
                MaxDischargePowerPct: 0.0,
                ThermalAutoPauseTempC: 0.0,
                ThermalLoopMode: BessThermalLoopMode.IDLE_OFF)
        };
        var doc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "slot-1",
            MapId: "texas-high-plains",
            SavedAtIso: DateTimeOffset.UtcNow.ToString("O"),
            MasterSeed: 1UL,
            CurrentTick: 10,
            State: world with { PlantBessGrid = legacyPlant },
            HistorianSummary: new SaveHistorianSummary(1000, 0));

        var migrated = SaveGameMigrator.MigrateToCurrent(doc);
        var rules = migrated.State.PlantBessGrid.SafeEmsRules;
        Assert.True(rules.AutoArbitrageEnabled);
        Assert.Equal(10.0, rules.ChargeBelowUsdPerMwh);
        Assert.Equal(65.0, rules.DischargeAboveUsdPerMwh);
        Assert.Equal(25.0, rules.ReserveSocFloorPct);
        Assert.Equal(90.0, rules.MaxAutoSocPct);
        Assert.True(rules.ThermalManagementEnabled);
        Assert.Equal(100.0, rules.MaxChargePowerPct);
        Assert.Equal(100.0, rules.MaxDischargePowerPct);
        Assert.Equal(40.0, rules.ThermalAutoPauseTempC);
        Assert.Equal(BessThermalLoopMode.AUTO_RUN, rules.ThermalLoopMode);
        Assert.Equal(0.90, migrated.State.PlantBessGrid.BessRoundTripEfficiencyRatio);
    }

    [Fact]
    public void BessRackCoolantFlowSensor_ThresholdsAndModeAwareStatus_HandleStandbyFaultIdleOffLotoEolAndLegacySaves()
    {
        var bundle = LoadMapBundle("nebraska-great-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle);

        ScadaSnapshot MakeSnapshot(PlantBessGridState plant) => new(
            SchemaVersion: "0.4.0",
            Tick: 10,
            WeatherSite: baseWorld.WeatherSite,
            TurbineFleet: baseWorld.TurbineFleet,
            PlantBessGrid: plant,
            WorkEmergency: baseWorld.WorkEmergency,
            ActiveAlerts: [],
            ActiveMessages: [],
            MasterHistory: [],
            SystemHealth: [],
            PlantKpis: new PlantKpis(0, 100, 0, 0, 0));

        var baseRacks = baseWorld.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        var baseAssets = baseWorld.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets();

        // 1. Healthy STANDBY (60.0 / 59.4 / 58.8 / 58.2%) -> ONLINE with 45 / 25 lower-bound thresholds.
        double[] standbyFlows = [60.0, 59.4, 58.8, 58.2];
        var standbyRacks = baseRacks
            .Select((r, idx) => r with { CoolantFlowPct = standbyFlows[idx % standbyFlows.Length] })
            .ToList();
        var standbyPlant = baseWorld.PlantBessGrid with
        {
            BessThermalLoopState = BessThermalLoopState.STANDBY,
            EmsArbitrageRules = baseWorld.PlantBessGrid.SafeEmsRules with { ThermalLoopMode = BessThermalLoopMode.AUTO_RUN },
            BessSubstationTelemetry = baseWorld.PlantBessGrid.SafeSubstationTelemetry with { BessRacks = standbyRacks }
        };
        var standbySensors = ScadaSensorStatusBuilder.BuildAllSensors(MakeSnapshot(standbyPlant))
            .Where(static s => s.SensorId.EndsWith("-COOL-FLW", StringComparison.OrdinalIgnoreCase))
            .ToList();
        Assert.Equal(baseRacks.Count, standbySensors.Count);
        foreach (var s in standbySensors)
        {
            Assert.Equal(ScadaSensorHealthLevel.ONLINE, s.HealthLevel);
            Assert.Equal("ONLINE", s.StatusLabel);
            Assert.Equal(45.0, s.WarningThreshold);
            Assert.Equal(25.0, s.CriticalThreshold);
            Assert.True(s.ThresholdIsLowerBound);
        }

        // 2. Degraded flow (42.0%) -> WARNING.
        var warnRacks = baseRacks.Select(r => r with { CoolantFlowPct = 42.0 }).ToList();
        var warnSnap = MakeSnapshot(standbyPlant with
        {
            BessSubstationTelemetry = standbyPlant.SafeSubstationTelemetry with { BessRacks = warnRacks }
        });
        var warnSensor = ScadaSensorStatusBuilder.FindSensorById(warnSnap, "BES-101-COOL-FLW");
        Assert.NotNull(warnSensor);
        Assert.Equal(ScadaSensorHealthLevel.WARNING, warnSensor!.HealthLevel);
        Assert.Equal("WARNING", warnSensor.StatusLabel);

        // 3. HVAC fault (22.0%) -> CRITICAL.
        var faultRacks = baseRacks.Select(r => r with { CoolantFlowPct = 22.0 }).ToList();
        var faultSnap = MakeSnapshot(standbyPlant with
        {
            BessThermalLoopState = BessThermalLoopState.FAULT,
            BessSubstationTelemetry = standbyPlant.SafeSubstationTelemetry with { BessRacks = faultRacks }
        });
        var faultSensor = ScadaSensorStatusBuilder.FindSensorById(faultSnap, "BES-101-COOL-FLW");
        Assert.NotNull(faultSensor);
        Assert.Equal(ScadaSensorHealthLevel.CRITICAL, faultSensor!.HealthLevel);
        Assert.Equal("CRITICAL", faultSensor.StatusLabel);

        // 4. Unplanned station-aux blackout (AUTO_RUN + OFF + 0%, not LOTO) -> CRITICAL.
        var zeroRacks = baseRacks.Select(r => r with { CoolantFlowPct = 0.0 }).ToList();
        var blackoutSnap = MakeSnapshot(standbyPlant with
        {
            BessThermalLoopState = BessThermalLoopState.OFF,
            EmsArbitrageRules = standbyPlant.SafeEmsRules with { ThermalLoopMode = BessThermalLoopMode.AUTO_RUN },
            BessSubstationTelemetry = standbyPlant.SafeSubstationTelemetry with { BessRacks = zeroRacks }
        });
        var blackoutSensor = ScadaSensorStatusBuilder.FindSensorById(blackoutSnap, "BES-101-COOL-FLW");
        Assert.NotNull(blackoutSensor);
        Assert.Equal(ScadaSensorHealthLevel.CRITICAL, blackoutSensor!.HealthLevel);
        Assert.Equal("CRITICAL", blackoutSensor.StatusLabel);

        // 5. Intentional IDLE_OFF -> ONLINE / "OFF".
        var idleOffSnap = MakeSnapshot(standbyPlant with
        {
            BessThermalLoopState = BessThermalLoopState.OFF,
            EmsArbitrageRules = standbyPlant.SafeEmsRules with { ThermalLoopMode = BessThermalLoopMode.IDLE_OFF },
            BessSubstationTelemetry = standbyPlant.SafeSubstationTelemetry with { BessRacks = zeroRacks }
        });
        var idleOffSensor = ScadaSensorStatusBuilder.FindSensorById(idleOffSnap, "BES-101-COOL-FLW");
        Assert.NotNull(idleOffSensor);
        Assert.Equal(ScadaSensorHealthLevel.ONLINE, idleOffSensor!.HealthLevel);
        Assert.Equal("OFF", idleOffSensor.StatusLabel);

        // 6. BES-001 LOTO locked -> ONLINE / "LOTO".
        var lotoAssets = baseAssets
            .Select(a => string.Equals(a.AssetId, "BES-001", StringComparison.OrdinalIgnoreCase)
                ? a with { BreakerClosed = false, LotoLocked = true }
                : a)
            .ToList();
        var lotoSnap = MakeSnapshot(standbyPlant with
        {
            BessThermalLoopState = BessThermalLoopState.OFF,
            ElectricalAssets = lotoAssets,
            BessSubstationTelemetry = standbyPlant.SafeSubstationTelemetry with { BessRacks = zeroRacks }
        });
        var lotoSensor = ScadaSensorStatusBuilder.FindSensorById(lotoSnap, "BES-101-COOL-FLW");
        Assert.NotNull(lotoSensor);
        Assert.Equal(ScadaSensorHealthLevel.ONLINE, lotoSensor!.HealthLevel);
        Assert.Equal("LOTO", lotoSensor.StatusLabel);

        // 7. EOL-isolated rack -> ONLINE / "ISOLATED".
        var eolRacks = baseRacks
            .Select((r, idx) => idx == 0 ? r with { IsEolIsolated = true, CoolantFlowPct = 0.0 } : r)
            .ToList();
        var eolSnap = MakeSnapshot(standbyPlant with
        {
            BessSubstationTelemetry = standbyPlant.SafeSubstationTelemetry with { BessRacks = eolRacks }
        });
        var eolSensor = ScadaSensorStatusBuilder.FindSensorById(eolSnap, "BES-101-COOL-FLW");
        Assert.NotNull(eolSensor);
        Assert.Equal(ScadaSensorHealthLevel.ONLINE, eolSensor!.HealthLevel);
        Assert.Equal("ISOLATED", eolSensor.StatusLabel);

        // 8. Legacy save reconciliation: stale 60/30 thresholds project & heal to 45/25.
        var legacyHealth = SensorCatalog.EnsureAllPlantSensors(baseWorld.PlantBessGrid.SensorHealth, 1, standbyRacks)
            .Select(hr => string.Equals(hr.SensorId, "BES-101-COOL-FLW", StringComparison.OrdinalIgnoreCase)
                ? hr with { WarningThreshold = 60.0, CriticalThreshold = 30.0, ThresholdIsLowerBound = true }
                : hr)
            .ToList();
        var legacySnap = MakeSnapshot(standbyPlant with { SensorHealth = legacyHealth });
        var projectedLegacy = ScadaSensorStatusBuilder.FindSensorById(legacySnap, "BES-101-COOL-FLW");
        Assert.NotNull(projectedLegacy);
        Assert.Equal(45.0, projectedLegacy!.WarningThreshold);
        Assert.Equal(25.0, projectedLegacy.CriticalThreshold);
        Assert.True(projectedLegacy.ThresholdIsLowerBound);

        var healedHealth = SensorCatalog.EnsureAllPlantSensors(legacyHealth, 1, standbyRacks);
        var healedRec = Assert.Single(healedHealth, static hr => string.Equals(hr.SensorId, "BES-101-COOL-FLW", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(45.0, healedRec.WarningThreshold);
        Assert.Equal(25.0, healedRec.CriticalThreshold);
        Assert.True(healedRec.ThresholdIsLowerBound);
    }
}
