using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-134 Wave 1B deterministic tests verifying two-stage physical down-tower cable untwist:
/// Stage 1 rotates YawAngleDeg at 27.0 deg/min opposite twist sign to exact 0.000 turns;
/// Stage 2 automatically slews the nacelle via the shortest path back into the wind
/// (within [-0.50, +0.50] turns) before emitting YAW-104 and remaining parked.
/// </summary>
public sealed class YawUntwistPhysicalRotationTests
{
    private static (SimulationWorldState World, TurbineSubsystemsEngine Engine) CreateParkedUntwistSetup(
        double windDirectionDeg,
        double initialYawDeg,
        double initialTwistTurns,
        AuxBusSource auxBusSource = AuxBusSource.GRID_STATION_SERVICE,
        string? modelIdOverride = null,
        double yawBackupBatterySocPct = 0.0)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        var template = baseWorld.TurbineFleet.Turbines[0];
        var model = modelIdOverride is not null && bundle.TurbineModels.TryGetValue(modelIdOverride, out var overrideModel)
            ? overrideModel
            : bundle.TurbineModels[template.ModelId];

        var unit = template with
        {
            TurbineId = "TUR-001",
            ModelId = model.ModelId,
            Archetype = model.Archetype,
            RatedPowerMw = model.RatedPowerMw,
            RotorDiameterM = model.RotorDiameterM,
            OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
            ParkedByOperator = true,
            BreakerClosed = false,
            LockoutReasons = TurbineLockoutReason.OperatorParked,
            ActivePowerMw = 0.0,
            YawBackupBatterySocPct = yawBackupBatterySocPct,
            YawBackupBatteryLastTestedDay = 1,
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
                FreeStreamWindSpeedMps = 9.5,
                WindDirectionDeg = windDirectionDeg,
                DayNumber = 1,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["TUR-001"] = new(9.5, 0.0, 0.12, 0.0)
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
        int stepMinutes = 1,
        params CommandEnvelope[] commands)
    {
        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(
                tick,
                stepMinutes,
                world,
                commands,
                [],
                new DeterministicRng(134200UL + (ulong)tick, "engine-turbine-subsystems", tick)),
            CancellationToken.None);
        return (output.StatePatch!(world), output.EmittedEvents);
    }

    private static CommandEnvelope UntwistCommand(long tick) => new(
        CommandId: $"cmd-untwist-{tick}",
        IssuedAtTick: tick,
        Issuer: CommandIssuer.PLAYER_OPERATOR,
        TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
        TargetEntityId: "TUR-001",
        CommandType: CommandType.COMMAND_YAW_UNTWIST,
        Payload: new Dictionary<string, string>());

    [Fact]
    public async Task PhysicalUntwist_PositiveTwist_RotatesToZeroNeutral_ThenRealignsIntoWindBeforeParking()
    {
        // +2.25 turns (810 deg) @ 180 deg -> unwinds CCW (-27 deg/tick) to exact 0.000 at 90 deg (30 ticks),
        // then auto PLC re-aligns CW (+27 deg/tick) from 90 deg to 180 deg (4 ticks), finishing at +0.250 turns.
        var (world, engine) = CreateParkedUntwistSetup(windDirectionDeg: 180.0, initialYawDeg: 180.0, initialTwistTurns: 2.25);

        bool sawNeutralRealign = false;
        bool sawYaw104 = false;
        int tickCompleted = -1;

        for (int t = 1; t <= 40; t++)
        {
            CommandEnvelope[] cmds = t == 1 ? [UntwistCommand(0)] : [];
            var (next, events) = await StepAsync(engine, world, t, stepMinutes: 1, cmds);
            world = next;
            var u = world.TurbineFleet.Turbines[0];

            if (t == 1)
            {
                // First unwind tick rotates CCW by exactly 27 deg: 180 -> 153 deg.
                Assert.Equal(153.0, u.SafeTelemetry.YawAngleDeg);
                Assert.Equal(2.175, u.SafeTelemetry.CableTwistTurns, precision: 3);
                Assert.False(u.YawUntwistRealigning);
            }

            if (u.YawUntwistRealigning)
            {
                sawNeutralRealign = true;
                Assert.Equal(TurbineTransitionPhase.YAW_UNTWISTING, u.TransitionPhase);
                Assert.Equal(TurbineOperationalState.YAW_CABLE_UNTWIST, u.OperationalState);
            }

            if (t == 30)
            {
                // Exact neutral reached on tick 30 (30 * 27 = 810 deg = 2.25 turns).
                Assert.Equal(90.0, u.SafeTelemetry.YawAngleDeg);
                Assert.Equal(0.0, u.SafeTelemetry.CableTwistTurns, precision: 3);
                Assert.True(u.YawUntwistRealigning);
            }

            if (events.Any(static e => e.EventType == "YAW_CABLE_UNTWIST_COMPLETED"))
            {
                sawYaw104 = true;
                tickCompleted = t;
                break;
            }
        }

        var done = world.TurbineFleet.Turbines[0];
        Assert.True(sawNeutralRealign);
        Assert.True(sawYaw104);
        Assert.Equal(34, tickCompleted);
        Assert.False(done.YawUntwistRealigning);
        Assert.Equal(TurbineTransitionPhase.NONE, done.TransitionPhase);
        Assert.True(done.ParkedByOperator);
        Assert.False(done.BreakerClosed);
        Assert.Equal(180.0, done.SafeTelemetry.YawAngleDeg);
        Assert.Equal(0.0, done.SafeTelemetry.YawErrorDeg, precision: 2);
        Assert.Equal(0.250, done.SafeTelemetry.CableTwistTurns, precision: 3);
    }

    [Fact]
    public async Task PhysicalUntwist_NegativeTwist_UnwindsClockwise_ThenRealignsCounterClockwise()
    {
        // -1.25 turns (-450 deg) @ 200 deg -> unwinds CW (+27 deg/tick) to 0.000 at 290 deg (17 ticks),
        // then re-aligns CCW (-27 deg/tick) from 290 deg to 200 deg (4 ticks), finishing at -0.250 turns.
        var (world, engine) = CreateParkedUntwistSetup(windDirectionDeg: 200.0, initialYawDeg: 200.0, initialTwistTurns: -1.25);

        bool sawNeutralRealign = false;
        bool sawYaw104 = false;

        for (int t = 1; t <= 30; t++)
        {
            CommandEnvelope[] cmds = t == 1 ? [UntwistCommand(0)] : [];
            var (next, events) = await StepAsync(engine, world, t, stepMinutes: 1, cmds);
            world = next;
            var u = world.TurbineFleet.Turbines[0];

            if (t == 1)
            {
                Assert.Equal(227.0, u.SafeTelemetry.YawAngleDeg);
                Assert.Equal(-1.175, u.SafeTelemetry.CableTwistTurns, precision: 3);
                Assert.False(u.YawUntwistRealigning);
            }

            if (u.YawUntwistRealigning && Math.Abs(u.SafeTelemetry.CableTwistTurns) < 0.001)
            {
                sawNeutralRealign = true;
                Assert.Equal(290.0, u.SafeTelemetry.YawAngleDeg);
            }

            if (events.Any(static e => e.EventType == "YAW_CABLE_UNTWIST_COMPLETED"))
            {
                sawYaw104 = true;
                break;
            }
        }

        var done = world.TurbineFleet.Turbines[0];
        Assert.True(sawNeutralRealign);
        Assert.True(sawYaw104);
        Assert.False(done.YawUntwistRealigning);
        Assert.True(done.ParkedByOperator);
        Assert.Equal(200.0, done.SafeTelemetry.YawAngleDeg);
        Assert.Equal(0.0, done.SafeTelemetry.YawErrorDeg, precision: 2);
        Assert.Equal(-0.250, done.SafeTelemetry.CableTwistTurns, precision: 3);
    }

    [Fact]
    public async Task PhysicalUntwist_ExactIntegerTwist_CompletesAtZeroNeutralWithoutExtraRealign()
    {
        // +1.00 turn (360 deg) @ 180 deg -> ceil(360 / 27) = 14 ticks, completes directly at 0.000 turns and 180 deg.
        var (world, engine) = CreateParkedUntwistSetup(windDirectionDeg: 180.0, initialYawDeg: 180.0, initialTwistTurns: 1.0);

        int tickCompleted = -1;
        bool everRealigned = false;
        for (int t = 1; t <= 20; t++)
        {
            CommandEnvelope[] cmds = t == 1 ? [UntwistCommand(0)] : [];
            var (next, events) = await StepAsync(engine, world, t, stepMinutes: 1, cmds);
            world = next;
            if (world.TurbineFleet.Turbines[0].YawUntwistRealigning)
            {
                everRealigned = true;
            }
            if (events.Any(static e => e.EventType == "YAW_CABLE_UNTWIST_COMPLETED"))
            {
                tickCompleted = t;
                break;
            }
        }

        var done = world.TurbineFleet.Turbines[0];
        Assert.Equal(14, tickCompleted);
        Assert.False(everRealigned);
        Assert.Equal(0.0, done.SafeTelemetry.CableTwistTurns, precision: 3);
        Assert.Equal(180.0, done.SafeTelemetry.YawAngleDeg);
        Assert.Equal(0.0, done.SafeTelemetry.YawErrorDeg, precision: 2);
        Assert.True(done.ParkedByOperator);
    }

    [Fact]
    public async Task PhysicalUntwist_LightTwist_CompletesProportionallyBelowOld15MinFloor()
    {
        // +0.20 turns (72 deg) @ 180 deg -> 3 ticks unwind to 108 deg (0.000) + 3 ticks re-align back to 180 deg = 6 ticks (< 15).
        var (world, engine) = CreateParkedUntwistSetup(windDirectionDeg: 180.0, initialYawDeg: 180.0, initialTwistTurns: 0.20);

        int tickCompleted = -1;
        for (int t = 1; t <= 12; t++)
        {
            CommandEnvelope[] cmds = t == 1 ? [UntwistCommand(0)] : [];
            var (next, events) = await StepAsync(engine, world, t, stepMinutes: 1, cmds);
            world = next;
            if (events.Any(static e => e.EventType == "YAW_CABLE_UNTWIST_COMPLETED"))
            {
                tickCompleted = t;
                break;
            }
        }

        var done = world.TurbineFleet.Turbines[0];
        Assert.Equal(6, tickCompleted);
        Assert.Equal(0.200, done.SafeTelemetry.CableTwistTurns, precision: 3);
        Assert.Equal(180.0, done.SafeTelemetry.YawAngleDeg);
        Assert.True(done.ParkedByOperator);
    }

    [Fact]
    public async Task PhysicalUntwist_PowerLossMidUntwist_PausesAndResumesCleanly()
    {
        var (world, engine) = CreateParkedUntwistSetup(
            windDirectionDeg: 180.0,
            initialYawDeg: 180.0,
            initialTwistTurns: 0.50,
            auxBusSource: AuxBusSource.GRID_STATION_SERVICE,
            modelIdOverride: "compact-starter-0p85mw",
            yawBackupBatterySocPct: 0.0);

        // Start untwist and advance 2 ticks (180 -> 126 deg, 0.50 -> 0.35 turns).
        (world, _) = await StepAsync(engine, world, 1, stepMinutes: 1, UntwistCommand(0));
        (world, _) = await StepAsync(engine, world, 2, stepMinutes: 1);
        double pausedYaw = world.TurbineFleet.Turbines[0].SafeTelemetry.YawAngleDeg;
        double pausedTwist = world.TurbineFleet.Turbines[0].SafeTelemetry.CableTwistTurns;
        Assert.Equal(126.0, pausedYaw);
        Assert.Equal(0.350, pausedTwist, precision: 3);

        // Drop station aux bus without backup battery -> untwist pauses strictly in place.
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                AuxBusSource = AuxBusSource.DE_ENERGIZED,
                UtilityBlackoutActive = true
            }
        };
        (world, _) = await StepAsync(engine, world, 3, stepMinutes: 2);
        var paused = world.TurbineFleet.Turbines[0];
        Assert.Equal(pausedYaw, paused.SafeTelemetry.YawAngleDeg);
        Assert.Equal(pausedTwist, paused.SafeTelemetry.CableTwistTurns, precision: 3);
        Assert.Equal(TurbineTransitionPhase.YAW_UNTWISTING, paused.TransitionPhase);

        // Restore station aux -> untwist resumes and completes cleanly.
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                AuxBusSource = AuxBusSource.GRID_STATION_SERVICE,
                UtilityBlackoutActive = false
            }
        };

        bool completed = false;
        for (int t = 4; t <= 20; t++)
        {
            var (next, events) = await StepAsync(engine, world, t, stepMinutes: 1);
            world = next;
            if (events.Any(static e => e.EventType == "YAW_CABLE_UNTWIST_COMPLETED"))
            {
                completed = true;
                break;
            }
        }

        var done = world.TurbineFleet.Turbines[0];
        Assert.True(completed);
        Assert.Equal(180.0, done.SafeTelemetry.YawAngleDeg);
        Assert.True(Math.Abs(done.SafeTelemetry.CableTwistTurns) <= 0.50);
        Assert.True(done.ParkedByOperator);
    }
}
