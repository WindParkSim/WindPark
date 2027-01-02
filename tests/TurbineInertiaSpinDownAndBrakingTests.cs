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

    [Fact]
    public async Task UnitEmergencyStop_MatchesAlertDiscTemp_AndDoesNotTeleportPitchOnArrest()
    {
        var models = LoadAllTurbinePresets();

        // 1. Alert brakeDiscTempC matches authoritative tick-1 telemetry (single consistent step, ramp preserved).
        var mega = models["offshore-mega-18mw"];
        var wMega = CreateSingleTurbineWorld(mega, windSpeedMps: 12.0, brakePadWearPct: 10.0);
        await using var orchMega = new SimulationOrchestrator(77040UL, 1, wMega, [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: models)], enforceWallClockWatchdog: false);
        await orchMega.StepTickAsync();
        orchMega.EnqueueCommand(new CommandEnvelope("es-temp", orchMega.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
        var r1 = await orchMega.StepTickAsync();
        var brakeEv = Assert.Single(r1.EmittedEvents, e => e.AlarmCode == "BRAKE-201");
        string rawTemp = brakeEv.Metadata!["brakeDiscTempC"].Replace(" °C", string.Empty, StringComparison.Ordinal).Trim();
        double alertDiscTempC = double.Parse(rawTemp, System.Globalization.CultureInfo.InvariantCulture);
        double actualDiscTempC = r1.WorldState.TurbineFleet.Turbines[0].SafeTelemetry.BrakeDiscTempC;
        Assert.Equal(alertDiscTempC, actualDiscTempC);

        // 2. Degraded pitch reserve arresting rotor before 88° must NOT teleport pitch to 88° on the arrest tick.
        var compact = models["compact-starter-0p85mw"];
        var rp = compact.EffectiveRotorPhysics;
        var wCompact = CreateSingleTurbineWorld(compact, windSpeedMps: 11.0, brakePadWearPct: 5.0);
        wCompact = wCompact with
        {
            TurbineFleet = wCompact.TurbineFleet with
            {
                Turbines =
                [
                    wCompact.TurbineFleet.Turbines[0] with
                    {
                        Telemetry = wCompact.TurbineFleet.Turbines[0].SafeTelemetry with
                        {
                            PitchReservePct = 20.0,
                            PitchAngleDeg = 2.0,
                            RotorRpm = rp.RatedRotorRpm
                        }
                    }
                ]
            }
        };
        await using var orchCompact = new SimulationOrchestrator(77041UL, 1, wCompact, [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: models)], enforceWallClockWatchdog: false);
        orchCompact.EnqueueCommand(new CommandEnvelope("es-pitch", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", CommandType.EMERGENCY_STOP_TURBINE, new Dictionary<string, string>()));
        double maxPitchPerTick = rp.EmergencyPitchSlewDegPerSec * (60.0 / TurbineRotorDynamics.ScadaTimeDilation) * 1.15;
        double prevPitch = 2.0;
        bool sawArrestBelow88 = false;
        for (int i = 0; i < 6; i++)
        {
            var r = await orchCompact.StepTickAsync();
            var t = r.WorldState.TurbineFleet.Turbines[0].SafeTelemetry;
            Assert.True(t.PitchAngleDeg - prevPitch <= maxPitchPerTick + 0.15,
                $"Pitch jumped impossibly from {prevPitch:F1}° to {t.PitchAngleDeg:F1}° (max {maxPitchPerTick:F1}°/tick).");
            if (t.RotorRpm == 0.0 && t.PitchAngleDeg < 87.5)
            {
                sawArrestBelow88 = true;
            }
            prevPitch = t.PitchAngleDeg;
        }
        Assert.True(sawArrestBelow88, "Expected degraded-pitch compact turbine to arrest rotor before reaching 88° feather.");
        Assert.Equal(88.0, orchCompact.CurrentState.TurbineFleet.Turbines[0].SafeTelemetry.PitchAngleDeg);
    }

    [Fact]
    public async Task SpinDown_PropagatesSimulatedMinutesPerTick_ToRotorIntegrator()
    {
        var models = LoadAllTurbinePresets();
        var mega = models["offshore-mega-18mw"];

        async Task<int> RunTicksAsync(int stepMinutes)
        {
            var initial = CreateSingleTurbineWorld(mega, windSpeedMps: 11.0);
            await using var orch = new SimulationOrchestrator(77042UL, stepMinutes, initial, [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: models)], enforceWallClockWatchdog: false);
            orch.EnqueueCommand(new CommandEnvelope("park-sm", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", CommandType.COMMAND_TURBINE_SPIN_DOWN_PARK, new Dictionary<string, string>()));
            for (int i = 1; i <= 30; i++)
            {
                var r = await orch.StepTickAsync();
                var u = r.WorldState.TurbineFleet.Turbines[0];
                if (u.ParkedByOperator && u.TransitionPhase == TurbineTransitionPhase.NONE)
                {
                    return i;
                }
            }
            throw new InvalidOperationException($"Did not park within 30 ticks at stepMinutes={stepMinutes}.");
        }

        int ticks1 = await RunTicksAsync(1);
        int ticks5 = await RunTicksAsync(5);
        Assert.True(ticks5 < ticks1, $"Expected 5 min/tick spin-down ({ticks5} ticks) to finish in fewer ticks than 1 min/tick ({ticks1} ticks).");
        Assert.True(ticks5 <= Math.Max(2, (int)Math.Ceiling(ticks1 / 3.0)), $"Expected 5 min/tick ({ticks5}) to scale roughly with stepMinutes vs 1 min/tick ({ticks1}).");
    }

    [Fact]
    public async Task SpinningDownBreaker_RetainsHoldingBrake_EmitsParkCompleted_AndAppliesStoppedTelemetry()
    {
        var models = LoadAllTurbinePresets();
        var geared = models["geared-dfig-3mw"];
        var baseWorld = CreateSingleTurbineWorld(geared, windSpeedMps: 8.0);
        var u0 = baseWorld.TurbineFleet.Turbines[0] with
        {
            BreakerClosed = false,
            ParkedByOperator = false,
            OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
            TransitionPhase = TurbineTransitionPhase.SPINNING_DOWN_BREAKER,
            TransitionTicksRemaining = 1,
            TransitionTotalTicks = 1,
            SpinDownEmergencyBraking = false,
            ActivePowerMw = 0.0,
            Telemetry = baseWorld.TurbineFleet.Turbines[0].SafeTelemetry with
            {
                RotorRpm = 0.20,
                GeneratorRpm = 13.0,
                PitchAngleDeg = 87.0,
                HoldingBrakeEngaged = true,
                GearboxOilPressureBar = 3.25
            }
        };
        var world = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [u0] } };
        await using var orch = new SimulationOrchestrator(77043UL, 1, world, [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: models)], enforceWallClockWatchdog: false);
        var r = await orch.StepTickAsync();
        var u1 = r.WorldState.TurbineFleet.Turbines[0];

        Assert.Equal(TurbineTransitionPhase.NONE, u1.TransitionPhase);
        Assert.True(u1.ParkedByOperator);
        Assert.True(u1.SafeTelemetry.HoldingBrakeEngaged);
        Assert.Equal(0.0, u1.SafeTelemetry.RotorRpm);
        Assert.Equal(0.0, u1.SafeTelemetry.GearboxOilPressureBar);
        Assert.Contains(r.EmittedEvents, e => e.EventType == "TURBINE_PARK_COMPLETED" && e.TargetEntityId == "TUR-001");
    }

    [Fact]
    public async Task ThermalTrip_EntersSmoothSpinDown_AndCompletesAsFaultTrip_Bl199()
    {
        var models = LoadAllTurbinePresets();
        var mega = models["offshore-mega-18mw"];
        var baseWorld = CreateSingleTurbineWorld(mega, windSpeedMps: 11.0);
        var u0 = baseWorld.TurbineFleet.Turbines[0] with
        {
            BreakerClosed = true,
            OperationalState = TurbineOperationalState.NOMINAL,
            ActivePowerMw = 14.0,
            Telemetry = baseWorld.TurbineFleet.Turbines[0].SafeTelemetry with
            {
                RotorRpm = mega.EffectiveRotorPhysics.RatedRotorRpm,
                PitchAngleDeg = 2.0,
                StatorWindingTempC = 140.0,
                ConverterTempC = 120.0
            }
        };
        var world = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [u0] } };
        await using var orch = new SimulationOrchestrator(77044UL, 1, world, [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: models)], enforceWallClockWatchdog: false);

        var r1 = await orch.StepTickAsync();
        var u1 = r1.WorldState.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, u1.OperationalState);
        Assert.False(u1.BreakerClosed);
        Assert.Equal(0.0, u1.ActivePowerMw);
        Assert.True(u1.SafeTelemetry.RotorRpm > 0.5, $"Expected thermal trip to spin down smoothly instead of snapping to 0 RPM (got {u1.SafeTelemetry.RotorRpm:F2}).");
        Assert.True(u1.SafeTelemetry.PitchAngleDeg < 88.0, $"Expected pitch still slewing on trip tick (got {u1.SafeTelemetry.PitchAngleDeg:F1}°).");
        Assert.NotEqual(TurbineTransitionPhase.NONE, u1.TransitionPhase);

        for (int i = 0; i < 20 && orch.CurrentState.TurbineFleet.Turbines[0].TransitionPhase != TurbineTransitionPhase.NONE; i++)
        {
            await orch.StepTickAsync();
        }
        var uEnd = orch.CurrentState.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineTransitionPhase.NONE, uEnd.TransitionPhase);
        Assert.False(uEnd.BreakerClosed);
        Assert.True(uEnd.OperationalState is TurbineOperationalState.FAULT_TRIP or TurbineOperationalState.PITCH_TO_FEATHER,
            $"Expected stopped thermal-tripped unit in FAULT_TRIP or parked PITCH_TO_FEATHER, got {uEnd.OperationalState}.");
        Assert.Equal(0.0, uEnd.SafeTelemetry.RotorRpm);
        Assert.Equal(88.0, uEnd.SafeTelemetry.PitchAngleDeg);
        Assert.True(uEnd.SafeTelemetry.HoldingBrakeEngaged);
    }

    [Fact]
    public async Task PlcRebootCompletion_PreservesActualRpmAndPitch_Bl199()
    {
        var models = LoadAllTurbinePresets();
        var geared = models["geared-dfig-3mw"];
        var baseWorld = CreateSingleTurbineWorld(geared, windSpeedMps: 10.0);
        var u0 = baseWorld.TurbineFleet.Turbines[0] with
        {
            BreakerClosed = false,
            PlcHeartbeatOk = false,
            OperationalState = TurbineOperationalState.FAULT_TRIP,
            TransitionPhase = TurbineTransitionPhase.PLC_REBOOTING,
            TransitionTicksRemaining = 1,
            TransitionTotalTicks = 0,
            ActivePowerMw = 0.0,
            Telemetry = baseWorld.TurbineFleet.Turbines[0].SafeTelemetry with
            {
                RotorRpm = 0.0,
                PitchAngleDeg = 86.5,
                HoldingBrakeEngaged = true
            }
        };
        var world = baseWorld with { TurbineFleet = baseWorld.TurbineFleet with { Turbines = [u0] } };
        await using var orch = new SimulationOrchestrator(77045UL, 1, world, [new TurbineSubsystemsEngine(enforceSubmoduleWatchdog: false, turbineModels: models)], enforceWallClockWatchdog: false);

        var r1 = await orch.StepTickAsync();
        var u1 = r1.WorldState.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineTransitionPhase.STARTING_GRID_SYNC, u1.TransitionPhase);
        Assert.Equal(0, u1.TransitionTotalTicks);
        Assert.True(u1.SafeTelemetry.RotorRpm < 1.0, $"Expected reboot completion to preserve 0.0 RPM instead of hardcoded 3.2 RPM (got {u1.SafeTelemetry.RotorRpm:F2}).");
        Assert.True(u1.SafeTelemetry.PitchAngleDeg >= 85.0, $"Expected reboot completion to preserve feathered pitch instead of hardcoded 38.0° (got {u1.SafeTelemetry.PitchAngleDeg:F1}°).");
    }

    [Fact]
    public void RotorDynamics_ColdBrakeDiscClamp_AndLightweightEtaEstimator_Bl199()
    {
        var models = LoadAllTurbinePresets();
        var mega = models["offshore-mega-18mw"];

        var step = TurbineRotorDynamics.StepRotorTick(new RotorStepInput(
            Preset: mega,
            Archetype: mega.Archetype,
            RotorDiameterM: mega.RotorDiameterM,
            RatedPowerMw: mega.RatedPowerMw,
            CurrentRpm: 0.0,
            CurrentPitchDeg: 88.0,
            CurrentBrakeDiscTempC: 10.0,
            CurrentBrakePadWearPct: 10.0,
            WindSpeedMps: 8.0,
            AirDensityKgM3: 1.225,
            AmbientTempC: 20.0,
            YawErrorDeg: 0.0,
            BladeIcePct: 0.0,
            LeadingEdgeErosionPct: 0.0,
            PitchReservePct: 100.0,
            PitchBearingWearPct: 10.0,
            DerateFactor: 1.0,
            AlgoPitchBiasDeg: 0.0,
            HwrtPitchExtraDeg: 0.0,
            BreakerClosed: false,
            HoldingBrakeEngaged: true,
            Mode: RotorOperatingMode.ParkedBraked,
            StepMinutes: 1));
        Assert.Equal(10.0, step.NextBrakeDiscTempC);

        var baseWorld = CreateSingleTurbineWorld(mega, windSpeedMps: 11.0);
        var running = baseWorld.TurbineFleet.Turbines[0] with
        {
            BreakerClosed = true,
            Telemetry = baseWorld.TurbineFleet.Turbines[0].SafeTelemetry with
            {
                RotorRpm = mega.EffectiveRotorPhysics.RatedRotorRpm,
                PitchAngleDeg = 2.0,
                HoldingBrakeEngaged = false
            }
        };
        var (pitchTicks, brakeTicks) = TurbineRotorDynamics.EstimateSpinDownTicks(running, models, 11.0, 1.225, isEmergencyBraking: false, stepMinutes: 1, ambientTempC: 12.0, pitchBearingWearPct: 60.0);
        var (relTicks, syncTicks) = TurbineRotorDynamics.EstimateSpinUpTicks(running with { Telemetry = running.SafeTelemetry with { RotorRpm = 0.0, PitchAngleDeg = 88.0 } }, models, 11.0, 1.225, stepMinutes: 1, ambientTempC: 12.0, pitchBearingWearPct: 60.0);
        Assert.True(pitchTicks >= 1 && brakeTicks >= 1);
        Assert.True(relTicks >= 1 && syncTicks >= 1);
    }
}
