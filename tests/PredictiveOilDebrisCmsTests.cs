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
/// Deterministic tests for BL-073: Leading-indicator ferrous oil debris monitoring (GEAR-205 >= 65 ppm)
/// rising ahead of CMS vibration spikes (VIB-201 >= 2.8 mm/s), firewall stripping of internal
/// BearingMicroPittingStage, and preventive recovery via pw-gearbox-oil-flush.
/// </summary>
public sealed class PredictiveOilDebrisCmsTests
{
    [Fact]
    public async Task BoostedGearedUnit_EmitsLeadingGear205OilDebrisBeforeVib201_AndFlushResetsPitting()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.5);
        var megaModel = bundle.TurbineModels["mega-onshore-7p5mw"]; // HasOilDebrisMonitor = true, Boost 110%

        var unit = baseWorld.TurbineFleet.Turbines[0] with
        {
            ModelId = megaModel.ModelId,
            RatedPowerMw = megaModel.RatedPowerMw,
            DerateCapPct = 110.0,
            RemoteFleetControl = false,
            HvacLastCheckedDay = 10,
            BladeHeaterLastCheckedDay = 10,
            Sensors = SensorCatalog.CreateDefaultTurbineSensors("TUR-001", megaModel.Archetype, 1, megaModel.EffectiveCapabilities).ToList()
        };

        var world = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                AmbientTempC = 22.0,
                DayNumber = 10,
                TurbineWindSamples = new Dictionary<string, TurbineWindSample>(StringComparer.OrdinalIgnoreCase)
                {
                    [unit.TurbineId] = new(11.5, 0.0, 0.05, 0.0)
                }
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = [unit] }
        };

        var engine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);

        long? gear205Tick = null;
        double? vibAtGear205 = null;
        long? vib201Tick = null;

        for (int tick = 1; tick <= 160; tick++)
        {
            var res = await engine.ExecuteTickAsync(
                new EngineTickInput(tick, 60, world, [], [], new DeterministicRng(73001UL, "engine-turbine-subsystems", tick)),
                CancellationToken.None);
            world = res.StatePatch!(world);
            var u = world.TurbineFleet.Turbines[0];

            if (gear205Tick is null && res.EmittedEvents.Any(e => e.AlarmCode == "GEAR-205" && e.Metadata?["sensorId"] == "TUR-001-OIL-DEBRIS"))
            {
                gear205Tick = tick;
                vibAtGear205 = u.SafeTelemetry.GearboxVibrationMmS;
            }
            if (vib201Tick is null && res.EmittedEvents.Any(e => e.AlarmCode == "VIB-201" && e.Metadata?["sensorId"] == "TUR-001-CMS-VIB"))
            {
                vib201Tick = tick;
                break;
            }
        }

        Assert.NotNull(gear205Tick);
        Assert.True(vibAtGear205 < 2.8, $"Expected GEAR-205 oil debris warning BEFORE vibration crossed 2.8 mm/s, got {vibAtGear205:F2} mm/s");
        Assert.NotNull(vib201Tick);
        Assert.True(gear205Tick < vib201Tick, $"Expected leading GEAR-205 (tick {gear205Tick}) strictly earlier than VIB-201 (tick {vib201Tick})");

        // Compile-time firewall: BearingMicroPittingStage lives strictly in DomainInternalState and never in ScadaSnapshot
        var snap = ScadaSnapshotProjector.Project(world, [], []);
        Assert.True(world.SafeDomainInternal.GetTurbine("TUR-001").BearingMicroPittingStage > 45.0);
        Assert.DoesNotContain("bearingMicroPittingStage", System.Text.Json.JsonSerializer.Serialize(snap), StringComparison.OrdinalIgnoreCase);

        // Preventive pw-gearbox-oil-flush resets micro-pitting & ferrous debris
        var flushEv = TestEventFactory.Create(
            EventId: "wo-flush-1",
            Tick: 99,
            SourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            TargetEntityId: "TUR-001",
            EventType: "WORK_ORDER_COMPLETED",
            Severity: AlarmSeverity.INFO,
            Visibility: EventVisibility.INTERNAL_BUS_ONLY,
            AlarmCode: null,
            Summary: "Gearbox oil flush complete",
            Metadata: new Dictionary<string, string>
            {
                ["targetSubsystem"] = nameof(WorkOrderSubsystem.DRIVETRAIN_GEARBOX),
                ["workType"] = nameof(WorkOrderType.PREVENTIVE),
                ["templateId"] = "pw-gearbox-oil-flush"
            });

        var flushOut = await engine.ExecuteTickAsync(
            new EngineTickInput(99, 10, world with { TurbineFleet = world.TurbineFleet with { Turbines = [world.TurbineFleet.Turbines[0] with { ParkedByOperator = true }] } }, [], [flushEv], new DeterministicRng(73099UL, "engine-turbine-subsystems", 99)),
            CancellationToken.None);
        var flushedWorld = flushOut.StatePatch!(world);
        var flushed = flushedWorld.TurbineFleet.Turbines[0];
        Assert.Equal(0.0, flushedWorld.SafeDomainInternal.GetTurbine("TUR-001").BearingMicroPittingStage);
        Assert.Equal(8.0, flushed.SafeTelemetry.OilDebrisPpm);
        Assert.Equal(0.35, flushed.SafeTelemetry.LubeFilterDeltaPBar);
        Assert.Contains(flushOut.EmittedEvents, e => e.AlarmCode == "GEAR-105");
    }
}
