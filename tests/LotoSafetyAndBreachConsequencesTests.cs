using WindPark.Adapters.Catalog;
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

public sealed class LotoSafetyAndBreachConsequencesTests
{
    [Fact]
    public async Task TurbineNacelleWorkOrder_RaisesWarningLotoRequest_RequiresParkThenLoto_AndStaysInLotoUntilRemoved()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // 1. Dispatch a nacelle inspection while TUR-001 is spinning -> raises SCADA WARNING LOTO-200 asking for Park + LOTO!
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-insp", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.BOOK_INSPECTION_SERVICE, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX)
            }));
        var r1 = await orch.StepTickAsync();

        var warn = Assert.Single(r1.EmittedEvents, e => e.AlarmCode == "LOTO-200" && e.TargetEntityId == "TUR-001");
        Assert.Equal(EventChannel.MESSAGE, warn.Channel);
        Assert.Equal(MessageUrgency.PRIORITY, warn.Message!.Urgency);
        var woWaiting = Assert.Single(r1.WorldState.WorkEmergency.WorkOrders!);
        Assert.Equal(WorkOrderStatus.WAITING_OFFLINE_WINDOW, woWaiting.Status);
        Assert.True(woWaiting.RequiresLoto);

        // 2. Trying to engage LOTO BEFORE parking MUST be rejected (strict 2-step workflow: Park -> Engage LOTO)!
        orch.EnqueueCommand(new CommandEnvelope(
            "loto-too-early", r1.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        var rEarly = await orch.StepTickAsync();
        Assert.Contains(rEarly.EmittedEvents, e => e.AlarmCode == "LOTO-202");
        Assert.False(rEarly.WorldState.TurbineFleet.Turbines[0].LotoLocked);

        // 3. Spin-down & Park TUR-001, then Engage LOTO -> enters LOTO_MAINTENANCE and crew proceeds!
        orch.EnqueueCommand(new CommandEnvelope(
            "park", rEarly.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        for (int i = 0; i < 10 && !orch.CurrentState.TurbineFleet.Turbines[0].ParkedByOperator; i++)
        {
            await orch.StepTickAsync();
        }

        orch.EnqueueCommand(new CommandEnvelope(
            "loto-on", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        var rLoto = await orch.StepTickAsync();
        Assert.True(rLoto.WorldState.TurbineFleet.Turbines[0].LotoLocked);
        Assert.Equal(TurbineOperationalState.LOTO_MAINTENANCE, rLoto.WorldState.TurbineFleet.Turbines[0].OperationalState);

        // 4. Wait for work order to finish hands-on work, demobilization (LOTO-102 fires when entering RETURNING), and return to bay; unit STAYS in LOTO until manual removal!
        EventEnvelope? woCompleteEvent = null;
        EventEnvelope? crewClearEvent = null;
        for (int i = 0; i < 60; i++)
        {
            var r = await orch.StepTickAsync();
            woCompleteEvent ??= r.EmittedEvents.FirstOrDefault(e => e.EventType == "WORK_ORDER_COMPLETED" && e.Channel == EventChannel.NOTICE);
            crewClearEvent ??= r.EmittedEvents.FirstOrDefault(e => e.AlarmCode == "LOTO-102");
            if (orch.CurrentState.WorkEmergency.WorkOrders!.Single().Status == WorkOrderStatus.COMPLETED) break;
        }
        Assert.NotNull(woCompleteEvent);
        string woCompleteSummary = MessageCatalog.Default.FormatSummary(woCompleteEvent!);
        Assert.DoesNotContain("hold LOTO", woCompleteSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Safe to remove LOTO", woCompleteSummary, StringComparison.OrdinalIgnoreCase);

        Assert.NotNull(crewClearEvent);
        string crewClearSummary = MessageCatalog.Default.FormatSummary(crewClearEvent!);
        Assert.Contains("Zero personnel in LOTO zone", crewClearSummary, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("Safe to remove LOTO", crewClearSummary, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(WorkOrderStatus.COMPLETED, orch.CurrentState.WorkEmergency.WorkOrders!.Single().Status);
        Assert.True(orch.CurrentState.TurbineFleet.Turbines[0].LotoLocked, "Turbine must stay in LOTO until operator removes it.");

        // 5. Restarting while still in LOTO is blocked (LOTO-203) until operator removes LOTO!
        orch.EnqueueCommand(new CommandEnvelope(
            "restart-blocked", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        var rBlocked = await orch.StepTickAsync();
        Assert.Contains(rBlocked.EmittedEvents, e => e.AlarmCode == "LOTO-203");
        Assert.True(rBlocked.WorldState.TurbineFleet.Turbines[0].LotoLocked);

        // 6. Operator manually removes LOTO & restarts cleanly -> zero emergency, resumes normal power!
        orch.EnqueueCommand(new CommandEnvelope(
            "rm-loto", rBlocked.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.REMOVE_TURBINE_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        var rRemoved = await orch.StepTickAsync();
        Assert.DoesNotContain(rRemoved.EmittedEvents, e => e.EventType == "LOTO_BREACH_EMERGENCY");
        Assert.False(rRemoved.WorldState.TurbineFleet.Turbines[0].LotoLocked);
    }

    [Fact]
    public async Task NonHazardGroundsWorkOrders_DoNotRequireLoto_WhileElectricalSystemsRequireElectricalLoto()
    {
        var initial = TestWorldFactory.Create(precipitationMmph: 0.0);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // 1. Non-hazardous grounds/access/admin/monitoring locations do NOT require LOTO!
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-culvert", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "CLV-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.CIVIL_ROAD_PAD),
                ["workType"] = nameof(WorkOrderType.CIVIL_REPAIR)
            }));
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-gate", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GAT-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.CIVIL_ROAD_PAD),
                ["workType"] = nameof(WorkOrderType.CIVIL_REPAIR)
            }));

        var rGrounds = await orch.StepTickAsync();
        Assert.DoesNotContain(rGrounds.EmittedEvents, e => e.AlarmCode == "LOTO-200");
        Assert.All(rGrounds.WorldState.WorkEmergency.WorkOrders!, wo =>
        {
            Assert.False(wo.RequiresLoto);
            Assert.Equal(LotoScope.NONE, wo.LotoScope);
        });

        // 2. Hazardous electrical systems (BESS, MV feeders) DO require Electrical LOTO (LOTO-200)!
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-bess", rGrounds.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "BES-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.BESS_PCS),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE)
            }));
        var rElec = await orch.StepTickAsync();
        Assert.Contains(rElec.EmittedEvents, e => e.AlarmCode == "LOTO-200" && e.TargetEntityId == "BES-001");
        var bessWo = Assert.Single(rElec.WorldState.WorkEmergency.WorkOrders!, w => w.TargetEntityId == "BES-001");
        Assert.True(bessWo.RequiresLoto);
        Assert.Equal(LotoScope.ELECTRICAL_ASSET, bessWo.LotoScope);
    }

    [Fact]
    public async Task RemovingLotoWhileGearboxCrewWorking_TriggersNacelleFire_RescueDispatch_OshaFine_AndCrewInjurySlotLoss()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var parkedLotoUnit = baseWorld.TurbineFleet.Turbines[0] with
        {
            ParkedByOperator = true,
            LotoLocked = true,
            BreakerClosed = false,
            OperationalState = TurbineOperationalState.LOTO_MAINTENANCE
        };
        var initial = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [parkedLotoUnit] }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new PlantBessGridEngine(),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // Dispatch gearbox oil service while TUR-001 is properly in LOTO -> advance until crew is actively IN_PROGRESS.
        orch.EnqueueCommand(new CommandEnvelope(
            "wo-gear", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE),
                ["schedulingMode"] = nameof(WorkSchedulingMode.PLANNED_WINDOW)
            }));
        await orch.StepTickAsync(); // QUEUED -> LOTO_ISOLATION
        await orch.StepTickAsync(); // LOTO_ISOLATION -> IN_PROGRESS

        Assert.Equal(WorkOrderStatus.IN_PROGRESS, orch.CurrentState.WorkEmergency.WorkOrders!.Single().Status);
        double cashBeforeBreach = orch.CurrentState.PlantBessGrid.CashBalanceUsd;

        // CARELESS OPERATOR removes LOTO while gearbox lubrication crew is actively working inside the nacelle!
        orch.EnqueueCommand(new CommandEnvelope(
            "careless-rm-loto", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.REMOVE_TURBINE_LOTO, new Dictionary<string, string>()));
        var rBreach = await orch.StepTickAsync();
        var rAftermath = await orch.StepTickAsync();

        // 1. Immediate EMERGENCY FIRE-903 alarm + auto-dispatched Emergency Rescue Response!
        var breachEvent = Assert.Single(rBreach.EmittedEvents, e => e.EventType == "LOTO_BREACH_EMERGENCY");
        Assert.Equal(AlarmSeverity.EMERGENCY, breachEvent.Severity);
        Assert.Equal("FIRE-903", breachEvent.AlarmCode);
        Assert.Contains(rBreach.WorldState.WorkEmergency.WorkOrders!, w => w.WorkType == WorkOrderType.EMERGENCY_RESCUE_RESPONSE);
        Assert.True(rBreach.WorldState.WorkEmergency.ActiveEmergencyDispatchCount >= 1);

        // 2. Real crew consequences: 1 injured crew member marks crew UNAVAILABLE (0 nominal slots) & drains stamina!
        Assert.Equal(1, rBreach.WorldState.WorkEmergency.InjuredCrewCount);
        Assert.Equal(0, rBreach.WorldState.WorkEmergency.AvailableCrewSlots);
        var injuredCrew = Assert.Single(rBreach.WorldState.WorkEmergency.CrewRoster!, c => c.CrewId == "plant-crew-alpha");
        Assert.Equal(CrewOperationalStatus.UNAVAILABLE, injuredCrew.Status);
        Assert.True(rBreach.WorldState.WorkEmergency.CrewFatiguePct < 80.0);

        // 3. Real physical turbine damage: nacelle fire, catastrophic drivetrain damage, emergency lockout!
        var damagedUnit = rAftermath.WorldState.TurbineFleet.Turbines[0];
        Assert.True(damagedUnit.NacelleFireActive);
        Assert.True(damagedUnit.CatastrophicFailure);
        Assert.True(damagedUnit.EmergencyStopLockout);
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, damagedUnit.OperationalState);

        // 4. Heavy OSHA fine ($95k) + Fire/EMS rescue cost ($24k) deducted from CashBalanceUsd!
        Assert.True(
            rAftermath.WorldState.PlantBessGrid.CashBalanceUsd <= cashBeforeBreach - 115_000.0,
            $"Expected heavy OSHA fine & rescue cost deduction (before={cashBeforeBreach:N0}, after={rAftermath.WorldState.PlantBessGrid.CashBalanceUsd:N0}).");
    }

    [Theory]
    [InlineData(WorkOrderSubsystem.CONVERTER_ELECTRICAL, "EMS-903", true, true, false)]
    [InlineData(WorkOrderSubsystem.ROTOR_BLADES_PITCH, "EMS-902", false, true, false)]
    [InlineData(WorkOrderSubsystem.BRAKING_SPEED, "EMS-904", false, true, false)]
    [InlineData(WorkOrderSubsystem.YAW_TOWER_NACELLE, "EMS-905", false, true, false)]
    [InlineData(WorkOrderSubsystem.GENERATOR_STATOR, "EMS-906", true, true, false)]
    [InlineData(WorkOrderSubsystem.NACELLE_HOUSING_SEAL, "EMS-907", false, false, true)]
    [InlineData(WorkOrderSubsystem.CMS_ANCILLARY, "EMS-908", false, false, false)]
    public async Task RemovingLotoDuringOtherSubsystems_ProducesRealisticSubsystemSpecificEmergencies(
        WorkOrderSubsystem subsystem,
        string expectedAlarmCode,
        bool expectFire,
        bool expectCatastrophic,
        bool expectSealDestroyed)
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var parkedLotoUnit = baseWorld.TurbineFleet.Turbines[0] with
        {
            ParkedByOperator = true,
            LotoLocked = true,
            BreakerClosed = false,
            HousingSealIntegrityPct = 100.0,
            OperationalState = TurbineOperationalState.LOTO_MAINTENANCE
        };
        var initial = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [parkedLotoUnit] } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine()
        ];

        await using var orch = new SimulationOrchestrator(42019UL, 1, initial, engines, enforceWallClockWatchdog: false);

        orch.EnqueueCommand(new CommandEnvelope(
            "wo-sub", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "TUR-001",
            CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = subsystem.ToString(),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["schedulingMode"] = nameof(WorkSchedulingMode.PLANNED_WINDOW)
            }));
        await orch.StepTickAsync();
        await orch.StepTickAsync();

        orch.EnqueueCommand(new CommandEnvelope(
            "breach", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.REMOVE_TURBINE_LOTO, new Dictionary<string, string>()));
        var rBreach = await orch.StepTickAsync();
        var rAfter = await orch.StepTickAsync();

        var ev = Assert.Single(rBreach.EmittedEvents, e => e.EventType == "LOTO_BREACH_EMERGENCY");
        Assert.Equal(expectedAlarmCode, ev.AlarmCode);
        Assert.Equal(AlarmSeverity.EMERGENCY, ev.Severity);

        var unit = rAfter.WorldState.TurbineFleet.Turbines[0];
        Assert.True(unit.EmergencyStopLockout);
        Assert.Equal(expectFire, unit.NacelleFireActive);
        Assert.Equal(expectCatastrophic, unit.CatastrophicFailure);
        if (expectSealDestroyed)
        {
            Assert.True(unit.HousingSealIntegrityPct <= 25.0);
        }
    }

    [Fact]
    public async Task PlantAndUnitEmergencyStop_AndPark_PreserveLotoLockedUnits_WhileStoppingActiveUnits()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var activeUnit = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-001",
            OperationalState = TurbineOperationalState.NOMINAL,
            BreakerClosed = true,
            ParkedByOperator = false,
            LotoLocked = false,
            EmergencyStopLockout = false
        };
        var lotoUnit = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-002",
            OperationalState = TurbineOperationalState.LOTO_MAINTENANCE,
            BreakerClosed = false,
            ParkedByOperator = true,
            LotoLocked = true,
            EmergencyStopLockout = false
        };
        var initial = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [activeUnit, lotoUnit] } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)
        ];

        await using var orch = new SimulationOrchestrator(42058UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // 1. Direct park and emergency stop against LOTO-locked TUR-002 must be blocked by engine LOTO guard.
        orch.EnqueueCommand(new CommandEnvelope(
            "park-loto", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-002",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            "estop-loto", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-002",
            CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));

        var r1 = await orch.StepTickAsync();
        Assert.Equal(2, r1.EmittedEvents.Count(e => e.EventType == "LOTO_COMMAND_BLOCKED" && e.TargetEntityId == "TUR-002"));
        var tur2AfterDirect = r1.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-002");
        Assert.True(tur2AfterDirect.LotoLocked);
        Assert.False(tur2AfterDirect.EmergencyStopLockout);
        Assert.Equal(TurbineOperationalState.LOTO_MAINTENANCE, tur2AfterDirect.OperationalState);

        // 2. PLANT_EMERGENCY_STOP commands controlled Spin-Down / Park on active TUR-001 (BL-076: zero E-Stop lockout)
        //    while leaving LOTO-locked TUR-002 completely untouched.
        orch.EnqueueCommand(new CommandEnvelope(
            "plant-estop", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null,
            CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>()));

        var r2 = await orch.StepTickAsync();
        var tur1AfterPlant = r2.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        var tur2AfterPlant = r2.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-002");

        Assert.False(tur1AfterPlant.EmergencyStopLockout);
        Assert.False(tur1AfterPlant.BreakerClosed);
        Assert.True(tur1AfterPlant.ParkedByOperator || tur1AfterPlant.TransitionPhase != TurbineTransitionPhase.NONE);
        Assert.True(tur2AfterPlant.LotoLocked);
        Assert.False(tur2AfterPlant.EmergencyStopLockout);
        Assert.Equal(TurbineOperationalState.LOTO_MAINTENANCE, tur2AfterPlant.OperationalState);
    }

    [Fact]
    public async Task Elec402_RequiresManualSpinDownBeforeLoto_WhileCatastrophicFireAndEStopAllowImmediateLoto()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var elec402Unit = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-001",
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            GroundFaultAlarm = true,
            BreakerClosed = false,
            ParkedByOperator = false,
            LotoLocked = false,
            CatastrophicFailure = false,
            NacelleFireActive = false,
            EmergencyStopLockout = false
        };
        var catastrophicUnit = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-002",
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            BreakerClosed = false,
            ParkedByOperator = false,
            LotoLocked = false,
            CatastrophicFailure = true
        };
        var fireUnit = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "TUR-003",
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            BreakerClosed = false,
            ParkedByOperator = false,
            LotoLocked = false,
            NacelleFireActive = true
        };
        var initial = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [elec402Unit, catastrophicUnit, fireUnit] } };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)
        ];

        await using var orch = new SimulationOrchestrator(42059UL, 1, initial, engines, enforceWallClockWatchdog: false);

        // 1. Direct LOTO on unparked ELEC-402 TUR-001 must be rejected (LOTO-202), while catastrophic TUR-002 and fire TUR-003 allow immediate LOTO.
        orch.EnqueueCommand(new CommandEnvelope(
            "loto-elec-early", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            "loto-catastrophic", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-002",
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        orch.EnqueueCommand(new CommandEnvelope(
            "loto-fire", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-003",
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));

        var r1 = await orch.StepTickAsync();
        Assert.Contains(r1.EmittedEvents, e => e.EventType == "LOTO_REQUIRES_PARK_FIRST" && e.AlarmCode == "LOTO-202" && e.TargetEntityId == "TUR-001");

        // 2. Manual Spin-Down / Park on ELEC-402 TUR-001 (while rotor is still turning) executes the staged spin-down sequence cleanly and parks the unit.
        orch.EnqueueCommand(new CommandEnvelope(
            "park-elec", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));

        var rParkStart = await orch.StepTickAsync();
        var t1SpinningDown = rParkStart.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.Equal(TurbineTransitionPhase.SPINNING_DOWN_PITCH, t1SpinningDown.TransitionPhase);

        // Complete tick 3 of catastrophic/fire LOTO on TUR-002/003 and remaining spin-down ticks on TUR-001.
        var r3 = await orch.StepTickAsync();
        Assert.False(r3.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").LotoLocked);
        Assert.True(r3.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-002").LotoLocked);
        Assert.True(r3.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-003").LotoLocked);

        for (int i = 0; i < 6; i++) await orch.StepTickAsync();
        var t1Parked = orch.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.Equal(TurbineTransitionPhase.NONE, t1Parked.TransitionPhase);
        Assert.True(t1Parked.ParkedByOperator);
        Assert.False(t1Parked.BreakerClosed);

        // 3. Now that TUR-001 is manually parked, LOTO engagement succeeds cleanly!
        orch.EnqueueCommand(new CommandEnvelope(
            "loto-elec-after-park", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        await orch.StepTickAsync();
        await orch.StepTickAsync();
        var rLoto = await orch.StepTickAsync();
        var t1Loto = rLoto.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.True(t1Loto.LotoLocked);
        Assert.Equal(TurbineOperationalState.LOTO_MAINTENANCE, t1Loto.OperationalState);
    }
}
