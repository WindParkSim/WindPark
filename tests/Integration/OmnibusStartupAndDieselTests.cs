using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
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

        // Step several more 1-min ticks while stalled: RPM reaches 0.0, then nacelle slews back into wind and resumes generation!
        bool hitZeroRpm = unit1.SafeTelemetry.RotorRpm == 0.0;
        for (int tick = 2; tick <= 12; tick++)
        {
            var r = await turEngine.ExecuteTickAsync(
                new EngineTickInput(tick, 1, state, [], [], new DeterministicRng(100UL, "turbine-subsystems", tick)),
                CancellationToken.None);
            state = r.StatePatch!(state);
            if (state.TurbineFleet.Turbines[0].SafeTelemetry.RotorRpm == 0.0)
            {
                hitZeroRpm = true;
            }
        }

        var recovered = state.TurbineFleet.Turbines[0];
        Assert.True(hitZeroRpm, "Expected stalled rotor to coast all the way to 0.0 RPM while >= 85° off-wind.");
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
        bool sawOverdueCompliance = false;
        for (ulong s = 1; s <= 12; s++)
        {
            var w = MapPresetLoader.CreateInitialWorld(caBundle, startupSeed: 9000UL + (s * 97UL));
            var urgent = w.TurbineFleet.Turbines
                .Where(t => Math.Abs(t.SafeTelemetry.CableTwistTurns) >= 2.20)
                .Select(t => t.TurbineId)
                .OrderBy(id => id, StringComparer.Ordinal)
                .ToList();
            Assert.InRange(urgent.Count, 2, 4);
            urgentSets.Add(string.Join(",", urgent));

            if (w.TurbineFleet.Turbines.Any(t => t.NextComplianceDueDay <= 0))
            {
                sawOverdueCompliance = true;
            }

            // California diesel stats always reflect neglect
            Assert.InRange(w.PlantBessGrid.DieselStarterBatteryVoltageV, 20.4, 22.8);
            Assert.True(w.PlantBessGrid.DieselLastTestDay <= -94);
            Assert.InRange(w.PlantBessGrid.DieselHoursSinceLastService, 420.0, 680.0);
            Assert.InRange(w.SafeDomainInternal.SafePlantBessGrid.DieselLifespanPct, 48.0, 78.0);
        }

        Assert.True(urgentSets.Count >= 3, "Expected California urgent cable-twist turbines to vary across fresh seeds.");
        Assert.True(sawOverdueCompliance, "Expected California to roll overdue compliance inspections across seeds.");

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
            daysSinceTest: 140, serviceHours: 560.0, starterBatteryV: 21.8, lifespanPct: 60.0);
        Assert.InRange(neglectedProb, 0.45, 0.78);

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
}
