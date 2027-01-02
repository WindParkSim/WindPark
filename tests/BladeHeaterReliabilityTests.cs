using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Deterministic tests for BL-063: Dry-cold AUTO blade heater false-activation,
/// single-value TUR-XXX-HTR-HRS sensor &amp; firewall stripping, 30-day safe floor +
/// 720..2160 hr 75% runtime wear curve, 90-day calendar 30% fail-to-engage risk,
/// and test/service recovery.
/// </summary>
public sealed class BladeHeaterReliabilityTests
{
    [Fact]
    public async Task DryColdSnap_AutoHeaterEngagesWithModelScaledDraw_AndOffPreventsWear()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "michigan-upper-peninsula");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);

        // Dry cold snap: -2.0 C, 0.0 mm/h precip, 0% ice!
        world = world with
        {
            WeatherSite = world.WeatherSite with
            {
                AmbientTempC = -2.0,
                PrecipitationMmph = 0.0,
                DayNumber = 10,
                TurbineWindSamples = world.TurbineFleet.Turbines.ToDictionary(
                    t => t.TurbineId,
                    _ => new TurbineWindSample(10.0, 0.0, 0.05, 0.0),
                    StringComparer.OrdinalIgnoreCase)
            },
            TurbineFleet = world.TurbineFleet with
            {
                Turbines = world.TurbineFleet.Turbines.Select((t, idx) =>
                    idx == 0 ? t with { BladeHeaterMode = BladeHeaterMode.AUTO, BladeHeaterLastCheckedDay = 10 }
                    : (idx == 1 ? t with { BladeHeaterMode = BladeHeaterMode.OFF, BladeHeaterLastCheckedDay = 10 } : t))
                    .ToList()
            }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var tickOut = await engine.ExecuteTickAsync(new EngineTickInput(
            Tick: 1,
            SimulatedMinutesPerTick: 60,
            ReadOnlyWorld: world,
            Commands: [],
            IncomingEvents: [],
            Rng: new DeterministicRng(63001UL, "engine-turbine-subsystems", 1)), CancellationToken.None);
        var nextWorld = tickOut.StatePatch!(world);

        var tAuto = nextWorld.TurbineFleet.Turbines[0];
        var tOff = nextWorld.TurbineFleet.Turbines[1];

        Assert.True(tAuto.SafeTelemetry.HeatersActive);
        Assert.Equal(0.14, tAuto.BladeHeaterDrawMw, precision: 3); // cold-climate-dfig-3p6mw = 140 kW
        Assert.Equal(1.0, tAuto.BladeHeaterRuntimeHours, precision: 3);
        Assert.Equal(1.0, tAuto.BladeHeaterHoursSinceService, precision: 3);

        Assert.False(tOff.SafeTelemetry.HeatersActive);
        Assert.Equal(0.0, tOff.BladeHeaterDrawMw, precision: 3);
        Assert.Equal(0.0, tOff.BladeHeaterRuntimeHours, precision: 3);

        // BL-135 Phase 2: BladeHeaterHoursSinceService remains a public CMMS runtime hour-meter for InspectionTrackerCatalog
        var snap = ScadaSnapshotProjector.Project(nextWorld, tickOut.EmittedEvents, []);
        Assert.Equal(1.0, snap.TurbineFleet.Turbines[0].BladeHeaterHoursSinceService, precision: 3);
        Assert.Equal(1.0, snap.TurbineFleet.Turbines[0].BladeHeaterRuntimeHours, precision: 3);
        var htrSensor = ScadaSensorStatusBuilder.FindSensorById(snap, $"{tAuto.TurbineId}-HTR-HRS");
        Assert.NotNull(htrSensor);
        Assert.Equal("1.0 hr", htrSensor!.CurrentValueDisplay);
        Assert.Equal($"{tAuto.TurbineId}-RTU-CMS", htrSensor.ControllerModuleId);
    }

    [Fact]
    public async Task SafeFloor720HrNeverFails_While720To2160HrCurveProducesApprox75PctFailureAndEmitsHtr401()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "michigan-upper-peninsula");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);
        var templateUnit = baseWorld.TurbineFleet.Turbines[0] with
        {
            BladeHeaterMode = BladeHeaterMode.MANUAL_ON,
            BladeHeaterLastCheckedDay = 10,
            BladeHeaterRuntimeHours = 0.0,
            BladeHeaterHoursSinceService = 0.0,
            BladeHeaterFaulted = false,
            Telemetry = baseWorld.TurbineFleet.Turbines[0].SafeTelemetry with { HeatersActive = true }
        };
        var wx = baseWorld.WeatherSite with
        {
            AmbientTempC = -5.0,
            PrecipitationMmph = 0.0,
            DayNumber = 10,
            TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
            {
                [templateUnit.TurbineId] = new TurbineWindSample(9.0, 0.0, 0.05, 0.0)
            }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        // 1. Verify 0% failures during 720-hour safe window
        var safeWorld = baseWorld with { WeatherSite = wx, TurbineFleet = baseWorld.TurbineFleet with { Turbines = [templateUnit with { BladeHeaterHoursSinceService = 700.0 }] } };
        for (int i = 1; i <= 19; i++)
        {
            var outTick = await engine.ExecuteTickAsync(new EngineTickInput(i, 60, safeWorld, [], [], new DeterministicRng(63002UL, "engine-turbine-subsystems", i)), CancellationToken.None);
            safeWorld = outTick.StatePatch!(safeWorld);
            Assert.False(safeWorld.TurbineFleet.Turbines[0].BladeHeaterFaulted);
        }

        // 2. Verify Monte Carlo over 200 seeds running from 720 hr -> 2,160 hr yields ~75% failures (within 65%..85%)
        int failures = 0;
        const int trials = 200;
        bool sawHtr401 = false;
        for (int seed = 1; seed <= trials; seed++)
        {
            var w = baseWorld with
            {
                WeatherSite = wx,
                TurbineFleet = baseWorld.TurbineFleet with
                {
                    Turbines = [templateUnit with { ParkedByOperator = true, BladeHeaterRuntimeHours = 720.0, BladeHeaterHoursSinceService = 720.0 }]
                }
            };
            // Run 60 steps of 1440 min (60 days = 1,440 hr) so 720 + 1440 = 2160 hr!
            for (int step = 1; step <= 60; step++)
            {
                var res = await engine.ExecuteTickAsync(new EngineTickInput(step, 1440, w, [], [], new DeterministicRng((ulong)(70000 + seed), "engine-turbine-subsystems", step)), CancellationToken.None);
                w = res.StatePatch!(w);
                if (w.TurbineFleet.Turbines[0].BladeHeaterFaulted)
                {
                    failures++;
                    if (res.EmittedEvents.Any(e => e.AlarmCode == "HTR-401" && e.Metadata?["sensorId"] == $"{templateUnit.TurbineId}-HEAT-RLY"))
                    {
                        sawHtr401 = true;
                    }
                    break;
                }
            }
        }

        double rate = failures / (double)trials;
        Assert.InRange(rate, 0.63, 0.87);
        Assert.True(sawHtr401, "Expected HTR-401 linked to TUR-XXX-HEAT-RLY on burnout");
    }

    [Fact]
    public async Task Overdue90DayWindow_Carries30PctFailToEngageRisk_AndServiceClearsFaultAndResetsWear()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "michigan-upper-peninsula");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0);
        var templateUnit = baseWorld.TurbineFleet.Turbines[0] with
        {
            BladeHeaterMode = BladeHeaterMode.MANUAL_ON,
            BladeHeaterDrawMw = 0.0,
            BladeHeaterLastCheckedDay = 1,
            BladeHeaterFaulted = false,
            Telemetry = baseWorld.TurbineFleet.Turbines[0].SafeTelemetry with { HeatersActive = false }
        };
        var wx = baseWorld.WeatherSite with
        {
            AmbientTempC = -4.0,
            DayNumber = 105, // 104 days since last check (> 90 days)
            TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
            {
                [templateUnit.TurbineId] = new TurbineWindSample(9.0, 0.0, 0.05, 0.0)
            }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        int failedEngagements = 0;
        TurbineUnitState? faultedUnit = null;
        for (int seed = 1; seed <= 200; seed++)
        {
            var w = baseWorld with { WeatherSite = wx, TurbineFleet = baseWorld.TurbineFleet with { Turbines = [templateUnit] } };
            var res = await engine.ExecuteTickAsync(new EngineTickInput(1, 10, w, [], [], new DeterministicRng((ulong)(80000 + seed), "engine-turbine-subsystems", 1)), CancellationToken.None);
            var u = res.StatePatch!(w).TurbineFleet.Turbines[0];
            if (u.BladeHeaterFaulted)
            {
                failedEngagements++;
                faultedUnit ??= u;
                Assert.Equal(0.0, u.BladeHeaterDrawMw);
            }
        }

        double failRate = failedEngagements / 200.0;
        Assert.InRange(failRate, 0.20, 0.42);
        Assert.NotNull(faultedUnit);

        // Complete pw-blade-heater-service -> clears fault, resets service hours to 0, updates last checked day
        var svcEvent = TestEventFactory.Create(
            EventId: "wo-htr-svc-1",
            Tick: 2,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: faultedUnit!.TurbineId,
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Blade heater serviced",
            Metadata: new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.CMS_ANCILLARY),
                ["workType"] = nameof(WorkOrderType.CORRECTIVE),
                ["templateId"] = "pw-blade-heater-service"
            });

        var repairWorld = baseWorld with
        {
            WeatherSite = wx,
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [faultedUnit with { BladeHeaterHoursSinceService = 950.0 }] }
        };
        var repairOut = await engine.ExecuteTickAsync(new EngineTickInput(2, 10, repairWorld, [], [svcEvent], new DeterministicRng(63099UL, "engine-turbine-subsystems", 2)), CancellationToken.None);
        var repaired = repairOut.StatePatch!(repairWorld).TurbineFleet.Turbines[0];
        Assert.False(repaired.BladeHeaterFaulted);
        Assert.Equal(105, repaired.BladeHeaterLastCheckedDay);
        Assert.True(repaired.BladeHeaterHoursSinceService < 1.0);
        Assert.Contains(repairOut.EmittedEvents, e => e.AlarmCode == "HTR-106");
    }
}
