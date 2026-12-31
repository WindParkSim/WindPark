using System.Collections.Specialized;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class Bl175SensorAlertFilterAndSilenceTests
{
    private static async Task<SimulationSessionHost> CreateSessionAsync(string mapId = "texas-high-plains", ulong seed = 175001UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        return await Task.FromResult(new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId));
    }

    [Fact]
    public async Task AlertFilterDropdown_ComposesWithCategory_TracksUserAndSilencedInPlace_AndResetsCleanly()
    {
        await using var session = await CreateSessionAsync();
        using var vm = new ScadaMainViewModel(session, false);

        Assert.Equal(ScadaMainViewModel.SensorAlertFilterOff, vm.SelectedSensorAlertFilter);
        Assert.Equal(
            [
                ScadaMainViewModel.SensorAlertFilterOff,
                ScadaMainViewModel.SensorAlertFilterAnySet,
                ScadaMainViewModel.SensorAlertFilterOem,
                ScadaMainViewModel.SensorAlertFilterUser,
                ScadaMainViewModel.SensorAlertFilterSilenced,
                ScadaMainViewModel.SensorAlertFilterNotSet
            ],
            vm.SensorAlertFilters);

        int totalCount = vm.ScadaSensors.Count;
        Assert.True(totalCount > 0);

        // Identify one sensor with OEM alert(s) and one without any OEM alert.
        var oemSensor = vm.ScadaSensors.First(s => SensorOemAlertCatalog.GetPredefinedAlertsForSensor(s.SensorId).Count > 0);
        var unmonitoredSensor = vm.ScadaSensors.First(s => SensorOemAlertCatalog.GetPredefinedAlertsForSensor(s.SensorId).Count == 0);
        Assert.True(oemSensor.HasOemAlert);
        Assert.False(unmonitoredSensor.HasOemAlert);

        // Alert Filter: Off shows all sensors.
        Assert.Equal(totalCount, vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().Count());

        // Alert Filter: OEM matches only OEM-monitored sensors.
        vm.SelectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterOem;
        var oemView = vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().ToList();
        Assert.NotEmpty(oemView);
        Assert.All(oemView, r => Assert.True(SensorOemAlertCatalog.GetPredefinedAlertsForSensor(r.SensorId).Count > 0));
        Assert.Contains(oemSensor, oemView);
        Assert.DoesNotContain(unmonitoredSensor, oemView);

        // Alert Filter: Not Set matches only sensors with zero OEM and zero User alerts.
        vm.SelectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterNotSet;
        var notSetView = vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().ToList();
        Assert.NotEmpty(notSetView);
        Assert.All(notSetView, r => Assert.False(r.HasOemAlert || r.HasUserAlert));
        Assert.Contains(unmonitoredSensor, notSetView);
        Assert.DoesNotContain(oemSensor, notSetView);

        // Track zero collection churn & in-place updates when adding/silencing rules.
        var collectionEvents = new List<NotifyCollectionChangedEventArgs>();
        vm.ScadaSensors.CollectionChanged += (_, e) => collectionEvents.Add(e);

        var rule = session.AddUserAlarmRule(
            unmonitoredSensor.SensorId,
            SensorAlarmComparisonOp.GREATER_OR_EQUAL,
            50.0,
            AlarmSeverity.WARNING,
            "BL-175 test");

        // Adding a custom rule updates HasUserAlert in-place and removes sensor from Not Set.
        Assert.Empty(collectionEvents);
        Assert.Same(unmonitoredSensor, vm.ScadaSensors.Single(s => s.SensorId == unmonitoredSensor.SensorId));
        Assert.True(unmonitoredSensor.HasUserAlert);
        Assert.False(unmonitoredSensor.HasSilencedAlert);
        Assert.DoesNotContain(unmonitoredSensor, vm.ScadaSensorsView.Cast<ScadaSensorRowItem>());

        // Alert Filter: User and Any Set include it.
        vm.SelectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterUser;
        Assert.Single(vm.ScadaSensorsView.Cast<ScadaSensorRowItem>(), r => r.SensorId == unmonitoredSensor.SensorId);

        vm.SelectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterAnySet;
        Assert.Contains(unmonitoredSensor, vm.ScadaSensorsView.Cast<ScadaSensorRowItem>());
        Assert.Contains(oemSensor, vm.ScadaSensorsView.Cast<ScadaSensorRowItem>());

        // Composable AND filtering: Category + Alert Filter: User.
        vm.SelectedSensorCategory = unmonitoredSensor.Category;
        vm.SelectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterUser;
        var combinedView = vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().ToList();
        Assert.Single(combinedView);
        Assert.Same(unmonitoredSensor, combinedView[0]);

        string otherCategory = vm.ScadaSensors
            .Select(s => s.Category)
            .First(c => !string.Equals(c, unmonitoredSensor.Category, StringComparison.OrdinalIgnoreCase));
        vm.SelectedSensorCategory = otherCategory;
        Assert.Empty(vm.ScadaSensorsView.Cast<ScadaSensorRowItem>());
        vm.SelectedSensorCategory = "All Categories";

        // Silencing a User rule puts sensor into Silenced while keeping it in User & Any Set (never Not Set).
        Assert.True(session.UpdateUserAlarmRule(rule.RuleId, rule.ComparisonOp, rule.ThresholdValue, rule.Severity, rule.CustomLabel, enabled: false));
        Assert.True(unmonitoredSensor.HasSilencedAlert);
        Assert.True(unmonitoredSensor.HasUserAlert);
        Assert.Empty(collectionEvents);

        vm.SelectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterSilenced;
        Assert.Contains(unmonitoredSensor, vm.ScadaSensorsView.Cast<ScadaSensorRowItem>());
        Assert.DoesNotContain(oemSensor, vm.ScadaSensorsView.Cast<ScadaSensorRowItem>());

        vm.SelectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterUser;
        Assert.Contains(unmonitoredSensor, vm.ScadaSensorsView.Cast<ScadaSensorRowItem>());

        vm.SelectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterNotSet;
        Assert.DoesNotContain(unmonitoredSensor, vm.ScadaSensorsView.Cast<ScadaSensorRowItem>());

        // Silencing an OEM alert puts OEM sensor into Silenced while keeping it in OEM (never Not Set).
        string oemCode = SensorOemAlertCatalog.GetPredefinedAlertsForSensor(oemSensor.SensorId)[0].AlarmCode;
        Assert.True(session.SetOemSensorAlertSilenced(oemSensor.SensorId, oemCode, true));
        Assert.True(oemSensor.HasSilencedAlert);
        Assert.True(oemSensor.HasOemAlert);

        vm.SelectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterSilenced;
        var silencedView = vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().ToList();
        Assert.Contains(unmonitoredSensor, silencedView);
        Assert.Contains(oemSensor, silencedView);

        vm.SelectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterOem;
        Assert.Contains(oemSensor, vm.ScadaSensorsView.Cast<ScadaSensorRowItem>());

        // ResetAllSensorFilters resets Alert Filter to Off.
        vm.ResetAllSensorFilters();
        Assert.Equal(ScadaMainViewModel.SensorAlertFilterOff, vm.SelectedSensorAlertFilter);
        Assert.Equal(totalCount, vm.ScadaSensorsView.Cast<ScadaSensorRowItem>().Count());

        // ApplyEquipmentSensorFilter also resets Alert Filter to Off.
        vm.SelectedSensorAlertFilter = ScadaMainViewModel.SensorAlertFilterSilenced;
        vm.ApplyEquipmentSensorFilter(new SensorFilterNavigationRequest(HostEntityId: "TUR-001"));
        Assert.Equal(ScadaMainViewModel.SensorAlertFilterOff, vm.SelectedSensorAlertFilter);
    }

    [Fact]
    public async Task MainWindow_And_AlertsManagementWindow_ExposeCompactLabelsAndSilencedControls()
    {
        await using var session = await CreateSessionAsync();

        WpfTestStaRunner.Run(() =>
        {
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var standby = new StandbySimulationSessionHost();
            var mainWin = new MainWindow(standby, enableDebugTags: false, audioService: audio);
            var reportsWin = new ReportsDetailWindow(session);
            var alertsWin = new AlertsManagementWindow(session, debugUiEnabled: false);
            try
            {
                var alertsOnly = Assert.IsType<CheckBox>(mainWin.FindName("WP_SENSORS_ALERTS_CHK"));
                var watchedOnly = Assert.IsType<CheckBox>(mainWin.FindName("WP_SENSORS_WATCHED_CHK"));
                Assert.Equal("Alarm", alertsOnly.Content);
                Assert.NotNull(watchedOnly);
                Assert.NotNull(reportsWin.FindName("WP_REPDET_SENSORS_GRID"));

                var silencedChk = Assert.IsType<CheckBox>(alertsWin.FindName("WP_ALRMGMT_EDIT_SILENCED"));
                Assert.Equal("Silenced", silencedChk.Content);
                Assert.NotNull(alertsWin.FindName("WP_ALRMGMT_TOGGLE_BTN"));
            }
            finally
            {
                alertsWin.Close();
                reportsWin.Close();
                mainWin.Close();
            }
        });
    }
}
