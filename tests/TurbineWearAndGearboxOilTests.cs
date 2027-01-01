using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

public sealed class TurbineWearAndGearboxOilTests
{
    [Fact]
    public async Task LeadingEdgeTurbine_WearsAndConsumesGearboxOilFasterThanTrailingWakeTurbine()
    {
        // Wind from 240 deg (WSW) blows toward ENE (+X, +Y). Place t-lead upwind and t-trail directly downwind in its wake.
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        baseWorld = baseWorld with { WeatherSite = baseWorld.WeatherSite with { FreeStreamWindSpeedMps = 10.5 } };
        var sharedTel = new TurbineComponentTelemetry(GearboxOilLevelPct: 90.0, GearboxWearPct: 5.0);
        var lead = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "t-lead",
            Position = new Point2D(0.0, 0.0),
            Archetype = DrivetrainArchetype.GEARED_DFIG,
            Telemetry = sharedTel
        };
        var trail = baseWorld.TurbineFleet.Turbines[0] with
        {
            TurbineId = "t-trail",
            Position = new Point2D(346.4, 200.0), // 400m directly downwind along 60 deg vector from 240 deg wind
            Archetype = DrivetrainArchetype.GEARED_DFIG,
            Telemetry = sharedTel
        };

        var initial = baseWorld with
        {
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [lead, trail] }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)
        ];

        // Simulate 3 full days (72 ticks at 60 sim min/tick)
        await using var orchestrator = new SimulationOrchestrator(42019UL, 60, initial, engines, enforceWallClockWatchdog: false);
        for (int i = 0; i < 72; i++)
        {
            await orchestrator.StepTickAsync();
        }

        var tLead = orchestrator.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "t-lead");
        var tTrail = orchestrator.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "t-trail");

        Assert.Equal(WindExposureTier.LEADING_EDGE, tLead.WindExposureTier);
        Assert.Equal(WindExposureTier.TRAILING_WAKE, tTrail.WindExposureTier);
        Assert.True(tLead.WearRateMultiplier > tTrail.WearRateMultiplier,
            $"Expected leading-edge wear ({tLead.WearRateMultiplier}) > trailing-wake wear ({tTrail.WearRateMultiplier}).");
        Assert.True(tLead.SafeTelemetry.GearboxOilLevelPct < tTrail.SafeTelemetry.GearboxOilLevelPct,
            $"Expected leading-edge oil ({tLead.SafeTelemetry.GearboxOilLevelPct:F2}%) < trailing-wake oil ({tTrail.SafeTelemetry.GearboxOilLevelPct:F2}%).");
        Assert.True(tLead.SafeTelemetry.GearboxWearPct > tTrail.SafeTelemetry.GearboxWearPct);
    }

    [Fact]
    public async Task IgnoredGearboxOilOverWeeks_EscalatesLowToCriticalToCatastrophicOrFire_AndRecoversOnDrivetrainService()
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        baseWorld = baseWorld with { WeatherSite = baseWorld.WeatherSite with { FreeStreamWindSpeedMps = 11.0 } };
        var t1 = baseWorld.TurbineFleet.Turbines[0] with
        {
            Archetype = DrivetrainArchetype.GEARED_DFIG,
            Telemetry = new TurbineComponentTelemetry(GearboxOilLevelPct: 95.0, GearboxWearPct: 4.0)
        };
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

        // 60 simulated minutes per tick -> 168 ticks = 1 week, up to 1,200 ticks = ~7 simulated weeks.
        await using var orchestrator = new SimulationOrchestrator(42019UL, 60, initial, engines, enforceWallClockWatchdog: false);

        long? lowOilTick = null;
        long? criticalOilTick = null;
        long? catastrophicTick = null;
        string? catastrophicCode = null;

        for (int i = 0; i < 1200; i++)
        {
            var r = await orchestrator.StepTickAsync();
            foreach (var ev in r.EmittedEvents)
            {
                if (ev.AlarmCode == "GEAR-201" && ev.Severity == AlarmSeverity.WARNING && lowOilTick is null)
                {
                    lowOilTick = r.Tick;
                }
                else if (ev.AlarmCode == "GEAR-401" && ev.Severity == AlarmSeverity.CRITICAL && criticalOilTick is null)
                {
                    criticalOilTick = r.Tick;
                }
                else if (ev.AlarmCode is "GEAR-501" or "FIRE-901" && ev.Severity == AlarmSeverity.EMERGENCY && catastrophicTick is null)
                {
                    catastrophicTick = r.Tick;
                    catastrophicCode = ev.AlarmCode;
                }
            }

            if (catastrophicTick is not null)
            {
                break;
            }
        }

        // Verify full multi-week ordered progression: takes multiple weeks (> 168 hours = 1 week), and fires Low -> Critical -> Catastrophic/Fire!
        Assert.NotNull(lowOilTick);
        Assert.NotNull(criticalOilTick);
        Assert.NotNull(catastrophicTick);
        Assert.True(lowOilTick > 240, $"Expected LOW GEAR OIL warning only after multi-week wear, occurred at {lowOilTick} hours.");
        Assert.True(lowOilTick < criticalOilTick && criticalOilTick < catastrophicTick,
            $"Expected strict escalation order: Low ({lowOilTick}) < Critical ({criticalOilTick}) < Catastrophic ({catastrophicTick}).");

        var failedUnit = orchestrator.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.True(failedUnit.CatastrophicFailure);
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, failedUnit.OperationalState);
        Assert.Equal(0.0, failedUnit.ActivePowerMw);
        if (catastrophicCode == "FIRE-901")
        {
            Assert.True(failedUnit.NacelleFireActive);
        }

        // PLC reboot (2 ticks) MUST NOT clear a physical catastrophic gearbox seizure or fire.
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "reboot-wont-fix", orchestrator.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS,
            "TUR-001", CommandType.REBOOT_TURBINE_CONTROLLER, new Dictionary<string, string>()));
        await orchestrator.StepTickAsync();
        await orchestrator.StepTickAsync();
        await orchestrator.StepTickAsync();
        Assert.True(orchestrator.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001").CatastrophicFailure);

        // Dispatching a DRIVETRAIN_GEARBOX service crew + engaging LOTO refills oil to 100%, clears failure/fire, updates LastServiceDay, and resumes generation after LOTO removal & restart!
        int dayBeforeRepair = orchestrator.CurrentState.WeatherSite.DayNumber;
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "loto-drivetrain", orchestrator.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS,
            "TUR-001", CommandType.ENGAGE_TURBINE_LOTO, new Dictionary<string, string>()));
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "svc-drivetrain", orchestrator.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY,
            "TUR-001", CommandType.CREATE_WORK_ORDER, new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                ["workType"] = nameof(WorkOrderType.MAJOR_COMPONENT_SWAP),
                ["schedulingMode"] = nameof(WorkSchedulingMode.EMERGENCY_EXPEDITED)
            }));

        for (int i = 0; i < 12; i++)
        {
            await orchestrator.StepTickAsync();
        }

        // Remove LOTO manually once crew finishes (3-tick verification) and restart turbine!
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "rm-loto-drivetrain", orchestrator.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS,
            "TUR-001", CommandType.REMOVE_TURBINE_LOTO, new Dictionary<string, string>()));
        await orchestrator.StepTickAsync();
        await orchestrator.StepTickAsync();
        await orchestrator.StepTickAsync();
        orchestrator.EnqueueCommand(new CommandEnvelope(
            "restart-drivetrain", orchestrator.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS,
            "TUR-001", CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
        for (int i = 0; i < 8; i++)
        {
            await orchestrator.StepTickAsync();
        }

        var recovered = orchestrator.CurrentState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");
        Assert.False(recovered.CatastrophicFailure);
        Assert.False(recovered.NacelleFireActive);
        Assert.True(recovered.SafeTelemetry.GearboxOilLevelPct > 95.0);
        Assert.True(recovered.LastServiceDay >= dayBeforeRepair);
        Assert.True(recovered.ActivePowerMw > 0.0, "Turbine should resume power generation after drivetrain overhaul.");
    }

    [Fact]
    public async Task EmergencyStop_SlamsBrakeAndHasApproxFivePercentFireChanceDuringHighWinds()
    {
        // 1. Calm wind (9.5 m/s): E-STOP parks & opens breaker with 0% fire risk across 50 seeds.
        for (ulong seed = 1; seed <= 50; seed++)
        {
            var calmWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
            calmWorld = calmWorld with { WeatherSite = calmWorld.WeatherSite with { FreeStreamWindSpeedMps = 9.5 } };
            ISimulationEngine[] calmEngines = [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)];
            await using var orch = new SimulationOrchestrator(seed, 1, calmWorld, calmEngines, enforceWallClockWatchdog: false);

            orch.EnqueueCommand(new CommandEnvelope(
                "estop-calm", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
                CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
            var r = await orch.StepTickAsync();
            var t1 = r.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");

            Assert.False(t1.NacelleFireActive);
            Assert.False(t1.BreakerClosed);
            Assert.Equal(0.0, t1.ActivePowerMw);
            Assert.Contains(r.EmittedEvents, e => e.AlarmCode == "BRAKE-201");
        }

        // 2. High wind (16.5 m/s): E-STOP triggers FIRE-902 at ~5% probability across 400 deterministic seeds.
        int highWindFires = 0;
        const int trials = 400;
        for (ulong seed = 1; seed <= trials; seed++)
        {
            var highWindWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
            highWindWorld = highWindWorld with { WeatherSite = highWindWorld.WeatherSite with { FreeStreamWindSpeedMps = 16.5 } };
            ISimulationEngine[] engines = [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false)];
            await using var orch = new SimulationOrchestrator(seed * 7919UL, 1, highWindWorld, engines, enforceWallClockWatchdog: false);

            orch.EnqueueCommand(new CommandEnvelope(
                "estop-high", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
                CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
            var r = await orch.StepTickAsync();
            var t1 = r.WorldState.TurbineFleet.Turbines.Single(t => t.TurbineId == "TUR-001");

            if (t1.NacelleFireActive)
            {
                highWindFires++;
                Assert.True(t1.CatastrophicFailure);
                Assert.Contains(r.EmittedEvents, e => e.AlarmCode == "FIRE-902" && e.Severity == AlarmSeverity.EMERGENCY);
            }
        }

        // Expected ~20 fires out of 400 (5%); verify realistic 5% band (8..36).
        Assert.InRange(highWindFires, 8, 36);
    }
}
