using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using Xunit;

namespace WindPark.Tests;

/// <summary>
/// BL-040 Phases 2 &amp; 3 deterministic tests verifying the 12 new Converter/Synchroscope/Generator/
/// Drivetrain/Pitch/Strain/LPS/Intake turbine sensors, automatic save-slot backfilling,
/// strict 4-tier OT/SCADA controller linkage, and live physics telemetry updates.
/// </summary>
public sealed class Wave3ExpandedTurbineSensorsTests
{
    private static readonly string[] ExpectedNewSuffixes =
    [
        "CONV-DC", "CONV-PF", "CONV-SYNC", "CONV-COOL", "PAD-XFMR",
        "GEN-PHASES", "GEN-BRG-DE", "GEN-BRG-NDE", "OIL-DEBRIS", "OIL-FILT-DP",
        "PITCH-ASYM", "PITCH-RESV", "BLD-STRAIN",
        "LPS-CNT", "AIR-FILT"
    ];

    [Fact]
    public async Task ExpandedTurbineSensorSuite_PopulatesAll12NewSensors_LinksToTrackedControllers_AndBackfillsLegacySaves()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 11.0);

        // Simulate a legacy save with empty sensor list on TUR-001 -> EnsureAllTurbineSensors must backfill all sensors!
        var legacyBackfilled = SensorCatalog.EnsureAllTurbineSensors(Array.Empty<SensorHealthRecord>(), "TUR-001", DrivetrainArchetype.GEARED_DFIG, 1);
        foreach (string suffix in ExpectedNewSuffixes)
        {
            Assert.Contains(legacyBackfilled, s => s.SensorId == $"TUR-001-{suffix}" && !string.IsNullOrWhiteSpace(s.ControllerModuleId));
        }

        await using var orch = new SimulationOrchestrator(
            73040UL, 10, world,
            [
                new WeatherSiteEngine(enableDynamicRainFronts: false),
                new ChaosEngine(events: [], map: bundle.Map),
                new TurbineSubsystemsEngine(turbineModels: bundle.TurbineModels, enforceSubmoduleWatchdog: false),
                new WorkFleetEmergencyEngine(),
                new PlantBessGridEngine(economyProfile: bundle.Map.EconomyProfile, marketProfile: bundle.Map.SafeMarketProfile)
            ],
            enforceWallClockWatchdog: false);

        for (int i = 0; i < 3; i++)
        {
            await orch.StepTickAsync();
        }

        var snap = ScadaSnapshotProjector.Project(orch.CurrentState, [], [], []);
        var allSensors = ScadaSensorStatusBuilder.BuildAllSensors(snap);

        foreach (var turbine in snap.TurbineFleet.Turbines)
        {
            var expectedControllers = ControllerModuleCatalog.CreateTurbineModules(turbine.TurbineId, turbine.Archetype)
                .Select(static m => m.ControllerModuleId)
                .ToHashSet(StringComparer.OrdinalIgnoreCase);

            foreach (string suffix in ExpectedNewSuffixes)
            {
                string sid = $"{turbine.TurbineId}-{suffix}";
                var item = allSensors.FirstOrDefault(s => s.SensorId == sid);

                // Direct-drive gearless models omit gearbox OIL-DEBRIS per BL-069 TurbineModelCapabilities.
                if (suffix == "OIL-DEBRIS" && turbine.Archetype == DrivetrainArchetype.DIRECT_DRIVE_SYNCHRONOUS)
                {
                    Assert.Null(item);
                    continue;
                }

                Assert.NotNull(item);
                Assert.Contains(item!.ControllerModuleId, expectedControllers);
                Assert.False(string.IsNullOrWhiteSpace(item.CurrentValueDisplay));
                Assert.True(item.LatencyMs > 0);
            }

            // Verify realistic live physics coupling on expanded telemetry!
            var tel = turbine.SafeTelemetry;
            Assert.InRange(tel.DcLinkVoltageV, 1050.0, 1250.0);
            Assert.InRange(tel.PowerFactor, 0.94, 1.0);
            Assert.True(tel.BladeRootStrainUe > 250.0);
            Assert.True(tel.PitchReservePct >= 50.0);
            Assert.True(tel.IntakeFilterDeltaPPa >= 55.0);
        }
    }
}
