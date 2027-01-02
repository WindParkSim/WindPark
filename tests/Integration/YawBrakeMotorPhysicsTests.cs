using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-111 Step 2B deterministic regression tests verifying yaw brake pad wear from dynamic
/// wind regimes and spin-up/down cycles, YAW-206/406 alerts + 0.0 mm high-wind protective trip,
/// YAW-207/407 motor thermal hold + cosine-squared generation loss + cooling recovery,
/// permanent failure lockout at 100% wear, and Chaos Chain 1 drag multiplier parity.
/// </summary>
public sealed class YawBrakeMotorPhysicsTests
{
    private static (SimulationWorldState World, TurbineSubsystemsEngine Engine) CreateSetup(
        string mapId = "texas-high-plains",
        double windSpeedMps = 10.5,
        double windDirectionDeg = 180.0,
        double padDepthMm = 18.0,
        double motorTempC = 26.0,
        double motorWearPct = 0.0,
        double dragMult = 1.0,
        bool parked = false)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: windSpeedMps);
        var template = baseWorld.TurbineFleet.Turbines[0];
        var model = bundle.TurbineModels[template.ModelId];

        var unit = template with
        {
            TurbineId = "TUR-001",
            ModelId = model.ModelId,
            Archetype = model.Archetype,
            RatedPowerMw = model.RatedPowerMw,
            RotorDiameterM = model.RotorDiameterM,
            OperationalState = parked ? TurbineOperationalState.PITCH_TO_FEATHER : TurbineOperationalState.NOMINAL,
            ParkedByOperator = parked,
            BreakerClosed = !parked,
            ActivePowerMw = parked ? 0.0 : model.RatedPowerMw * 0.65,
            Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", model.Archetype, 1, model.EffectiveCapabilities).ToList(),
            Telemetry = template.SafeTelemetry with
            {
                YawAngleDeg = windDirectionDeg,
                YawErrorDeg = 0.0,
                CableTwistTurns = 0.0,
                RotorRpm = parked ? 0.0 : 11.5,
                PitchAngleDeg = parked ? 88.0 : 4.0,
                HoldingBrakeEngaged = parked,
                YawBrakePadDepthMm = padDepthMm,
                YawMotorTempC = motorTempC,
                YawBrakeLastServicedDay = 1
            }
        };

        var world = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                FreeStreamWindSpeedMps = windSpeedMps,
                WindDirectionDeg = windDirectionDeg,
                AmbientTempC = 20.0,
                DayNumber = 1,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["TUR-001"] = new(windSpeedMps, 0.0, 0.12, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [unit] },
            DomainInternal = baseWorld.SafeDomainInternal.WithTurbine(
                "TUR-001",
                TurbineInternalState.Default with
                {
                    YawMotorWearPct = motorWearPct,
                    YawBrakeDragMultiplier = dragMult
                })
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        return (world, engine);
    }

    private static async Task<(SimulationWorldState State, IReadOnlyList<EventEnvelope> Events)> StepAsync(
        TurbineSubsystemsEngine engine,
        SimulationWorldState world,
        long tick,
        int stepMinutes = 1,
        CommandEnvelope[]? commands = null,
        EventEnvelope[]? incoming = null)
    {
        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(
                tick,
                stepMinutes,
                world,
                commands ?? [],
                incoming ?? [],
                new DeterministicRng(111250UL + (ulong)tick, "engine-turbine-subsystems", tick)),
            CancellationToken.None);
        return (output.StatePatch!(world), output.EmittedEvents);
    }

    [Fact]
    public async Task DynamicWindRegime_SwingingWindWearsYawBrakeFasterThanSteadyWind()
    {
        var (steadyWorld, engine) = CreateSetup(windDirectionDeg: 180.0, padDepthMm: 18.0);
        var (swingWorld, _) = CreateSetup(windDirectionDeg: 180.0, padDepthMm: 18.0);

        for (int t = 1; t <= 40; t++)
        {
            double txDir = 180.0 + ((t % 2 == 0) ? 2.0 : -2.0); // steady Texas regime (inside deadband)
            double coDir = 180.0 + (((t / 4) % 2 == 0) ? 45.0 : -45.0); // dynamic Colorado/California swings
            steadyWorld = steadyWorld with { WeatherSite = steadyWorld.WeatherSite with { WindDirectionDeg = txDir } };
            swingWorld = swingWorld with { WeatherSite = swingWorld.WeatherSite with { WindDirectionDeg = coDir } };
            (steadyWorld, _) = await StepAsync(engine, steadyWorld, t, stepMinutes: 1);
            (swingWorld, _) = await StepAsync(engine, swingWorld, t, stepMinutes: 1);
        }

        double steadyDepth = steadyWorld.TurbineFleet.Turbines[0].SafeTelemetry.YawBrakePadDepthMm;
        double swingDepth = swingWorld.TurbineFleet.Turbines[0].SafeTelemetry.YawBrakePadDepthMm;
        Assert.Equal(18.0, steadyDepth, precision: 3);
        Assert.True(swingDepth < steadyDepth - 0.15, $"Expected swinging wind regime to wear yaw brake faster (steady={steadyDepth}, swing={swingDepth}).");
    }

    [Fact]
    public async Task SpinUpAndSpinDownTransitions_AccrueYawBrakePadWear()
    {
        var (world, engine) = CreateSetup(windDirectionDeg: 180.0, padDepthMm: 18.0, parked: false);
        double startDepth = world.TurbineFleet.Turbines[0].SafeTelemetry.YawBrakePadDepthMm;

        var parkCmd = new CommandEnvelope("park-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>());
        long tick = 1;
        for (; tick <= 20; tick++)
        {
            (world, _) = await StepAsync(engine, world, tick, commands: tick == 1 ? [parkCmd] : null);
            if (world.TurbineFleet.Turbines[0].ParkedByOperator) break;
        }
        double afterParkDepth = world.TurbineFleet.Turbines[0].SafeTelemetry.YawBrakePadDepthMm;
        Assert.True(afterParkDepth < startDepth, $"Expected spin-down clamp to wear yaw brake pad ({startDepth} -> {afterParkDepth}).");

        var startCmd = new CommandEnvelope("start-1", tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001",
            CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>());
        (world, _) = await StepAsync(engine, world, tick + 1, commands: [startCmd]);
        double afterStartDepth = world.TurbineFleet.Turbines[0].SafeTelemetry.YawBrakePadDepthMm;
        Assert.True(afterStartDepth < afterParkDepth, $"Expected spin-up release/clamp to wear yaw brake pad ({afterParkDepth} -> {afterStartDepth}).");
    }

    [Fact]
    public async Task DepletedYawBrakePad_EmitsYaw206AndYaw406_AndTripsUnderHighWind()
    {
        // 1. Warn crossing (<= 4.5 mm) via 27-deg slew from 180 -> 240 deg
        var (warnWorld, engine) = CreateSetup(windSpeedMps: 15.0, windDirectionDeg: 180.0, padDepthMm: 4.51);
        warnWorld = warnWorld with { WeatherSite = warnWorld.WeatherSite with { WindDirectionDeg = 240.0 } };
        (warnWorld, var warnEv) = await StepAsync(engine, warnWorld, 1);
        Assert.True(warnWorld.TurbineFleet.Turbines[0].SafeTelemetry.YawBrakePadDepthMm <= 4.5);
        Assert.Contains(warnEv, static e => e.AlarmCode == "YAW-206" && e.Metadata?["sensorId"] == "TUR-001-YAW-BRK-DEP");

        // 2. Critical crossing (<= 2.0 mm) + elevated tower vibration
        var (critWorld, _) = CreateSetup(windSpeedMps: 15.0, windDirectionDeg: 180.0, padDepthMm: 2.01);
        critWorld = critWorld with { WeatherSite = critWorld.WeatherSite with { WindDirectionDeg = 240.0 } };
        (critWorld, var critEv) = await StepAsync(engine, critWorld, 1);
        Assert.True(critWorld.TurbineFleet.Turbines[0].SafeTelemetry.YawBrakePadDepthMm <= 2.0);
        Assert.Contains(critEv, static e => e.AlarmCode == "YAW-406" && e.Metadata?["sensorId"] == "TUR-001-YAW-BRK-DEP");
        Assert.True(critWorld.TurbineFleet.Turbines[0].SafeTelemetry.TowerVibrationMmS > 1.2);

        // 3. Depleted pad (0.0 mm) under high wind (>= 14 m/s) trips FAULT_TRIP and latches YawBrakeDepletedLockout
        var (tripWorld, _) = CreateSetup(windSpeedMps: 16.0, windDirectionDeg: 180.0, padDepthMm: 0.0);
        (tripWorld, var tripEv) = await StepAsync(engine, tripWorld, 1);
        var tripped = tripWorld.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, tripped.OperationalState);
        Assert.False(tripped.BreakerClosed);
        Assert.Equal(0.0, tripped.ActivePowerMw);
        Assert.True(tripped.YawBrakeDepletedLockout);
        Assert.Contains(tripEv, static e => e.AlarmCode == "YAW-406" && e.Metadata?["sensorId"] == "TUR-001-YAW-BRK-DEP");
    }

    [Fact]
    public async Task OverheatedYawMotor_TriggersThermalPauseAndPowerLoss_ThenRecoversWhenCooled()
    {
        var (world, engine) = CreateSetup(windSpeedMps: 10.5, windDirectionDeg: 180.0, motorTempC: 70.0, dragMult: 3.0);
        double alignedMw = 0.0;
        bool sawYaw207 = false;
        bool sawYaw407 = false;

        long tick = 1;
        for (; tick <= 25; tick++)
        {
            world = world with { WeatherSite = world.WeatherSite with { WindDirectionDeg = (tick % 2 == 0) ? 210.0 : 150.0 } };
            (world, var ev) = await StepAsync(engine, world, tick, stepMinutes: 1);
            if (tick == 1) alignedMw = world.TurbineFleet.Turbines[0].ActivePowerMw;
            if (ev.Any(static e => e.AlarmCode == "YAW-207")) sawYaw207 = true;
            if (ev.Any(static e => e.AlarmCode == "YAW-407")) sawYaw407 = true;
            if (world.TurbineFleet.Turbines[0].YawMotorThermalLockout) break;
        }

        Assert.True(sawYaw207);
        Assert.True(sawYaw407);
        var held = world.TurbineFleet.Turbines[0];
        Assert.True(held.YawMotorThermalLockout);
        Assert.NotEqual(TurbineOperationalState.FAULT_TRIP, held.OperationalState);

        // Shift wind +45 deg from frozen yaw heading -> nacelle stays frozen AND ActivePowerMw drops via cos^2 loss.
        double frozenYaw = held.SafeTelemetry.YawAngleDeg;
        world = world with
        {
            WeatherSite = world.WeatherSite with { WindDirectionDeg = TurbineSubsystemsEngine.NormalizeRoundedCompassDeg(frozenYaw + 45.0) }
        };
        (world, _) = await StepAsync(engine, world, ++tick, stepMinutes: 1);
        var misaligned = world.TurbineFleet.Turbines[0];
        Assert.Equal(frozenYaw, misaligned.SafeTelemetry.YawAngleDeg);
        Assert.True(misaligned.ActivePowerMw < alignedMw * 0.70, $"Expected cos^2 power loss during thermal hold (aligned={alignedMw}, held={misaligned.ActivePowerMw}).");

        // Clear drag multiplier and allow passive cooling below 72°C -> thermal hold clears automatically!
        world = world with
        {
            DomainInternal = world.SafeDomainInternal.WithTurbine(
                "TUR-001",
                world.SafeDomainInternal.GetTurbine("TUR-001") with { YawBrakeDragMultiplier = 1.0 })
        };
        for (int i = 0; i < 30; i++)
        {
            (world, _) = await StepAsync(engine, world, ++tick, stepMinutes: 2);
            if (!world.TurbineFleet.Turbines[0].YawMotorThermalLockout) break;
        }
        Assert.False(world.TurbineFleet.Turbines[0].YawMotorThermalLockout);
    }

    [Fact]
    public async Task CriticalMotorWear_LocksYawDrivePermanently_AndChaosChain1UnifiesDragMultiplier()
    {
        var (world, engine) = CreateSetup(windSpeedMps: 10.5, windDirectionDeg: 180.0, motorWearPct: 99.98, dragMult: 1.0);
        var chaosEv = TestEventFactory.Create(
            "ev-yaw-drag-1", 1, EngineId.CHAOS_ENGINE, "TUR-001", "INTERNAL_EVENT_EFFECT",
            AlarmSeverity.INFO, EventVisibility.INTERNAL_BUS_ONLY, null, "Yaw brake drag",
            new Dictionary<string, string> { ["eventId"] = "yaw-brake-drag-heat-cascade" });

        // Inject Chaos Chain 1 -> unifies YawBrakeDragActive with YawBrakeDragMultiplier >= 2.5 and triggers motor failure at 100% wear!
        world = world with { WeatherSite = world.WeatherSite with { WindDirectionDeg = 250.0 } };
        (world, var ev1) = await StepAsync(engine, world, 1, stepMinutes: 1, incoming: [chaosEv]);

        var u1 = world.TurbineFleet.Turbines[0];
        var int1 = world.SafeDomainInternal.GetTurbine("TUR-001");
        Assert.True(u1.YawBrakeDragActive);
        Assert.True(int1.YawBrakeDragMultiplier >= 2.5);
        Assert.True(u1.YawMotorFailed);
        Assert.Contains(ev1, static e => e.AlarmCode == "YAW-408");

        // Even after cooling back down, YawMotorFailed stays latched and yaw stays frozen.
        double lockedYaw = u1.SafeTelemetry.YawAngleDeg;
        world = world with
        {
            TurbineFleet = world.TurbineFleet with { Turbines = [u1 with { YawBrakeDragActive = false, Telemetry = u1.SafeTelemetry with { YawMotorTempC = 30.0 } }] },
            DomainInternal = world.SafeDomainInternal.WithTurbine("TUR-001", int1 with { YawBrakeDragMultiplier = 1.0 })
        };
        (world, _) = await StepAsync(engine, world, 2, stepMinutes: 1);
        Assert.True(world.TurbineFleet.Turbines[0].YawMotorFailed);
        Assert.Equal(lockedYaw, world.TurbineFleet.Turbines[0].SafeTelemetry.YawAngleDeg);
    }
}
