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

public sealed class WorkOrderStatusDiagnosticsTests
{
    private static SimulationOrchestrator CreateOrchestrator(
        Func<SimulationWorldState, SimulationWorldState>? transformWorld = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
        if (transformWorld is not null)
        {
            world = transformWorld(world);
        }

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new ChaosEngine(events: [], wrenches: [], map: bundle.Map)
        ];

        return new SimulationOrchestrator(
            masterSeed: 80001UL,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task RoutineCompliance_BlockedByActivePlantFault_ClassifiesAsHeldActivePlantFaultNotWeather()
    {
        await using var orch = CreateOrchestrator(w =>
        {
            var turbines = w.TurbineFleet.Turbines.ToList();
            turbines[0] = turbines[0] with
            {
                LotoLocked = true,
                ParkedByOperator = true,
                BreakerClosed = false,
                OperationalState = TurbineOperationalState.LOTO_MAINTENANCE
            };
            turbines[1] = turbines[1] with
            {
                GroundFaultAlarm = true,
                OperationalState = TurbineOperationalState.FAULT_TRIP,
                BreakerClosed = false
            };
            return w with { TurbineFleet = w.TurbineFleet with { Turbines = turbines } };
        });

        orch.EnqueueCommand(new CommandEnvelope(
            "rc-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.ROUTINE_COMPLIANCE),
                ["schedulingMode"] = nameof(WorkSchedulingMode.PLANNED_WINDOW),
                ["requiresLoto"] = "true"
            }));
        await orch.StepTickAsync();

        var wo = Assert.Single(orch.CurrentState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatus.WAITING_WEATHER_GATE, wo.Status);
        Assert.Equal(WorkOrderStatusReason.HELD_ACTIVE_PLANT_FAULT, wo.StatusReasonCode);
    }

    [Fact]
    public async Task BladeDroneSurvey_OnSpinningTurbineInCalmWeather_ClassifiesAsWaitingRotorStopped()
    {
        await using var orch = CreateOrchestrator(w => w with
        {
            WeatherSite = w.WeatherSite with
            {
                FreeStreamWindSpeedMps = 5.0,
                GustWindSpeedMps = 6.0,
                PrecipitationMmph = 0.0
            }
        });

        orch.EnqueueCommand(new CommandEnvelope(
            "drone-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "ec-blade-drone-inspect",
                ["resourceType"] = nameof(DispatchResourceType.EXTERNAL_CONTRACTOR),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.ROTOR_BLADES_PITCH),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            }));
        await orch.StepTickAsync();
        await orch.StepTickAsync();

        var wo = Assert.Single(orch.CurrentState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatus.WAITING_WEATHER_GATE, wo.Status);
        Assert.Equal(WorkOrderStatusReason.WAITING_ROTOR_STOPPED, wo.StatusReasonCode);
    }

    [Fact]
    public async Task QueuedWorkOrder_DuringSecurityShelterInPlace_ClassifiesAsSecurityLockdownHold()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.0);
        world = world with
        {
            WeatherSite = world.WeatherSite with
            {
                SiteSecurity = world.WeatherSite.SafeSiteSecurity with { ShelterInPlaceActive = true }
            }
        };

        await using var orch = new SimulationOrchestrator(
            masterSeed: 80002UL,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: [new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels)],
            enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "wo-sec", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-patrol",
                ["requiresLoto"] = "false",
                ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            }));
        await orch.StepTickAsync();

        var wo = Assert.Single(orch.CurrentState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatusReason.SECURITY_LOCKDOWN_HOLD, wo.StatusReasonCode);
    }

    [Fact]
    public async Task QueuedWorkOrder_WhenAllCrewsRestingOrWindGustBlocked_ClassifiesDistinctHoldReason()
    {
        // Case A: All plant crews in mandatory CREW_REST -> QUEUED_CREWS_RESTING
        await using var orchRest = CreateOrchestrator(w =>
        {
            var resting = (w.WorkEmergency.CrewRoster ?? Array.Empty<CrewUnitState>())
                .Select(c => c.ResourceType == DispatchResourceType.PLANT_WORKFORCE
                    ? c with { Status = CrewOperationalStatus.CREW_REST, CooldownTicksRemaining = 600 }
                    : c)
                .ToList();
            return w with { WorkEmergency = w.WorkEmergency with { CrewRoster = resting } };
        });

        orchRest.EnqueueCommand(new CommandEnvelope(
            "wo-rest", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-patrol",
                ["requiresLoto"] = "false",
                ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            }));
        await orchRest.StepTickAsync();
        var woRest = Assert.Single(orchRest.CurrentState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatus.QUEUED, woRest.Status);
        Assert.Equal(WorkOrderStatusReason.QUEUED_CREWS_RESTING, woRest.StatusReasonCode);

        // Case B: Nominal crews blocked by extreme wind gusts -> WEATHER_HOLD_WIND_GUSTS
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var gustWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 28.0);
        gustWorld = gustWorld with
        {
            WeatherSite = gustWorld.WeatherSite with
            {
                FreeStreamWindSpeedMps = 28.0,
                GustWindSpeedMps = 38.0
            }
        };
        await using var orchGust = new SimulationOrchestrator(
            masterSeed: 80003UL,
            simulatedMinutesPerTick: 1,
            initialState: gustWorld,
            engines: [new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels)],
            enforceWallClockWatchdog: false);
        orchGust.EnqueueCommand(new CommandEnvelope(
            "wo-gust", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["templateId"] = "pw-security-patrol",
                ["requiresLoto"] = "false",
                ["resourceType"] = nameof(DispatchResourceType.PLANT_WORKFORCE),
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            }));
        await orchGust.StepTickAsync();
        var woGust = Assert.Single(orchGust.CurrentState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatus.QUEUED, woGust.Status);
        Assert.Equal(WorkOrderStatusReason.WEATHER_HOLD_WIND_GUSTS, woGust.StatusReasonCode);
    }

    [Fact]
    public async Task LotoHeldOrder_ClassifiesAsAwaitingLotoClearance_WithoutTargetIdClues()
    {
        await using var orch = CreateOrchestrator();
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-loto", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["requiresLoto"] = "true"
            }));
        await orch.StepTickAsync();

        var wo = Assert.Single(orch.CurrentState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatus.WAITING_OFFLINE_WINDOW, wo.Status);
        Assert.Equal(WorkOrderStatusReason.AWAITING_LOTO_CLEARANCE, wo.StatusReasonCode);
        Assert.Null(wo.StatusReasonMetric);
    }
}
