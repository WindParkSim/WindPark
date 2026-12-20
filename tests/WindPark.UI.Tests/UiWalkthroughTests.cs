using System.IO;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

public sealed class UiWalkthroughTests
{
    private static string LocateUiSourceDir()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            string candidate = Path.Combine(dir.FullName, "src", "ui");
            if (Directory.Exists(candidate) && File.Exists(Path.Combine(candidate, "MainWindow.xaml")))
            {
                return candidate;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate src/ui directory.");
    }

    [Fact]
    public void Catalog_AllNineSurfacesTargetRealXamlElements_AndFollowInstructionalCopyRules()
    {
        string uiDir = LocateUiSourceDir();
        Assert.Equal(9, UiWalkthroughCatalog.AllSurfaces.Count);

        foreach (var surface in UiWalkthroughCatalog.AllSurfaces)
        {
            if (surface.SurfaceId == UiWalkthroughCatalog.MainConsoleSurfaceId)
            {
                Assert.InRange(surface.Steps.Count, 4, 5);
            }
            else
            {
                Assert.InRange(surface.Steps.Count, 2, 3);
            }

            string xamlPath = Path.Combine(uiDir, surface.TargetXamlFile);
            Assert.True(File.Exists(xamlPath), $"Expected XAML file '{xamlPath}' for walkthrough '{surface.SurfaceId}'.");
            string xaml = File.ReadAllText(xamlPath);

            foreach (var step in surface.Steps)
            {
                Assert.Contains($"x:Name=\"{step.TargetElementName}\"", xaml, StringComparison.Ordinal);
                Assert.False(string.IsNullOrWhiteSpace(step.Title));
                Assert.False(string.IsNullOrWhiteSpace(step.Body));
                Assert.InRange(step.Body.Length, 40, 260);
                Assert.DoesNotContain("—", step.Title);
                Assert.DoesNotContain("—", step.Body);
                Assert.DoesNotContain("wind farm", step.Body, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("simulation tick", step.Body, StringComparison.OrdinalIgnoreCase);
            }
        }
    }

    [Fact]
    public void WalkthroughSession_AutoPausesRunningSimulation_RestoresOnFinishOrSkip_AndPersistsCompletion()
    {
        string tempSettingsPath = Path.Combine(Path.GetTempPath(), $"wp-wt-{Guid.NewGuid():N}", "user-settings.json");
        try
        {
            var store = new UserSettingsStore(tempSettingsPath);
            var fakeSession = new MinimalPauseSession(initiallyPaused: false);
            var def = UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.CrewStatusSurfaceId)!;

            bool prevSuppressed = UiWalkthroughCoordinator.IsSuppressed;
            try
            {
                UiWalkthroughCoordinator.IsSuppressed = false;
                Assert.True(UiWalkthroughCoordinator.ShouldStart(def.SurfaceId, store));

                var wt = new UiWalkthroughSession(def, fakeSession, store);
                Assert.True(fakeSession.IsPaused, "Walkthrough must auto-pause running simulation on start.");
                Assert.Equal(0, wt.CurrentIndex);
                Assert.False(wt.IsLastStep);

                Assert.True(wt.Next());
                Assert.Equal(1, wt.CurrentIndex);
                Assert.True(wt.IsLastStep);

                bool? completedAll = null;
                wt.Completed += all => completedAll = all;
                Assert.False(wt.Next());
                Assert.True(completedAll);
                Assert.False(wt.IsActive);
                Assert.False(fakeSession.IsPaused, "Walkthrough must restore running simulation state upon completion.");
                Assert.False(UiWalkthroughCoordinator.ShouldStart(def.SurfaceId, store));

                // Skip while simulation was ALREADY paused -> must remain paused!
                var alreadyPaused = new MinimalPauseSession(initiallyPaused: true);
                var def2 = UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.FinancialReportSurfaceId)!;
                var wt2 = new UiWalkthroughSession(def2, alreadyPaused, store);
                Assert.True(alreadyPaused.IsPaused);
                wt2.Skip();
                Assert.True(alreadyPaused.IsPaused, "Walkthrough must preserve prior paused state when skipped.");
                Assert.False(UiWalkthroughCoordinator.ShouldStart(def2.SurfaceId, store));

                // Settings reset clears all completion flags and re-enables walkthroughs!
                var plantSettings = new PlantSettingsViewModel(null, _ => { }, store);
                Assert.Contains("2 of 9", plantSettings.WalkthroughProgressHint);
                plantSettings.EnableUiWalkthroughs = false;
                Assert.False(UiWalkthroughCoordinator.ShouldStart(UiWalkthroughCatalog.MainConsoleSurfaceId, store));

                plantSettings.ResetWalkthroughsCommand.Execute(null);
                Assert.True(plantSettings.EnableUiWalkthroughs);
                Assert.Contains("0 of 9", plantSettings.WalkthroughProgressHint);
                Assert.True(UiWalkthroughCoordinator.ShouldStart(def.SurfaceId, store));

                // CLI suppression blocks launch cleanly.
                UiWalkthroughCoordinator.IsSuppressed = true;
                Assert.False(UiWalkthroughCoordinator.ShouldStart(def.SurfaceId, store));
            }
            finally
            {
                UiWalkthroughCoordinator.IsSuppressed = prevSuppressed;
            }
        }
        finally
        {
            string? dir = Path.GetDirectoryName(tempSettingsPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    [Fact]
    public void TryDisableAllTours_RespectsConfirmationCancelAndAccept_AndDirectsPlayerToSettings()
    {
        Assert.Contains("MENU -> Settings -> Plant & Simulation -> UI Walkthroughs", UiWalkthroughCoordinator.DisableAllToursImpactSummary, StringComparison.Ordinal);
        Assert.Contains("Reset Walkthroughs", UiWalkthroughCoordinator.DisableAllToursImpactSummary, StringComparison.Ordinal);
        Assert.DoesNotContain("—", UiWalkthroughCoordinator.DisableAllToursImpactSummary);
        Assert.DoesNotContain("wind farm", UiWalkthroughCoordinator.DisableAllToursImpactSummary, StringComparison.OrdinalIgnoreCase);

        string tempSettingsPath = Path.Combine(Path.GetTempPath(), $"wp-wt-disable-{Guid.NewGuid():N}", "user-settings.json");
        try
        {
            var store = new UserSettingsStore(tempSettingsPath);
            var fakeSession = new MinimalPauseSession(initiallyPaused: false);
            var mainDef = UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.MainConsoleSurfaceId)!;

            bool prevSuppressed = UiWalkthroughCoordinator.IsSuppressed;
            try
            {
                UiWalkthroughCoordinator.IsSuppressed = false;
                var wt = new UiWalkthroughSession(mainDef, fakeSession, store);
                bool? completedAll = null;
                wt.Completed += all => completedAll = all;

                // Cancelling the confirmation dialog keeps the tour open and automatic tours enabled.
                Assert.False(wt.TryDisableAllTours(() => false));
                Assert.True(wt.IsActive);
                Assert.Null(completedAll);
                Assert.True(fakeSession.IsPaused);
                Assert.True(store.Load().Walkthrough.Enabled);
                Assert.True(UiWalkthroughCoordinator.ShouldStart(UiWalkthroughCatalog.MainConsoleSurfaceId, store));

                // Accepting the confirmation dialog disables all future tours, ends the tour, and restores pause state.
                Assert.True(wt.TryDisableAllTours(() => true));
                Assert.False(wt.IsActive);
                Assert.False(completedAll);
                Assert.False(fakeSession.IsPaused);
                Assert.False(store.Load().Walkthrough.Enabled);
                Assert.False(UiWalkthroughCoordinator.ShouldStart(UiWalkthroughCatalog.MainConsoleSurfaceId, store));
                Assert.False(UiWalkthroughCoordinator.ShouldStart(UiWalkthroughCatalog.TurbineDetailSurfaceId, store));

                // Re-enabling and resetting from Plant Settings restores automatic tours.
                var plantSettings = new PlantSettingsViewModel(null, _ => { }, store);
                Assert.False(plantSettings.EnableUiWalkthroughs);
                plantSettings.ResetWalkthroughsCommand.Execute(null);
                Assert.True(plantSettings.EnableUiWalkthroughs);
                Assert.True(UiWalkthroughCoordinator.ShouldStart(UiWalkthroughCatalog.MainConsoleSurfaceId, store));
                Assert.True(UiWalkthroughCoordinator.ShouldStart(UiWalkthroughCatalog.TurbineDetailSurfaceId, store));
            }
            finally
            {
                UiWalkthroughCoordinator.IsSuppressed = prevSuppressed;
            }
        }
        finally
        {
            string? dir = Path.GetDirectoryName(tempSettingsPath);
            if (!string.IsNullOrEmpty(dir) && Directory.Exists(dir))
            {
                Directory.Delete(dir, recursive: true);
            }
        }
    }

    private sealed class MinimalPauseSession : ISimulationSessionHost
    {
        public MinimalPauseSession(bool initiallyPaused) => IsPaused = initiallyPaused;

        public bool IsStandbyMode => false;
        public string MapTitle => "West Texas";
        public string MapId => "texas-high-plains";
        public string? ActiveSaveSlotId => "slot-1";
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot { get; } = StandbySimulationSessionHost.BuildEmptyStandbySnapshot();
        public int SpeedMultiplier { get; private set; } = 1;
        public bool IsPaused { get; private set; }

        public event Action<ScadaSnapshot>? SnapshotUpdated { add { } remove { } }
        public event Action<EventEnvelope>? SpeedAutoResetTo1x { add { } remove { } }
        public event Action? WatchedSensorsChanged { add { } remove { } }
        public event Action? UserAlarmRulesChanged { add { } remove { } }
        public event Action? SilencedSensorAlertsChanged { add { } remove { } }
        public event Action<string>? SessionSaved { add { } remove { } }

        public CommandValidationResult SubmitCommand(CommandEnvelope command) => new(true);
        public bool SaveNow(string? overrideSlotId = null) => true;
        public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId) => Array.Empty<SensorHistoryPoint>();
        public SensorAlertHistorySummary GetSensorAlertHistory(string sensorId) => new(sensorId, 0, Array.Empty<SensorAlertRecord>());
        public bool IsSensorWatched(string sensorId) => false;
        public void SetSensorWatched(string sensorId, bool watched) { }
        public IReadOnlySet<string> GetWatchedSensorIds() => new HashSet<string>();
        public bool IsTurbineComponentWatched(string turbineId, string componentKey) => false;
        public void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched) { }
        public IReadOnlyList<WatchlistEntry> GetWatchlistEntries() => Array.Empty<WatchlistEntry>();
        public bool RemoveWatchlistEntry(string entryId) => false;
        public IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null) => Array.Empty<UserSensorAlarmRule>();
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel = null) => throw new NotSupportedException();
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp comparisonOp, double thresholdValue, AlarmSeverity severity, string? customLabel, bool enabled) => false;
        public bool DeleteUserAlarmRule(string ruleId) => false;
        public (int CopiedCount, int SkippedExistingCount, int TotalSimilarSensors, string AlarmCode) CopyUserAlarmRuleToSimilarSensors(string ruleId) => (0, 0, 0, string.Empty);
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => false;
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => false;
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => new HashSet<string>();
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => Array.Empty<DailyFinancialSummary>();
        public void SetSpeedMultiplier(int multiplier) => SpeedMultiplier = multiplier;
        public void SetPaused(bool paused) => IsPaused = paused;
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
