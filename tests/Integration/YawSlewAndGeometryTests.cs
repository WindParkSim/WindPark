using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests.Integration;

/// <summary>
/// BL-134 Wave 1A deterministic tests verifying rate-limited nacelle yaw slew,
/// running vs. parked deadband hysteresis, strict CableTwistTurns coupling,
/// LOTO/blackout azimuth freeze, 360-degree wrap-around geometry, and unified
/// YawErrorDeg / {uid}-YAW-ERR projection.
/// </summary>
public sealed class YawSlewAndGeometryTests
{
    private static (SimulationWorldState World, TurbineSubsystemsEngine Engine, IReadOnlyDictionary<string, TurbineModelPreset> Models)
        CreateSingleTurbineSetup(
            double windSpeedMps = 10.5,
            double windDirectionDeg = 180.0,
            double initialYawDeg = 180.0,
            double initialTwistTurns = 0.0,
            bool parkedByOperator = false,
            bool lotoLocked = false,
            double wakeSteeringOffsetDeg = 0.0,
            AuxBusSource auxBusSource = AuxBusSource.GRID_STATION_SERVICE,
            string? modelIdOverride = null,
            double yawBackupBatterySocPct = 100.0)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: windSpeedMps);
        var template = baseWorld.TurbineFleet.Turbines[0];
        var model = modelIdOverride is not null && bundle.TurbineModels.TryGetValue(modelIdOverride, out var overrideModel)
            ? overrideModel
            : bundle.TurbineModels[template.ModelId];

        TurbineLockoutReason lockouts = TurbineLockoutReason.None;
        if (lotoLocked) lockouts |= TurbineLockoutReason.Loto;
        if (parkedByOperator) lockouts |= TurbineLockoutReason.OperatorParked;

        bool breakerClosed = !parkedByOperator && !lotoLocked;
        var opState = lotoLocked
            ? TurbineOperationalState.LOTO_MAINTENANCE
            : (parkedByOperator ? TurbineOperationalState.PITCH_TO_FEATHER : TurbineOperationalState.NOMINAL);

        var unit = template with
        {
            TurbineId = "TUR-001",
            ModelId = model.ModelId,
            Archetype = model.Archetype,
            RatedPowerMw = model.RatedPowerMw,
            RotorDiameterM = model.RotorDiameterM,
            OperationalState = opState,
            BreakerClosed = breakerClosed,
            LockoutReasons = lockouts,
            RemoteFleetControl = false,
            WakeSteeringOffsetDeg = wakeSteeringOffsetDeg,
            ActivePowerMw = breakerClosed ? model.RatedPowerMw * 0.65 : 0.0,
            YawBackupBatterySocPct = yawBackupBatterySocPct,
            YawBackupBatteryLastTestedDay = 1,
            Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", model.Archetype, 1, model.EffectiveCapabilities).ToList(),
            Telemetry = template.SafeTelemetry with
            {
                YawAngleDeg = initialYawDeg,
                YawErrorDeg = TurbineSubsystemsEngine.ComputeYawErrorDeg(initialYawDeg, windDirectionDeg),
                CableTwistTurns = initialTwistTurns,
                RotorRpm = breakerClosed ? 11.5 : 0.0,
                PitchAngleDeg = breakerClosed ? 4.0 : 88.0,
                HoldingBrakeEngaged = !breakerClosed
            }
        };

        var world = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                FreeStreamWindSpeedMps = windSpeedMps,
                WindDirectionDeg = windDirectionDeg,
                DayNumber = 1,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    ["TUR-001"] = new(windSpeedMps, 0.0, 0.12, 0.0)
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
        return (world, engine, bundle.TurbineModels);
    }

    private static async Task<SimulationWorldState> StepOnceAsync(
        TurbineSubsystemsEngine engine,
        SimulationWorldState world,
        long tick,
        int stepMinutes = 1)
    {
        var output = await engine.ExecuteTickAsync(
            new EngineTickInput(
                tick,
                stepMinutes,
                world,
                [],
                [],
                new DeterministicRng(134100UL + (ulong)tick, "engine-turbine-subsystems", tick)),
            CancellationToken.None);
        return output.StatePatch!(world);
    }

    [Fact]
    public async Task RunningYawSlew_RespectsRateLimitAndDeadband_AndCouplesCableTwistStrictly()
    {
        // 1. Small wind shift (+5 deg, inside RunningYawDeadbandDeg = 7 deg): nacelle holds position.
        var (deadbandWorld, engine, _) = CreateSingleTurbineSetup(
            windSpeedMps: 10.5,
            windDirectionDeg: 185.0,
            initialYawDeg: 180.0,
            initialTwistTurns: 0.25);

        deadbandWorld = await StepOnceAsync(engine, deadbandWorld, tick: 1, stepMinutes: 1);
        var deadbandUnit = deadbandWorld.TurbineFleet.Turbines[0];
        Assert.Equal(180.0, deadbandUnit.SafeTelemetry.YawAngleDeg);
        Assert.Equal(0.25, deadbandUnit.SafeTelemetry.CableTwistTurns);
        Assert.Equal(-5.0, deadbandUnit.SafeTelemetry.YawErrorDeg);

        var deadbandSnap = ScadaSnapshotProjector.Project(deadbandWorld, [], []);
        var deadbandSensor = ScadaSensorStatusBuilder.FindSensorById(deadbandSnap, "TUR-001-YAW-ERR");
        Assert.NotNull(deadbandSensor);
        Assert.Equal(5.0, deadbandSensor!.CurrentNumericValue, precision: 2);

        // 2. Large wind shift (+90 deg at 1 min/tick): slews 27, 27, 27, 9 deg without snapping in 1 tick.
        var (world, slewEngine, _) = CreateSingleTurbineSetup(
            windSpeedMps: 10.5,
            windDirectionDeg: 270.0,
            initialYawDeg: 180.0,
            initialTwistTurns: 0.10);

        double[] expectedYaw = [207.0, 234.0, 261.0, 270.0];
        double[] expectedTwist = [0.175, 0.250, 0.325, 0.350];
        double[] expectedErr = [-63.0, -36.0, -9.0, 0.0];

        for (int i = 0; i < expectedYaw.Length; i++)
        {
            world = await StepOnceAsync(slewEngine, world, tick: i + 1, stepMinutes: 1);
            var u = world.TurbineFleet.Turbines[0];
            Assert.Equal(expectedYaw[i], u.SafeTelemetry.YawAngleDeg);
            Assert.Equal(expectedTwist[i], u.SafeTelemetry.CableTwistTurns, precision: 3);
            Assert.Equal(expectedErr[i], u.SafeTelemetry.YawErrorDeg, precision: 2);

            var snap = ScadaSnapshotProjector.Project(world, [], []);
            var errSensor = ScadaSensorStatusBuilder.FindSensorById(snap, "TUR-001-YAW-ERR");
            Assert.NotNull(errSensor);
            Assert.Equal(Math.Abs(expectedErr[i]), errSensor!.CurrentNumericValue, precision: 2);
        }
    }

    [Fact]
    public async Task ParkedWithYawPower_TracksWindWithinWideDeadband_AndIgnoresWakeSteering()
    {
        // +12 deg shift (inside ParkedYawDeadbandDeg = 18 deg): stays motionless.
        var (holdWorld, engine, _) = CreateSingleTurbineSetup(
            windSpeedMps: 9.0,
            windDirectionDeg: 192.0,
            initialYawDeg: 180.0,
            initialTwistTurns: -0.10,
            parkedByOperator: true,
            wakeSteeringOffsetDeg: 15.0);

        holdWorld = await StepOnceAsync(engine, holdWorld, tick: 1, stepMinutes: 1);
        var held = holdWorld.TurbineFleet.Turbines[0];
        Assert.Equal(180.0, held.SafeTelemetry.YawAngleDeg);
        Assert.Equal(-0.10, held.SafeTelemetry.CableTwistTurns);
        Assert.Equal(-12.0, held.SafeTelemetry.YawErrorDeg);

        // +60 deg shift (> 18 deg): slews at 27 deg/min toward pure wind direction (240 deg), ignoring +15 deg wake offset.
        var (trackWorld, trackEngine, _) = CreateSingleTurbineSetup(
            windSpeedMps: 9.0,
            windDirectionDeg: 240.0,
            initialYawDeg: 180.0,
            initialTwistTurns: -0.10,
            parkedByOperator: true,
            wakeSteeringOffsetDeg: 15.0);

        double[] expectedYaw = [207.0, 234.0, 234.0];
        double[] expectedTwist = [-0.025, 0.050, 0.050];
        for (int i = 0; i < expectedYaw.Length; i++)
        {
            trackWorld = await StepOnceAsync(trackEngine, trackWorld, tick: i + 1, stepMinutes: 1);
            var u = trackWorld.TurbineFleet.Turbines[0];
            Assert.Equal(expectedYaw[i], u.SafeTelemetry.YawAngleDeg);
            Assert.Equal(expectedTwist[i], u.SafeTelemetry.CableTwistTurns, precision: 3);
            Assert.Equal(
                TurbineSubsystemsEngine.ComputeYawErrorDeg(u.SafeTelemetry.YawAngleDeg, 240.0),
                u.SafeTelemetry.YawErrorDeg,
                precision: 2);
        }
    }

    [Fact]
    public async Task LotoAndUnpoweredBlackout_FreezeYawAzimuth_BuildTrueYawError_AndSyncSensor()
    {
        // 1. LOTO-locked turbine across a +120 deg wind shift stays strictly frozen.
        var (lotoWorld, engine, _) = CreateSingleTurbineSetup(
            windSpeedMps: 10.0,
            windDirectionDeg: 300.0,
            initialYawDeg: 180.0,
            initialTwistTurns: 0.40,
            lotoLocked: true);

        lotoWorld = await StepOnceAsync(engine, lotoWorld, tick: 1, stepMinutes: 5);
        var lotoUnit = lotoWorld.TurbineFleet.Turbines[0];
        Assert.Equal(180.0, lotoUnit.SafeTelemetry.YawAngleDeg);
        Assert.Equal(0.40, lotoUnit.SafeTelemetry.CableTwistTurns);
        Assert.Equal(-120.0, lotoUnit.SafeTelemetry.YawErrorDeg);

        var lotoSnap = ScadaSnapshotProjector.Project(lotoWorld, [], []);
        var lotoErrSensor = ScadaSensorStatusBuilder.FindSensorById(lotoSnap, "TUR-001-YAW-ERR");
        Assert.NotNull(lotoErrSensor);
        Assert.Equal(120.0, lotoErrSensor!.CurrentNumericValue, precision: 2);
        Assert.Equal(ScadaSensorHealthLevel.CRITICAL, lotoErrSensor.HealthLevel);

        // 2. Unpowered blackout (< 18 m/s, no backup battery) across a -90 deg wind shift stays frozen.
        var (blackoutWorld, blkEngine, _) = CreateSingleTurbineSetup(
            windSpeedMps: 10.0,
            windDirectionDeg: 90.0,
            initialYawDeg: 180.0,
            initialTwistTurns: 0.20,
            parkedByOperator: true,
            auxBusSource: AuxBusSource.DE_ENERGIZED,
            modelIdOverride: "compact-starter-0p85mw",
            yawBackupBatterySocPct: 0.0);

        blackoutWorld = await StepOnceAsync(blkEngine, blackoutWorld, tick: 1, stepMinutes: 5);
        var blkUnit = blackoutWorld.TurbineFleet.Turbines[0];
        Assert.Equal(180.0, blkUnit.SafeTelemetry.YawAngleDeg);
        Assert.Equal(0.20, blkUnit.SafeTelemetry.CableTwistTurns);
        Assert.Equal(90.0, blkUnit.SafeTelemetry.YawErrorDeg);

        // 3. Equipped Yaw Backup Battery during DE_ENERGIZED blackout continues slewing within ParkedYawDeadbandDeg.
        var (battWorld, battEngine, _) = CreateSingleTurbineSetup(
            windSpeedMps: 10.0,
            windDirectionDeg: 240.0,
            initialYawDeg: 180.0,
            initialTwistTurns: 0.0,
            parkedByOperator: true,
            auxBusSource: AuxBusSource.DE_ENERGIZED,
            modelIdOverride: "mega-onshore-7p5mw",
            yawBackupBatterySocPct: 80.0);

        battWorld = await StepOnceAsync(battEngine, battWorld, tick: 1, stepMinutes: 1);
        var battUnit = battWorld.TurbineFleet.Turbines[0];
        Assert.Equal(207.0, battUnit.SafeTelemetry.YawAngleDeg);
        Assert.Equal(0.075, battUnit.SafeTelemetry.CableTwistTurns, precision: 3);
        Assert.Equal(-33.0, battUnit.SafeTelemetry.YawErrorDeg, precision: 2);
    }

    [Fact]
    public async Task CompassWrapAround360_AndSignedErrorGeometry_NeverOverflowOrDrift()
    {
        // CW crossing North: 350 -> 20 (+30 deg)
        var (cwWorld, engine, _) = CreateSingleTurbineSetup(
            windSpeedMps: 10.5,
            windDirectionDeg: 20.0,
            initialYawDeg: 350.0,
            initialTwistTurns: 0.0);

        cwWorld = await StepOnceAsync(engine, cwWorld, tick: 1, stepMinutes: 1);
        var cw1 = cwWorld.TurbineFleet.Turbines[0];
        Assert.Equal(17.0, cw1.SafeTelemetry.YawAngleDeg);
        Assert.Equal(0.075, cw1.SafeTelemetry.CableTwistTurns, precision: 3);
        Assert.Equal(-3.0, cw1.SafeTelemetry.YawErrorDeg, precision: 2);

        // CCW crossing North: 10 -> 340 (-30 deg)
        var (ccwWorld, ccwEngine, _) = CreateSingleTurbineSetup(
            windSpeedMps: 10.5,
            windDirectionDeg: 340.0,
            initialYawDeg: 10.0,
            initialTwistTurns: 0.0);

        ccwWorld = await StepOnceAsync(ccwEngine, ccwWorld, tick: 1, stepMinutes: 1);
        var ccw1 = ccwWorld.TurbineFleet.Turbines[0];
        Assert.Equal(343.0, ccw1.SafeTelemetry.YawAngleDeg);
        Assert.Equal(-0.075, ccw1.SafeTelemetry.CableTwistTurns, precision: 3);
        Assert.Equal(3.0, ccw1.SafeTelemetry.YawErrorDeg, precision: 2);

        // Rounding boundary: 359.96 wraps cleanly to 0.0, never 360.0.
        Assert.Equal(0.0, TurbineSubsystemsEngine.NormalizeRoundedCompassDeg(359.96));
        Assert.Equal(0.0, TurbineSubsystemsEngine.NormalizeRoundedCompassDeg(360.0));
        Assert.Equal(350.0, TurbineSubsystemsEngine.NormalizeRoundedCompassDeg(-10.0));
    }
}
