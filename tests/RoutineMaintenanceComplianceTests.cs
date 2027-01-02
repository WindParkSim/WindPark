using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class RoutineMaintenanceComplianceTests
{
    [Fact]
    public async Task RoutineComplianceAlert_AutoRunsWhenParkedInClearWeather_AndCertifiesFor30Days()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var t1 = baseWorld.TurbineFleet.Turbines[0] with
        {
            LastComplianceInspectionDay = 0,
            NextComplianceDueDay = 2 // Due on Day 2
        };
        var initial = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with { DayNumber = 2, MinuteOfDay = 480 },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [t1] }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // Tick 1 on Day 2: raises blue INFO MAINT-101 asking operator to safe & park TUR-001.
        var r1 = await orchestrator.StepTickAsync();
        Assert.Contains(r1.EmittedEvents, e => e.AlarmCode == "MAINT-101" && e.Severity == AlarmSeverity.INFO && e.TargetEntityId == "TUR-001");
        Assert.Equal(2, r1.WorldState.TurbineFleet.Turbines[0].ComplianceRequestRaisedDay);

        // Operator safes & parks TUR-001, then engages LOTO -> crew starts routine inspection in clear weather!
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "park-t1", r1.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        for (int i = 0; i < 10 && !orchestrator.CurrentState.TurbineFleet.Turbines[0].ParkedByOperator; i++)
        {
            await orchestrator.StepTickAsync();
        }

        orchestrator.EnqueueCommand(new CommandEnvelope(
            "loto-t1", orchestrator.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));

        bool sawCrewEntered = false;
        bool sawPassed = false;
        for (int i = 0; i < 12; i++)
        {
            var r = await orchestrator.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.AlarmCode is "WO-100" or "LOTO-103")) sawCrewEntered = true;
            if (r.EmittedEvents.Any(e => e.AlarmCode == "MAINT-104")) sawPassed = true;
            if (sawPassed) break;
        }

        Assert.True(sawCrewEntered, "Expected routine compliance inspection crew to enter once parked & LOTO engaged in clear weather.");
        Assert.True(sawPassed, "Expected routine compliance inspection to pass and issue MAINT-104.");

        var certified = orchestrator.CurrentState.TurbineFleet.Turbines[0];
        Assert.Equal(2, certified.LastComplianceInspectionDay);
        Assert.Equal(32, certified.NextComplianceDueDay); // 30 days later
        Assert.Null(certified.ComplianceRequestRaisedDay);
        Assert.False(certified.ComplianceFineLeviedForCycle);
    }

    [Fact]
    public async Task RoutineInspection_BlockedByOtherWarningOrCriticalAlert_AndCancelledByInclementWeather()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var t1 = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-001",
            NextComplianceDueDay = 1,
            ComplianceRequestRaisedDay = 1,
            ParkedByOperator = true,
            LotoLocked = true,
            BreakerClosed = false
        };
        var t2Faulted = baseWorld.TurbineFleet.Turbines[1] with
        {
            TurbineId = "TUR-002",
            GroundFaultAlarm = true // Active CRITICAL fault elsewhere in plant!
        };

        var initial = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [t1, t2Faulted] }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // While TUR-002 has an active fault alert, routine inspection on TUR-001 MUST NOT start.
        var rBlocked = await orchestrator.StepTickAsync();
        Assert.DoesNotContain(rBlocked.EmittedEvents, e => e.EventType == "WORK_ORDER_CREATED" && e.Channel == EventChannel.NOTICE);
        Assert.Empty(rBlocked.WorldState.WorkEmergency.WorkOrders ?? Array.Empty<WorkOrderRecord>());

        // Clear fault on TUR-002 -> Stage 2 clears fault, Stage 3 (WorkFleetEmergency) sees clean state and starts routine inspection!
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "clr-t2", rBlocked.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-002",
            CommandType.DEBUG_CLEAR_TURBINE_FAULTS, new Dictionary<string, string>()));
        var rStarted = await orchestrator.StepTickAsync();
        Assert.Contains(rStarted.EmittedEvents, e => e.EventType == "WORK_ORDER_CREATED" && e.Channel == EventChannel.NOTICE && e.TargetEntityId == "TUR-001");

        // Inject rain while routine inspection is in progress -> Stage 1 sets rain, Stage 3 immediately cancels inspection!
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "rain-cancel", orchestrator.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WEATHER_SITE, null,
            CommandType.DEBUG_SET_WEATHER, new Dictionary<string, string> { ["preset"] = "RAIN" }));
        var rCancel = await orchestrator.StepTickAsync();

        Assert.Contains(rCancel.EmittedEvents, e => e.AlarmCode == "MAINT-103" && e.TargetEntityId == "TUR-001");
        Assert.Contains(rCancel.WorldState.WorkEmergency.WorkOrders!, o => o.TargetEntityId == "TUR-001" && o.Status == WorkOrderStatus.CANCELLED);
        Assert.NotNull(rCancel.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").ComplianceRequestRaisedDay);
    }

    [Fact]
    public async Task EarlyRoutineInspectionCosts20PctMore_AndEmergencySafetyInspectionCosts50PctMore()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var t1 = baseWorld.TurbineFleet.Turbines[0] with { NextComplianceDueDay = 25, ParkedByOperator = true };
        var t2 = baseWorld.TurbineFleet.Turbines[1] with { NextComplianceDueDay = 25, ParkedByOperator = true };
        var initial = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with { DayNumber = 1 },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [t1, t2] }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // Order routine inspection EARLY on TUR-001 (+20% over $1,800 = $2,160)
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "ord-early", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.ROUTINE_COMPLIANCE),
                ["schedulingMode"] = nameof(WorkSchedulingMode.PLANNED_WINDOW)
            }));

        // Order EMERGENCY_SAFETY_INSPECTION on TUR-002 (+50% over $1,800 = $2,700)
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "ord-emg", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-002",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.EMERGENCY_SAFETY_INSPECTION),
                ["schedulingMode"] = nameof(WorkSchedulingMode.EMERGENCY_EXPEDITED)
            }));

        var r = await orchestrator.StepTickAsync();
        var orders = r.WorldState.WorkEmergency.WorkOrders!;
        var earlyWo = orders.Single(o => o.TargetEntityId == "TUR-001");
        var emgWo = orders.Single(o => o.TargetEntityId == "TUR-002");

        Assert.Equal(WorkFleetEmergencyEngine.RoutineComplianceBaseCostUsd * 1.20, earlyWo.EstimatedCostUsd);
        Assert.Equal(0.0, emgWo.EstimatedCostUsd);
        Assert.Equal(DispatchPriority.EMERGENCY, emgWo.Priority);
    }

    [Fact]
    public async Task OverdueOperatingTurbine_ReceivesWarningFineAfter7Days_WhileParkedTurbineReceivesNoFine()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        // TUR-001 operates past due date; TUR-002 is parked BEFORE due date and kept parked out of service (with rain preventing auto-inspect).
        var tOperating = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-001",
            NextComplianceDueDay = 2,
            ParkedByOperator = false
        };
        var tParked = baseWorld.TurbineFleet.Turbines[1] with
        {
            TurbineId = "TUR-002",
            NextComplianceDueDay = 2,
            ParkedByOperator = true
        };

        var initial = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with { DayNumber = 1, MinuteOfDay = 1380, PrecipitationMmph = 2.0 },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [tOperating, tParked] }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine()
        ];

        // 120 simulated minutes/tick -> 12 ticks/day. Step 10 simulated days (~120 ticks).
        await using var orchestrator = new SimulationOrchestrator(42019UL, 120, initial, engines, enforceWallClockWatchdog: false);

        EventEnvelope? fineForOperating = null;
        EventEnvelope? fineForParked = null;

        for (int i = 0; i < 120; i++)
        {
            var r = await orchestrator.StepTickAsync();
            foreach (var ev in r.EmittedEvents.Where(e => e.AlarmCode == "MAINT-205"))
            {
                if (ev.TargetEntityId == "TUR-001") fineForOperating = ev;
                if (ev.TargetEntityId == "TUR-002") fineForParked = ev;
            }
        }

        // TUR-001 operated without compliance past 7 days -> WARNING MAINT-205 fine levied!
        Assert.NotNull(fineForOperating);
        Assert.Equal(AlarmSeverity.WARNING, fineForOperating.Severity);
        Assert.True(orchestrator.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").ComplianceFineLeviedForCycle);

        // TUR-002 was parked before due and kept out of service -> ZERO fine!
        Assert.Null(fineForParked);
        var parkedFinal = orchestrator.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-002");
        Assert.False(parkedFinal.OperatedWithoutCompliance);
        Assert.False(parkedFinal.ComplianceFineLeviedForCycle);
    }

    [Fact]
    public async Task EmergencySafetyInspectionTeam_RemainsBlockedUntilOperatorSafelyParksTurbine()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var t1 = baseWorld.TurbineFleet.Turbines[0] with { ParkedByOperator = false, NextComplianceDueDay = 25 };
        var initial = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [t1] }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine()
        ];

        await using var orchestrator = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // Order EMERGENCY_SAFETY_INSPECTION while TUR-001 is still running -> MUST stay blocked in WAITING_OFFLINE_WINDOW!
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "ord-emg-unparked", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.YAW_TOWER_NACELLE),
                ["workType"] = nameof(WorkOrderType.EMERGENCY_SAFETY_INSPECTION),
                ["schedulingMode"] = nameof(WorkSchedulingMode.EMERGENCY_EXPEDITED)
            }));

        for (int i = 0; i < 6; i++)
        {
            await orchestrator.StepTickAsync();
        }

        var blockedOrder = Assert.Single(orchestrator.CurrentState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatus.WAITING_OFFLINE_WINDOW, blockedOrder.Status);
        Assert.False(orchestrator.CurrentState.TurbineFleet.Turbines[0].LotoLocked);

        // Now operator safely parks TUR-001 & engages LOTO -> inspection team proceeds and completes!
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "park-now", orchestrator.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        for (int i = 0; i < 10 && !orchestrator.CurrentState.TurbineFleet.Turbines[0].ParkedByOperator; i++)
        {
            await orchestrator.StepTickAsync();
        }

        orchestrator.EnqueueCommand(new CommandEnvelope(
            "loto-now", orchestrator.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));

        for (int i = 0; i < 60; i++)
        {
            await orchestrator.StepTickAsync();
            if (orchestrator.CurrentState.WorkEmergency.WorkOrders!.Single().Status == WorkOrderStatus.COMPLETED) break;
        }

        var completedOrder = Assert.Single(orchestrator.CurrentState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatus.COMPLETED, completedOrder.Status);
    }
}
