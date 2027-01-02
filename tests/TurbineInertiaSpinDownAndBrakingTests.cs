using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using Xunit;

namespace WindPark.Tests;

public sealed class TurbineInertiaSpinDownAndBrakingTests
{
    private static string ResolveDataRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "data");
            if (Directory.Exists(Path.Combine(candidate, "turbines")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }

        throw new DirectoryNotFoundException("Could not locate WindPark data/turbines directory.");
    }

    private static IReadOnlyDictionary<string, TurbineModelPreset> LoadAllTurbinePresets() =>
        MapPresetLoader.LoadMap(ResolveDataRoot(), MapPresetLoader.DefaultMapId).TurbineModels;

    private static SimulationWorldState CreateSingleTurbineWorld(
        TurbineModelPreset preset,
        double windSpeedMps = 10.5,
        double brakePadWearPct = 10.0)
    {
        var baseWorld = TestWorldFactory.Create(precipitationMmph: 0.0);
        var template = baseWorld.TurbineFleet.Turbines[0];
        var unit = template with
        {
            TurbineId = "TUR-001",
            ModelId = preset.ModelId,
            Archetype = preset.Archetype,
            RotorDiameterM = preset.RotorDiameterM,
            RatedPowerMw = preset.RatedPowerMw,
            ParkedByOperator = false,
            BreakerClosed = true,
            LotoLocked = false,
            OperationalState = TurbineOperationalState.NOMINAL,
            TransitionPhase = TurbineTransitionPhase.NONE,
            TransitionTicksRemaining = 0,
            TransitionTotalTicks = 0,
            SpinDownEmergencyBraking = false,
            Telemetry = TurbineComponentTelemetry.Default with
            {
                RotorRpm = preset.EffectiveRotorPhysics.RatedRotorRpm,
                GeneratorRpm = Math.Round(preset.EffectiveRotorPhysics.RatedRotorRpm * preset.EffectiveRotorPhysics.GearboxRatio, 0),
                PitchAngleDeg = 2.0,
                BrakePadWearPct = brakePadWearPct,
                BrakeDiscTempC = 30.0
            },
            Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", preset.Archetype, 1, preset.EffectiveCapabilities)
        };

        return baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                FreeStreamWindSpeedMps = windSpeedMps,
                GustWindSpeedMps = windSpeedMps + 0.8,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>
                {
                    ["TUR-001"] = new(windSpeedMps, 0.0, 0.08, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [unit] }
        };
    }

    private static async Task<(int TotalTicks, int PitchTicks, int BrakeTicks, TurbineUnitState FinalUnit, List<double> RpmTrace, List<EventEnvelope> AllEvents)> RunSpinDownAsync(
        TurbineModelPreset preset,
        IReadOnlyDictionary<string, TurbineModelPreset> allModels,
        double windSpeedMps = 10.5,
        double brakePadWearPct = 10.0,
        bool usePlantEmergency = false)
    {
        var initial = CreateSingleTurbineWorld(preset, windSpeedMps, brakePadWearPct);
        ISimulationEngine[] engines =
        [
            new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: allModels)
        ];

        await using var orch = new SimulationOrchestrator(77019UL, 1, initial, engines, enforceWallClockWatchdog: false);
        // Warm up 1 tick so live RPM and MW match the model's power curve at windSpeedMps.
        await orch.StepTickAsync();

        var cmd = usePlantEmergency
            ? new CommandEnvelope("emerg-park", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, null, CommandType.PLANT_EMERGENCY_STOP, new Dictionary<string, string>())
            : new CommandEnvelope("norm-park", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>());
        orch.EnqueueCommand(cmd);

        int totalTicks = 0;
        int pitchTicks = 0;
        int brakeTicks = 0;
        var rpmTrace = new List<double>();
        var allEvents = new List<EventEnvelope>();

        for (int i = 0; i < 60; i++)
        {
            var r = await orch.StepTickAsync();
            totalTicks++;
            allEvents.AddRange(r.EmittedEvents);
            var u = r.WorldState.TurbineFleet.Turbines[0];
            rpmTrace.Add(u.SafeTelemetry.RotorRpm);

            if (u.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_PITCH) pitchTicks++;
            else if (u.TransitionPhase == TurbineTransitionPhase.SPINNING_DOWN_BRAKE) brakeTicks++;

            if (u.ParkedByOperator && u.TransitionPhase == TurbineTransitionPhase.NONE)
            {
                return (totalTicks, pitchTicks, brakeTicks, u, rpmTrace, allEvents);
            }
        }

        throw new InvalidOperationException($"Turbine {preset.ModelId} did not finish spin-down within 60 ticks.");
    }

    [Fact]
    public void All14OemPresets_DeclareExplicitInertiaProfiles_WithinBalancedScadaBands()
    {
        var models = LoadAllTurbinePresets();
        Assert.Equal(14, models.Count);

        foreach (var preset in models.Values)
        {
            Assert.NotNull(preset.NominalSpinDownTicks);
            Assert.NotNull(preset.NominalSpinUpTicks);

            int down = preset.NominalSpinDownTicks!.Value;
            int up = preset.NominalSpinUpTicks!.Value;
            Assert.InRange(up, 2, 12);

            switch (preset.SizeClass)
            {
                case "COMPACT_STARTER":
                    Assert.InRange(down, 3, 5);
                    break;
                case "STANDARD_UTILITY":
                    Assert.InRange(down, 5, 8);
                    break;
                case "HEAVY_UTILITY":
                    Assert.InRange(down, 8, 11);
                    break;
                case "MEGA_CLASS":
                    Assert.InRange(down, 12, 18);
                    break;
                default:
                    Assert.Fail($"Unexpected size class: {preset.SizeClass}");
                    break;
            }
        }

        Assert.True(models["compact-starter-0p85mw"].NominalSpinDownTicks < models["geared-dfig-3mw"].NominalSpinDownTicks);
        Assert.True(models["geared-dfig-3mw"].NominalSpinDownTicks < models["direct-drive-6mw"].NominalSpinDownTicks);
        Assert.True(models["direct-drive-6mw"].NominalSpinDownTicks < models["offshore-mega-18mw"].NominalSpinDownTicks);
    }

    [Fact]
    public async Task SpinDownDuration_ScalesMonotonicallyWithGeneratorInertia_FromCompactToMega()
    {
        var models = LoadAllTurbinePresets();

        var compact = await RunSpinDownAsync(models["compact-starter-0p85mw"], models, windSpeedMps: 11.0);
        var standard = await RunSpinDownAsync(models["geared-dfig-3mw"], models, windSpeedMps: 11.0);
        var heavy = await RunSpinDownAsync(models["direct-drive-6mw"], models, windSpeedMps: 11.0);
        var mega = await RunSpinDownAsync(models["offshore-mega-18mw"], models, windSpeedMps: 11.0);

        Assert.True(compact.TotalTicks < standard.TotalTicks, $"Expected compact ({compact.TotalTicks}) < standard ({standard.TotalTicks})");
        Assert.True(standard.TotalTicks < heavy.TotalTicks, $"Expected standard ({standard.TotalTicks}) < heavy ({heavy.TotalTicks})");
        Assert.True(heavy.TotalTicks <= mega.TotalTicks, $"Expected heavy ({heavy.TotalTicks}) <= mega ({mega.TotalTicks})");
        Assert.True(mega.TotalTicks >= 6, $"Expected 18 MW mega generator to take >= 6 ticks to stop under BL-182 calibration, got {mega.TotalTicks}");

        // Verify smooth monotonic RPM deceleration trace for mega unit (never snapping to 0 on Tick 1).
        Assert.True(mega.RpmTrace[0] > 4.0, $"Expected mega rotor still turning > 4 RPM on Tick 1, got {mega.RpmTrace[0]}");
        for (int i = 1; i < mega.RpmTrace.Count; i++)
        {
            Assert.True(mega.RpmTrace[i] <= mega.RpmTrace[i - 1], $"RPM must decay monotonically at tick {i}: {mega.RpmTrace[i - 1]} -> {mega.RpmTrace[i]}");
        }
        Assert.Equal(0.0, mega.FinalUnit.SafeTelemetry.RotorRpm);
    }

    [Fact]
    public async Task SpinDownDuration_TakesLongerAtHighWindAndHighRpm_ThanAtLowWind()
    {
        var models = LoadAllTurbinePresets();
        var mega = models["offshore-mega-15mw"];

        var lowWind = await RunSpinDownAsync(mega, models, windSpeedMps: 5.5);
        var highWind = await RunSpinDownAsync(mega, models, windSpeedMps: 20.5);

        Assert.True(highWind.TotalTicks > lowWind.TotalTicks,
            $"Expected high-wind/high-RPM spin-down ({highWind.TotalTicks} ticks) to take longer than low-wind ({lowWind.TotalTicks} ticks).");
    }

    [Fact]
    public async Task WornRotorBrakes_StretchMechanicalBrakingPhaseAndHeatDisc_WithoutExtraAlarms()
    {
        var models = LoadAllTurbinePresets();
        var mega = models["offshore-mega-18mw"];

        // Under BL-182, normal stops latch the holding brake only below safe low RPM (<1-3 RPM),
        // whereas Emergency Stop dissipates full 1/2 J w^2 kinetic energy across worn vs. fresh pads.
        var fresh = await RunSpinDownAsync(mega, models, windSpeedMps: 12.0, brakePadWearPct: 10.0, usePlantEmergency: true);
        var worn = await RunSpinDownAsync(mega, models, windSpeedMps: 12.0, brakePadWearPct: 85.0, usePlantEmergency: true);

        Assert.True(worn.TotalTicks >= fresh.TotalTicks,
            $"Expected worn emergency brakes ({worn.TotalTicks} ticks) to take at least as long as fresh ({fresh.TotalTicks} ticks).");
        // Both discs heat dramatically during a full-KE 18 MW emergency arrest; worn pads fade torque so aero braking absorbs a larger share.
        Assert.True(fresh.FinalUnit.SafeTelemetry.BrakeDiscTempC > 120.0,
            $"Expected fresh emergency brake disc temp > 120°C, got {fresh.FinalUnit.SafeTelemetry.BrakeDiscTempC:F1}°C.");
        Assert.True(worn.FinalUnit.SafeTelemetry.BrakeDiscTempC > 120.0,
            $"Expected worn emergency brake disc temp > 120°C, got {worn.FinalUnit.SafeTelemetry.BrakeDiscTempC:F1}°C.");

        // No extra spurious SCADA alarms emitted solely for sluggish spin-down.
        Assert.DoesNotContain(worn.AllEvents, e => e.Visibility == EventVisibility.PLAYER_SCADA && e.Channel == EventChannel.ALERT);
    }

    [Fact]
    public async Task EmergencyShutdown_AppliesHeavy2xFasterBraking_WithAcceleratedBrakeAndRotorWear()
    {
        var models = LoadAllTurbinePresets();
        var mega = models["offshore-mega-18mw"];

        var normal = await RunSpinDownAsync(mega, models, windSpeedMps: 12.0, brakePadWearPct: 10.0, usePlantEmergency: false);
        var plantEmerg = await RunSpinDownAsync(mega, models, windSpeedMps: 12.0, brakePadWearPct: 10.0, usePlantEmergency: true);

        // Plant Emergency stops ~2x faster than normal controlled park!
        Assert.True(plantEmerg.TotalTicks <= (int)Math.Ceiling(normal.TotalTicks * 0.60),
            $"Expected Plant Emergency ({plantEmerg.TotalTicks} ticks) to be ~2x faster than normal ({normal.TotalTicks} ticks).");
        Assert.False(plantEmerg.FinalUnit.EmergencyStopLockout); // BL-081 Step 5 preserves zero E-Stop lockout.

        // Heavy emergency braking incurs much faster brake pad wear and disc heating (1/2 J w^2).
        Assert.True(plantEmerg.FinalUnit.SafeTelemetry.BrakePadWearPct > normal.FinalUnit.SafeTelemetry.BrakePadWearPct + 4.0,
            $"Expected much heavier brake wear on emergency shutdown ({plantEmerg.FinalUnit.SafeTelemetry.BrakePadWearPct:F2}% vs {normal.FinalUnit.SafeTelemetry.BrakePadWearPct:F2}%).");
        Assert.True(plantEmerg.FinalUnit.SafeTelemetry.BrakeDiscTempC > normal.FinalUnit.SafeTelemetry.BrakeDiscTempC + 40.0);

        // Unit Emergency Stop on a spinning 18 MW mega unit: immediate lockout & 0 MW, rapid multi-tick emergency braking arrest + heavy wear.
        var initial = CreateSingleTurbineWorld(mega, windSpeedMps: 12.0, brakePadWearPct: 10.0);
        ISimulationEngine[] engines = [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: models)];
        await using var orch = new SimulationOrchestrator(77021UL, 1, initial, engines, enforceWallClockWatchdog: false);
        await orch.StepTickAsync();
        double preRpm = orch.CurrentState.TurbineFleet.Turbines[0].SafeTelemetry.RotorRpm;
        double preBrakeWear = orch.CurrentState.TurbineFleet.Turbines[0].SafeTelemetry.BrakePadWearPct;
        double preRotorWear = orch.CurrentState.TurbineFleet.Turbines[0].SafeTelemetry.LeadingEdgeErosionPct;

        orch.EnqueueCommand(new CommandEnvelope("u-estop", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
        var r1 = await orch.StepTickAsync();
        var u1 = r1.WorldState.TurbineFleet.Turbines[0];
        Assert.True(u1.EmergencyStopLockout);
        Assert.False(u1.BreakerClosed);
        Assert.Equal(0.0, u1.ActivePowerMw);
        Assert.True(u1.SafeTelemetry.RotorRpm > 0.0 && u1.SafeTelemetry.RotorRpm < preRpm,
            $"Expected 18 MW mega rotor still decelerating under heavy emergency brake on Tick 1 ({preRpm:F2} -> {u1.SafeTelemetry.RotorRpm:F2} RPM).");

        int estopTicks = 1;
        while (orch.CurrentState.TurbineFleet.Turbines[0].SafeTelemetry.RotorRpm > 0.0 && estopTicks < 20)
        {
            await orch.StepTickAsync();
            estopTicks++;
        }

        var uStopped = orch.CurrentState.TurbineFleet.Turbines[0];
        Assert.Equal(0.0, uStopped.SafeTelemetry.RotorRpm);
        Assert.True(estopTicks < normal.TotalTicks, $"Unit E-Stop ({estopTicks} ticks) must stop faster than normal spin-down ({normal.TotalTicks} ticks).");
        Assert.True(uStopped.SafeTelemetry.BrakePadWearPct > preBrakeWear + 8.0);
        Assert.True(uStopped.SafeTelemetry.LeadingEdgeErosionPct > preRotorWear + 2.0);
    }

    [Fact]
    public async Task SpinUpAndAutomaticHighWindOrLullCoastDown_RespectPerModelInertia()
    {
        var models = LoadAllTurbinePresets();
        var compact = models["compact-starter-0p85mw"];
        var mega = models["offshore-mega-18mw"];

        async Task<int> MeasureSpinUpTicksAsync(TurbineModelPreset preset)
        {
            var w = CreateSingleTurbineWorld(preset, windSpeedMps: 11.0);
            w = w with
            {
                TurbineFleet = w.TurbineFleet with
                {
                    Turbines =
                    [
                        w.TurbineFleet.Turbines[0] with
                        {
                            ParkedByOperator = true,
                            BreakerClosed = false,
                            OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                            ActivePowerMw = 0.0,
                            Telemetry = TurbineComponentTelemetry.Default with { RotorRpm = 0.0, PitchAngleDeg = 88.0, HoldingBrakeEngaged = true }
                        }
                    ]
                }
            };
            ISimulationEngine[] engines = [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: models)];
            await using var orch = new SimulationOrchestrator(77030UL, 1, w, engines, enforceWallClockWatchdog: false);
            orch.EnqueueCommand(new CommandEnvelope("start", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", CommandType.COMMAND_TURBINE_RESTART, new Dictionary<string, string>()));
            int ticks = 0;
            for (int i = 0; i < 25; i++)
            {
                var r = await orch.StepTickAsync();
                ticks++;
                if (r.WorldState.TurbineFleet.Turbines[0].TransitionPhase == TurbineTransitionPhase.NONE)
                {
                    return ticks;
                }
            }
            return ticks;
        }

        int compactUp = await MeasureSpinUpTicksAsync(compact);
        int megaUp = await MeasureSpinUpTicksAsync(mega);
        Assert.True(megaUp > compactUp + 2, $"Expected 18 MW spin-up ({megaUp} ticks) to take noticeably longer than 0.85 MW ({compactUp} ticks).");

        // Automatic High-Wind Cut-Out coast-down on 18 MW mega: enters HIGH_WIND_WARN & 0 MW immediately, but RotorRpm coasts smoothly over multiple ticks!
        var hwWorld = CreateSingleTurbineWorld(mega, windSpeedMps: 12.0);
        ISimulationEngine[] hwEngines = [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: models)];
        await using var hwOrch = new SimulationOrchestrator(77031UL, 1, hwWorld, hwEngines, enforceWallClockWatchdog: false);
        await hwOrch.StepTickAsync(); // spinning at rated RPM
        double runningRpm = hwOrch.CurrentState.TurbineFleet.Turbines[0].SafeTelemetry.RotorRpm;
        Assert.True(runningRpm > 5.0);

        // Inject extreme storm wind via WeatherSiteEngine-style state patch (simulate sudden 32 m/s cut-out).
        var stormWorld = hwOrch.CurrentState with
        {
            WeatherSite = hwOrch.CurrentState.WeatherSite with
            {
                FreeStreamWindSpeedMps = 32.0,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample> { ["TUR-001"] = new(32.0, 0.0, 0.14, 0.0) }
            }
        };
        await using var stormOrch = new SimulationOrchestrator(77032UL, 1, stormWorld, [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: models)], enforceWallClockWatchdog: false);
        var s1 = await stormOrch.StepTickAsync();
        var tStorm1 = s1.WorldState.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineOperationalState.HIGH_WIND_WARN, tStorm1.OperationalState);
        Assert.Equal(0.0, tStorm1.ActivePowerMw);
        Assert.True(tStorm1.SafeTelemetry.RotorRpm > 5.0 && tStorm1.SafeTelemetry.RotorRpm < mega.EffectiveRotorPhysics.MaxOverspeedRpm,
            $"Expected mega rotor to stay spinning with bounded transient surge during sudden high-wind cut-out while slewing past beta0 (got {tStorm1.SafeTelemetry.RotorRpm:F2} RPM).");

        // Once feathered past beta0 on subsequent ticks, the rotor coasts smoothly below running RPM without snapping to 0.
        await stormOrch.StepTickAsync();
        var s3 = await stormOrch.StepTickAsync();
        var tStorm3 = s3.WorldState.TurbineFleet.Turbines[0];
        Assert.True(tStorm3.SafeTelemetry.RotorRpm < runningRpm && tStorm3.SafeTelemetry.RotorRpm > 0.5,
            $"Expected mega rotor to coast smoothly below {runningRpm:F2} RPM after feathering (got {tStorm3.SafeTelemetry.RotorRpm:F2} RPM).");
    }
}
