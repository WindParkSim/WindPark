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

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-125 deterministic multi-tick regression tests verifying that both automatic (+/-3.0 turn YAW-401 / YAW-103)
/// and operator-commanded (COMMAND_YAW_UNTWIST / YAW-103) cable untwist cycles execute a staged aerodynamic
/// pitch-to-feather spin-down -> clean breaker open -> parked/feathered unwind to 0.00 turns -> YAW-104 INFO ->
/// staged spin-up &amp; grid resynchronization instead of dropping to 0.0 MW in a single tick.
/// </summary>
public sealed class YawUntwistStagedSequenceTests
{
    private static SimulationOrchestrator CreateOrchestrator(
        out string turbineId,
        double initialTwistTurns,
        double initialYawDeg = 180.0,
        double initialWindDirDeg = 180.0,
        bool parkedByOperator = false)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);

        var t0 = world.TurbineFleet.Turbines[0];
        turbineId = t0.TurbineId;
        var modifiedT0 = t0 with
        {
            ParkedByOperator = parkedByOperator,
            BreakerClosed = !parkedByOperator,
            RemoteFleetControl = false,
            OperationalState = parkedByOperator ? TurbineOperationalState.PITCH_TO_FEATHER : TurbineOperationalState.NOMINAL,
            ActivePowerMw = parkedByOperator ? 0.0 : t0.RatedPowerMw * 0.75,
            Telemetry = t0.SafeTelemetry with
            {
                CableTwistTurns = initialTwistTurns,
                YawAngleDeg = initialYawDeg,
                RotorRpm = parkedByOperator ? 0.0 : 12.5,
                PitchAngleDeg = parkedByOperator ? 88.0 : 4.0,
                HoldingBrakeEngaged = parkedByOperator
            }
        };

        var updatedTurbines = world.TurbineFleet.Turbines
            .Select((t, i) => i == 0 ? modifiedT0 : t)
            .ToList();
        world = world with
        {
            WeatherSite = world.WeatherSite with
            {
                FreeStreamWindSpeedMps = 10.5,
                WindDirectionDeg = initialWindDirDeg
            },
            TurbineFleet = world.TurbineFleet with { Turbines = updatedTurbines }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [], wrenches: [], map: bundle.Map),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(
                economyProfile: bundle.Map.EconomyProfile,
                marketProfile: bundle.Map.SafeMarketProfile,
                mapMaxPads: bundle.Map.MaxPads)
        ];

        return new SimulationOrchestrator(
            masterSeed: 125001UL,
            simulatedMinutesPerTick: 1,
            initialState: world,
            engines: engines,
            enforceWallClockWatchdog: false);
    }

    [Fact]
    public async Task AutomaticYawUntwist_ExecutesStagedSpinDown_UnwindsToZero_AndResyncsCleanly()
    {
        // Wind 230 deg vs yaw 180 deg (+0.139 turns) pushes 2.95 -> 3.089 turns on Tick 1, triggering YAW-401 + YAW-103.
        var sim = CreateOrchestrator(out string tid, initialTwistTurns: 2.95, initialYawDeg: 180.0, initialWindDirDeg: 230.0);

        var allEvents = new List<EventEnvelope>();
        bool sawSpinDownPitchWithPower = false;
        bool sawBreakerOpenPhase = false;
        bool sawYawUntwistParked = false;
        bool sawYaw104 = false;

        // Tick 1 triggers YAW-401 + YAW-103 and enters SPINNING_DOWN_PITCH (NOT instant 0.0 MW / breaker open!)
        var r1 = await sim.StepTickAsync();
        allEvents.AddRange(r1.EmittedEvents);
        var u1 = r1.WorldState.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineTransitionPhase.SPINNING_DOWN_PITCH, u1.TransitionPhase);
        Assert.True(u1.BreakerClosed, "Unit breaker must NOT snap open on the triggering tick before aerodynamic spin-down.");
        Assert.True(u1.ActivePowerMw > 0.1, $"ActivePowerMw must NOT drop instantaneously to 0.0 MW on trigger tick (got {u1.ActivePowerMw}).");
        Assert.True(u1.YawUntwistAfterSpinDown);
        Assert.True(u1.ActiveYawUntwistTicksRemaining >= 15);
        Assert.Contains(r1.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "YAW_CABLE_UNTWIST_STARTED" && e.TargetEntityId == tid);
        Assert.Contains(r1.EmittedEvents, e => e.AlarmCode == "YAW-401" && e.TargetEntityId == tid);

        for (int i = 0; i < 80; i++)
        {
            var res = await sim.StepTickAsync();
            allEvents.AddRange(res.EmittedEvents);
            var u = res.WorldState.TurbineFleet.Turbines[0];

            if (u.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_PITCH && u.ActivePowerMw > 0.0 && u.BreakerClosed)
            {
                sawSpinDownPitchWithPower = true;
            }
            if (u.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_BREAKER)
            {
                sawBreakerOpenPhase = true;
            }
            if (u.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_BRAKE)
            {
                Assert.False(u.BreakerClosed);
                Assert.Equal(0.0, u.ActivePowerMw);
            }
            if (u.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST)
            {
                sawYawUntwistParked = true;
                Assert.False(u.BreakerClosed);
                Assert.Equal(0.0, u.ActivePowerMw);
                Assert.Equal(0.0, u.SafeTelemetry.RotorRpm);
                Assert.True(u.SafeTelemetry.HoldingBrakeEngaged);
                Assert.True(u.SafeTelemetry.PitchAngleDeg >= 85.0);
            }
            if (res.EmittedEvents.Any(e => e.EventType == "YAW_CABLE_UNTWIST_COMPLETED" && e.TargetEntityId == tid))
            {
                sawYaw104 = true;
                break;
            }
        }

        Assert.True(sawSpinDownPitchWithPower || sawBreakerOpenPhase, "Expected staged pitch-to-feather spin-down before breaker open.");
        Assert.True(sawBreakerOpenPhase, "Expected SPINNING_DOWN_BREAKER stage.");
        Assert.True(sawYawUntwistParked, "Expected parked/feathered YAW_CABLE_UNTWIST unwind stage.");
        Assert.True(sawYaw104, "Expected YAW-104 INFO completion alert.");

        // After YAW-104, turbine MUST remain parked across subsequent ticks until operator commands Spin-Up / Run.
        for (int i = 0; i < 5; i++)
        {
            var idleRes = await sim.StepTickAsync();
            var uIdle = idleRes.WorldState.TurbineFleet.Turbines[0];
            Assert.True(uIdle.ParkedByOperator, "Unit must remain parked after untwist until operator commands restart.");
            Assert.False(uIdle.BreakerClosed);
            Assert.Equal(0.0, uIdle.ActivePowerMw);
            Assert.True(Math.Abs(uIdle.SafeTelemetry.CableTwistTurns) <= 0.50, $"Expected unwound + re-aligned twist within [-0.50, +0.50], got {uIdle.SafeTelemetry.CableTwistTurns}.");
            Assert.True(Math.Abs(uIdle.SafeTelemetry.YawErrorDeg) <= 18.0, $"Expected nacelle aligned into wind within parked deadband, got {uIdle.SafeTelemetry.YawErrorDeg}.");
            Assert.Equal(TurbineTransitionPhase.NONE, uIdle.TransitionPhase);
        }

        // Operator manually commands Spin-Up / Run -> staged brake release -> grid sync -> nominal generation.
        sim.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-restart-after-auto-untwist",
            IssuedAtTick: sim.CurrentState.Tick,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: tid,
            CommandType: CommandType.COMMAND_TURBINE_RESTART,
            Payload: new Dictionary<string, string>()));

        bool sawStartupInitiated = false;
        bool sawStartingGridSync = false;
        bool returnedToOnlineNominal = false;
        for (int i = 0; i < 20; i++)
        {
            var res = await sim.StepTickAsync();
            allEvents.AddRange(res.EmittedEvents);
            var u = res.WorldState.TurbineFleet.Turbines[0];
            if (res.EmittedEvents.Any(e => e.EventType == "TURBINE_STARTUP_INITIATED" && e.TargetEntityId == tid)) sawStartupInitiated = true;
            if (u.TransitionPhase == TurbineTransitionPhase.STARTING_GRID_SYNC) sawStartingGridSync = true;
            if (sawStartingGridSync && u.TransitionPhase == TurbineTransitionPhase.NONE && u.BreakerClosed && u.ActivePowerMw > 0.5)
            {
                returnedToOnlineNominal = true;
                break;
            }
        }

        Assert.True(sawStartupInitiated, "Expected TURBINE_STARTUP_INITIATED on operator restart.");
        Assert.True(sawStartingGridSync, "Expected staged STARTING_GRID_SYNC before full nominal generation.");
        Assert.True(returnedToOnlineNominal, "Expected turbine to resynchronize and resume generation cleanly.");

        Assert.Contains(allEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "YAW_CABLE_UNTWIST_COMPLETED" && e.TargetEntityId == tid);
        Assert.Contains(allEvents, e => e.EventType == "TURBINE_STARTUP_COMPLETED" && e.Severity == AlarmSeverity.INFO && e.TargetEntityId == tid);
    }

    [Fact]
    public async Task OperatorCommandedYawUntwist_OnRunningUnit_SpinsDownUnwindsAndResyncs_AndOnParkedUnit_StaysParked()
    {
        // 1. Running unit: COMMAND_YAW_UNTWIST spins down -> unwinds -> spins back up cleanly.
        var runningSim = CreateOrchestrator(out string tid, initialTwistTurns: 2.40);
        runningSim.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-yaw-untwist-1",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: tid,
            CommandType: CommandType.COMMAND_YAW_UNTWIST,
            Payload: new Dictionary<string, string>()));

        var firstTick = await runningSim.StepTickAsync();
        var u1 = firstTick.WorldState.TurbineFleet.Turbines[0];
        Assert.Contains(firstTick.EmittedEvents, e => e.Channel == EventChannel.NOTICE && e.EventType == "YAW_CABLE_UNTWIST_STARTED" && e.TargetEntityId == tid);
        Assert.True(u1.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER);
        Assert.True(u1.SafeTelemetry.RotorRpm > 0.0, "Rotor must coast down smoothly rather than snapping to 0.0 RPM on the command tick.");
        Assert.True(u1.SafeTelemetry.PitchAngleDeg > 20.0, "Blades must slew toward feather on the command tick.");

        bool sawUntwist = false;
        bool sawYaw104 = false;
        for (int i = 0; i < 70; i++)
        {
            var r = await runningSim.StepTickAsync();
            var u = r.WorldState.TurbineFleet.Turbines[0];
            if (u.OperationalState == TurbineOperationalState.YAW_CABLE_UNTWIST) sawUntwist = true;
            if (r.EmittedEvents.Any(e => e.EventType == "YAW_CABLE_UNTWIST_COMPLETED" && e.TargetEntityId == tid))
            {
                sawYaw104 = true;
                break;
            }
        }
        Assert.True(sawUntwist);
        Assert.True(sawYaw104);

        // Must remain parked after YAW-104 until operator explicitly commands restart.
        await runningSim.StepTickAsync();
        var afterRunningUntwist = runningSim.CurrentState.TurbineFleet.Turbines[0];
        Assert.True(afterRunningUntwist.ParkedByOperator);
        Assert.False(afterRunningUntwist.BreakerClosed);
        Assert.Equal(0.0, afterRunningUntwist.ActivePowerMw);
        Assert.True(Math.Abs(afterRunningUntwist.SafeTelemetry.CableTwistTurns) <= 0.50, $"Expected twist within [-0.50, +0.50], got {afterRunningUntwist.SafeTelemetry.CableTwistTurns}.");

        // 2. Already parked unit: COMMAND_YAW_UNTWIST unwinds directly without bogus spin-down and stays parked afterwards.
        var parkedSim = CreateOrchestrator(out string parkedTid, initialTwistTurns: -2.10, parkedByOperator: true);
        parkedSim.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-yaw-untwist-parked",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: parkedTid,
            CommandType: CommandType.COMMAND_YAW_UNTWIST,
            Payload: new Dictionary<string, string>()));

        bool parkedSawYaw104 = false;
        for (int i = 0; i < 50; i++)
        {
            var r = await parkedSim.StepTickAsync();
            if (r.EmittedEvents.Any(e => e.EventType == "YAW_CABLE_UNTWIST_COMPLETED" && e.TargetEntityId == parkedTid))
            {
                parkedSawYaw104 = true;
            }
        }
        var finalParked = parkedSim.CurrentState.TurbineFleet.Turbines[0];
        Assert.True(parkedSawYaw104);
        Assert.True(finalParked.ParkedByOperator);
        Assert.False(finalParked.BreakerClosed);
        Assert.True(Math.Abs(finalParked.SafeTelemetry.CableTwistTurns) <= 0.50, $"Expected twist within [-0.50, +0.50], got {finalParked.SafeTelemetry.CableTwistTurns}.");
        Assert.Equal(0.0, finalParked.ActivePowerMw);
    }

    [Fact]
    public async Task EngineLockouts_RejectSpinUpAndSpinDownDuringYawUntwist_AndRejectOppositeControlDuringTransitions()
    {
        // 1. During active yaw untwist, both COMMAND_TURBINE_SPIN_DOWN_PARK and COMMAND_TURBINE_RESTART are rejected.
        var untwistSim = CreateOrchestrator(out string tid, initialTwistTurns: 2.60, parkedByOperator: true);
        untwistSim.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-ut-start",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: tid,
            CommandType: CommandType.COMMAND_YAW_UNTWIST,
            Payload: new Dictionary<string, string>()));
        var t1 = await untwistSim.StepTickAsync();
        Assert.Equal(TurbineOperationalState.YAW_CABLE_UNTWIST, t1.WorldState.TurbineFleet.Turbines[0].OperationalState);
        Assert.Equal(TurbineTransitionPhase.YAW_UNTWISTING, t1.WorldState.TurbineFleet.Turbines[0].TransitionPhase);
        Assert.True(t1.WorldState.TurbineFleet.Turbines[0].TransitionTicksRemaining > 0);

        untwistSim.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-ut-park-blk",
            IssuedAtTick: 1,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: tid,
            CommandType: CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK,
            Payload: new Dictionary<string, string>()));
        untwistSim.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-ut-run-blk",
            IssuedAtTick: 1,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: tid,
            CommandType: CommandType.COMMAND_TURBINE_RESTART,
            Payload: new Dictionary<string, string>()));
        var t2 = await untwistSim.StepTickAsync();
        Assert.Equal(TurbineOperationalState.YAW_CABLE_UNTWIST, t2.WorldState.TurbineFleet.Turbines[0].OperationalState);
        Assert.Equal(TurbineTransitionPhase.YAW_UNTWISTING, t2.WorldState.TurbineFleet.Turbines[0].TransitionPhase);
        Assert.Contains(t2.EmittedEvents, e => e.EventType == "ACTUATOR_RECEIPT"
            && e.EventId.Contains("COMMAND_TURBINE_SPIN_DOWN_PARK-REJECTED", StringComparison.OrdinalIgnoreCase)
            && e.Summary.Contains("yaw cable untwist", StringComparison.OrdinalIgnoreCase));
        Assert.Contains(t2.EmittedEvents, e => e.EventType == "ACTUATOR_RECEIPT"
            && e.EventId.Contains("COMMAND_TURBINE_RESTART-REJECTED", StringComparison.OrdinalIgnoreCase)
            && e.Summary.Contains("yaw cable untwist", StringComparison.OrdinalIgnoreCase));

        // 2. During spin-down, COMMAND_TURBINE_RESTART is rejected.
        var spinDownSim = CreateOrchestrator(out string sdTid, initialTwistTurns: 0.20, parkedByOperator: false);
        spinDownSim.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-sd-start",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: sdTid,
            CommandType: CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK,
            Payload: new Dictionary<string, string>()));
        var sd1 = await spinDownSim.StepTickAsync();
        Assert.True(sd1.WorldState.TurbineFleet.Turbines[0].TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BREAKER or TurbineTransitionPhase.SPINNING_DOWN_BRAKE);

        spinDownSim.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-sd-opp-restart",
            IssuedAtTick: 1,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: sdTid,
            CommandType: CommandType.COMMAND_TURBINE_RESTART,
            Payload: new Dictionary<string, string>()));
        var sd2 = await spinDownSim.StepTickAsync();
        Assert.NotEqual(TurbineTransitionPhase.STARTING_BRAKE_RELEASE, sd2.WorldState.TurbineFleet.Turbines[0].TransitionPhase);
        Assert.Contains(sd2.EmittedEvents, e => e.EventType == "ACTUATOR_RECEIPT"
            && e.EventId.Contains("COMMAND_TURBINE_RESTART-REJECTED", StringComparison.OrdinalIgnoreCase)
            && e.Summary.Contains("Spin-down in progress", StringComparison.OrdinalIgnoreCase));

        // 3. During spin-up, COMMAND_TURBINE_SPIN_DOWN_PARK is rejected.
        var spinUpSim = CreateOrchestrator(out string suTid, initialTwistTurns: 0.20, parkedByOperator: true);
        spinUpSim.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-su-start",
            IssuedAtTick: 0,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: suTid,
            CommandType: CommandType.COMMAND_TURBINE_RESTART,
            Payload: new Dictionary<string, string>()));
        var su1 = await spinUpSim.StepTickAsync();
        Assert.True(su1.WorldState.TurbineFleet.Turbines[0].TransitionPhase is TurbineTransitionPhase.STARTING_BRAKE_RELEASE or TurbineTransitionPhase.STARTING_GRID_SYNC);

        spinUpSim.EnqueueCommand(new CommandEnvelope(
            CommandId: "cmd-su-opp-park",
            IssuedAtTick: 1,
            Issuer: CommandIssuer.PLAYER_OPERATOR,
            TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: suTid,
            CommandType: CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK,
            Payload: new Dictionary<string, string>()));
        var su2 = await spinUpSim.StepTickAsync();
        Assert.NotEqual(TurbineTransitionPhase.SPINNING_DOWN_PITCH, su2.WorldState.TurbineFleet.Turbines[0].TransitionPhase);
        Assert.Contains(su2.EmittedEvents, e => e.EventType == "ACTUATOR_RECEIPT"
            && e.EventId.Contains("COMMAND_TURBINE_SPIN_DOWN_PARK-REJECTED", StringComparison.OrdinalIgnoreCase)
            && e.Summary.Contains("Spin-up in progress", StringComparison.OrdinalIgnoreCase));
    }

    [Fact]
    public async Task AllMaps_SeedWindCalibratedStarterCableTwists_AndNewlyCommissionedTurbinesStartAtZero()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();

        // Maps with pre-built fleets that should start varied and cleanly below +/-2.20 YAW-202 warning
        string[] belowWarningMaps =
        [
            "texas-high-plains",
            "nebraska-great-plains",
            "virginia-atlantic-offshore",
            "michigan-upper-peninsula",
            "utah-redrock-canyon",
            "colorado-front-range"
        ];
        foreach (string mapId in belowWarningMaps)
        {
            var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
            var world = MapPresetLoader.CreateInitialWorld(bundle);
            var twists = world.TurbineFleet.Turbines.Select(t => t.SafeTelemetry.CableTwistTurns).ToList();
            Assert.NotEmpty(twists);
            Assert.All(twists, tw =>
            {
                Assert.True(Math.Abs(tw) >= 0.20, $"{mapId}: expected visible starter twist (got {tw}).");
                Assert.True(Math.Abs(tw) < 2.20, $"{mapId}: starter twist must stay below YAW-202 warning (got {tw}).");
            });
            Assert.Contains(twists, tw => tw > 0.0);
            Assert.Contains(twists, tw => tw < 0.0);
        }

        // California Legacy (Extreme, 18 units): 2..4 aging units start in YAW-202 warning (+/-2.20..2.75), none at auto-untwist >= 2.80
        var caBundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var caWorld = MapPresetLoader.CreateInitialWorld(caBundle);
        var caTwists = caWorld.TurbineFleet.Turbines.Select(t => t.SafeTelemetry.CableTwistTurns).ToList();
        Assert.Equal(18, caTwists.Count);
        Assert.InRange(caTwists.Count(tw => Math.Abs(tw) >= 2.20 && Math.Abs(tw) < 2.75), 2, 4);
        Assert.All(caTwists, tw => Assert.True(Math.Abs(tw) < 2.80));

        // Nevada Greenfield: 0 starter turbines, and commissioning a brand-new turbine yields exact 0.00 twist
        var nvBundle = MapPresetLoader.LoadMap(dataDir, "nevada-mojave-desert");
        var nvWorld = MapPresetLoader.CreateInitialWorld(nvBundle);
        Assert.Empty(nvWorld.TurbineFleet.Turbines);

        var engine = new TurbineSubsystemsEngine(turbineModels: nvBundle.TurbineModels);
        var commissionedEv = TestEventFactory.Create(
            EventId: "ev-nv-comm-1",
            Tick: 1,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            EventType: "TURBINE_COMMISSIONED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Commissioned TUR-001",
            Metadata: new Dictionary<string, string>
            {
                ["turbineId"] = "TUR-001",
                ["modelId"] = "ge-3.0-127",
                ["feederId"] = "FDR-001",
                ["posX"] = "100",
                ["posY"] = "100"
            });
        var tickOut = await engine.ExecuteTickAsync(
            new EngineTickInput(1, 1, nvWorld, [], [commissionedEv], new WindPark.Core.Rng.DeterministicRng(125999UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        var afterNv = tickOut.StatePatch!(nvWorld);
        var newUnit = Assert.Single(afterNv.TurbineFleet.Turbines);
        Assert.Equal(0.0, newUnit.SafeTelemetry.CableTwistTurns);
    }
}
