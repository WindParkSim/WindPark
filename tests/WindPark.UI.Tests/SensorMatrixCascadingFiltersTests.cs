using System.Windows.Controls;
using System.Windows.Data;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Persistence;
using WindPark.UI;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class SensorMatrixCascadingFiltersTests
{
    [Fact]
    public async Task SensorMatrix_CascadesCategoryLocationComponent_AutoResetsInvalidChildren_AndFiltersGen001Cleanly()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(bundle.Map.DefaultSeed, 1, world, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        using var vm = new ScadaMainViewModel(session, false);

        // 1. GEN-001 Backup Diesel Generator appears as its own distinct Location under Grid / BESS
        Assert.Contains("GEN-001 Backup Diesel Generator", vm.SensorLocationFilters);

        // Selecting Category = "Weather" narrows Location & Component dropdowns to Weather sensors only
        vm.SelectedSensorCategory = "Weather";
        Assert.DoesNotContain("GEN-001 Backup Diesel Generator", vm.SensorLocationFilters);
        Assert.Contains("MET-001 Met Mast #1", vm.SensorLocationFilters);
        Assert.DoesNotContain("Backup Diesel Generator", vm.SensorComponentFilters);

        // Select a Weather location + component, then switch Category to "Grid / BESS" -> invalid children auto-reset!
        vm.SelectedSensorLocation = "MET-001 Met Mast #1";
        vm.SelectedSensorComponent = "Wind Profiling";
        Assert.Equal("MET-001 Met Mast #1", vm.SelectedSensorLocation);
        Assert.Equal("Wind Profiling", vm.SelectedSensorComponent);

        vm.SelectedSensorCategory = "Grid / BESS";
        Assert.Equal("All Locations", vm.SelectedSensorLocation);
        Assert.Equal("All Components", vm.SelectedSensorComponent);
        Assert.Contains("GEN-001 Backup Diesel Generator", vm.SensorLocationFilters);

        // 2. Selecting GEN-001 narrows Component dropdown strictly to Backup Diesel Generator and shows only GEN-001 sensors
        vm.SelectedSensorLocation = "GEN-001 Backup Diesel Generator";
        Assert.Equal(["All Components", "Backup Diesel Generator"], vm.SensorComponentFilters.ToArray());

        var visibleGenSensors = vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().ToList();
        Assert.True(visibleGenSensors.Count >= 5);
        Assert.All(visibleGenSensors, s =>
        {
            Assert.Equal("GEN-001", s.HostEntityId);
            Assert.Equal("diesel-gen", s.ComponentKey);
            Assert.Equal("GEN-001-RTU-AUX", s.ControllerModuleId);
        });

        // 3. Switching Location to SUB-001 auto-resets invalid "Backup Diesel Generator" component and excludes diesel sensors
        vm.SelectedSensorComponent = "Backup Diesel Generator";
        vm.SelectedSensorLocation = "SUB-001 Substation (138 kV)";
        Assert.Equal("All Components", vm.SelectedSensorComponent);
        Assert.DoesNotContain("Backup Diesel Generator", vm.SensorComponentFilters);
        var visibleSubSensors = vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().ToList();
        Assert.DoesNotContain(visibleSubSensors, s => s.HostEntityId == "GEN-001");

        // 4. Deep-link navigation from Equipment Detail -> Sensors tab focuses cleanly on GEN-001 / diesel-gen
        vm.ApplyEquipmentSensorFilter(new SensorFilterNavigationRequest("GEN-001", "diesel-gen"));
        Assert.Equal("GEN-001 Backup Diesel Generator", vm.SelectedSensorLocation);
        Assert.Equal("Backup Diesel Generator", vm.SelectedSensorComponent);
        var deepLinked = vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().ToList();
        Assert.NotEmpty(deepLinked);
        Assert.All(deepLinked, s => Assert.Equal("GEN-001", s.HostEntityId));

        // 5. Post-construction BL-100 parity: commissioning INF_TX_LINE_UPRATE + expanded BESS rack BES-105 populates immediately
        vm.ResetAllSensorFilters();
        var racks = session.CurrentSnapshot.PlantBessGrid.SafeSubstationTelemetry.SafeRacks.ToList();
        racks.Add(racks[0] with { RackId = "BES-105", SlotIndex = 5 });
        var upgradedSnap = session.CurrentSnapshot with
        {
            PlantBessGrid = session.CurrentSnapshot.PlantBessGrid with
            {
                InstalledPlantUpgrades = ["INF_TX_LINE_UPRATE"],
                BessSubstationTelemetry = session.CurrentSnapshot.PlantBessGrid.SafeSubstationTelemetry with
                {
                    BessRacks = racks,
                    PoiDynamicLineRatingMw = 165.0
                }
            }
        };
        vm.ApplySnapshot(upgradedSnap);
        Assert.Contains("BES-105 BESS Rack #5", vm.SensorLocationFilters);
        Assert.Contains(vm.ScadaSensors, s => s.SensorId == "SUB-001-POI-DLR" && s.HostEntityId == "SUB-001");
    }

    [Fact]
    public void SaveGameMigrator_MigratesLegacySub001DieselSensorsToGen001_PreservingHealthAndServiceHistory()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);

        // Simulate a legacy save where diesel sensors still carry SUB-001-* IDs and point to SUB-001 / station-aux / SUB-001-RTU-AUX
        var legacyPlantSensors = SensorCatalog.CreateDefaultPlantSensors(1)
            .Select(s => s.SensorId switch
            {
                "GEN-001-AUX-DSL" => s with { SensorId = "SUB-001-AUX-DSL", HostEntityId = "SUB-001", ComponentKey = "station-aux", ControllerModuleId = "SUB-001-RTU-AUX", HealthPct = 77.5, LastServicedDay = 12 },
                "GEN-001-DSL-TEMP" => s with { SensorId = "SUB-001-DSL-TEMP", HostEntityId = "SUB-001", ComponentKey = "station-aux", ControllerModuleId = "SUB-001-RTU-AUX", HealthPct = 77.5, LastServicedDay = 12 },
                "GEN-001-DSL-OILP" => s with { SensorId = "SUB-001-DSL-OILP", HostEntityId = "SUB-001", ComponentKey = "station-aux", ControllerModuleId = "SUB-001-RTU-AUX", HealthPct = 77.5, LastServicedDay = 12 },
                "GEN-001-DSL-RUN" => s with { SensorId = "SUB-001-DSL-RUN", HostEntityId = "SUB-001", ComponentKey = "station-aux", ControllerModuleId = "SUB-001-RTU-AUX", HealthPct = 77.5, LastServicedDay = 12 },
                "GEN-001-DSL-HRS" => s with { SensorId = "SUB-001-DSL-HRS", HostEntityId = "SUB-001", ComponentKey = "station-aux", ControllerModuleId = "SUB-001-RTU-AUX", HealthPct = 77.5, LastServicedDay = 12 },
                _ => s
            })
            .ToList();

        var legacyWorld = world with
        {
            PlantBessGrid = world.PlantBessGrid with { SensorHealth = legacyPlantSensors }
        };

        var doc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "legacy-bl115-test",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2026-01-01T00:00:00Z",
            MasterSeed: bundle.Map.DefaultSeed,
            CurrentTick: 10,
            State: legacyWorld,
            HistorianSummary: new SaveHistorianSummary(120, 0),
            MapTitle: bundle.Map.DisplayName,
            SimulatedMinutesPerTick: 1);

        var migrated = SaveGameMigrator.MigrateToCurrent(doc);
        var migratedDiesel = migrated.State.PlantBessGrid.SensorHealth!
            .Where(s => s.SensorId is "GEN-001-AUX-DSL" or "GEN-001-DSL-TEMP" or "GEN-001-DSL-OILP" or "GEN-001-DSL-RUN" or "GEN-001-DSL-HRS")
            .ToList();

        Assert.Equal(5, migratedDiesel.Count);
        Assert.All(migratedDiesel, s =>
        {
            Assert.Equal("GEN-001", s.HostEntityId);
            Assert.Equal("diesel-gen", s.ComponentKey);
            Assert.Equal("GEN-001-RTU-AUX", s.ControllerModuleId);
            Assert.Equal(77.5, s.HealthPct);
            Assert.Equal(12, s.LastServicedDay);
        });
    }

    [Fact]
    public async Task SensorMatrix_SearchMatchesFullAndPartialSensorId_AlongsideLocationDropdown()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(bundle.Map.DefaultSeed, 1, world, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        using var vm = new ScadaMainViewModel(session, false);

        // Full canonical Sensor ID search (case-insensitive)
        vm.SensorsFilterText = "GEN-001-DSL-HRS";
        var exactMatches = vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().ToList();
        Assert.Single(exactMatches);
        Assert.Equal("GEN-001-DSL-HRS", exactMatches[0].SensorId);

        vm.SensorsFilterText = "sub-001-xfmr-oil";
        var lowerMatches = vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().ToList();
        Assert.Single(lowerMatches);
        Assert.Equal("SUB-001-XFMR-OIL", lowerMatches[0].SensorId);

        // Partial Sensor ID token search across turbines, then narrowed by retained Location dropdown
        vm.SensorsFilterText = "OIL-LVL";
        var partialMatches = vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().ToList();
        Assert.True(partialMatches.Count >= 1);
        Assert.All(partialMatches, s => Assert.Contains("OIL-LVL", s.SensorId, StringComparison.OrdinalIgnoreCase));

        string firstTurbineLoc = partialMatches[0].LocationDisplay;
        vm.SelectedSensorLocation = firstTurbineLoc;
        var scopedMatches = vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().ToList();
        Assert.Single(scopedMatches);
        Assert.Equal(partialMatches[0].SensorId, scopedMatches[0].SensorId);
    }

    [Fact]
    public async Task SensorMatrix_MainWindowGrid_ShowsFullSensorIdColumnAndRetainsLocationDropdown()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(bundle.Map.DefaultSeed, 1, world, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        WpfTestStaRunner.Run(() =>
        {
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);

            var mainWindow = new MainWindow(session, enableDebugTags: false, audioService: audio);
            var reportsWindow = new ReportsDetailWindow(session);
            try
            {
                // Rev 6: MainWindow Left Rail Sensors tab is compact 3-column summary.
                var summaryGrid = Assert.IsType<DataGrid>(mainWindow.FindName("WP_SCADA_SENSORS_GRID"));
                Assert.Equal(["Sensor", "Live", "Watch"], summaryGrid.Columns.Select(c => c.Header?.ToString()).ToList());

                // Full Sensors Directory with ID column & filter dropdowns lives in ReportsDetailWindow.
                var detailGrid = Assert.IsType<DataGrid>(reportsWindow.FindName("WP_REPDET_SENSORS_GRID"));
                var headers = detailGrid.Columns.Select(c => c.Header?.ToString()).ToList();
                Assert.Equal(["ID", "Sensor", "Location", "Live Reading", "Status", "Watch"], headers);

                var idCol = Assert.IsType<DataGridTextColumn>(detailGrid.Columns[0]);
                var binding = Assert.IsType<Binding>(idCol.Binding);
                Assert.Equal(nameof(ScadaSensorRowItem.SensorId), binding.Path.Path);
            }
            finally
            {
                reportsWindow.Close();
                mainWindow.Close();
            }
        });
    }
}
