using WindPark.Contracts.Domains;
using System.Diagnostics;
using System.Windows.Threading;
using WindPark.Adapters.Demo;
using WindPark.Adapters.Session;
using WindPark.Contracts.Diagnostics;
using WindPark.UI.ViewModels;

namespace WindPark.UI.Helpers;

/// <summary>
/// Deterministic DispatcherTimer-driven coordinator for interactive phased --stress-test runs (BL-141).
/// Waits for warmup, drives all 6 StressTestPhasePlan waves + mid-storm serialization/history sweeps,
/// continuously cycles MainWindow tabs, cascading 2,600+ row sensor filters, and 11 child consoles,
/// then closes all child windows cleanly prior to end-of-run memory/window-leak checks.
/// </summary>
public sealed class StressTestUiChurnDriver : IDisposable
{
    private const double CleanupFraction = 0.80;
    private static readonly string[] ConsoleCycle =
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
        "PlantPolicies"
    ];

    private static readonly PlantDashboardTab[] DashboardTabCycle =
    [
        PlantDashboardTab.Generation,
        PlantDashboardTab.DemandAndBess,
        PlantDashboardTab.MarketAndPrices,
        PlantDashboardTab.Financials
    ];

    private static readonly (string Category, string Location, string Component, bool AlertsOnly, bool WatchedOnly, string Search)[] FilterCycle =
    [
        ("All Categories", "All Locations", "All Components", false, true, ""),
        ("All Categories", "All Locations", "All Components", true, false, ""),
        ("Turbine", "All Locations", "All Components", false, false, "VIB"),
        ("All Categories", "All Locations", "All Components", false, false, "TMP"),
        ("All Categories", "All Locations", "All Components", false, false, "PLC"),
        ("All Categories", "All Locations", "All Components", false, false, "TUR-01"),
        ("All Categories", "All Locations", "All Components", false, false, "")
    ];

    private readonly MainWindow _mainWindow;
    private readonly ISimulationSessionHost _session;
    private readonly Action<int, string, string, long, string>? _recordPhaseMarker;
    private readonly ulong _seed;
    private readonly int _warmupSeconds;
    private readonly int _durationSeconds;
    private readonly DispatcherTimer _timer;
    private readonly Stopwatch _clock = new();
    private readonly HashSet<int> _executedPhases = new();
    private readonly HashSet<int> _executedSubWaves = new();
    private bool _cleanupCompleted;
    private bool _disposed;
    private int _stepCounter;
    private int _consoleIndex;
    private int _dashboardTabIndex;
    private int _turbineStepIndex;
    private int _filterIndex;

    public StressTestUiChurnDriver(
        MainWindow mainWindow,
        ISimulationSessionHost session,
        Action<int, string, string, long, string>? recordPhaseMarker,
        ulong seed,
        int warmupSeconds,
        int durationSeconds)
    {
        _mainWindow = mainWindow;
        _session = session;
        _recordPhaseMarker = recordPhaseMarker;
        _seed = seed;
        _warmupSeconds = Math.Max(0, warmupSeconds);
        _durationSeconds = Math.Max(10, durationSeconds);

        _timer = new DispatcherTimer(DispatcherPriority.Normal, mainWindow.Dispatcher)
        {
            Interval = TimeSpan.FromMilliseconds(450)
        };
        _timer.Tick += OnTimerTick;
    }

    public int ActionsExecuted { get; private set; }
    public int SerializationRuns { get; private set; }
    public double MaxSerializationMs { get; private set; }
    public bool CleanupCompleted => _cleanupCompleted;

    public void Start()
    {
        if (_disposed) return;
        _clock.Restart();
        _timer.Start();
    }

    public void StopAndCleanup()
    {
        _timer.Stop();
        if (!_cleanupCompleted)
        {
            RunCleanupAndRecordMarker();
        }
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _timer.Stop();
        _timer.Tick -= OnTimerTick;
    }

    private void OnTimerTick(object? sender, EventArgs e)
    {
        if (_disposed) return;

        double elapsedSec = _clock.Elapsed.TotalSeconds;
        if (elapsedSec < _warmupSeconds)
        {
            return;
        }

        double activeElapsed = elapsedSec - _warmupSeconds;
        double progress = Math.Clamp(activeElapsed / Math.Max(1.0, _durationSeconds), 0.0, 1.5);

        if (progress >= CleanupFraction)
        {
            StopAndCleanup();
            return;
        }

        var snapshot = _session.CurrentSnapshot;

        // 1. Trigger scheduled simulation stress phases deterministically.
        foreach (var phase in StressTestPhasePlan.Phases)
        {
            if (!_executedPhases.Contains(phase.PhaseIndex) && progress >= phase.StartFraction)
            {
                _executedPhases.Add(phase.PhaseIndex);
                SubmitCommands(StressTestPhasePlan.BuildPhaseCommands(phase.PhaseIndex, snapshot, _seed));
                _recordPhaseMarker?.Invoke(phase.PhaseIndex, phase.PhaseId, phase.PhaseName, snapshot.Tick, phase.Summary);

                if (phase.PhaseIndex == StressTestPhasePlan.Phase4SerializationHistory)
                {
                    RunSerializationAndHistorySweeps(snapshot);
                }
            }
        }

        // Follow-up sub-waves: PLC reboot recovery after Phase 2 & mid-phase gale/BESS flip inside Phase 3.
        if (_executedPhases.Contains(StressTestPhasePlan.Phase2OtCommsLoss)
            && !_executedSubWaves.Contains(StressTestPhasePlan.Phase2OtCommsLoss)
            && progress >= 0.22)
        {
            _executedSubWaves.Add(StressTestPhasePlan.Phase2OtCommsLoss);
            SubmitCommands(StressTestPhasePlan.BuildPhaseSubWaveCommands(StressTestPhasePlan.Phase2OtCommsLoss, snapshot));
        }
        if (_executedPhases.Contains(StressTestPhasePlan.Phase3MultiSystemSaturation)
            && !_executedSubWaves.Contains(StressTestPhasePlan.Phase3MultiSystemSaturation)
            && progress >= 0.44)
        {
            _executedSubWaves.Add(StressTestPhasePlan.Phase3MultiSystemSaturation);
            SubmitCommands(StressTestPhasePlan.BuildPhaseSubWaveCommands(StressTestPhasePlan.Phase3MultiSystemSaturation, snapshot));
        }

        // 2. Continuous MainWindow tab, cascading 2,600+ row Sensors/Watchlist filter, and child console churn.
        _stepCounter++;
        _mainWindow.SelectOperationalTabByIndex(_stepCounter);
        ActionsExecuted++;

        if (_stepCounter % 2 == 0)
        {
            _mainWindow.SelectMapTabByIndex(_stepCounter / 2);
            ActionsExecuted++;
        }

        // Drive heavy filter & search churn on the Sensors grid (intensified during Phase 5).
        bool peakFilterPhase = _executedPhases.Contains(StressTestPhasePlan.Phase5UiFilterPeak);
        if (peakFilterPhase || _stepCounter % 2 == 1)
        {
            var f = FilterCycle[_filterIndex % FilterCycle.Length];
            _filterIndex++;
            _mainWindow.SelectOperationalTabByIndex(1); // Sensors tab
            _mainWindow.ApplyStressSensorFilter(f.Category, f.Location, f.Component, f.AlertsOnly, f.WatchedOnly, f.Search);
            ActionsExecuted++;
        }

        // Keep at most 1-2 child consoles open at a time, cycling cleanly across all 11 consoles.
        if (_stepCounter % 2 == 0)
        {
            _mainWindow.CloseAllStressChildWindows();
            string consoleKey = ConsoleCycle[_consoleIndex % ConsoleCycle.Length];
            _consoleIndex++;

            string? targetId = null;
            PlantDashboardTab dashTab = DashboardTabCycle[_dashboardTabIndex % DashboardTabCycle.Length];
            if (string.Equals(consoleKey, "TurbineDetail", StringComparison.Ordinal))
            {
                var turbines = snapshot.TurbineFleet.Turbines;
                if (turbines.Count > 0)
                {
                    targetId = turbines[_turbineStepIndex % turbines.Count].TurbineId;
                    _turbineStepIndex += 5;
                }
            }
            else if (string.Equals(consoleKey, "SensorDetail", StringComparison.Ordinal))
            {
                targetId = "TUR-001-NAC-ANEM";
            }
            else if (string.Equals(consoleKey, "PlantDashboards", StringComparison.Ordinal))
            {
                _dashboardTabIndex++;
            }

            _mainWindow.OpenStressChildConsole(consoleKey, targetId, dashTab);
            ActionsExecuted++;

            // Step TurbineDetail across multiple units or PlantDashboards across tabs while open.
            if (string.Equals(consoleKey, "TurbineDetail", StringComparison.Ordinal) && snapshot.TurbineFleet.Turbines.Count > 2)
            {
                string nextUid = snapshot.TurbineFleet.Turbines[(_turbineStepIndex + 1) % snapshot.TurbineFleet.Turbines.Count].TurbineId;
                _mainWindow.OpenStressChildConsole("TurbineDetail", nextUid);
                ActionsExecuted++;
            }
            else if (string.Equals(consoleKey, "PlantDashboards", StringComparison.Ordinal))
            {
                _mainWindow.OpenStressChildConsole("PlantDashboards", null, DashboardTabCycle[_dashboardTabIndex % DashboardTabCycle.Length]);
                _dashboardTabIndex++;
                ActionsExecuted++;
            }
        }
    }

    private void RunSerializationAndHistorySweeps(WindPark.Contracts.Runtime.ScadaSnapshot snapshot)
    {
        for (int i = 0; i < 3; i++)
        {
            _session.SampleAllSensorHistoryNow();
            var (_, elapsedMs) = _session.RunInMemorySerializationStressPass();
            SerializationRuns++;
            if (elapsedMs > MaxSerializationMs)
            {
                MaxSerializationMs = elapsedMs;
            }
            _ = _session.GetSensorHistory("TUR-001-NAC-ANEM");
            _ = _session.GetSensorHistory(WeatherSensorIds.Met1Anem90);
            ActionsExecuted++;
        }

        // Also touch a few extra turbine sensor histories under load.
        int sampleCount = Math.Min(6, snapshot.TurbineFleet.Turbines.Count);
        for (int i = 0; i < sampleCount; i++)
        {
            _ = _session.GetSensorHistory(TurbineSensorIds.For(snapshot.TurbineFleet.Turbines[i].TurbineId).CmsVib);
        }
    }

    private void SubmitCommands(IReadOnlyList<WindPark.Contracts.Common.CommandEnvelope> commands)
    {
        foreach (var cmd in commands)
        {
            _session.SubmitCommand(cmd);
        }
        ActionsExecuted++;
    }

    private void RunCleanupAndRecordMarker()
    {
        _cleanupCompleted = true;
        _mainWindow.CloseAllStressChildWindows();
        _mainWindow.ResetStressSensorFilters();
        _mainWindow.SelectPlantMimicTab();
        _mainWindow.SelectOperationalTabByIndex(2); // Watchlist
        int openAfter = WindParkPerfEventSource.Log.OpenConsoleWindowCount;
        _recordPhaseMarker?.Invoke(
            7,
            "P7_CLEANUP_VERIFY",
            "Cleanup & Window Leak Verification",
            _session.CurrentSnapshot.Tick,
            $"Closed all child consoles; openConsoleWindows={openAfter}");

        // Drain Win32 HwndWrapper finalizers once on ContextIdle after closing all child windows so
        // end-of-run dotnet-gcdump checks true retained managed roots rather than unfinalized freachable wrappers.
        UiDispatcher.Post(
            _mainWindow.Dispatcher,
            static () =>
            {
                GC.Collect();
                GC.WaitForPendingFinalizers();
                GC.Collect();
            },
            () => _disposed,
            DispatcherPriority.ContextIdle);
    }
}
