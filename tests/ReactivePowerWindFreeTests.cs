using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Presets;
using WindPark.Core.Rng;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// Deterministic tests for BL-072: Model-tiered reactive power (NONE vs. DYNAMIC_ONLINE_ONLY vs.
/// STOPPED_ROTOR_STATCOM / WindFREE™), single-value TUR-XXX-CONV-MVAR sensor, converter thermal rise,
/// ancillary reactive revenue ($/MVArh), and 138 kV POI voltage support avoiding GRID-209 penalties.
/// </summary>
public sealed class ReactivePowerWindFreeTests
{
    [Fact]
    public async Task CalmWindLull_StatcomSuppliesStoppedRotorMvar_EarnsAncillaryRevenueAndPreventsGrid209()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var baseWorld = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 1.5);
        var megaModel = bundle.TurbineModels["mega-onshore-7p5mw"]; // STOPPED_ROTOR_STATCOM
        var dfigModel = bundle.TurbineModels["geared-dfig-3mw"];    // DYNAMIC_ONLINE_ONLY

        var units = Enumerable.Range(1, 4).Select(i =>
        {
            string id = $"TUR-{i:D3}";
            var m = i <= 3 ? megaModel : dfigModel;
            return baseWorld.TurbineFleet.Turbines[0] with
            {
                TurbineId = id,
                ModelId = m.ModelId,
                Archetype = m.Archetype,
                RatedPowerMw = m.RatedPowerMw,
                ReactivePowerMode = ReactivePowerMode.STOPPED_ROTOR_STATCOM,
                Sensors = SensorCatalog.CreateDefaultTurbineSensors(id, m.Archetype, 1, m.EffectiveCapabilities).ToList()
            };
        }).ToList();

        // Calm wind lull (1.5 m/s -> below cut-in -> 0 MW active generation!)
        var lullWorld = baseWorld with
        {
            WeatherSite = baseWorld.WeatherSite with
            {
                FreeStreamWindSpeedMps = 1.5,
                AmbientTempC = 20.0,
                DayNumber = 5,
                TurbineWindSamples = units.ToDictionary(
                    u => u.TurbineId,
                    _ => new TurbineWindSample(1.5, 0.0, 0.05, 0.0),
                    StringComparer.OrdinalIgnoreCase)
            },
            TurbineFleet = baseWorld.TurbineFleet with { Turbines = units },
            PlantBessGrid = baseWorld.PlantBessGrid with { PoiReactiveTargetMvar = 4.0 }
        };

        var turEngine = new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false);
        var plantEngine = new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile);

        // Step 1: Turbine engine computes stopped-rotor STATCOM MVAr for mega models, 0 MVAr for DFIG online-only
        var turOut = await turEngine.ExecuteTickAsync(
            new EngineTickInput(1, 60, lullWorld, [], [], new DeterministicRng(72001UL, "engine-turbine-subsystems", 1)),
            CancellationToken.None);
        var afterTur = turOut.StatePatch!(lullWorld);

        Assert.Equal(0.0, afterTur.TurbineFleet.Turbines[0].ActivePowerMw);
        Assert.Equal(TurbineOperationalState.STANDBY, afterTur.TurbineFleet.Turbines[0].OperationalState);
        Assert.True(afterTur.TurbineFleet.Turbines[0].ReactivePowerMvar >= 0.9,
            $"Expected WindFREE STATCOM unit to supply reactive MVAr while stopped, got {afterTur.TurbineFleet.Turbines[0].ReactivePowerMvar}");
        Assert.Equal(0.0, afterTur.TurbineFleet.Turbines[3].ReactivePowerMvar); // DFIG online-only drops to 0 MVAr when stopped

        // Verify TUR-001-CONV-MVAR sensor projects STATCOM status
        var snap = ScadaSnapshotProjector.Project(afterTur, turOut.EmittedEvents, []);
        var qSensor = ScadaSensorStatusBuilder.FindSensorById(snap, "TUR-001-CONV-MVAR");
        Assert.NotNull(qSensor);
        Assert.Equal("STATCOM", qSensor!.StatusLabel);
        Assert.Equal("TUR-001-PLC-CONV", qSensor.ControllerModuleId);

        // Step 2: Plant engine settles ancillary revenue and holds POI voltage inside 0.95..1.05 p.u. (no GRID-209!)
        var plantOut = await plantEngine.ExecuteTickAsync(
            new EngineTickInput(1, 60, afterTur, [], [], new DeterministicRng(72002UL, "engine-plant-bess-grid", 1)),
            CancellationToken.None);
        var afterPlant = plantOut.StatePatch!(afterTur);

        Assert.True(afterPlant.PlantBessGrid.AncillaryReactiveRevenueUsd > 0.0);
        Assert.True(afterPlant.PlantBessGrid.PoiReactiveSupportMvar >= 2.5);
        Assert.InRange(afterPlant.PlantBessGrid.PoiVoltagePu, 0.96, 1.04);
        Assert.DoesNotContain(plantOut.EmittedEvents, e => e.AlarmCode == "GRID-209");

        // Compare against UNITY_PF (0 MVAr support) during the same calm lull -> voltage droops & GRID-209 penalty fires!
        var noSupportWorld = afterTur with
        {
            TurbineFleet = afterTur.TurbineFleet with
            {
                Turbines = afterTur.TurbineFleet.Turbines.Select(t => t with { ReactivePowerMvar = 0.0 }).ToList()
            }
        };
        var penaltyOut = await plantEngine.ExecuteTickAsync(
            new EngineTickInput(2, 60, noSupportWorld, [], [], new DeterministicRng(72003UL, "engine-plant-bess-grid", 2)),
            CancellationToken.None);
        var penaltyPlant = penaltyOut.StatePatch!(noSupportWorld).PlantBessGrid;
        Assert.Equal(0.0, penaltyPlant.AncillaryReactiveRevenueUsd);
        Assert.True(penaltyPlant.PoiVoltagePu <= 0.96);
    }
}
