using System.Windows;
using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Diagnostics;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class StressTestUiChurnTests
{
    [Fact]
    public void MainWindow_StressChurnHooks_CycleTabsFiltersAndAllChildConsoles_LeavingZeroOpenWindows()
    {
        WpfTestStaRunner.Run(() =>
        {
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var (bundle, world) = StressTestScenarioBuilder.BuildPeakScaleWorld(dataDir);

            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true, startMuted: true);
            var orchestrator = new SimulationOrchestrator(
                masterSeed: StressTestScenarioBuilder.DefaultStressSeed,
                simulatedMinutesPerTick: 1,
                initialState: world,
                engines: Array.Empty<ISimulationEngine>(),
                enforceWallClockWatchdog: false);

            var session = new SimulationSessionHost(
                mapTitle: $"{bundle.Map.DisplayName} [STRESS-UI-TEST]",
                orchestrator: orchestrator,
                mapId: bundle.Map.MapId,
                saveRepository: null,
                activeSaveSlotId: null,
                autosaveIntervalTicks: 0,
                debugUiEnabled: false,
                readOnlyDemoMode: true,
                disableAutoSlowdownOnAlert: true);

            bool prevSuspended = DialogSizeMemory.IsSuspended;
            DialogSizeMemory.IsSuspended = true;
            try
            {
                int baselineOpen = WindParkPerfEventSource.Log.OpenConsoleWindowCount;
                var main = new MainWindow(session, enableDebugTags: false, audioService: audio)
                {
                    SuppressModalDialogs = true,
                    WindowStartupLocation = WindowStartupLocation.Manual,
                    Left = -3200,
                    Top = 0,
                    ShowInTaskbar = false,
                    ShowActivated = false
                };

                try
                {
                    main.Show();
                    main.UpdateLayout();

                    // Cycle upper map tabs & lower operational tabs.
                    for (int i = 0; i < 3; i++)
                    {
                        main.SelectMapTabByIndex(i);
                    }
                    for (int i = 0; i < 7; i++)
                    {
                        main.SelectOperationalTabByIndex(i);
                    }

                    // Apply and reset cascading sensor filters.
                    main.SelectOperationalTabByIndex(1);
                    main.ApplyStressSensorFilter("Turbine", "All Locations", "All Components", false, false, "VIB");
                    main.ResetStressSensorFilters();

                    // Open & close every child console supported by the stress churn harness.
                    string[] consoles =
                    [
                        "PlantMimic",
                        "TurbineDetail",
                        "SensorDetail",
                        "BessGridControl",
                        "DispatchOrder",
                        "AlertsManagement",
                        "CrewStatus",
                        "FarmExpansion",
                        "FinancialReport",
                        "PlantDashboards",
                        "GlobalFeathering"
                    ];

                    foreach (string consoleKey in consoles)
                    {
                        string? targetId = consoleKey switch
                        {
                            "TurbineDetail" => "TUR-001",
                            "SensorDetail" => "TUR-001-NAC-ANEM",
                            _ => null
                        };
                        main.OpenStressChildConsole(consoleKey, targetId, PlantDashboardTab.Generation);
                        if (string.Equals(consoleKey, "TurbineDetail", StringComparison.Ordinal))
                        {
                            main.OpenStressChildConsole("TurbineDetail", "TUR-010");
                        }
                        if (string.Equals(consoleKey, "PlantDashboards", StringComparison.Ordinal))
                        {
                            main.OpenStressChildConsole("PlantDashboards", null, PlantDashboardTab.Financials);
                        }
                        main.CloseAllStressChildWindows();
                    }

                    Assert.Equal(baselineOpen, WindParkPerfEventSource.Log.OpenConsoleWindowCount);
                }
                finally
                {
                    main.CloseAllStressChildWindows();
                    main.Close();
                }
            }
            finally
            {
                DialogSizeMemory.IsSuspended = prevSuspended;
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}
