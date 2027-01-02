using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.Audio;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class ScadaAlarmCardsVisualTests
{
    private static SimulationSessionHost CreateLiveSession(bool debugUi = false)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.0);
        var orch = new SimulationOrchestrator(93093UL, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orch,
            mapId: bundle.Map.MapId,
            debugUiEnabled: debugUi);
    }

    private static string? Out(string? dir, string file) =>
        string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, file);

    [Fact]
    public void ScadaAlarmPalette_DrivesColorsStrictlyFromSeverityAndIsLoto_WithZeroPrefixOverrides()
    {
        // Even with a "WX-4" or "GEAR-5" prefix, INFO severity stays Sky Blue (zero legacy prefix leakage!)
        var infoPal = ScadaAlarmPalette.Resolve(AlarmSeverity.INFO, isLoto: false);
        var critPal = ScadaAlarmPalette.Resolve(AlarmSeverity.CRITICAL, isLoto: false);
        var emergPal = ScadaAlarmPalette.Resolve(AlarmSeverity.EMERGENCY, isLoto: false);
        var warnPal = ScadaAlarmPalette.Resolve(AlarmSeverity.WARNING, isLoto: false);
        var advPal = ScadaAlarmPalette.Resolve(AlarmSeverity.ADVISORY, isLoto: false);
        var lotoPal = ScadaAlarmPalette.Resolve(AlarmSeverity.INFO, isLoto: true);

        // 1A Unified Red: EMERGENCY and CRITICAL share identical red visual palette
        Assert.Equal(critPal.UnreadBorder, emergPal.UnreadBorder);
        Assert.Equal(critPal.UnreadBackground, emergPal.UnreadBackground);
        Assert.Equal("EMERGENCY", emergPal.DisplayTierLabel);
        Assert.Equal("CRITICAL", critPal.DisplayTierLabel);

        // Five distinct visual tiers
        var borders = new HashSet<Color>
        {
            ((SolidColorBrush)critPal.UnreadBorder).Color,
            ((SolidColorBrush)warnPal.UnreadBorder).Color,
            ((SolidColorBrush)advPal.UnreadBorder).Color,
            ((SolidColorBrush)infoPal.UnreadBorder).Color,
            ((SolidColorBrush)lotoPal.UnreadBorder).Color
        };
        Assert.Equal(5, borders.Count);

        // LOTO-401 CRITICAL OSHA violation stays Red, while LOTO-101 INFO stays Grey
        Assert.False(ScadaAlarmPalette.ResolveIsLoto(AlarmSeverity.CRITICAL, "LOTO-401"));
        Assert.True(ScadaAlarmPalette.ResolveIsLoto(AlarmSeverity.INFO, "LOTO-101"));
    }

    [Fact]
    public void ScadaAlarmPresentation_FormatsT2TimestampsAndClassifiesAll4OptionP1EntityClasses()
    {
        var (day, min) = ScadaAlarmPresentation.ResolveEventClock(
            eventTick: 142,
            snapshotTick: 202,
            snapshotDayNumber: 1,
            snapshotMinuteOfDay: 202);
        Assert.Equal("D01 02:22", ScadaAlarmPresentation.FormatShortTimestamp(day, min));
        Assert.Equal("Day 01 02:22", ScadaAlarmPresentation.FormatLongTimestamp(day, min));

        // Option P1 classifiers
        Assert.True(ScadaAlarmPresentation.IsConsoleBackedAsset("TUR-004"));
        Assert.True(ScadaAlarmPresentation.IsConsoleBackedAsset("SUB-001"));
        Assert.True(ScadaAlarmPresentation.IsConsoleBackedAsset("BES-001"));
        Assert.False(ScadaAlarmPresentation.IsConsoleBackedAsset("SITE"));
        Assert.False(ScadaAlarmPresentation.IsConsoleBackedAsset("FNC-001"));

        Assert.True(ScadaAlarmPresentation.IsTrackedControllerId("TUR-004-IO-DRVT"));
        Assert.True(ScadaAlarmPresentation.IsTrackedControllerId("SUB-001-IED-POI"));
        Assert.False(ScadaAlarmPresentation.IsTrackedControllerId("TUR-004-CMS-VIB"));

        Assert.True(ScadaAlarmPresentation.IsClickableSensorId("TUR-004-CMS-VIB"));
        Assert.False(ScadaAlarmPresentation.IsClickableSensorId("TUR-004-IO-DRVT"));

        Assert.True(ScadaAlarmPresentation.IsWorkOrderId("WO-0018"));
        Assert.False(ScadaAlarmPresentation.IsWorkOrderId("Field Crew Load Test"));
    }

    [Fact]
    public void BL093_AllAlarmCardSurfaces_RenderDarkScadaMatchingMockup_AndOptionP1RoutingWorks()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");

        WpfTestStaRunner.Run(() =>
        {
            var session = CreateLiveSession(debugUi: false);
            var debugSession = CreateLiveSession(debugUi: true);
            try
            {
            var baseSnap = session.CurrentSnapshot;
            string uid = baseSnap.TurbineFleet.Turbines[0].TurbineId;

            // Create 1 custom USR-* rule so AlertsManagementWindow and SensorDetailWindow show populated monitors
            session.AddUserAlarmRule($"{uid}-CMS-VIB", SensorAlarmComparisonOp.GREATER_OR_EQUAL, 4.5, AlarmSeverity.CRITICAL, "CMS watch");

            var sampleAlarms = new List<EventEnvelope>
            {
                TestEventFactory.Create("ev-crit", baseSnap.Tick, EngineId.TURBINE_SUBSYSTEMS, uid, "TURBINE_HIGH_VIBRATION_TRIP",
                    AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "VIB-401",
                    "Drivetrain CMS vibration at 6.8 mm/s (critical limit >= 6.0 mm/s). Automated protective shutdown in progress.",
                    new Dictionary<string, string>
                    {
                        ["sensorId"] = $"{uid}-CMS-VIB",
                        ["controllerModuleId"] = $"{uid}-IO-DRVT",
                        ["readingDisplay"] = "6.8 mm/s (crit >= 6.0)"
                    }),
                TestEventFactory.Create("ev-warn", baseSnap.Tick, EngineId.TURBINE_SUBSYSTEMS, uid, "TURBINE_EMERGENCY_STOP",
                    AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "BRAKE-201",
                    "E-Stop activated. Emergency braking engaged (disc temp 245.0 C). Breaker automatically opened to isolate unit. E-Stop safety interlock engaged; remote restart disabled.",
                    new Dictionary<string, string>
                    {
                        ["commandSource"] = "UNIT EMERGENCY",
                        ["readingDisplay"] = "Disc 245.0 C"
                    }),
                TestEventFactory.Create("ev-adv", baseSnap.Tick, EngineId.PLANT_BESS_GRID, "SUB-001", "ISO_BASELOAD_CAPACITY_REQUEST",
                    AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "GRID-209",
                    "ISO capacity call active. Regional nuclear unit outage (+18.0 MW demand, 1.45x spot LMP for 24h).",
                    new Dictionary<string, string>
                    {
                        ["controllerModuleId"] = "SUB-001-IED-POI",
                        ["sensorSource"] = "Regional ISO Telemetry"
                    }),
                TestEventFactory.Create("ev-wo", baseSnap.Tick, EngineId.TURBINE_SUBSYSTEMS, uid, "YAW_BATTERY_TEST_COMPLETED",
                    AlarmSeverity.INFO, EventVisibility.PLAYER_SCADA, "YAW-105",
                    $"Yaw storm backup battery load test complete ({uid}-YAW-BATT; SoC 96 %, cell health 91 %; 90-day test window reset).",
                    new Dictionary<string, string>
                    {
                        ["workOrderId"] = "WO-0018",
                        ["sensorSource"] = "Field Crew Load Test"
                    }),
                TestEventFactory.Create("ev-loto", baseSnap.Tick, EngineId.TURBINE_SUBSYSTEMS, uid, "LOTO_REQUIRES_PARK_FIRST",
                    AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, "LOTO-202",
                    "LOTO engagement rejected. Unit not parked.",
                    new Dictionary<string, string>
                    {
                        ["commandSource"] = "ENGAGE_LOTO",
                        ["isLoto"] = "true"
                    })
            };

            var acked = sampleAlarms
                .Select((a, idx) => a with
                {
                    SequenceId = 100 + idx,
                    InboxState = EventInboxState.SHELVED,
                    IsRead = true
                })
                .ToList();
            var richSnap = baseSnap with
            {
                HistoryVersion = baseSnap.HistoryVersion + 1,
                ActiveAlerts = sampleAlarms,
                MasterHistory = acked
            };

            // 1. MainWindow: Short S2 + Info I2 (Critical Sensor, -debug-ui OFF) + Verify Inspect Impacted Unit removed
            using var silentAudio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var main = new MainWindow(session, enableDebugTags: false, audioService: silentAudio);
            try
            {
                main.Width = 1440;
                main.Height = 860;
                var vm = (ScadaMainViewModel)main.DataContext;
                vm.ApplySnapshot(richSnap);
                vm.SelectedAlarm = vm.ActiveAlarms[0]; // VIB-401 (read), others unread -> shows both unread 2px and read 1px!

                Assert.Null(main.FindName("WP_ALARM_DETAIL_SELECT_UNIT"));
                Assert.NotNull(main.FindName("WP_ALARMS_LIST"));
                Assert.NotNull(main.FindName("WP_MESSAGES_LIST"));
                Assert.NotNull(main.FindName("WP_ALARMS_HISTORY_LIST"));
                Assert.Equal(Visibility.Collapsed, vm.DebugUiVisibility);

                var rtb1 = WpfVisualCaptureHelper.ShowAndCaptureWindow(main, Out(captureDir, "01-main-short-and-info-critical.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb1, "MainWindow Short S2 + Info I2 Critical");

                // 2. MainWindow Info I2: Work Order (WO-0018)
                var woRow = vm.ActiveAlarms.Concat(vm.ActiveMessages).First(a => a.AlarmCodeDisplay == "YAW-105");
                vm.SelectedAlarm = woRow;
                Assert.Equal("WO-0018", vm.SelectedAlarm.Card.SourceDisplay);
                Assert.Equal(AlarmEntityLinkKind.WORK_ORDER, vm.SelectedAlarm.Card.SourceLinkKind);
                var rtb2 = WpfVisualCaptureHelper.CaptureRenderedWindow(main, Out(captureDir, "02-main-info-workorder-and-cmd.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb2, "MainWindow Info I2 Work Order");

                // 3. MainWindow Alarms History tab (Rev 6 center Alerts Browser)
                vm.ActiveBrowserTab = ScadaAlertsBrowserTab.History;
                var rtb4 = WpfVisualCaptureHelper.CaptureRenderedWindow(main, Out(captureDir, "04-main-alarms-history-long.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb4, "MainWindow Alarms History Long L2+H1");

                // Verify Option P1 Tier-3 Controller navigation filters WP_TAB_SENSORS cleanly!
                main.HandleAlarmEntityNavigation(new AlarmEntityLinkRequest(AlarmEntityLinkKind.CONTROLLER, $"{uid}-IO-DRVT", uid));
                Assert.Equal($"{uid}-IO-DRVT", vm.SensorsFilterText);
            }
            finally
            {
                main.Close();
            }

            // 4. MainWindow with -debug-ui ON verifying debug metadata box renders cleanly
            var debugMain = new MainWindow(debugSession, enableDebugTags: true, audioService: silentAudio);
            try
            {
                debugMain.Width = 1440;
                debugMain.Height = 860;
                var dvm = (ScadaMainViewModel)debugMain.DataContext;
                dvm.ApplySnapshot(richSnap);
                dvm.SelectedAlarm = dvm.ActiveAlarms[0];
                Assert.Equal(Visibility.Visible, dvm.DebugUiVisibility);
                var rtb3 = WpfVisualCaptureHelper.ShowAndCaptureWindow(debugMain, Out(captureDir, "03-main-info-debug-ui-on.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb3, "MainWindow Info I2 -debug-ui ON");
            }
            finally
            {
                debugMain.Close();
            }

            // 5. TurbineDetailWindow: Open dedicated Alarms tab to inspect Read-Only Long (L2 + H1) cards
            var tdet = new TurbineDetailWindow(session, uid);
            try
            {
                var tvm = (TurbineDetailViewModel)tdet.DataContext;
                tvm.ApplySnapshot(richSnap);
                tvm.SelectedTabIndex = TurbineDetailViewModel.AlarmsTabIndex;
                WpfVisualCaptureHelper.ShowAndCaptureWindow(tdet);
                var rtb5 = WpfVisualCaptureHelper.ScrollElementIntoViewAndCapture(tdet, "WP_TDET_UNIT_ALARMS_LIST", Out(captureDir, "05-turbine-detail-unit-alarms.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb5, "TurbineDetailWindow Active Unit Alarms Long L2+H1");
            }
            finally
            {
                tdet.Close();
            }

            // 6. SensorDetailWindow: Populate Sensor Alerts History with Long (L2 + H1) cards + OEM/USR monitors
            var sdet = new SensorDetailWindow(session, $"{uid}-CMS-VIB", debugUiEnabled: false);
            try
            {
                var svm = (SensorDetailViewModel)sdet.DataContext;
                var rec1 = new SensorAlertRecord("ev-crit", baseSnap.Tick, 1, 360, "VIB-401", AlarmSeverity.CRITICAL,
                    "Drivetrain CMS vibration at 6.8 mm/s (critical limit >= 6.0 mm/s). Automated protective shutdown in progress.",
                    $"{uid}-CMS-VIB", HostEntityId: uid, ControllerModuleId: $"{uid}-IO-DRVT", ReadingDisplay: "6.8 mm/s (crit >= 6.0)");
                var rec2 = new SensorAlertRecord("ev-wo", baseSnap.Tick, 1, 355, "GEAR-105", AlarmSeverity.INFO,
                    $"Gearbox kidney-loop oil flush and filtration complete. {uid}-OIL-DEBRIS cleared to nominal.",
                    "Field Crew Maintenance", HostEntityId: uid, ControllerModuleId: $"{uid}-IO-DRVT", WorkOrderId: "WO-0018");
                var card1 = ScadaAlarmPresentation.FromSensorAlertRecord(rec1, $"{uid}-CMS-VIB", uid, $"{uid}-IO-DRVT");
                var card2 = ScadaAlarmPresentation.FromSensorAlertRecord(rec2, $"{uid}-CMS-VIB", uid, $"{uid}-IO-DRVT");
                svm.AlertHistory.Add(new SensorAlertRowItem(rec1.EventId, card1.AlarmCode, "", card1.Summary, card1.Palette.UnreadBackground, card1.Palette.UnreadBorder, card1.Palette.UnreadCodeForeground, card1));
                svm.AlertHistory.Add(new SensorAlertRowItem(rec2.EventId, card2.AlarmCode, "", card2.Summary, card2.Palette.UnreadBackground, card2.Palette.UnreadBorder, card2.Palette.UnreadCodeForeground, card2));
                sdet.SelectTab(2);
                var rtb6 = WpfVisualCaptureHelper.ShowAndCaptureWindow(sdet);
                var rtb6Scrolled = WpfVisualCaptureHelper.ScrollElementIntoViewAndCapture(sdet, "WP_SENSDET_ALMHIST_CARD", Out(captureDir, "06-sensor-detail-alerts-history.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb6Scrolled, "SensorDetailWindow OEM/USR & Alerts History");
            }
            finally
            {
                sdet.Close();
            }

            // 7. AlertsManagementWindow (USR-*)
            var amgmt = new AlertsManagementWindow(session, debugUiEnabled: false);
            try
            {
                var rtb7 = WpfVisualCaptureHelper.ShowAndCaptureWindow(amgmt, Out(captureDir, "07-alerts-management-usr.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb7, "AlertsManagementWindow USR-*");
            }
            finally
            {
                amgmt.Close();
            }
            }
            finally
            {
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                debugSession.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}
