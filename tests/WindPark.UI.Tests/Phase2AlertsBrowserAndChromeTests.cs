using System.IO;
using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class Phase2AlertsBrowserAndChromeTests
{
    private static SimulationSessionHost CreateLiveSession(IReadOnlyList<EventEnvelope>? initialAlarms = null, bool lowOilOnTur0 = false)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
        if (lowOilOnTur0 && world.TurbineFleet.Turbines.Count > 0)
        {
            var tlist = world.TurbineFleet.Turbines.ToList();
            tlist[0] = tlist[0] with { Telemetry = tlist[0].SafeTelemetry with { GearboxOilLevelPct = 12.4 } };
            world = world with { TurbineFleet = world.TurbineFleet with { Turbines = tlist } };
        }
        var orch = new SimulationOrchestrator(42178UL, 1, world, [], enforceWallClockWatchdog: false);
        WindPark.Persistence.SaveSessionBuffers? buffers = initialAlarms is null
            ? null
            : new WindPark.Persistence.SaveSessionBuffers(
                Historian: Array.Empty<HistorianSample>(),
                UserAlarmNextSequence: 1,
                UserAlarmRules: Array.Empty<UserSensorAlarmRule>(),
                WatchlistEntries: Array.Empty<WatchlistEntry>(),
                SensorHistory: new Dictionary<string, List<SensorHistoryPoint>>(),
                SensorAlerts: new Dictionary<string, SensorAlertHistorySummary>(),
                ActiveAlarms: initialAlarms);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, restoredBuffers: buffers, debugUiEnabled: false);
    }

    private static List<EventEnvelope> CreatePhase2SampleEvents(long tick, string turId) =>
    [
        TestEventFactory.Create("p2-crit-oil", tick, EngineId.TURBINE_SUBSYSTEMS, turId, "GEARBOX_OIL_LEVEL_LOW",
            AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "GEAR-401",
            "Gearbox sump oil level at 12.4% (below critical threshold). Active power capped.",
            new Dictionary<string, string>
            {
                ["controllerModuleId"] = $"{turId}-IO-DRVT",
                ["sensorId"] = TurbineSensorIds.For(turId).OilLvl
            }),
        TestEventFactory.Create("p2-warn-sub", tick, EngineId.PLANT_BESS_GRID, "FDR-002", "FEEDER_BREAKER_OPEN",
            AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "ELEC-204",
            "Collector breaker FDR-002 is OPEN. Downstream turbine isolated from 138 kV bus.",
            new Dictionary<string, string>
            {
                ["controllerModuleId"] = "FDR-002-IED"
            }),
        TestEventFactory.Create("p2-adv-wx", tick, EngineId.WEATHER_SITE, "MET-001", "WIND_BACKING_ADVISORY",
            AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "WX-201",
            "Free-stream wind backing across row B.",
            new Dictionary<string, string>
            {
                ["controllerModuleId"] = "MET-001-RTU",
                ["sensorId"] = "MET-001-ANEM-90"
            }),
        TestEventFactory.Create("p2-loto", tick, EngineId.TURBINE_SUBSYSTEMS, turId, "LOTO_REQUIRES_PARK_FIRST",
            AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "LOTO-202",
            "LOTO engagement rejected. Unit not parked.",
            new Dictionary<string, string> { ["isLoto"] = "true" }),
        TestEventFactory.Create("p2-msg-crew", tick, EngineId.WORK_FLEET_EMERGENCY, "PLT-01", "CREW_ARRIVED_ON_SITE",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "CREW-102",
            "Crew PLT-01 on site at SUB-001 gate. Relay flag latched.",
            new Dictionary<string, string> { ["unitCode"] = "PLT-01", ["workOrderId"] = "WO-1012" }),
        TestEventFactory.Create("p2-msg-log", tick, EngineId.WORK_FLEET_EMERGENCY, "EXT-01", "CRANE_DELIVERY_SCHEDULED",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "LOG-101",
            "Heavy crane delivery scheduled Day 05 07:30. Surface wind limit 10.0 m/s."),
        TestEventFactory.Create("p2-ops-auto", tick, EngineId.PLANT_BESS_GRID, "BES-001", "BESS_AUTO_IDLE",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "BESS-108",
            "Auto-balance controller entered standby idle.")
    ];

    [Fact]
    public void ScadaEventRouter_EnforcesThreeLayerBoundary_AndLeftRailOpsLogFilter()
    {
        var loto = TestEventFactory.Create("1", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "LOTO_REQUIRES_PARK_FIRST",
            AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "LOTO-202", "LOTO blocked", new Dictionary<string, string> { ["isLoto"] = "true" });
        var lotoLog = TestEventFactory.Create("1b", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "TURBINE_LOTO_ENGAGED",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "LOTO-101", "LOTO active", new Dictionary<string, string> { ["isLoto"] = "true" });
        var lotoReqMsg = TestEventFactory.Create("1c", 1, EngineId.WORK_FLEET_EMERGENCY, "TUR-001", "CREW_LOTO_REQUESTED",
            AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "LOTO-200", "Hold for LOTO");
        var crit = TestEventFactory.Create("2", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "FIRE",
            AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "FIRE-402", "Fire detected");
        var wxWarn = TestEventFactory.Create("3", 1, EngineId.WEATHER_SITE, "SITE", "WIND_WARN",
            AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "WX-201", "High wind");
        var wxAdv = TestEventFactory.Create("4", 1, EngineId.WEATHER_SITE, "SITE", "WIND_ADV",
            AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "WX-105", "Wind advisory");
        var crewMsg = TestEventFactory.Create("5", 1, EngineId.WORK_FLEET_EMERGENCY, "PLT-01", "CREW_POSTED",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "CREW-107", "Open position posted");
        var contMsg = TestEventFactory.Create("6", 1, EngineId.PLANT_BESS_GRID, "PLANT", "CONTRACT_OFFER",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "CONT-101", "New PPA offer");
        var autoLog = TestEventFactory.Create("7", 1, EngineId.PLANT_BESS_GRID, "BES-001", "BESS_MODE_SWITCH",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "BESS-108", "Auto-balance idle");
        var auxLog = TestEventFactory.Create("8", 1, EngineId.PLANT_BESS_GRID, "ATS-001", "AUX_TRANSFER",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "AUX-101", "ATS switched to grid");
        var gridLog = TestEventFactory.Create("9", 1, EngineId.PLANT_BESS_GRID, "SUB-001", "GRID_MODE",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "GRID-103", "Grid export cap updated");

        Assert.Equal(ScadaEventRoute.Alert, ScadaEventRouter.Classify(loto));
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(lotoLog));
        Assert.Equal(ScadaEventRoute.Message, ScadaEventRouter.Classify(lotoReqMsg));
        Assert.Equal(ScadaEventRoute.Alert, ScadaEventRouter.Classify(crit));
        Assert.Equal(ScadaEventRoute.Alert, ScadaEventRouter.Classify(wxWarn));
        Assert.Equal(ScadaEventRoute.Alert, ScadaEventRouter.Classify(wxAdv));
        Assert.Equal(ScadaEventRoute.Message, ScadaEventRouter.Classify(crewMsg));
        Assert.Equal(ScadaEventRoute.Message, ScadaEventRouter.Classify(contMsg));
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(autoLog));
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(auxLog));
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(gridLog));

        var welcomeScada = WindPark.UI.Helpers.UiWalkthroughCatalog.CreateStartupWelcomeAlarm(1);
        var otherScadaInfo = TestEventFactory.Create("10", 1, EngineId.PLANT_BESS_GRID, "SITE", "SCADA_DIAG_REPORT",
            AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "SCADA-102", "SCADA diagnostic report");
        Assert.Equal(ScadaEventRoute.Alert, ScadaEventRouter.Classify(welcomeScada));
        Assert.Equal(ScadaAudioSoundId.INFO_ADVISORY, ScadaAlarmAudioClassifier.Classify(welcomeScada).SoundId);
        Assert.Equal(ScadaEventRoute.OpsLogOnly, ScadaEventRouter.Classify(otherScadaInfo));

        Assert.Equal(ScadaAudioSoundId.INBOX_MESSAGE, ScadaAlarmAudioClassifier.Classify(crewMsg).SoundId);
        Assert.Equal(ScadaAudioSoundId.INBOX_MESSAGE, ScadaAlarmAudioClassifier.Classify(contMsg).SoundId);
        Assert.Equal(ScadaAudioSoundId.INFO_ADVISORY, ScadaAlarmAudioClassifier.Classify(autoLog).SoundId);

        Assert.False(MasterHistoryRowBuilder.ShouldShowInLeftRailLog(
            ScadaEventEmitter.SessionUi.EmitNtcSysLegacyMigrated(EngineId.TURBINE_SUBSYSTEMS, "l1", 1, "TUR-001", "Set derate", NoticeTag.COMMAND, NoticePriority.OP_LOG, NoticeActorKind.OPERATOR)));
        Assert.True(MasterHistoryRowBuilder.ShouldShowInLeftRailLog(
            ScadaEventEmitter.SessionUi.EmitNtcUiOperatorNote(EngineId.PLANT_BESS_GRID, "l2", 1, "SHIFT", "Shift note")));
        Assert.False(MasterHistoryRowBuilder.ShouldShowInLeftRailLog(crewMsg));
    }

    [Fact]
    public void AlertsBrowser_NoAutoReadOnMessages_FilterAutoFocus_HornState_AndRestoreAll()
    {
        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var probeSession = CreateLiveSession(lowOilOnTur0: true);
            var uid = probeSession.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
            var events = CreatePhase2SampleEvents(probeSession.CurrentSnapshot.Tick, uid);
            probeSession.DisposeAsync().AsTask().GetAwaiter().GetResult();

            var session = CreateLiveSession(initialAlarms: events, lowOilOnTur0: true);
            try
            {
                var vm = new ScadaMainViewModel(session, false, audio);
                session.SnapshotUpdated += vm.ApplySnapshot;

                // 3-layer routing: 4 ALERTS (crit/warn/adv/loto), 2 MESSAGES (crew/log), 1 OpsLogOnly excluded
                Assert.Equal(4, vm.ActiveAlertCount);
                Assert.Equal(2, vm.ActiveMessageCount);
                Assert.Equal(2, vm.UnseenMessageCount);
                Assert.True(vm.HasUnseenMessages);
                Assert.False(vm.IsHornActive);

                // MAI derived strictly from SensorDescriptors (zero magic literals)
                var critRow = vm.ActiveAlarms.Single(a => a.EventId == "p2-crit-oil");
                Assert.NotNull(critRow.Mai);
                Assert.Equal(TurbineSensorDescriptors.OilLevelWarningPct, critRow.Mai!.WarnThreshold);
                Assert.Equal(TurbineSensorDescriptors.OilLevelCriticalPct, critRow.Mai.CritThreshold);

                // Non-sensor event returns null MAI
                var lotoRow = vm.ActiveAlarms.Single(a => a.EventId == "p2-loto");
                Assert.Null(lotoRow.Mai);

                // MESSAGES no-auto-read invariant on tab switch
                vm.ActiveBrowserTab = ScadaAlertsBrowserTab.Messages;
                Assert.True(vm.IsMessagesBrowserTabActive);
                Assert.Equal(2, vm.UnseenMessageCount);
                Assert.All(vm.ActiveMessages, m =>
                {
                    Assert.False(m.IsRead);
                    Assert.False(m.IsExpanded);
                });

                // Explicit click expands and marks ONLY that message read
                vm.ToggleAlertRowExpansion(vm.ActiveMessages[0]);
                Assert.True(vm.ActiveMessages[0].IsRead);
                Assert.True(vm.ActiveMessages[0].IsExpanded);
                Assert.Equal(1, vm.UnseenMessageCount);

                // Clicking severity filter from MESSAGES auto-focuses ALERTS with that filter
                vm.ToggleAlarmBucketFilter("CRIT");
                Assert.True(vm.IsAlertsBrowserTabActive);
                Assert.True(vm.IsCritAlarmFilterActive);
                Assert.Single(vm.ActiveAlarmsView.Cast<object>());

                // Shelve visible CRIT alert, verify History count = 1, then Restore All
                vm.ExecuteBottomBulkAction();
                Assert.Equal(3, vm.ActiveAlertCount);
                Assert.Equal(1, vm.HistoryItemCount);

                vm.ActiveBrowserTab = ScadaAlertsBrowserTab.History;
                Assert.Equal("Restore All", vm.BottomBulkButtonLabel);
                vm.ExecuteBottomBulkAction();
                Assert.Equal(4, vm.ActiveAlertCount);
                Assert.Equal(0, vm.HistoryItemCount);

                // Silence Horn stays muted by default
                Assert.Equal("Silence Horn", vm.SilenceHornButtonLabel);
                Assert.False(vm.IsHornActive);
                session.SnapshotUpdated -= vm.ApplySnapshot;
                vm.Dispose();
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void Fixed176pxEstop_ZeroHorizontalShift_AndCaptureThreeThemeMainWindow()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_PHASE2_CAPTURE_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, name);

        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var session = CreateLiveSession();
            var win = new MainWindow(session, enableDebugTags: false, audioService: audio)
            {
                Width = 1560,
                Height = 900
            };

            try
            {
                var vm = Assert.IsType<ScadaMainViewModel>(win.DataContext);
                var baseSnap = session.CurrentSnapshot;
                var turbines = baseSnap.TurbineFleet.Turbines.ToList();
                string uid = turbines[0].TurbineId;
                turbines[0] = turbines[0] with
                {
                    Telemetry = turbines[0].SafeTelemetry with { GearboxOilLevelPct = 12.4 }
                };
                var events = CreatePhase2SampleEvents(baseSnap.Tick, uid);
                var shelvedHistEv = TestEventFactory.Create(
                    "p2-hist-1",
                    Math.Max(0, baseSnap.Tick - 45),
                    EngineId.PLANT_BESS_GRID,
                    "BES-001",
                    "BESS_HVAC_ADVISORY",
                    AlarmSeverity.WARNING,
                    EventVisibility.PLAYER_SCADA,
                    "HVAC-201",
                    "BESS enclosure intake delta +4.2 C above nominal band.") with
                {
                    SequenceId = 99,
                    InboxState = EventInboxState.SHELVED,
                    IsRead = true
                };
                var richSnap = baseSnap with
                {
                    HistoryVersion = baseSnap.HistoryVersion + 1,
                    TurbineFleet = baseSnap.TurbineFleet with { Turbines = turbines },
                    ActiveAlerts = events.Where(static e => e.Channel == EventChannel.ALERT).ToList(),
                    ActiveMessages = events.Where(static e => e.Channel == EventChannel.MESSAGE).ToList(),
                    MasterHistory = [shelvedHistEv, .. events]
                };
                vm.ApplySnapshot(richSnap);
                vm.ToggleAlertRowExpansion(vm.ActiveAlarms[0]);

                // Capture Dark, Warm, Light MainWindow showcases BEFORE mutating estop.Content directly
                var rtbDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("phase2-mainwindow-alerts-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbDark, "Phase 2 MainWindow Dark");

                // Warm theme
                ScadaThemeManager.ApplyTheme(UiThemeMode.Warm, forceBroadcast: true);
                vm.RefreshThemeProperties();
                var rtbWarm = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("phase2-mainwindow-alerts-warm.png"));
                WpfVisualCaptureHelper.AssertWarmScadaSurface(rtbWarm, "Phase 2 MainWindow Warm");

                // Light theme + Messages tab (unread rows stay collapsed with unseen dot)
                ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                vm.RefreshThemeProperties();
                vm.ActiveBrowserTab = ScadaAlertsBrowserTab.Messages;
                var rtbLight = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("phase2-mainwindow-messages-light.png"));
                WpfVisualCaptureHelper.AssertLightScadaSurface(rtbLight, "Phase 2 MainWindow Light Messages", minLightPixelRatio: 0.40);

                // History tab capture in Dark (showing real shelved row + Restore button)
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                vm.RefreshThemeProperties();
                vm.ActiveBrowserTab = ScadaAlertsBrowserTab.History;
                WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("phase2-mainwindow-history-dark.png"));

                // Verify fixed 176px E-Stop position invariance across all 5 state labels
                var estop = Assert.IsType<Button>(win.FindName("WP_ACT_PLANT_EMERGENCY"));
                var topBar = Assert.IsType<Border>(win.FindName("WP_TOP_BAR"));
                var weatherFrame = Assert.IsType<Border>(win.FindName("WP_TOP_KPIS_FRAME"));
                double baseEstopWidth = estop.ActualWidth;
                double baseWeatherWidth = weatherFrame.ActualWidth;
                double baseEstopLeft = estop.TransformToAncestor(topBar).Transform(new Point(0, 0)).X;
                Assert.Equal(176.0, baseEstopWidth, 0.5);
                Assert.Equal(28.0, estop.ActualHeight, 0.5);
                Assert.Null(win.FindName("WP_FOOTER_BAR"));
                Assert.Null(win.FindName("WP_HIST_CARD"));

                foreach (string lbl in new[] { "PLANT EMERGENCY", "ISOLATING PLANT...", "INSPECTION REQ", "INSPECTING (3/7)", "SYS ARM" })
                {
                    estop.Content = lbl;
                    win.UpdateLayout();
                    Assert.Equal(baseEstopWidth, estop.ActualWidth, 0.1);
                    Assert.Equal(baseWeatherWidth, weatherFrame.ActualWidth, 0.1);
                    Assert.Equal(baseEstopLeft, estop.TransformToAncestor(topBar).Transform(new Point(0, 0)).X, 0.1);
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                win.Close();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void MasterHistory_FilterChips_UrgentMessagePinning_ReportsDetailParity_AndLivePseudoLocaleToggle()
    {
        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var probeSession = CreateLiveSession(lowOilOnTur0: true);
            string uid = probeSession.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
            long baseTick = probeSession.CurrentSnapshot.Tick;
            probeSession.DisposeAsync().AsTask().GetAwaiter().GetResult();

            var routineMsg = ScadaEventEmitter.WorkEmergency.EmitMsgWorkCrewArrived(
                eventId: "msg-routine-1",
                tick: baseTick,
                targetEntityId: "PLT-01",
                unitCode: "PLT-01",
                crewName: "Crew Alpha",
                tierTitle: "Senior Tech",
                escrowUsd: 2500.0,
                hourlyPayrollUsd: 85.0) with { SequenceId = 1 };
            var urgentMsg = ScadaEventEmitter.WeatherSite.EmitMsgWxSecCrewArmedSighting(
                eventId: "msg-urgent-1",
                tick: baseTick,
                targetEntityId: "FNC-001") with { SequenceId = 2 };
            var critAlert = ScadaEventEmitter.SensorOemTurbine.EmitAltOemGear401CritLubeLevel(
                eventId: "alt-oil-1",
                tick: baseTick,
                targetEntityId: uid,
                hostId: uid,
                sensorId: $"{uid}-OIL-LVL",
                readingDisplay: "12.4%",
                controllerModuleId: $"{uid}-IO-DRVT",
                readingValue: 12.4,
                conditionKey: $"OEM:{uid}-OIL-LVL:GEAR-401") with { SequenceId = 3 };

            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
            var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
            var tlist = world.TurbineFleet.Turbines.ToList();
            tlist[0] = tlist[0] with { Telemetry = tlist[0].SafeTelemetry with { GearboxOilLevelPct = 12.4 } };
            world = world with { TurbineFleet = world.TurbineFleet with { Turbines = tlist } };
            var orch = new SimulationOrchestrator(42178UL, 1, world, [], enforceWallClockWatchdog: false);
            var buffers = WindPark.Persistence.SaveGameMigrator.CreateEmptySessionBuffers() with
            {
                EventQueues = WindPark.Persistence.SaveEventQueueBuffers.Empty with
                {
                    NextEventSequenceId = 4,
                    ActiveAlerts = [critAlert],
                    ActiveMessages = [routineMsg, urgentMsg]
                }
            };
            string? captureDir = WpfVisualCaptureHelper.ResolveOptionalCaptureDir();
            string? Out(string fileName) => WpfVisualCaptureHelper.OptionalOutputPath(captureDir, fileName);
            bool prevSuspended = WindPark.UI.Helpers.DialogSizeMemory.IsSuspended;
            WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = true;
            var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, restoredBuffers: buffers, debugUiEnabled: true);
            MainWindow? mainWin = null;
            ReportsDetailWindow? repWin = null;
            try
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                mainWin = new MainWindow(session, enableDebugTags: false, audioService: audio)
                {
                    Width = 1540,
                    Height = 880
                };
                repWin = new ReportsDetailWindow(session);
                repWin.SelectTab(4);

                var mainVm = Assert.IsType<ScadaMainViewModel>(mainWin.DataContext);
                var reportsVm = repWin.ViewModel;

                // Issue a physical simulation state command -> must record NoticePriority.OP_LOG
                var derateRes = session.SubmitCommand(new CommandEnvelope(
                    CommandId: "cmd-test-derate",
                    IssuedAtTick: session.CurrentSnapshot.Tick,
                    Issuer: CommandIssuer.PLAYER_OPERATOR,
                    TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                    TargetEntityId: uid,
                    CommandType: CommandType.SET_TURBINE_DERATE_CAP,
                    Payload: new Dictionary<string, string> { ["derateCapPct"] = "70" }));
                Assert.True(derateRes.IsValid);

                // Post an operator note -> NoticePriority.MILESTONE_NOTE
                mainVm.AddOperationalLogNote("PLANT-WIDE", "Shift check complete.");
                mainVm.ApplySnapshot(session.CurrentSnapshot);
                reportsVm.ApplySnapshot(session.CurrentSnapshot);

                // Unread URGENT message pins to top of ActiveMessages with URGENT badge & P1 Critical gutter
                Assert.True(mainVm.ActiveMessages.Count >= 2);
                Assert.Equal("msg-urgent-1", mainVm.ActiveMessages[0].EventId);
                Assert.Equal("URGENT", mainVm.ActiveMessages[0].UrgencyBadgeText);
                Assert.Equal(ScadaPriorityTier.Critical, mainVm.ActiveMessages[0].Tier);

                // Capture MESSAGES tab with URGENT pinned card in Dark theme
                mainVm.ActiveBrowserTab = ScadaAlertsBrowserTab.Messages;
                mainWin.SelectOperationalTabByIndex(5); // Left-rail Log tab visible alongside MESSAGES
                var rtbMsgDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(mainWin, Out("bl184-01-main-messages-urgent-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbMsgDark, "BL-184 MainWindow MESSAGES Dark");

                // Pure UI tab/filter clicks MUST NOT record additional OP_LOG entries
                int opLogBeforeUiClicks = session.CurrentSnapshot.SafeMasterHistory.Count(
                    static e => e.Channel == EventChannel.NOTICE && e.Notice?.NoticePriority == NoticePriority.OP_LOG);
                Assert.True(opLogBeforeUiClicks >= 1);

                mainVm.ActiveBrowserTab = ScadaAlertsBrowserTab.History;
                mainVm.HistoryChannelFilter = MasterHistoryChannelFilter.Notices;
                Assert.DoesNotContain(mainVm.AcknowledgedAlarmsView.Cast<AlarmHistoryRowItem>(), static r => r.NoticePriority == NoticePriority.OP_LOG);

                mainVm.HistoryIncludeOpLog = true;
                Assert.Contains(mainVm.AcknowledgedAlarmsView.Cast<AlarmHistoryRowItem>(), static r => r.NoticePriority == NoticePriority.OP_LOG);

                int opLogAfterUiClicks = session.CurrentSnapshot.SafeMasterHistory.Count(
                    static e => e.Channel == EventChannel.NOTICE && e.Notice?.NoticePriority == NoticePriority.OP_LOG);
                Assert.Equal(opLogBeforeUiClicks, opLogAfterUiClicks);

                // Shelve alert -> restorable in both MainWindow HISTORY and ReportsDetailWindow History
                var alertRow = mainVm.ActiveAlarms.Single(a => a.EventId == "alt-oil-1");
                mainVm.ShelveOrArchiveRow(alertRow);
                mainVm.ApplySnapshot(session.CurrentSnapshot);
                reportsVm.ApplySnapshot(session.CurrentSnapshot);

                mainVm.HistoryChannelFilter = MasterHistoryChannelFilter.Alerts;
                var shelvedHist = Assert.Single(mainVm.AcknowledgedAlarmsView.Cast<AlarmHistoryRowItem>(), r => r.EventId == "alt-oil-1");
                Assert.True(shelvedHist.CanRestore);
                Assert.Equal("SHELVED", shelvedHist.InboxBadgeText);

                reportsVm.HistoryChannelFilter = MasterHistoryChannelFilter.Alerts;
                var repShelved = Assert.Single(reportsVm.MasterHistoryView.Cast<AlarmHistoryRowItem>(), r => r.EventId == "alt-oil-1");
                Assert.True(repShelved.CanRestore);

                // Show All + Include OpLog across Dark, Warm, and Light on both MainWindow HISTORY and ReportsDetailWindow History
                mainVm.HistoryChannelFilter = MasterHistoryChannelFilter.All;
                reportsVm.HistoryChannelFilter = MasterHistoryChannelFilter.All;
                reportsVm.HistoryIncludeOpLog = true;

                var rtbHistDark = WpfVisualCaptureHelper.CaptureRenderedWindow(mainWin, Out("bl184-02-main-history-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbHistDark, "BL-184 MainWindow HISTORY Dark");
                var rtbRepDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(repWin, Out("bl184-03-reports-history-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbRepDark, "BL-184 ReportsDetailWindow History Dark");

                ScadaThemeManager.ApplyTheme(UiThemeMode.Warm, forceBroadcast: true);
                var rtbHistWarm = WpfVisualCaptureHelper.CaptureRenderedWindow(mainWin, Out("bl184-04-main-history-warm.png"));
                WpfVisualCaptureHelper.AssertWarmScadaSurface(rtbHistWarm, "BL-184 MainWindow HISTORY Warm");
                var rtbRepWarm = WpfVisualCaptureHelper.CaptureRenderedWindow(repWin, Out("bl184-05-reports-history-warm.png"));
                WpfVisualCaptureHelper.AssertWarmScadaSurface(rtbRepWarm, "BL-184 ReportsDetailWindow History Warm");

                ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                var rtbHistLight = WpfVisualCaptureHelper.CaptureRenderedWindow(mainWin, Out("bl184-06-main-history-light.png"));
                WpfVisualCaptureHelper.AssertLightScadaSurface(rtbHistLight, "BL-184 MainWindow HISTORY Light");
                var rtbRepLight = WpfVisualCaptureHelper.CaptureRenderedWindow(repWin, Out("bl184-07-reports-history-light.png"));
                WpfVisualCaptureHelper.AssertLightScadaSurface(rtbRepLight, "BL-184 ReportsDetailWindow History Light");

                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);

                // Live pseudo-locale switch updates summaries across MainWindow & ReportsDetailWindow while preserving entity IDs
                reportsVm.HistoryChannelFilter = MasterHistoryChannelFilter.Alerts;
                repShelved = Assert.Single(reportsVm.MasterHistoryView.Cast<AlarmHistoryRowItem>(), r => r.EventId == "alt-oil-1");
                string enSummary = repShelved.Summary;
                mainVm.TogglePseudoLocale();
                Assert.True(mainVm.IsPseudoLocaleEnabled);
                mainVm.ApplySnapshot(session.CurrentSnapshot);
                reportsVm.ApplySnapshot(session.CurrentSnapshot);

                var pseudoShelved = Assert.Single(reportsVm.MasterHistoryView.Cast<AlarmHistoryRowItem>(), r => r.EventId == "alt-oil-1");
                Assert.NotEqual(enSummary, pseudoShelved.Summary);
                Assert.StartsWith("[⟪ ", pseudoShelved.Summary, StringComparison.Ordinal);
                Assert.Contains(uid, pseudoShelved.Summary, StringComparison.Ordinal);

                reportsVm.HistoryChannelFilter = MasterHistoryChannelFilter.All;
                var rtbHistPseudo = WpfVisualCaptureHelper.CaptureRenderedWindow(mainWin, Out("bl184-08-main-history-qps-ploc-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbHistPseudo, "BL-184 MainWindow HISTORY qps-ploc Dark");

                // Toggle back to en-US and restore from ReportsDetailWindow
                mainVm.TogglePseudoLocale();
                Assert.False(mainVm.IsPseudoLocaleEnabled);
                mainVm.ApplySnapshot(session.CurrentSnapshot);
                reportsVm.ApplySnapshot(session.CurrentSnapshot);
                reportsVm.HistoryChannelFilter = MasterHistoryChannelFilter.Alerts;
                var restoredTarget = Assert.Single(reportsVm.MasterHistoryView.Cast<AlarmHistoryRowItem>(), r => r.EventId == "alt-oil-1");
                Assert.Equal(enSummary, restoredTarget.Summary);
                restoredTarget.ReactivateCommand.Execute(null);

                mainVm.ApplySnapshot(session.CurrentSnapshot);
                Assert.Contains(mainVm.ActiveAlarms, a => a.EventId == "alt-oil-1");
            }
            finally
            {
                repWin?.Close();
                mainWin?.Close();
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = prevSuspended;
                session.SetActiveLocale(WindPark.Adapters.Catalog.MessageTemplateRenderer.DefaultLocale);
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void AlertsBrowser_Tier4InfoFilter_CountsAlertsOnly_AutoFocuses_AndFitsAllThreeThemes()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_TIER4_CAPTURE_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, name);

        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var session = CreateLiveSession(lowOilOnTur0: true);
            var win = new MainWindow(session, enableDebugTags: false, audioService: audio)
            {
                Width = 1560,
                Height = 900
            };

            try
            {
                var vm = Assert.IsType<ScadaMainViewModel>(win.DataContext);
                var baseSnap = session.CurrentSnapshot;
                string uid = baseSnap.TurbineFleet.Turbines[0].TurbineId;
                var baseEvents = CreatePhase2SampleEvents(baseSnap.Tick, uid);
                var infoAlert = WindPark.UI.Helpers.UiWalkthroughCatalog.CreateStartupWelcomeAlarm(baseSnap.Tick) with
                {
                    EventId = "p2-info-maint"
                };
                Assert.Equal(EventChannel.ALERT, infoAlert.Channel);
                Assert.Equal(AlarmSeverity.INFO, infoAlert.Severity);
                var activeAlerts = baseEvents.Where(static e => e.Channel == EventChannel.ALERT).Append(infoAlert).ToList();
                var activeMessages = baseEvents.Where(static e => e.Channel == EventChannel.MESSAGE).ToList();
                Assert.Equal(2, activeMessages.Count);

                vm.ApplySnapshot(baseSnap with
                {
                    ActiveAlerts = activeAlerts,
                    ActiveMessages = activeMessages
                });

                // InfoAlarmCount counts active Tier-4 INFO alerts (1), NOT ActiveMessages (2).
                Assert.Equal(5, vm.ActiveAlertCount);
                Assert.Equal(1, vm.CritAlarmCount);
                Assert.Equal(1, vm.WarnAlarmCount);
                Assert.Equal(1, vm.AdvAlarmCount);
                Assert.Equal(1, vm.InfoAlarmCount);
                Assert.Equal(1, vm.LotoAlarmCount);
                Assert.Equal(2, vm.ActiveMessageCount);

                var strip = Assert.IsType<Border>(win.FindName("WP_ALARMS_COUNTER_STRIP"));
                var infoBtn = Assert.IsType<Button>(win.FindName("WP_ALARMS_FILTER_INFO"));
                var historyBtn = Assert.IsType<Button>(win.FindName("WP_HISTORY_TAB_BTN"));
                Assert.True(strip.IsAncestorOf(infoBtn));

                // Clicking INFO from MESSAGES auto-focuses ALERTS and filters to only the P4 INFO alert.
                vm.ActiveBrowserTab = ScadaAlertsBrowserTab.Messages;
                Assert.False(vm.IsInfoFilterButtonSelected);
                vm.ToggleAlarmBucketFilter("INFO");
                Assert.True(vm.IsAlertsBrowserTabActive);
                Assert.True(vm.IsInfoAlarmFilterActive);
                Assert.True(vm.IsInfoFilterButtonSelected);
                var onlyInfo = Assert.Single(vm.ActiveAlarmsView.Cast<AlarmRowItem>());
                Assert.Equal("p2-info-maint", onlyInfo.EventId);

                // Visual capture across all 3 themes with P4 INFO filter active at 1560x900.
                WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("tier4-info-filter-dark.png"));

                ScadaThemeManager.ApplyTheme(UiThemeMode.Warm, forceBroadcast: true);
                vm.RefreshThemeProperties();
                WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("tier4-info-filter-warm.png"));

                ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                vm.RefreshThemeProperties();
                WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("tier4-info-filter-light.png"));

                // Verify layout clearance at both 1560x900 and 1280x760 (zero clipping/overlap).
                void AssertHeaderFits(string label)
                {
                    win.UpdateLayout();
                    var stripParent = (FrameworkElement)strip.Parent;
                    double stripRight = strip.TransformToAncestor(stripParent).Transform(new Point(strip.ActualWidth, 0)).X;
                    double historyLeft = historyBtn.TransformToAncestor(stripParent).Transform(new Point(0, 0)).X;
                    Assert.True(infoBtn.ActualWidth >= 40.0, $"[{label}] WP_ALARMS_FILTER_INFO width too narrow ({infoBtn.ActualWidth:F1}).");
                    Assert.True(stripRight <= historyLeft + 0.5, $"[{label}] Filter strip ({stripRight:F1}) overlaps HISTORY tab ({historyLeft:F1}).");
                }
                AssertHeaderFits("1560x900");

                win.Width = 1280;
                win.Height = 760;
                AssertHeaderFits("1280x760");
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                vm.RefreshThemeProperties();
                WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("tier4-info-filter-dark-1280.png"));

                // Multi-select union (INFO + CRIT) -> 2, clearing both restores all 5 alerts.
                vm.ToggleAlarmBucketFilter("CRIT");
                Assert.Equal(2, vm.ActiveAlarmsView.Cast<object>().Count());
                vm.ToggleAlarmBucketFilter("INFO");
                vm.ToggleAlarmBucketFilter("CRIT");
                Assert.False(vm.HasAlarmBucketFilter);
                Assert.Equal(5, vm.ActiveAlarmsView.Cast<object>().Count());
            }
            finally
            {
                win.Close();
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void AlertsAndMessagesTabBadges_AreStrictlyUnreadDriven_AutoHideAtZero_AndHistoryHasNoCounter()
    {
        WpfTestStaRunner.Run(() =>
        {
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var session = CreateLiveSession(lowOilOnTur0: true);
            var win = new MainWindow(session, enableDebugTags: false, audioService: audio)
            {
                Width = 1560,
                Height = 900
            };
            var vm = Assert.IsType<ScadaMainViewModel>(win.DataContext);
            try
            {
                var baseSnap = session.CurrentSnapshot;
                string uid = baseSnap.TurbineFleet.Turbines[0].TurbineId;
                var events = CreatePhase2SampleEvents(baseSnap.Tick, uid);
                var activeAlerts = events.Where(static e => e.Channel == EventChannel.ALERT).ToList();
                var activeMessages = events.Where(static e => e.Channel == EventChannel.MESSAGE).ToList();
                vm.ApplySnapshot(baseSnap with
                {
                    HistoryVersion = baseSnap.HistoryVersion + 1,
                    ActiveAlerts = activeAlerts,
                    ActiveMessages = activeMessages
                });

                var histBtn = Assert.IsType<Button>(win.FindName("WP_HISTORY_TAB_BTN"));
                var histContent = Assert.IsType<TextBlock>(histBtn.Content);
                Assert.Equal("HISTORY", histContent.Text);

                Assert.Equal(activeAlerts.Count, vm.UnreadAlertCount);
                Assert.Equal(Visibility.Visible, vm.UnreadAlertBadgeVisibility);
                Assert.Equal(activeMessages.Count, vm.UnseenMessageCount);
                Assert.Equal(Visibility.Visible, vm.UnreadMessageBadgeVisibility);

                // Tab switches never auto-read.
                vm.ActiveBrowserTab = ScadaAlertsBrowserTab.Messages;
                Assert.Equal(activeMessages.Count, vm.UnseenMessageCount);
                vm.ActiveBrowserTab = ScadaAlertsBrowserTab.Alerts;
                Assert.Equal(activeAlerts.Count, vm.UnreadAlertCount);

                // Reading each alert individually decrements badge and hides at zero.
                foreach (var row in vm.ActiveAlarms.ToList())
                {
                    vm.ToggleAlertRowExpansion(row);
                }
                Assert.Equal(0, vm.UnreadAlertCount);
                Assert.False(vm.HasUnreadAlerts);
                Assert.Equal(Visibility.Collapsed, vm.UnreadAlertBadgeVisibility);

                // Reading each message individually decrements badge and hides at zero.
                foreach (var msg in vm.ActiveMessages.ToList())
                {
                    vm.ToggleAlertRowExpansion(msg);
                }
                Assert.Equal(0, vm.UnseenMessageCount);
                Assert.False(vm.HasUnseenMessages);
                Assert.Equal(Visibility.Collapsed, vm.UnreadMessageBadgeVisibility);

                // Severity escalation (lower -> CRITICAL on unread=false) flips row back to UNREAD and re-shows badge.
                var target = vm.ActiveAlarms.First(a => a.RawEvent.Severity < AlarmSeverity.CRITICAL);
                var escalated = target.RawEvent with
                {
                    Alert = target.RawEvent.Alert! with { Severity = AlarmSeverity.CRITICAL },
                    IsRead = false,
                    Tick = target.RawEvent.Tick + 10
                };
                var escSnap = session.CurrentSnapshot with
                {
                    HistoryVersion = baseSnap.HistoryVersion + 100,
                    ActiveAlerts = activeAlerts
                        .Select(a => string.Equals(a.EventId, target.EventId, StringComparison.Ordinal) ? escalated : a)
                        .ToList(),
                    ActiveMessages = activeMessages
                };
                vm.ApplySnapshot(escSnap);
                Assert.Equal(1, vm.UnreadAlertCount);
                Assert.Equal(Visibility.Visible, vm.UnreadAlertBadgeVisibility);
            }
            finally
            {
                win.Close();
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}
