using System.Text.Json.Nodes;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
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

public sealed class DieselExpandedSensorsAndAtsTests
{
    private static readonly string[] ExpandedDieselSensorIds =
    [
        "GEN-001-PWR-KW",
        "GEN-001-STAT-TEMP",
        "GEN-001-PAD-VIB",
        "GEN-001-OIL-TEMP",
        "GEN-001-FUEL-FLOW",
        "GEN-001-ENG-RPM",
        "GEN-001-BATT-V"
    ];

    private static SimulationOrchestrator CreateScenario(
        AuxBusSource auxBusSource = AuxBusSource.GRID_STATION_SERVICE,
        BessPcsMode bessMode = BessPcsMode.IDLE,
        bool utilityBlackout = false,
        bool subClosed = true,
        double initialBessSocPct = 40.0,
        double initialStarterBattV = 26.4,
        bool dieselAtsAutoStarted = false,
        int minutesPerTick = 1,
        double initialWindMps = 0.0)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: initialWindMps);

        var parkedTurbines = world.TurbineFleet.Turbines
            .Select(t => t with
            {
                OperationalState = TurbineOperationalState.LOTO_MAINTENANCE,
                LotoLocked = true,
                BreakerClosed = false,
                ParkedByOperator = true,
                ActivePowerMw = 0.0
            })
            .ToList();

        var assets = (world.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets())
            .Select(a => a.AssetId == "SUB-001"
                ? a with { BreakerClosed = subClosed, LotoLocked = false, Faulted = false, FireActive = false, EmergencyLockout = false }
                : a with { BreakerClosed = true, LotoLocked = false, Faulted = false, FireActive = false, EmergencyLockout = false })
            .ToList();

        world = world with
        {
            TurbineFleet = world.TurbineFleet with { Turbines = parkedTurbines },
            PlantBessGrid = world.PlantBessGrid with
            {
                UtilityBlackoutActive = utilityBlackout,
                AuxBusSource = auxBusSource,
                BessPcsMode = bessMode,
                BessSocPct = initialBessSocPct,
                DieselFuelReservePct = 100.0,
                DieselHoursSinceLastService = 0.0,
                DieselStarterBatteryVoltageV = initialStarterBattV,
                DieselAtsAutoStarted = dieselAtsAutoStarted,
                DieselAtsRetransferTicksRemaining = 0,
                ElectricalAssets = assets,
                EmsArbitrageRules = world.PlantBessGrid.SafeEmsRules with { ThermalLoopMode = BessThermalLoopMode.IDLE_OFF }
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];

        return new SimulationOrchestrator(74116UL, minutesPerTick, world, engines, enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task ExpandedDieselSensors_ScaleWithAuxVsBessChargingLoad_AndFollow4TierGen001Hierarchy()
    {
        // 1. Stopped baseline
        await using var stoppedOrch = CreateScenario(auxBusSource: AuxBusSource.GRID_STATION_SERVICE, minutesPerTick: 60);
        await stoppedOrch.StepTickAsync();
        var stoppedSnap = ScadaSnapshotProjector.Project(stoppedOrch.CurrentState, Array.Empty<EventEnvelope>(), Array.Empty<SubsystemSupervisionRecord>());
        var stoppedSensors = ScadaSensorStatusBuilder.Build(stoppedSnap, "WTG-001");

        foreach (string sid in ExpandedDieselSensorIds)
        {
            var item = Assert.Single(stoppedSensors, s => s.SensorId == sid);
            Assert.Equal("GEN-001", item.HostEntityId);
            Assert.Equal("diesel-gen", item.ComponentKey);
            Assert.Equal("GEN-001-RTU-AUX", item.ControllerModuleId);
        }

        var stoppedTel = stoppedOrch.CurrentState.PlantBessGrid.SafeSubstationTelemetry;
        Assert.Equal(0.0, stoppedTel.DieselActivePowerKw);
        Assert.Equal(0.0, stoppedTel.DieselRpm);
        Assert.Equal(0.0, stoppedTel.DieselFuelFlowRateGph);
        Assert.Equal(0.0, stoppedTel.DieselPadVibrationMms);

        // 2. Aux-only running (blackout, BESS IDLE, all 6 turbines LOTO-isolated -> 300 kW control-house baseline, 1800 RPM, ~28 gal/h)
        await using var auxOrch = CreateScenario(
            auxBusSource: AuxBusSource.BACKUP_DIESEL_GENERATOR,
            bessMode: BessPcsMode.IDLE,
            utilityBlackout: true,
            subClosed: false,
            minutesPerTick: 60);
        for (int i = 0; i < 6; i++)
        {
            await auxOrch.StepTickAsync();
        }
        var auxTel = auxOrch.CurrentState.PlantBessGrid.SafeSubstationTelemetry;
        Assert.Equal(auxOrch.CurrentState.PlantBessGrid.StationAuxLoadKw, auxTel.DieselActivePowerKw, 1);
        Assert.InRange(auxTel.DieselActivePowerKw, DispatchPricingPolicy.StationAuxControlHouseBaseKw - 1.0, DispatchPricingPolicy.StationAuxControlHouseBaseKw + 1.0);
        Assert.Equal(1800.0, auxTel.DieselRpm);
        Assert.InRange(auxTel.DieselFuelFlowRateGph, 27.5, 28.5);
        Assert.True(auxTel.DieselPadVibrationMms > 1.5);

        // 3. Full BESS charging under blackout (1500 kW, 1800 RPM, ~84 gal/h, elevated temps & vibration)
        await using var chgOrch = CreateScenario(
            auxBusSource: AuxBusSource.BACKUP_DIESEL_GENERATOR,
            bessMode: BessPcsMode.CHARGE_ARBITRAGE,
            utilityBlackout: true,
            subClosed: false,
            minutesPerTick: 60);
        for (int i = 0; i < 6; i++)
        {
            await chgOrch.StepTickAsync();
        }
        var chgTel = chgOrch.CurrentState.PlantBessGrid.SafeSubstationTelemetry;
        Assert.InRange(chgTel.DieselActivePowerKw, 1495.0, 1500.0);
        Assert.Equal(1800.0, chgTel.DieselRpm);
        Assert.InRange(chgTel.DieselFuelFlowRateGph, 83.0, 85.0);
        Assert.True(chgTel.DieselStatorWindingTempC > auxTel.DieselStatorWindingTempC + 25.0);
        Assert.True(chgTel.DieselLubeOilTempC > auxTel.DieselLubeOilTempC + 10.0);
        Assert.True(chgTel.DieselPadVibrationMms > auxTel.DieselPadVibrationMms + 1.0);
    }

    [Fact]
    public async Task StartingBattery_DecaysSilentlyWhileIdle_FailsStartBelow21V_AndRechargesWhenRunningOrServiced()
    {
        // Strict BL-116 invariant: GEN-001-BATT-V has ZERO predefined OEM alerts!
        Assert.Empty(SensorOemAlertCatalog.GetPredefinedAlertsForSensor("GEN-001-BATT-V"));

        // 1. Run 65 simulated idle days -> voltage decays below 21.0 V with ZERO automatic battery alarms!
        await using var idleOrch = CreateScenario(auxBusSource: AuxBusSource.GRID_STATION_SERVICE, minutesPerTick: 60);
        var allEmitted = new List<EventEnvelope>();
        for (int h = 0; h < 65 * 24; h++)
        {
            var res = await idleOrch.StepTickAsync();
            allEmitted.AddRange(res.EmittedEvents);
        }

        double decayedV = idleOrch.CurrentState.PlantBessGrid.DieselStarterBatteryVoltageV;
        Assert.True(decayedV < DispatchPricingPolicy.DieselStarterBatteryMinCrankV,
            $"Expected idle starter battery to decay below 21.0 V after 65 idle days (actual={decayedV:F2} V).");
        Assert.DoesNotContain(allEmitted, e =>
            e.Metadata is not null
            && e.Metadata.TryGetValue("sensorId", out var sid)
            && string.Equals(sid, "GEN-001-BATT-V", StringComparison.OrdinalIgnoreCase)
            && e.Visibility == EventVisibility.PLAYER_SCADA);

        // 2. Attempting to start the diesel below 21.0 V fails crank and latches AUX-402 lockout!
        idleOrch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-start-low-batt",
            IssuedAtTick: idleOrch.CurrentState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_AUX_BLACK_START_SOURCE,
            Payload: new Dictionary<string, string> { ["source"] = nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) }));
        var startFailTick = await idleOrch.StepTickAsync();
        Assert.True(idleOrch.CurrentState.PlantBessGrid.DieselFailedToStartLocked);
        Assert.Contains(startFailTick.EmittedEvents, e => e.AlarmCode == "AUX-402" && e.EventType == "DIESEL_GEN_START_FAILED");

        // 3. Running diesel drops voltage on crank, then alternator recharges toward 27.2 V while running!
        await using var runOrch = CreateScenario(
            auxBusSource: AuxBusSource.GRID_STATION_SERVICE,
            initialStarterBattV: 25.0,
            minutesPerTick: 1);
        runOrch.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-start-ok",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.PLANT_BESS_GRID,
            TargetEntityId: "SUB-001",
            CommandType: CommandType.SET_AUX_BLACK_START_SOURCE,
            Payload: new Dictionary<string, string> { ["source"] = nameof(AuxBusSource.BACKUP_DIESEL_GENERATOR) }));
        await runOrch.StepTickAsync();
        double postCrankV = runOrch.CurrentState.PlantBessGrid.DieselStarterBatteryVoltageV;
        Assert.True(postCrankV < 24.0, $"Expected crank drop from 25.0 V (actual={postCrankV:F2} V).");
        Assert.Equal(450.0, runOrch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.DieselRpm);

        // Advance 2 hours running -> alternator recharges above starting voltage toward 27.2 V!
        for (int m = 0; m < 120; m++)
        {
            await runOrch.StepTickAsync();
        }
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, runOrch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.True(runOrch.CurrentState.PlantBessGrid.DieselStarterBatteryVoltageV >= 26.8,
            $"Expected alternator to recharge starter battery toward 27.2 V (actual={runOrch.CurrentState.PlantBessGrid.DieselStarterBatteryVoltageV:F2} V).");
    }

    [Fact]
    public async Task AtsStartedDiesel_AutoRetransfersAndShutsDownOnStableGridRestore_WhileManualDieselStaysRunning()
    {
        // 1. ATS-started diesel during restored grid + closed SUB-001 automatically retransfers after 3-min hold window!
        await using var atsOrch = CreateScenario(
            auxBusSource: AuxBusSource.BACKUP_DIESEL_GENERATOR,
            utilityBlackout: false,
            subClosed: true,
            dieselAtsAutoStarted: true,
            minutesPerTick: 1);

        await atsOrch.StepTickAsync(); // 2 min remaining
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, atsOrch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.Equal(2, atsOrch.CurrentState.PlantBessGrid.DieselAtsRetransferTicksRemaining);

        await atsOrch.StepTickAsync(); // 1 min remaining
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, atsOrch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.Equal(1, atsOrch.CurrentState.PlantBessGrid.DieselAtsRetransferTicksRemaining);

        var retransferTick = await atsOrch.StepTickAsync(); // 0 -> retransfers to GRID_STATION_SERVICE!
        Assert.Equal(AuxBusSource.GRID_STATION_SERVICE, atsOrch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.False(atsOrch.CurrentState.PlantBessGrid.DieselAtsAutoStarted);
        Assert.Equal(0, atsOrch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.DieselRunState);
        Assert.Contains(retransferTick.EmittedEvents, e =>
            e.Channel == EventChannel.NOTICE && e.EventType == "AUX_BUS_ATS_AUTO_GRID_RESTORE");

        // 2. Manual operator-selected diesel MUST remain running even when utility power and SUB-001 are online!
        await using var manualOrch = CreateScenario(
            auxBusSource: AuxBusSource.BACKUP_DIESEL_GENERATOR,
            utilityBlackout: false,
            subClosed: true,
            dieselAtsAutoStarted: false,
            minutesPerTick: 1);

        for (int i = 0; i < 10; i++)
        {
            await manualOrch.StepTickAsync();
        }
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, manualOrch.CurrentState.PlantBessGrid.AuxBusSource);
        Assert.Equal(1, manualOrch.CurrentState.PlantBessGrid.SafeSubstationTelemetry.DieselRunState);
    }

    [Fact]
    public void SaveGameMigrator_BackfillsMissingStarterBatteryVoltageToNominal26_4V()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        var doc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "legacy-diesel-batt-test",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-01-01T00:00:00Z",
            MasterSeed: bundle.Map.DefaultSeed,
            CurrentTick: 0,
            State: world,
            HistorianSummary: new SaveHistorianSummary(120, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: 1);

        string json = SaveGameSerializer.Serialize(doc);
        var root = JsonNode.Parse(json)!.AsObject();
        var plantObj = root["state"]!["plantBessGrid"]!.AsObject();
        plantObj["dieselStarterBatteryVoltageV"] = 0.0;
        if (plantObj["bessSubstationTelemetry"] is JsonObject telObj)
        {
            telObj["dieselStarterBatteryVoltageV"] = 0.0;
        }

        var loaded = SaveGameSerializer.Deserialize(root.ToJsonString());

        Assert.Equal(DispatchPricingPolicy.DieselStarterBatteryNominalV, loaded.State.PlantBessGrid.DieselStarterBatteryVoltageV);

        // Also verify BL-135 Wave 3A fallback lift when legacy 0.4.0/0.5.0 saves only populated bessSubstationTelemetry shadow fields.
        var fallbackRoot = JsonNode.Parse(json)!.AsObject();
        var fbPlant = fallbackRoot["state"]!["plantBessGrid"]!.AsObject();
        fbPlant.Remove("dieselFuelReservePct");
        fbPlant.Remove("dieselTotalRuntimeHours");
        fbPlant["dieselStarterBatteryVoltageV"] = 0.0;
        fbPlant["systemAvgTempC"] = 99.9;
        var fbTel = fbPlant["bessSubstationTelemetry"]!.AsObject();
        fbTel["dieselFuelReservePct"] = 63.5;
        fbTel["dieselTotalRuntimeHours"] = 214.25;
        fbTel["dieselStarterBatteryVoltageV"] = 24.8;

        var fbLoaded = SaveGameSerializer.Deserialize(fallbackRoot.ToJsonString());
        Assert.Equal(63.5, fbLoaded.State.PlantBessGrid.DieselFuelReservePct);
        Assert.Equal(214.25, fbLoaded.State.PlantBessGrid.DieselTotalRuntimeHours);
        Assert.Equal(24.8, fbLoaded.State.PlantBessGrid.DieselStarterBatteryVoltageV);

        string reserialized = SaveGameSerializer.Serialize(fbLoaded);
        Assert.DoesNotContain("\"systemAvgTempC\"", reserialized, StringComparison.OrdinalIgnoreCase);
        var reserializedTel = JsonNode.Parse(reserialized)!["state"]!["plantBessGrid"]!["bessSubstationTelemetry"]!.AsObject();
        Assert.False(reserializedTel.ContainsKey("dieselFuelReservePct"));
        Assert.False(reserializedTel.ContainsKey("dieselTotalRuntimeHours"));
        Assert.False(reserializedTel.ContainsKey("dieselStarterBatteryVoltageV"));
    }
}
