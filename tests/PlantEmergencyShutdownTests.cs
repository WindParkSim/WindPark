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

public sealed class PlantEmergencyShutdownTests
{
    private static SimulationOrchestrator BuildFullPlantOrchestrator(
        double dieselFuelPct = 92.0,
        bool dieselLocked = false,
        int simulatedMinutesPerTick = 1)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);

        // Configure diverse pre-emergency state on turbines & compliance & diesel to verify full normalization + LOTO preservation!
        var turbines = world.TurbineFleet.Turbines.ToList();
        turbines[0] = turbines[0] with
        {
            BladeHeaterMode = BladeHeaterMode.MANUAL_ON,
            HvacRecirculationMode = HvacRecirculationMode.FRESH_AIR,
            HvacCoolingMode = HvacCoolingMode.AUTO,
            PitchAlgorithm = PitchFeatherAlgorithm.AGGRESSIVE_MAX_OUTPUT,
            WakeSteeringOffsetDeg = -15.0,
            LotoLocked = false
        };
        turbines[1] = turbines[1] with
        {
            LotoLocked = true,
            ParkedByOperator = true,
            BreakerClosed = false,
            OperationalState = TurbineOperationalState.LOTO_MAINTENANCE
        };
        turbines[4] = turbines[4] with
        {
            NacelleFireActive = true,
            CatastrophicFailure = true,
            ParkedByOperator = true,
            BreakerClosed = false
        };

        world = world with
        {
            WeatherSite = world.WeatherSite with
            {
                IceThrowExclusionActive = true,
                WildlifeCurtailmentPolicy = WildlifeCurtailmentPolicy.AUTO_SMART,
                ShadowFlickerCurtailmentEnabled = true
            },
            TurbineFleet = world.TurbineFleet with { Turbines = turbines },
            PlantBessGrid = world.PlantBessGrid with
            {
                BessPcsMode = BessPcsMode.AUTO_PLANT_BALANCE,
                DieselFuelReservePct = dieselFuelPct,
                DieselFailedToStartLocked = dieselLocked
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new ChaosEngine(events: [], wrenches: [], map: bundle.Map)
        ];

        return new SimulationOrchestrator(
            masterSeed: 76001UL,
            simulatedMinutesPerTick: simulatedMinutesPerTick,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task PlantEmergencyShutdown_ExecutesControlledSequence_Enforces30MinHold_AndResetsCleanly()
    {
        await using var orch = BuildFullPlantOrchestrator();

        // Seed 3 active work orders: Plant Crew, External Contractor, and 911 Emergency Services.
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-plt", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-003",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-turbine-visual-inspect",
                ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            }));
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-ext", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-004",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "ec-blade-drone-inspect",
                ["resourceType"] = nameof(DispatchResourceType.EXTERNAL_CONTRACTOR),
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.ROTOR_BLADES_PITCH),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            }));
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-911", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-005",
            CommandType.DISPATCH_EMERGENCY_SERVICE, new Dictionary<string, string>
            {
                ["emergencyAgency"] = nameof(EmergencyAgencyType.FIRE),
                ["emergencyRole"] = nameof(EmergencyUnitRole.FIRE_PUMPER_TRUCK)
            }));
        await orch.StepTickAsync();

        var preOrders = orch.CurrentState.WorkEmergency.WorkOrders!;
        string plantWoId = Assert.Single(preOrders, o => o.ResourceType == DispatchResourceType.PLANT_WORKFORCE).WorkOrderId;
        string contractorWoId = Assert.Single(preOrders, o => o.ResourceType == DispatchResourceType.EXTERNAL_CONTRACTOR).WorkOrderId;
        string ems911WoId = Assert.Single(preOrders, o => o.ResourceType == DispatchResourceType.EMERGENCY_SERVICES).WorkOrderId;

        double tur0WakeBefore = orch.CurrentState.TurbineFleet.Turbines[0].WakeSteeringOffsetDeg;

        // 1. Initiate Plant Emergency Shutdown!
        orch.EnqueueCommand(new CommandEnvelope(
            "plant-emerg", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));

        var allEmitted = new List<EventEnvelope>();
        for (int i = 0; i < 6; i++)
        {
            var r = await orch.StepTickAsync();
            allEmitted.AddRange(r.EmittedEvents);
        }

        // Verify all audit alarms fired (critical EMERG-400 + electrical, workforce, turbine park, fleet norm, weather compliance).
        Assert.Contains(allEmitted, e => e.AlarmCode == "EMERG-400" && e.Severity == AlarmSeverity.CRITICAL && e.Summary.Contains("30-minute", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(allEmitted, e => e.AlarmCode == "EMERG-101");
        Assert.Contains(allEmitted, e => e.AlarmCode == "EMERG-102");
        Assert.Contains(allEmitted, e => e.AlarmCode == "EMERG-103");
        Assert.Contains(allEmitted, e => e.AlarmCode == "EMERG-104");
        Assert.Contains(allEmitted, e => e.AlarmCode == "EMERG-105");

        var stateAfter = orch.CurrentState;
        Assert.True(stateAfter.PlantBessGrid.PlantEmergencyActive);
        Assert.True(stateAfter.PlantBessGrid.PlantEmergencyHoldMinutesRemaining > 0);
        Assert.Equal(BessPcsMode.IDLE, stateAfter.PlantBessGrid.BessPcsMode);
        Assert.Equal(AuxBusSource.BACKUP_DIESEL_GENERATOR, stateAfter.PlantBessGrid.AuxBusSource);
        Assert.All(stateAfter.PlantBessGrid.ElectricalAssets!, a => Assert.False(a.BreakerClosed));

        // Verify controlled Spin-Down / Park (NO EmergencyStopLockout, NO brake fire), fleet normalization, zero yaw change, LOTO preserved.
        var t0 = stateAfter.TurbineFleet.Turbines[0];
        var t1 = stateAfter.TurbineFleet.Turbines[1];
        Assert.False(t0.EmergencyStopLockout);
        Assert.False(t0.NacelleFireActive);
        Assert.False(t0.LotoLocked);
        Assert.True(t0.ParkedByOperator);
        Assert.Equal(TurbineOperationalState.PITCH_TO_FEATHER, t0.OperationalState);
        Assert.Equal(BladeHeaterMode.OFF, t0.BladeHeaterMode);
        Assert.Equal(HvacCoolingMode.ECO_OFF, t0.HvacCoolingMode);
        Assert.Equal(PitchFeatherAlgorithm.BALANCED_NOMINAL, t0.PitchAlgorithm);
        Assert.Equal(tur0WakeBefore, t0.WakeSteeringOffsetDeg);
        Assert.True(t1.LotoLocked);
        Assert.Equal(TurbineOperationalState.LOTO_MAINTENANCE, t1.OperationalState);

        // Verify weather/compliance normalization.
        Assert.False(stateAfter.WeatherSite.IceThrowExclusionActive);
        Assert.Equal(WildlifeCurtailmentPolicy.MANUAL, stateAfter.WeatherSite.WildlifeCurtailmentPolicy);
        Assert.False(stateAfter.WeatherSite.ShadowFlickerCurtailmentEnabled);

        // Verify workforce protocol: Plant cancelled, Contractor on EMERGENCY_HOLD, 911 untouched!
        var ordersAfter = stateAfter.WorkEmergency.WorkOrders!;
        Assert.Equal(WorkOrderStatus.CANCELLED, ordersAfter.Single(o => o.WorkOrderId == plantWoId).Status);
        Assert.Equal(WorkOrderStatus.EMERGENCY_HOLD, ordersAfter.Single(o => o.WorkOrderId == contractorWoId).Status);
        var ems911 = ordersAfter.Single(o => o.WorkOrderId == ems911WoId);
        Assert.NotEqual(WorkOrderStatus.CANCELLED, ems911.Status);
        Assert.NotEqual(WorkOrderStatus.EMERGENCY_HOLD, ems911.Status);

        // 2. Operator queues a new Plant Crew order during hold -> stays QUEUED until reset!
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-during-hold", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-003",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-turbine-visual-inspect",
                ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                ["dispatchPriority"] = nameof(DispatchPriority.NORMAL),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            }));
        await orch.StepTickAsync();
        string queuedDuringHoldId = orch.CurrentState.WorkEmergency.WorkOrders!
            .Last(o => o.ResourceType == DispatchResourceType.PLANT_WORKFORCE && o.WorkOrderId != plantWoId).WorkOrderId;
        Assert.Equal(WorkOrderStatus.QUEUED, orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == queuedDuringHoldId).Status);

        // 3. Premature RESET_PLANT_EMERGENCY before 30 minutes is blocked (EMERG-201)!
        orch.EnqueueCommand(new CommandEnvelope(
            "early-reset", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.RESET_PLANT_EMERGENCY, new Dictionary<string, string>()));
        var earlyRes = await orch.StepTickAsync();
        Assert.Contains(earlyRes.EmittedEvents, e => e.AlarmCode == "EMERG-201");
        Assert.True(orch.CurrentState.PlantBessGrid.PlantEmergencyActive);

        // 4. Advance past 30 simulated minutes -> hold elapses (EMERG-107), queued job STILL waiting until reset!
        bool sawHoldElapsed = false;
        for (int i = 0; i < 30; i++)
        {
            var r = await orch.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.AlarmCode == "EMERG-107")) sawHoldElapsed = true;
        }
        Assert.True(sawHoldElapsed);
        Assert.Equal(0, orch.CurrentState.PlantBessGrid.PlantEmergencyHoldMinutesRemaining);
        Assert.Equal(WorkOrderStatus.QUEUED, orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == queuedDuringHoldId).Status);

        // 5. Execute RESET_PLANT_EMERGENCY -> resets posture, releases contractor EMERGENCY_HOLD, unlocks queued Plant Crew order!
        orch.EnqueueCommand(new CommandEnvelope(
            "valid-reset", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.RESET_PLANT_EMERGENCY, new Dictionary<string, string>()));
        var resetStep1 = await orch.StepTickAsync();
        var resetStep2 = await orch.StepTickAsync();
        var resetEvents = resetStep1.EmittedEvents.Concat(resetStep2.EmittedEvents).ToList();
        Assert.Contains(resetEvents, e => e.AlarmCode == "EMERG-100");
        Assert.Contains(resetEvents, e => e.AlarmCode == "EMERG-106");
        Assert.False(orch.CurrentState.PlantBessGrid.PlantEmergencyActive);
        Assert.Equal(PlantPosture.NORMAL_AUTO_DISPATCH, orch.CurrentState.PlantBessGrid.PlantPosture);
        Assert.NotEqual(WorkOrderStatus.EMERGENCY_HOLD, orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == contractorWoId).Status);

        // Advance 2 ticks so newly unlocked Plant Crew job is picked up and starts moving!
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        var unlockedPlantWo = orch.CurrentState.WorkEmergency.WorkOrders!.Single(o => o.WorkOrderId == queuedDuringHoldId);
        Assert.NotEqual(WorkOrderStatus.QUEUED, unlockedPlantWo.Status);
    }

    [Fact]
    public async Task PlantEmergencyShutdown_WhenDieselUnfueledOrLocked_CausesStationAuxBlackout()
    {
        await using var orch = BuildFullPlantOrchestrator(dieselFuelPct: 0.0, dieselLocked: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "plant-emerg-blk", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, "SUB-001",
            CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));

        var r = await orch.StepTickAsync();

        Assert.True(r.WorldState.PlantBessGrid.PlantEmergencyActive);
        Assert.Equal(AuxBusSource.DE_ENERGIZED, r.WorldState.PlantBessGrid.AuxBusSource);
        Assert.Contains(r.EmittedEvents, e => e.AlarmCode == "EMERG-401" && e.Severity == AlarmSeverity.CRITICAL);
    }
}
