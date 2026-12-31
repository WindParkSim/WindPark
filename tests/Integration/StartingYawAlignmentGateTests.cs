using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-134 Wave 1C deterministic tests verifying the pre-start wind-envelope alignment gate:
/// STARTING_YAW_ALIGNMENT holds blades feathered and brake engaged when |yawError| &gt; 15 deg,
/// respects cable-twist-aware direction selection, transitions to STARTING_BRAKE_RELEASE once
/// |yawError| &lt;= 10 deg, projects ACTION_BTN:TURBINE:SPIN_UP_RUN ETA, and enforces lockouts.
/// </summary>
public sealed class StartingYawAlignmentGateTests
{
    private static (SimulationWorldState World, TurbineSubsystemsEngine Engine) CreateSetup(
        double windDirectionDeg,
        double initialYawDeg,
        double initialTwistTurns = 0.0,
        bool lotoLocked = false,
        AuxBusSource auxBusSource = AuxBusSource.GRID_STATION_SERVICE)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);
        var template = baseWorld.TurbineFleet.Turbines[0];
        var model = bundle.TurbineModels[template.ModelId];

        TurbineLockoutReason lockouts = TurbineLockoutReason.OperatorParked;
        if (lotoLocked) lockouts |= TurbineLockoutReason.Loto;

        var unit = template with
        {
            TurbineId = "TUR-001",
            ModelId = model.ModelId,
            Archetype = model.Archetype,
            RatedPowerMw = model.RatedPowerMw,
            RotorDiameterM = model.RotorDiameterM,
            OperationalState = lotoLocked ? TurbineOperationalState.LOTO_MAINTENANCE : TurbineOperationalState.PITCH_TO_FEATHER,
            BreakerClosed = false,
            LockoutReasons = lockouts,
            ActivePowerMw = 0.0,
            Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", model.Archetype, 1, model.EffectiveCapabilities).ToList(),
            Telemetry = template.SafeTelemetry with
            {
                YawAngleDeg = initialYawDeg,
                YawErrorDeg = TurbineSubsystemsEngine.ComputeYawErrorDeg(initialYawDeg, windDirectionDeg),
                CableTwistTurns = initialTwistTurns,
                RotorRpm = 0.0,
                PitchAngleDeg = 88.0,
                HoldingBrakeEngaged = true
            }
        };

        var world = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                FreeStreamWindSpeedMps = 10.5,
                WindDirectionDeg = windDirectionDeg,
                DayNumber = 1,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["TUR-001"] = new(10.5, 0.0, 0.12, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [unit] },
            PlantBessGrid = baseWorld.PlantBessGrid with
            {
                AuxBusSource = auxBusSource,
                UtilityBlackoutActive = auxBusSource == AuxBusSource.DE_ENERGIZED
            }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        return (world, engine);
    }

    private static async Task<(SimulationWorldState State, IReadOnlyList<EventEnvelope> Events)> StepAsync(
        TurbineSubsystemsEngine engine,
        SimulationWorldState world,
        long tick,
        params CommandEnvelope[] commands)
    {
        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(
                tick,
                1,
                world,
                commands,
                [],
                new DeterministicRng(134300UL + (ulong)tick, "engine-turbine-subsystems", tick)),
            CancellationToken.None);
        return (output.StatePatch!(world), output.EmittedEvents);
    }

    private static CommandEnvelope RestartCmd(long tick) => new(
        $"cmd-start-{tick}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
        CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>());

    private static CommandEnvelope ParkCmd(long tick) => new(
        $"cmd-park-{tick}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
        CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>());

    private static CommandEnvelope RemoveLotoCmd(long tick) => new(
        $"cmd-unloto-{tick}", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
        CommandType.REMOVE_TURBINE_LOTO, new Dictionary<string, string>());

    [Fact]
    public async Task LotoWindShiftRestart_EntersStartingYawAlignment_HoldsFeatheredAndBraked_ThenReleasesBrake()
    {
        // 1. Turbine sits under LOTO at 180 deg while wind shifts +120 deg to 300 deg.
        var (world, engine) = CreateSetup(windDirectionDeg: 300.0, initialYawDeg: 180.0, initialTwistTurns: 0.10, lotoLocked: true);
        (world, _) = await StepAsync(engine, world, 1);
        Assert.Equal(180.0, world.TurbineFleet.Turbines[0].SafeTelemetry.YawAngleDeg);
        Assert.Equal(-120.0, world.TurbineFleet.Turbines[0].SafeTelemetry.YawErrorDeg);

        // 2. Remove LOTO (3-tick verification transition) and then command Spin-Up / Run -> enters STARTING_YAW_ALIGNMENT.
        (world, _) = await StepAsync(engine, world, 2, RemoveLotoCmd(1));
        (world, _) = await StepAsync(engine, world, 3);
        (world, _) = await StepAsync(engine, world, 4);
        Assert.False(world.TurbineFleet.Turbines[0].LotoLocked);
        (world, var ev2) = await StepAsync(engine, world, 5, RestartCmd(4));
        var u2 = world.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineTransitionPhase.STARTING_YAW_ALIGNMENT, u2.TransitionPhase);
        Assert.True(u2.SafeTelemetry.HoldingBrakeEngaged);
        Assert.Equal(88.0, u2.SafeTelemetry.PitchAngleDeg);
        Assert.Equal(0.0, u2.SafeTelemetry.RotorRpm);
        Assert.False(u2.BreakerClosed);
        Assert.True(u2.TransitionTicksRemaining >= 1);

        // ActionButton ETA projects SPIN_UP_RUN as EXECUTING.
        var snap2 = ScadaSnapshotProjector.Project(world, ev2, []);
        var spinUpAct = Assert.Single(snap2.ActiveActuators!, a => a.ActionBtnTag == "ACTION_BTN:TURBINE:SPIN_UP_RUN");
        Assert.Equal(ActuatorProgressState.EXECUTING, spinUpAct.ProgressState);
        Assert.True(spinUpAct.EstimatedTicksRemaining >= 1);

        // Conflicting Spin-Down/Park command is rejected during STARTING_YAW_ALIGNMENT.
        (world, var ev3) = await StepAsync(engine, world, 3, ParkCmd(2));
        Assert.Equal(TurbineTransitionPhase.STARTING_YAW_ALIGNMENT, world.TurbineFleet.Turbines[0].TransitionPhase);
        Assert.Contains(ev3, e => e.EventType == "ACTUATOR_RECEIPT"
            && e.EventId.Contains("COMMAND_TURBINE_SPIN_DOWN_PARK-REJECTED", StringComparison.OrdinalIgnoreCase));

        // 3. Continue stepping until |yawError| <= 10 deg -> transitions cleanly to STARTING_BRAKE_RELEASE -> online.
        bool sawBrakeRelease = false;
        bool sawGridSync = false;
        for (int t = 4; t <= 16; t++)
        {
            (world, _) = await StepAsync(engine, world, t);
            var u = world.TurbineFleet.Turbines[0];
            if (u.TransitionPhase == TurbineTransitionPhase.STARTING_YAW_ALIGNMENT)
            {
                Assert.True(u.SafeTelemetry.HoldingBrakeEngaged);
                Assert.Equal(88.0, u.SafeTelemetry.PitchAngleDeg);
                Assert.Equal(0.0, u.SafeTelemetry.RotorRpm);
            }
            else if (u.TransitionPhase == TurbineTransitionPhase.STARTING_BRAKE_RELEASE)
            {
                if (!sawBrakeRelease)
                {
                    Assert.True(Math.Abs(u.SafeTelemetry.YawErrorDeg) <= TurbineSubsystemsEngine.PreStartYawAlignExitDeg);
                }
                sawBrakeRelease = true;
            }
            else if (u.TransitionPhase == TurbineTransitionPhase.STARTING_GRID_SYNC)
            {
                sawGridSync = true;
            }
            else if (sawGridSync && u.BreakerClosed && u.ActivePowerMw > 0.1)
            {
                break;
            }
        }

        Assert.True(sawBrakeRelease);
        Assert.True(sawGridSync);
        Assert.True(world.TurbineFleet.Turbines[0].BreakerClosed);
        Assert.True(world.TurbineFleet.Turbines[0].ActivePowerMw > 0.1);
    }

    [Fact]
    public async Task SmallInitialMisalignment_Inside15DegEnvelope_SkipsYawAlignStraightToBrakeRelease()
    {
        var (world, engine) = CreateSetup(windDirectionDeg: 192.0, initialYawDeg: 180.0);
        (world, var events) = await StepAsync(engine, world, 1, RestartCmd(0));
        // On a 1-tick brake-release model, Tick 1 enters STARTING_BRAKE_RELEASE and advances directly to STARTING_GRID_SYNC.
        Assert.Contains(events, e => e.EventType == "TURBINE_STARTUP_INITIATED"
            && e.Summary.Contains("Releasing holding brake", StringComparison.OrdinalIgnoreCase));
        Assert.NotEqual(TurbineTransitionPhase.STARTING_YAW_ALIGNMENT, world.TurbineFleet.Turbines[0].TransitionPhase);
        Assert.True(world.TurbineFleet.Turbines[0].TransitionPhase is TurbineTransitionPhase.STARTING_BRAKE_RELEASE or TurbineTransitionPhase.STARTING_GRID_SYNC);
    }

    [Fact]
    public async Task PreStartYawAlignment_NearCableTwistLimit_ChoosesOppositeUnwindingDirection()
    {
        // Twist = +2.70, yaw = 180 deg, wind = 240 deg:
        // Shortest path (+60 deg CW) would push twist to +2.867 (> 2.8 limit), so planner must pick -300 deg CCW.
        var (delta, _) = TurbineSubsystemsEngine.ComputePreStartYawAlignmentPlan(
            currentYawDeg: 180.0,
            currentCableTwistTurns: 2.70,
            windDirectionDeg: 240.0);
        Assert.True(delta < 0.0, $"Expected CCW unwind direction, got {delta}");

        var (world, engine) = CreateSetup(windDirectionDeg: 240.0, initialYawDeg: 180.0, initialTwistTurns: 2.70);
        (world, _) = await StepAsync(engine, world, 1, RestartCmd(0));
        var u1 = world.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineTransitionPhase.STARTING_YAW_ALIGNMENT, u1.TransitionPhase);
        Assert.Equal(153.0, u1.SafeTelemetry.YawAngleDeg);
        Assert.True(u1.SafeTelemetry.CableTwistTurns < 2.70);
    }
}
