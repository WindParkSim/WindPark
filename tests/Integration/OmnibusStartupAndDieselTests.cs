using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests.Integration;

public sealed class OmnibusStartupAndDieselTests
{
    private static readonly string[] AllMapIds =
    [
        "california-coastal-basin",
        "colorado-front-range",
        "michigan-upper-peninsula",
        "nebraska-great-plains",
        "nevada-mojave-desert",
        "texas-high-plains",
        "utah-redrock-canyon",
        "virginia-atlantic-offshore"
    ];

    [Fact]
    public async Task AllMaps_StartWithContinuousWindAndNacelleAlignmentOnTickOne()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();

        foreach (string mapId in AllMapIds)
        {
            var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
            var world = MapPresetLoader.CreateInitialWorld(bundle, startupSeed: bundle.Map.DefaultSeed);
            double tick0WindDir = world.WeatherSite.WindDirectionDeg;

            // Every turbine starts aligned to the initial 06:00 AM diurnal wind bearing (within deadband).
            foreach (var t in world.TurbineFleet.Turbines)
            {
                double startDelta = Math.Abs(WindRegimeMath.NormalizeSignedAngle(t.SafeTelemetry.YawAngleDeg - tick0WindDir));
                Assert.True(startDelta <= 3.0, $"{mapId}/{t.TurbineId}: startup yaw {t.SafeTelemetry.YawAngleDeg} misaligned from wind {tick0WindDir} by {startDelta:F2}°.");
            }

            var wxEngine = new WeatherSiteEngine(enableDynamicRainFronts: false);
            var wxOut = await wxEngine.ExecuteTickAsync(
                new EngineTickInput(1, 1, world, [], [], new DeterministicRng(bundle.Map.DefaultSeed, "weather-site", 1)),
                CancellationToken.None);
            var afterWx = wxOut.StatePatch!(world);
            double tick1WindDir = afterWx.WeatherSite.WindDirectionDeg;
            double jumpDeg = Math.Abs(WindRegimeMath.NormalizeSignedAngle(tick1WindDir - tick0WindDir));

            Assert.True(jumpDeg <= 3.5, $"{mapId}: Tick 0 -> Tick 1 wind direction jumped {jumpDeg:F2}° ({tick0WindDir:F1}° -> {tick1WindDir:F1}°).");
        }
    }

    [Fact]
    public async Task MisalignedOnlineTurbine_GeneratesZeroPower_CoastsToZeroRpm_CastsNoWake_AndRecoversOnSlew()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0, startupSeed: 424242UL);

        var t0 = world.TurbineFleet.Turbines[0] with
        {
            OperationalState = TurbineOperationalState.NOMINAL,
            BreakerClosed = true,
            ParkedByOperator = false,
            ActivePowerMw = 2.0,
            Telemetry = world.TurbineFleet.Turbines[0].SafeTelemetry with
            {
                YawAngleDeg = 90.0,
                YawErrorDeg = 180.0,
                RotorRpm = 12.0,
                GeneratorRpm = 1254.0
            }
        };

        var misalignedWorld = world with
        {
            WeatherSite = world.WeatherSite with
            {
                FreeStreamWindSpeedMps = 10.0,
                WindDirectionDeg = 270.0,
                PrevailingWindCorridorDeg = 270.0,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>
                {
                    [t0.TurbineId] = new TurbineWindSample(10.0, 0.0, 0.08, 0.0)
                }
            },
            TurbineFleet = world.TurbineFleet with { Turbines = [t0] }
        };

        // Wake cone must be suppressed when misaligned >= 85° or stalled.
        Assert.False(WakeConeGeometry.ProducesWake(t0));

        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var state = misalignedWorld;
        double prevRpm = t0.SafeTelemetry.RotorRpm;

        // Tick 1 (180° -> 153° off-wind): zero power, RPM drops cleanly, zero generator RPM.
        var r1 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, state, [], [], new DeterministicRng(100UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        state = r1.StatePatch!(state);
        var unit1 = state.TurbineFleet.Turbines[0];
        Assert.Equal(0.0, unit1.ActivePowerMw);
        Assert.True(unit1.SafeTelemetry.RotorRpm < prevRpm, $"Expected RPM to coast down while facing away from wind (was {prevRpm}, got {unit1.SafeTelemetry.RotorRpm}).");
        Assert.Equal(0.0, unit1.SafeTelemetry.GeneratorRpm);
        Assert.False(WakeConeGeometry.ProducesWake(unit1));

        // Step several more 1-min ticks while stalled: RPM coasts into freewheeling idle (<= 1.2 RPM), then nacelle slews back into wind and resumes generation!
        bool hitIdleRpm = unit1.SafeTelemetry.RotorRpm <= 1.2;
        for (int tick = 2; tick <= 12; tick++)
        {
            var r = await turEngine.ExecuteTickAsync(
                new EngineTickInput(tick, 1, state, [], [], new DeterministicRng(100UL, "turbine-subsystems", tick)),
                CancellationToken.None);
            state = r.StatePatch!(state);
            if (state.TurbineFleet.Turbines[0].SafeTelemetry.RotorRpm <= 1.2)
            {
                hitIdleRpm = true;
            }
        }

        var recovered = state.TurbineFleet.Turbines[0];
        Assert.True(hitIdleRpm, "Expected stalled rotor to coast down to freewheeling idle (<= 1.2 RPM) while >= 85° off-wind.");
        Assert.True(Math.Abs(recovered.SafeTelemetry.YawErrorDeg) <= 10.0, $"Expected active yaw tracking to realign nacelle (got {recovered.SafeTelemetry.YawErrorDeg}°).");
        Assert.True(recovered.ActivePowerMw > 1.0, $"Expected realigned turbine to resume generation (got {recovered.ActivePowerMw} MW).");
        Assert.True(recovered.SafeTelemetry.RotorRpm > 5.0);
        Assert.True(WakeConeGeometry.ProducesWake(recovered));
    }

    [Fact]
    public void SeededStartupRandomization_IsDeterministicPerSeed_VariesAcrossSeeds_AndMeetsMapProfiles()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();

        // 1. California determinism & variance across seeds
        var caBundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var caA1 = MapPresetLoader.CreateInitialWorld(caBundle, startupSeed: 111111UL);
        var caA2 = MapPresetLoader.CreateInitialWorld(caBundle, startupSeed: 111111UL);
        Assert.Equal(
            caA1.TurbineFleet.Turbines.Select(t => t.SafeTelemetry.CableTwistTurns),
            caA2.TurbineFleet.Turbines.Select(t => t.SafeTelemetry.CableTwistTurns));
        Assert.Equal(
            caA1.TurbineFleet.Turbines.Select(t => t.NextComplianceDueDay),
            caA2.TurbineFleet.Turbines.Select(t => t.NextComplianceDueDay));
        Assert.Equal(caA1.PlantBessGrid.DieselStarterBatteryVoltageV, caA2.PlantBessGrid.DieselStarterBatteryVoltageV);

        var urgentSets = new HashSet<string>(StringComparer.Ordinal);
        for (ulong s = 1; s <= 20; s++)
        {
            var w = MapPresetLoader.CreateInitialWorld(caBundle, startupSeed: 9000UL + (s * 97UL));
            var urgent = w.TurbineFleet.Turbines
                .Where(t => Math.Abs(t.SafeTelemetry.CableTwistTurns) >= 2.20)
                .Select(t => t.TurbineId)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();
            Assert.InRange(urgent.Count, 2, 4);
            Assert.All(
                w.TurbineFleet.Turbines.Where(t => Math.Abs(t.SafeTelemetry.CableTwistTurns) >= 2.20),
                t => Assert.InRange(Math.Abs(t.SafeTelemetry.CableTwistTurns), 2.25, 2.60));
            urgentSets.Add(string.Join(",", urgent));

            // Strict plant-wide overdue inspection budget (2..4 total across fleet + GEN-001).
            int totalOverdue = CountBuiltInOverdueInspections(w, caBundle);
            Assert.InRange(totalOverdue, 2, 4);

            // California diesel stats always reflect neglect
            Assert.InRange(w.PlantBessGrid.DieselStarterBatteryVoltageV, 20.0, 22.2);
            Assert.True(w.PlantBessGrid.DieselLastTestDay <= -129);
            Assert.InRange(w.PlantBessGrid.DieselHoursSinceLastService, 520.0, 700.0);
            Assert.InRange(w.SafeDomainInternal.SafePlantBessGrid.DieselLifespanPct, 42.0, 70.0);
        }

        Assert.True(urgentSets.Count >= 3, "Expected California urgent cable-twist turbines to vary across fresh seeds.");

        // 2. Texas starter fleet: exactly 1 turbine due soon (4..6), rest healthy (>= 16)
        var txBundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        for (ulong s = 1; s <= 8; s++)
        {
            var tx = MapPresetLoader.CreateInitialWorld(txBundle, startupSeed: 5000UL + (s * 53UL));
            var dueSoon = tx.TurbineFleet.Turbines.Where(t => t.NextComplianceDueDay is >= 4 and <= 6).ToList();
            var healthy = tx.TurbineFleet.Turbines.Where(t => t.NextComplianceDueDay >= 16).ToList();
            Assert.Single(dueSoon);
            Assert.Equal(tx.TurbineFleet.Turbines.Count - 1, healthy.Count);
            Assert.InRange(tx.PlantBessGrid.DieselStarterBatteryVoltageV, 25.8, 26.5);
            Assert.True(tx.PlantBessGrid.DieselHoursSinceLastService <= 85.0);
        }
    }

    [Fact]
    public async Task DieselNeglectFailureCurve_ScalesWithNeglect_AndRecoversToZeroAfterServiceAndLoadTest()
    {
        // Maintained diesel => 0.0 fail probability
        Assert.Equal(0.0, PlantBessGridEngine.ComputeDieselFailToStartProbability(
            daysSinceTest: 30, serviceHours: 40.0, starterBatteryV: 26.2, lifespanPct: 98.0));

        // Neglected California-like diesel => substantial fail probability
        double neglectedProb = PlantBessGridEngine.ComputeDieselFailToStartProbability(
            daysSinceTest: 180, serviceHours: 610.0, starterBatteryV: 21.4, lifespanPct: 55.0);
        Assert.InRange(neglectedProb, 0.50, 0.88);

        // Closed-loop service + load test clears neglect and restores reliable 0.0% failure curve
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var world = MapPresetLoader.CreateInitialWorld(bundle, startupSeed: bundle.Map.DefaultSeed);
        world = world with
        {
            PlantBessGrid = world.PlantBessGrid with
            {
                DieselFuelReservePct = 85.0,
                DieselStarterBatteryVoltageV = 22.0,
                DieselLastTestDay = -120,
                DieselHoursSinceLastService = 540.0,
                DieselFailedToStartLocked = false
            },
            DomainInternal = world.SafeDomainInternal with
            {
                PlantBessGrid = world.SafeDomainInternal.SafePlantBessGrid with
                {
                    DieselLifespanPct = 65.0
                }
            }
        };

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: bundle.Map, turbineModels: bundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
        ];

        await using var orch = new SimulationOrchestrator(88001UL, 60, world, engines, enforceWallClockWatchdog: false);

        // Dispatch GEN-001 service (clears hours, restores starter battery to 26.4 V)
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-dsl-svc", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GEN-001",
            CommandType.CREATE_WORK_ORDER,
            new Dictionary<string, string>
            {
                ["templateId"] = "ec-diesel-gen-service",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        for (int i = 0; i < 12; i++) await orch.StepTickAsync();

        var afterService = orch.CurrentState.PlantBessGrid;
        Assert.Equal(0.0, afterService.DieselHoursSinceLastService);
        Assert.True(afterService.DieselStarterBatteryVoltageV >= 26.0);
        Assert.False(afterService.DieselFailedToStartLocked);

        // Run load test to update DieselLastTestDay
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-dsl-test", orch.CurrentState.Tick, CommandIssuer.PLAYER_OPERATOR, EngineId.WORK_FLEET_EMERGENCY, "GEN-001",
            CommandType.BOOK_INSPECTION_SERVICE,
            new Dictionary<string, string>
            {
                ["templateId"] = "pw-diesel-gen-test",
                ["dispatchPriority"] = nameof(DispatchPriority.EMERGENCY)
            }));
        for (int i = 0; i < 10; i++) await orch.StepTickAsync();

        var afterTest = orch.CurrentState.PlantBessGrid;
        int daysSinceTest = Math.Max(0, orch.CurrentState.WeatherSite.DayNumber - afterTest.DieselLastTestDay);
        Assert.Equal(0.0, PlantBessGridEngine.ComputeDieselFailToStartProbability(
            daysSinceTest,
            afterTest.DieselHoursSinceLastService,
            afterTest.DieselStarterBatteryVoltageV,
            orch.CurrentState.SafeDomainInternal.SafePlantBessGrid.DieselLifespanPct));
    }

    [Fact]
    public void DispatchCatalog_CoversGeneratorBrushesAndSlipRings_AndPassesTechnicalCopyRules()
    {
        var catalog = DispatchCatalog.LoadDefault();
        var genSvc = catalog.DispatchTypes.Single(t => t.TemplateId == "pw-generator-service");
        Assert.Contains("carbon brush", genSvc.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("slip ring", genSvc.Description, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("contactor", genSvc.Description, StringComparison.OrdinalIgnoreCase);

        foreach (var tpl in catalog.DispatchTypes)
        {
            Assert.DoesNotContain("\u2014", tpl.Description, StringComparison.Ordinal);
            Assert.DoesNotContain("Chaos Engine", tpl.Description, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("simulation tick", tpl.Description, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public async Task CaliforniaTickOne_EmitsYaw202WarningForPreTwistedUnits_WithoutCriticalOrAutoUntwist()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var caBundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var world = MapPresetLoader.CreateInitialWorld(caBundle, startupSeed: caBundle.Map.DefaultSeed);
        var expectedPreTwisted = world.TurbineFleet.Turbines
            .Where(t => Math.Abs(t.SafeTelemetry.CableTwistTurns) >= TurbineSensorDescriptors.YawTwistWarningTurns)
            .Select(t => t.TurbineId)
            .OrderBy(static id => id, StringComparer.Ordinal)
            .ToList();
        Assert.InRange(expectedPreTwisted.Count, 2, 4);

        var turEngine = new TurbineSubsystemsEngine(turbineModels: caBundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var outTick1 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, world, [], [], new DeterministicRng(caBundle.Map.DefaultSeed, "turbine-subsystems", 1)),
            CancellationToken.None);

        var yaw202Targets = outTick1.EmittedEvents
            .Where(static e => e.AlarmCode == "YAW-202")
            .Select(static e => e.TargetEntityId ?? string.Empty)
            .OrderBy(static id => id, StringComparer.Ordinal)
            .ToList();

        Assert.Equal(expectedPreTwisted, yaw202Targets);
        Assert.DoesNotContain(outTick1.EmittedEvents, static e => e.AlarmCode == "YAW-401");
        Assert.DoesNotContain(outTick1.EmittedEvents, static e => e.AlarmCode == "YAW-103");
    }

    [Fact]
    public async Task CaliforniaRain_DoesNotTripAllTenDegradedSealTurbinesSimultaneously()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var caBundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var rainEvent = caBundle.Events["rain-nacelle-seal-ground-fault"];
        var world = MapPresetLoader.CreateInitialWorld(caBundle, initialPrecipitationMmph: 4.0, startupSeed: caBundle.Map.DefaultSeed);

        // Sanity-check that California really does have >= 8 legacy turbines below the 72% seal threshold.
        int vulnerableCount = world.TurbineFleet.Turbines.Count(t => t.HousingSealIntegrityPct <= 72.0);
        Assert.True(vulnerableCount >= 8, $"Expected California legacy fleet to have >= 8 units with seal <= 72% (found {vulnerableCount}).");

        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(enableDynamicRainFronts: false),
            new ChaosEngine(events: [rainEvent], wrenches: [], map: caBundle.Map),
            new TurbineSubsystemsEngine(turbineModels: caBundle.TurbineModels, enforceSubmoduleWatchdog: false),
            new WorkFleetEmergencyEngine(activeMap: caBundle.Map, turbineModels: caBundle.TurbineModels),
            new PlantBessGridEngine(economyProfile: caBundle.Map.EconomyProfile, marketProfile: caBundle.Map.SafeMarketProfile)
        ];

        await using var orch = new SimulationOrchestrator(caBundle.Map.DefaultSeed, 1, world, engines, enforceWallClockWatchdog: false);
        orch.EnqueueCommand(new CommandEnvelope(
            "cmd-ca-rain-front",
            0,
            CommandIssuer.PLAYER_OPERATOR,
            EngineId.WEATHER_SITE,
            null,
            CommandType.DEBUG_SET_WEATHER,
            new Dictionary<string, string> { ["preset"] = "RAIN" }));
        var tripsByTick = new Dictionary<long, int>();
        var trippedUnits = new HashSet<string>(StringComparer.Ordinal);

        for (int i = 0; i < 60; i++)
        {
            var r = await orch.StepTickAsync();
            foreach (var ev in r.EmittedEvents.Where(static e => e.AlarmCode == "ELEC-402"))
            {
                trippedUnits.Add(ev.TargetEntityId ?? string.Empty);
                tripsByTick[r.WorldState.Tick] = tripsByTick.GetValueOrDefault(r.WorldState.Tick) + 1;
            }
        }

        Assert.InRange(trippedUnits.Count, 1, 2);
        Assert.All(tripsByTick.Values, count => Assert.Equal(1, count));
    }

    [Fact]
    public async Task ManualDieselStart_ChecksNeglectFailureProbability_OnCalifornia()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var caBundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        int failures = 0;

        for (ulong s = 1; s <= 25; s++)
        {
            ulong seed = 70000UL + (s * 131UL);
            var world = MapPresetLoader.CreateInitialWorld(caBundle, startupSeed: seed);
            var plantEngine = new PlantBessGridEngine(economyProfile: caBundle.Map.EconomyProfile, marketProfile: caBundle.Map.SafeMarketProfile);
            var cmd = new CommandEnvelope(
                $"cmd-manual-dsl-{s}",
                1,
                CommandIssuer.PLAYER_OPERATOR,
                EngineId.PLANT_BESS_GRID,
                "GEN-001",
                CommandType.SET_AUX_UNIT_MODE,
                new Dictionary<string, string>
                {
                    ["unitId"] = "GEN-001",
                    ["mode"] = nameof(AuxUnitOperatingMode.START_RUN)
                });

            var result = await plantEngine.ExecuteTickAsync(
                new EngineTickInput(1, 1, world, [cmd], [], new DeterministicRng(seed, "plant-bess-grid", 1)),
                CancellationToken.None);

            if (result.EmittedEvents.Any(static e => e.EventType == "DIESEL_GEN_START_FAILED" && e.AlarmCode == "AUX-402"))
            {
                failures++;
            }
        }

        Assert.True(failures >= 12, $"Expected manual GEN-001 START_RUN on neglected California seeds to fail majority of the time (got {failures}/25 failures).");
    }

    [Fact]
    public async Task GroundFaultTrip_AutoTriggersStagedSpinDownAndParksTurbine()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0, startupSeed: 424242UL);
        string targetId = world.TurbineFleet.Turbines[0].TurbineId;

        var runningUnit = world.TurbineFleet.Turbines[0] with
        {
            OperationalState = TurbineOperationalState.NOMINAL,
            BreakerClosed = true,
            ParkedByOperator = false,
            ActivePowerMw = 2.0,
            Telemetry = world.TurbineFleet.Turbines[0].SafeTelemetry with
            {
                RotorRpm = 12.1,
                GeneratorRpm = 1264.0,
                PitchAngleDeg = 2.0,
                HoldingBrakeEngaged = false
            }
        };

        var state = world with
        {
            WeatherSite = world.WeatherSite with
            {
                FreeStreamWindSpeedMps = 10.0,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>
                {
                    [targetId] = new TurbineWindSample(10.0, 0.0, 0.08, 0.0)
                }
            },
            TurbineFleet = world.TurbineFleet with { Turbines = [runningUnit] }
        };

        var gfTrigger = TestEventFactory.Create(
            EventId: $"test-gf-{targetId}-t1",
            Tick: 1,
            SourceEngine: EngineId.CHAOS_ENGINE,
            TargetEntityId: targetId,
            EventType: "INTERNAL_GROUND_FAULT_TRIGGER",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Test ground fault trigger.",
            Metadata: new Dictionary<string, string>
            {
                ["alarmCode"] = "ELEC-402",
                ["scadaAlarmText"] = "ELECTRICAL GROUND/INSULATION FAULT: PROTECTIVE TRIP",
                ["triggerMoistureSensor"] = "false"
            });

        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var r1 = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 1, state, [], [gfTrigger], new DeterministicRng(100UL, "turbine-subsystems", 1)),
            CancellationToken.None);
        state = r1.StatePatch!(state);
        var t1 = state.TurbineFleet.Turbines[0];

        Assert.Contains(r1.EmittedEvents, static e => e.AlarmCode == "ELEC-402");
        Assert.True(t1.GroundFaultAlarm);
        Assert.False(t1.BreakerClosed);
        Assert.Equal(0.0, t1.ActivePowerMw);
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, t1.OperationalState);
        Assert.False(t1.ParkedByOperator);
        Assert.True(
            t1.TransitionPhase is TurbineTransitionPhase.SPINNING_DOWN_PITCH or TurbineTransitionPhase.SPINNING_DOWN_BRAKE,
            $"Expected staged aerodynamic spin-down on ELEC-402 trip, got {t1.TransitionPhase}.");
        Assert.True(t1.SafeTelemetry.RotorRpm > 0.1, $"Expected rotor RPM to coast down rather than snap to 0 instantly (got {t1.SafeTelemetry.RotorRpm}).");

        for (int tick = 2; tick <= 12; tick++)
        {
            var r = await turEngine.ExecuteTickAsync(
                new EngineTickInput(tick, 1, state, [], [], new DeterministicRng(100UL, "turbine-subsystems", tick)),
                CancellationToken.None);
            state = r.StatePatch!(state);
            if (state.TurbineFleet.Turbines[0].ParkedByOperator)
            {
                break;
            }
        }

        var parked = state.TurbineFleet.Turbines[0];
        Assert.Equal(TurbineTransitionPhase.NONE, parked.TransitionPhase);
        Assert.Equal(0.0, parked.SafeTelemetry.RotorRpm);
        Assert.True(parked.SafeTelemetry.HoldingBrakeEngaged);
        Assert.True(parked.ParkedByOperator);
        Assert.Equal(TurbineOperationalState.FAULT_TRIP, parked.OperationalState);
    }

    private static int CountBuiltInOverdueInspections(SimulationWorldState world, LoadedMapBundle bundle)
    {
        const int currentDay = 1;
        int overdue = 0;
        foreach (var unit in world.TurbineFleet.Turbines)
        {
            var model = bundle.TurbineModels[unit.ModelId];
            var caps = model.EffectiveCapabilities;
            if (unit.NextComplianceDueDay - currentDay < 0) overdue++;
            if (180 - (currentDay - unit.SafeTelemetry.YawBrakeLastServicedDay) < 0) overdue++;
            if (30 - (currentDay - unit.LastPitchExerciseDay) < 0) overdue++;
            if (unit.Archetype != DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
            {
                int oilCycle = caps.HasOilDebrisMonitor ? 540 : 360;
                if (oilCycle - (currentDay - unit.LastGearboxOilChangeDay) < 0) overdue++;
            }
            if (caps.HasBladeHeaterSystem && 90 - (currentDay - unit.BladeHeaterLastCheckedDay) < 0) overdue++;
            if (caps.NacelleCoolingType == NacelleCoolingType.ACTIVE_HVAC_CHILLER && 90 - (currentDay - unit.HvacLastCheckedDay) < 0) overdue++;
            if ((caps.HasYawBackupBattery || unit.HasRetrofit("YAW_BACKUP_BATTERY")) && 90 - (currentDay - unit.YawBackupBatteryLastTestedDay) < 0) overdue++;
        }

        var plant = world.PlantBessGrid;
        if (plant.IsDieselBuilt)
        {
            if (90 - (currentDay - plant.DieselLastTestDay) < 0) overdue++;
            if (DispatchPricingPolicy.DieselServiceIntervalHours - plant.DieselHoursSinceLastService <= 0.0) overdue++;
        }

        return overdue;
    }
}
