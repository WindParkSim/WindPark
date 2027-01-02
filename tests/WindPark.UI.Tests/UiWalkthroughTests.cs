using System.IO;
using System.Windows;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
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
        Assert.Equal(13, UiWalkthroughCatalog.AllSurfaces.Count);

        foreach (var surface in UiWalkthroughCatalog.AllSurfaces)
        {
            if (surface.SurfaceId == UiWalkthroughCatalog.MainConsoleSurfaceId)
            {
                Assert.Equal(7, surface.Steps.Count);
                Assert.Equal(
                    ["WP_ALARMS_PANEL", "WP_TOP_HEADER_BAND", "WP_MAP_CARD", "WP_MAP_CARD", "WP_TABS_CARD", "WP_TOP_HELP_MENU", "WP_DETAIL_CARD"],
                    surface.Steps.Select(static s => s.TargetElementName).ToArray());
                Assert.Null(surface.Steps[0].SecondaryTargetElementName);
                Assert.Contains("CRIT, WARN, ADV, and LOTO", surface.Steps[0].Body, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("filter", surface.Steps[0].Body, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(UiWalkthroughCatalog.ActionSelectWelcomeAlarm, surface.Steps[0].StepActionId);
                Assert.DoesNotContain("? for Help", surface.Steps[1].Body, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("wake cones", surface.Steps[2].Body, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("yaw", surface.Steps[2].Body, StringComparison.OrdinalIgnoreCase);
                Assert.Equal(UiWalkthroughCatalog.ActionShowSiteOverviewTab, surface.Steps[2].StepActionId);
                Assert.Equal(UiWalkthroughCatalog.ActionShowPlantMimicTab, surface.Steps[3].StepActionId);
                Assert.DoesNotContain("Look here", surface.Steps[4].Body, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("Reports Detail", surface.Steps[4].Body, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("tabs", surface.Steps[4].Body, StringComparison.OrdinalIgnoreCase);
                Assert.Equal("WP_WO_DISPATCH_BTN", surface.Steps[6].SecondaryTargetElementName);
                Assert.Equal(UiWalkthroughCatalog.ActionShowDispatchTab, surface.Steps[6].StepActionId);
            }
            else
            {
                Assert.InRange(surface.Steps.Count, 2, 4);
            }

            string xamlPath = Path.Combine(uiDir, surface.TargetXamlFile);
            Assert.True(File.Exists(xamlPath), $"Expected XAML file '{xamlPath}' for walkthrough '{surface.SurfaceId}'.");
            string xaml = File.ReadAllText(xamlPath);

            int maxBodyLength = surface.SurfaceId == UiWalkthroughCatalog.MainConsoleSurfaceId ? 650 : 260;
            foreach (var step in surface.Steps)
            {
                Assert.Contains($"x:Name=\"{step.TargetElementName}\"", xaml, StringComparison.Ordinal);
                if (!string.IsNullOrWhiteSpace(step.SecondaryTargetElementName))
                {
                    Assert.Contains($"x:Name=\"{step.SecondaryTargetElementName}\"", xaml, StringComparison.Ordinal);
                }
                Assert.False(string.IsNullOrWhiteSpace(step.Title));
                Assert.False(string.IsNullOrWhiteSpace(step.Body));
                Assert.InRange(step.Body.Length, 40, maxBodyLength);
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
                Assert.Contains("2 of 13", plantSettings.WalkthroughProgressHint);
                plantSettings.EnableUiWalkthroughs = false;
                Assert.False(UiWalkthroughCoordinator.ShouldStart(UiWalkthroughCatalog.MainConsoleSurfaceId, store));

                plantSettings.ResetWalkthroughsCommand.Execute(null);
                Assert.True(plantSettings.EnableUiWalkthroughs);
                Assert.Contains("0 of 13", plantSettings.WalkthroughProgressHint);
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
        Assert.Contains("MENU -> Settings -> Plant & Career -> UI Walkthroughs", UiWalkthroughCoordinator.DisableAllToursImpactSummary, StringComparison.Ordinal);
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

    [Fact]
    public async Task StartupWelcomeAlarm_InjectsInfoAlarm_RespectsReadOnlyDemoGuard_AndMovesToHistoryOnAck()
    {
        var welcomeAlarm = UiWalkthroughCatalog.CreateStartupWelcomeAlarm(tick: 0);
        Assert.Equal(UiWalkthroughCatalog.WelcomeAlarmEventId, welcomeAlarm.EventId);
        Assert.Equal(UiWalkthroughCatalog.WelcomeAlarmCode, welcomeAlarm.AlarmCode);
        Assert.Equal(AlarmSeverity.INFO, welcomeAlarm.Severity);
        Assert.Equal(EventVisibility.PLAYER_SCADA, welcomeAlarm.Visibility);
        string renderedWelcomeSummary = WindPark.Adapters.Catalog.MessageCatalog.Default.FormatSummary(welcomeAlarm);
        Assert.Equal("Welcome to WindPark SCADA. All systems online.", renderedWelcomeSummary);
        Assert.DoesNotContain("—", renderedWelcomeSummary);
        Assert.False(SensorOemAlertCatalog.CanSilence("PLANT-WIDE", welcomeAlarm.AlarmCode));

        var audioClass = ScadaAlarmAudioClassifier.Classify(welcomeAlarm);
        Assert.Equal(ScadaAudioSoundId.INFO_ADVISORY, audioClass.SoundId);
        Assert.False(audioClass.RepeatsWhenActive);

        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(bundle.Map.DefaultSeed, 1, world, [], enforceWallClockWatchdog: false);

        // Automated screenshot / demo sessions run in readOnlyDemoMode and must never inject the onboarding alarm.
        await using var demoSession = new SimulationSessionHost(
            bundle.Map.DisplayName,
            orch,
            bundle.Map.MapId,
            readOnlyDemoMode: true);
        Assert.Null(demoSession.TryInjectStartupWelcomeAlarm(welcomeAlarm));
        Assert.Empty(demoSession.CurrentSnapshot.ActiveAlarms);

        // Interactive session injects once idempotently, renders as selectable INFO alarm, and archives to Alarms History on ack.
        var interactiveOrch = new SimulationOrchestrator(bundle.Map.DefaultSeed, 1, MapPresetLoader.CreateInitialWorld(bundle), [], enforceWallClockWatchdog: false);
        await using var liveSession = new SimulationSessionHost(
            bundle.Map.DisplayName,
            interactiveOrch,
            bundle.Map.MapId,
            readOnlyDemoMode: false);

        Assert.NotNull(liveSession.TryInjectStartupWelcomeAlarm(welcomeAlarm));
        Assert.Null(liveSession.TryInjectStartupWelcomeAlarm(welcomeAlarm));
        Assert.Single(liveSession.CurrentSnapshot.ActiveAlarms);
        Assert.Equal(1, liveSession.CurrentSnapshot.PlantKpis.ActiveAlarmCount);
        Assert.Equal(0, liveSession.CurrentSnapshot.PlantKpis.CriticalAlarmCount);

        using var vm = new ScadaMainViewModel(liveSession, false);
        var row = Assert.Single(vm.ActiveAlarms);
        Assert.Empty(vm.ActiveMessages);
        Assert.Equal(UiWalkthroughCatalog.WelcomeAlarmCode, row.AlarmCodeDisplay);
        Assert.Equal("INFO", row.SeverityLabel);
        Assert.Equal(Visibility.Collapsed, vm.AlarmDetailVisibility);

        vm.SelectedAlarm = row;
        Assert.Equal(Visibility.Visible, vm.AlarmDetailVisibility);
        Assert.Equal(UiWalkthroughCatalog.WelcomeAlarmSummary, vm.SelectedAlarm.Summary);

        vm.AcknowledgeSelectedAlarmCommand.Execute(null);
        Assert.Empty(liveSession.CurrentSnapshot.ActiveAlarms);
        Assert.NotNull(liveSession.CurrentSnapshot.AcknowledgedAlarms);
        Assert.Single(liveSession.CurrentSnapshot.AcknowledgedAlarms);

        vm.ApplySnapshot(liveSession.CurrentSnapshot);
        Assert.Empty(vm.ActiveAlarms);
        Assert.Empty(vm.ActiveMessages);
        Assert.Equal(1, vm.HistoryItemCount);
        var shelvedWelcome = Assert.Single(vm.AcknowledgedAlarms, static r => r.CanRestore);
        Assert.Equal(UiWalkthroughCatalog.WelcomeAlarmCode, shelvedWelcome.AlarmCode);
        Assert.Null(liveSession.TryInjectStartupWelcomeAlarm(welcomeAlarm));
    }

    [Fact]
    public void FirstStartWarmUpTick_GatingRules_AllowFreshWalkthroughStartAndSkipResumedOrSuppressed()
    {
        bool prevSuppressed = UiWalkthroughCoordinator.IsSuppressed;
        try
        {
            UiWalkthroughCoordinator.IsSuppressed = false;

            // Fresh career at Tick 0 with walkthroughs enabled & first-start/clean-start -> advance 1 warm-up tick
            Assert.True(UiWalkthroughCoordinator.ShouldRunFirstStartWarmUpTick(
                isFreshCareer: true, currentTick: 0, shouldEmitWelcomeAlarm: true, walkthroughsEnabled: true));

            // Resumed save (loadedDoc != null) -> never advance extra tick
            Assert.False(UiWalkthroughCoordinator.ShouldRunFirstStartWarmUpTick(
                isFreshCareer: false, currentTick: 0, shouldEmitWelcomeAlarm: true, walkthroughsEnabled: true));

            // Already past Tick 0 -> never advance extra tick
            Assert.False(UiWalkthroughCoordinator.ShouldRunFirstStartWarmUpTick(
                isFreshCareer: true, currentTick: 1, shouldEmitWelcomeAlarm: true, walkthroughsEnabled: true));

            // Walkthroughs disabled or welcome alarm already shown -> skip warm-up
            Assert.False(UiWalkthroughCoordinator.ShouldRunFirstStartWarmUpTick(
                isFreshCareer: true, currentTick: 0, shouldEmitWelcomeAlarm: true, walkthroughsEnabled: false));
            Assert.False(UiWalkthroughCoordinator.ShouldRunFirstStartWarmUpTick(
                isFreshCareer: true, currentTick: 0, shouldEmitWelcomeAlarm: false, walkthroughsEnabled: true));

            // Automated CLI / demo / screenshot mode -> never advance extra tick
            UiWalkthroughCoordinator.IsSuppressed = true;
            Assert.False(UiWalkthroughCoordinator.ShouldRunFirstStartWarmUpTick(
                isFreshCareer: true, currentTick: 0, shouldEmitWelcomeAlarm: true, walkthroughsEnabled: true));
        }
        finally
        {
            UiWalkthroughCoordinator.IsSuppressed = prevSuppressed;
        }
    }

    [Fact]
    public async Task StartupWelcomeAlarm_StaysRaisedAndExplicitlySelectable_EvenWhenHigherSeverityTick1AlarmExists()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, MapPresetLoader.DefaultMapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(bundle.Map.DefaultSeed, 1, world, [], enforceWallClockWatchdog: false);

        var restoredTick1Critical = new EventEnvelope(
            EventId: "evt-tick1-crit-001",
            Tick: 1,
            SourceEngine: EngineId.WEATHER_SITE,
            TargetEntityId: "SITE-WIDE",
            EventType: "HIGH_WIND_ADVISORY",
            Severity: AlarmSeverity.CRITICAL,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "WX-401",
            Summary: "SITE-WIDE: Simulated high-severity tick-1 alarm.");

        var buffers = new WindPark.Persistence.SaveSessionBuffers(
            Historian: Array.Empty<HistorianSample>(),
            ActiveAlarms: [restoredTick1Critical],
            AcknowledgedAlarms: Array.Empty<AcknowledgedAlarmRecord>(),
            OperationalLog: Array.Empty<OperationalLogEntry>(),
            UserAlarmNextSequence: 1,
            UserAlarmRules: Array.Empty<UserSensorAlarmRule>(),
            WatchlistEntries: Array.Empty<WatchlistEntry>(),
            SensorHistory: new Dictionary<string, List<SensorHistoryPoint>>(),
            SensorAlerts: new Dictionary<string, SensorAlertHistorySummary>());

        await using var session = new SimulationSessionHost(
            bundle.Map.DisplayName,
            orch,
            bundle.Map.MapId,
            restoredBuffers: buffers,
            readOnlyDemoMode: false);

        // Inject SCADA-100 after tick 1 -> must preserve existing tick-1 alarm while placing SCADA-100 first
        var welcome = UiWalkthroughCatalog.CreateStartupWelcomeAlarm(tick: 1);
        Assert.NotNull(session.TryInjectStartupWelcomeAlarm(welcome));
        Assert.Equal(2, session.CurrentSnapshot.ActiveAlarms.Count);
        Assert.Equal(UiWalkthroughCatalog.WelcomeAlarmCode, session.CurrentSnapshot.ActiveAlarms[0].AlarmCode);
        Assert.Contains(session.CurrentSnapshot.ActiveAlarms, a => a.EventId == "evt-tick1-crit-001");

        using var vm = new ScadaMainViewModel(session, false);
        Assert.Equal(2, vm.ActiveAlarms.Count);
        Assert.Empty(vm.ActiveMessages);
        var matchedWelcome = vm.ActiveAlarms.FirstOrDefault(a =>
            string.Equals(a.EventId, UiWalkthroughCatalog.WelcomeAlarmEventId, StringComparison.OrdinalIgnoreCase)
            || string.Equals(a.AlarmCodeDisplay, UiWalkthroughCatalog.WelcomeAlarmCode, StringComparison.OrdinalIgnoreCase));
        Assert.NotNull(matchedWelcome);

        vm.SelectedAlarm = matchedWelcome;
        Assert.Equal(UiWalkthroughCatalog.WelcomeAlarmEventId, vm.SelectedAlarm?.EventId);
        Assert.Equal(Visibility.Visible, vm.AlarmDetailVisibility);
    }

    [Fact]
    public void StartupPreferences_TracksHasShownInitialScadaAlarm_AndResetsWhenSettingsMissing()
    {
        string tempSettingsPath = Path.Combine(Path.GetTempPath(), $"wp-wt-alarm-{Guid.NewGuid():N}", "user-settings.json");
        try
        {
            var store = new UserSettingsStore(tempSettingsPath);
            var initial = store.Load();
            Assert.False(initial.Startup.HasShownInitialScadaAlarm);

            initial.Startup.HasShownInitialScadaAlarm = true;
            store.Save(initial);
            Assert.True(store.Load().Startup.HasShownInitialScadaAlarm);

            // Simulates --clean-start purge removing user-settings.json.
            File.Delete(tempSettingsPath);
            Assert.False(store.Load().Startup.HasShownInitialScadaAlarm);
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

    [Theory]
    [InlineData(1260, 720)]
    [InlineData(1540, 880)]
    [InlineData(1920, 1080)]
    [InlineData(900, 600)]
    public void WalkthroughLayoutCalculator_ScalesCleanlyAndStaysWithinViewportBounds(double viewW, double viewH)
    {
        var mainDef = UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.MainConsoleSurfaceId)!;
        double maxBodyH = UiWalkthroughLayoutCalculator.ComputeMaxBodyHeight(viewH);
        Assert.InRange(maxBodyH, 140.0, viewH - 120.0);

        Rect[] sampleTargets =
        [
            new(10, 96, 264, viewH - 140),              // WP_ALARMS_PANEL
            new(10, 10, viewW - 20, 82),                // WP_TOP_HEADER_BAND
            new(282, 96, viewW * 0.42, viewH * 0.46),   // WP_MAP_CARD
            new(282, viewH * 0.56, viewW * 0.42, viewH * 0.36), // WP_TABS_CARD
            new(260, 0, 44, 24),                        // WP_TOP_HELP_MENU
            new(viewW - 360, 96, 350, viewH - 140),     // WP_DETAIL_CARD
            Rect.Empty                                  // Fallback centered
        ];

        for (int i = 0; i < mainDef.Steps.Count; i++)
        {
            var step = mainDef.Steps[i];
            bool multiParagraph = step.Body.Contains("\n\n", StringComparison.Ordinal);
            double cardW = UiWalkthroughLayoutCalculator.ComputeCardWidth(viewW, step.Body.Length, multiParagraph);
            Assert.InRange(cardW, 280.0, viewW - (UiWalkthroughLayoutCalculator.ViewportMargin * 2.0));

            double simulatedCardH = Math.Min(viewH - (UiWalkthroughLayoutCalculator.ViewportMargin * 2.0), multiParagraph ? 340.0 : 210.0);
            var target = sampleTargets[i];
            var pos = UiWalkthroughLayoutCalculator.ComputeCalloutPosition(viewW, viewH, target, cardW, simulatedCardH);

            Assert.True(pos.X >= UiWalkthroughLayoutCalculator.ViewportMargin - 0.5, $"X={pos.X} clipped left on {viewW}x{viewH}");
            Assert.True(pos.Y >= UiWalkthroughLayoutCalculator.ViewportMargin - 0.5, $"Y={pos.Y} clipped top on {viewW}x{viewH}");
            Assert.True(pos.X + cardW <= viewW - UiWalkthroughLayoutCalculator.ViewportMargin + 0.5, $"Right edge clipped on {viewW}x{viewH}");
            Assert.True(pos.Y + simulatedCardH <= viewH - UiWalkthroughLayoutCalculator.ViewportMargin + 0.5, $"Bottom edge clipped on {viewW}x{viewH}");
        }
    }

    [Fact]
    public void MainWindow_TopHeaderBand_WrapsBothToolbarAndPlantStatusBarInSingleContainer()
    {
        WpfTestStaRunner.Run(() =>
        {
            var standbySession = new StandbySimulationSessionHost(debugUiEnabled: false);
            using var silentAudio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var win = new WindPark.UI.MainWindow(standbySession, false, audioService: silentAudio)
            {
                Width = 1280,
                Height = 760,
                ShowInTaskbar = false,
                Left = -10000,
                Top = -10000
            };
            win.Show();
            win.UpdateLayout();

            try
            {
                var headerBand = Assert.IsType<System.Windows.Controls.Grid>(win.FindName("WP_TOP_HEADER_BAND"));
                var topBar = Assert.IsType<System.Windows.Controls.Border>(win.FindName("WP_TOP_BAR"));
                var plantStatusBar = Assert.IsType<WindPark.UI.Controls.ScadaStatusBar>(win.FindName("WP_TOP_PLANT_STATUS_BAR"));

                Assert.True(headerBand.IsAncestorOf(topBar), "WP_TOP_BAR must be a descendant of WP_TOP_HEADER_BAND.");
                Assert.True(headerBand.IsAncestorOf(plantStatusBar), "WP_TOP_PLANT_STATUS_BAR must be a descendant of WP_TOP_HEADER_BAND.");
                Assert.Equal(68.0, headerBand.ActualHeight, 1);
                Assert.True(headerBand.ActualHeight >= topBar.ActualHeight + plantStatusBar.ActualHeight - 1.0);
            }
            finally
            {
                win.Close();
            }
        });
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
