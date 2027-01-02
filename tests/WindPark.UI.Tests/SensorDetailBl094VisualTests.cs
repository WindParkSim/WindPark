using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Theme;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class SensorDetailBl094VisualTests
{
    private sealed class RichSensorFakeSession : ISimulationSessionHost
    {
        public ScadaSnapshot CurrentSnapshot { get; set; }
        public bool IsRunning => false;
        public bool IsPaused { get; set; } = true;
        public int SpeedMultiplier { get; set; } = 1;
        public string ActiveMapTitle => "BL-094 Visual Verification";
        public string MapTitle => "BL-094 Visual Verification";
        public string MapId => "nebraska-great-plains";
        public string? ActiveSaveSlotId => null;
        public bool DebugUiEnabled => false;
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string ExportDebugDiagnosticDump(string? outputDirectory = null) => string.Empty;

        private readonly Dictionary<string, IReadOnlyList<SensorHistoryPoint>> _histories = new(StringComparer.OrdinalIgnoreCase);
        private readonly List<UserSensorAlarmRule> _rules = [];
        private readonly HashSet<string> _watched = new(StringComparer.OrdinalIgnoreCase);
        private readonly HashSet<string> _silenced = new(StringComparer.OrdinalIgnoreCase);
        private readonly Dictionary<string, int> _intervals = new(StringComparer.OrdinalIgnoreCase);

        public event Action<ScadaSnapshot>? SnapshotUpdated { add { } remove { } }
        public event Action<EventEnvelope>? SpeedAutoResetTo1x { add { } remove { } }
        public event Action? WatchedSensorsChanged { add { } remove { } }
        public event Action? UserAlarmRulesChanged { add { } remove { } }
        public event Action? SilencedSensorAlertsChanged { add { } remove { } }
        public event Action? SensorSampleIntervalChanged { add { } remove { } }
        public event Action<string>? SensorHistoryReset { add { } remove { } }
        public event Action<string>? SessionSaved { add { } remove { } }

        public RichSensorFakeSession(ScadaSnapshot snap)
        {
            CurrentSnapshot = snap;
        }

        public void SeedHistory(string sensorId, IReadOnlyList<SensorHistoryPoint> points) => _histories[sensorId] = points;
        public void SetHistoryInterval(string sensorId, int ticks) => _intervals[sensorId] = ticks;

        public CommandValidationResult SubmitCommand(CommandEnvelope command) => new(true);
        public bool SaveNow(string? overrideSlotId = null) => true;
        public IReadOnlyList<SensorHistoryPoint> GetSensorHistory(string sensorId) =>
            _histories.TryGetValue(sensorId, out var pts) ? pts : Array.Empty<SensorHistoryPoint>();
        public int GetSensorSampleIntervalTicks(string sensorId, int defaultIntervalTicks = 15) =>
            _intervals.TryGetValue(sensorId, out int custom) ? custom : defaultIntervalTicks;
        public bool SetSensorSampleIntervalTicks(string sensorId, int intervalTicks) { _intervals[sensorId] = intervalTicks; return true; }
        public void ClearSensorHistory(string sensorId) => _histories[sensorId] = [new SensorHistoryPoint(CurrentSnapshot.Tick, 1, 0, float.NaN)];
        public SensorAlertHistorySummary GetSensorAlertHistory(string sensorId) => new(sensorId, 0, Array.Empty<SensorAlertRecord>());
        public bool IsSensorWatched(string sensorId) => _watched.Contains(sensorId);
        public void SetSensorWatched(string sensorId, bool watched) { if (watched) _watched.Add(sensorId); else _watched.Remove(sensorId); }
        public IReadOnlySet<string> GetWatchedSensorIds() => _watched;
        public bool IsTurbineComponentWatched(string turbineId, string componentKey) => false;
        public void SetTurbineComponentWatched(string turbineId, string componentKey, string displayName, bool watched) { }
        public IReadOnlyList<WatchlistEntry> GetWatchlistEntries() => Array.Empty<WatchlistEntry>();
        public bool RemoveWatchlistEntry(string entryId) => false;
        public IReadOnlyList<UserSensorAlarmRule> GetUserAlarmRules(string? sensorId = null) =>
            sensorId is null ? _rules : _rules.Where(r => string.Equals(r.SensorId, sensorId, StringComparison.OrdinalIgnoreCase)).ToList();
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp op, double threshold, AlarmSeverity severity, string? label = null)
        {
            var r = new UserSensorAlarmRule($"usr-{_rules.Count + 1}", $"USR-{_rules.Count + 1}", sensorId, op, threshold, severity, true, label ?? string.Empty, false);
            _rules.Add(r);
            return r;
        }
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp op, double threshold, AlarmSeverity severity, string? label, bool enabled) => true;
        public bool DeleteUserAlarmRule(string ruleId) => _rules.RemoveAll(r => r.RuleId == ruleId) > 0;
        public (int CopiedCount, int SkippedExistingCount, int TotalSimilarSensors, string AlarmCode) CopyUserAlarmRuleToSimilarSensors(string ruleId) => (0, 0, 0, "USR-1");
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => _silenced.Contains($"{sensorId}::{alarmCode}");
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced)
        {
            string key = $"{sensorId}::{alarmCode}";
            if (silenced) _silenced.Add(key); else _silenced.Remove(key);
            return true;
        }
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => _silenced;
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => Array.Empty<DailyFinancialSummary>();
        public void SetSpeedMultiplier(int multiplier) => SpeedMultiplier = multiplier;
        public void SetPaused(bool paused) => IsPaused = paused;
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken cancellationToken = default) => Task.FromResult(CurrentSnapshot);
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public void SensorDetailWindow_AndCopyPreview_CaptureCleanlyAcrossAllTabsAndStates()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_BL094_CAPTURE_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, name);
        if (!string.IsNullOrWhiteSpace(captureDir))
        {
            Directory.CreateDirectory(captureDir);
        }

        var bundle = MapPresetLoader.LoadMap(MapPresetLoader.LocateDataDirectory(), "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var baseRacks = world.PlantBessGrid.SafeSubstationTelemetry.SafeRacks;
        var baseSnap = new ScadaSnapshot(
            SchemaVersion: "0.4.0",
            Tick: 200,
            WeatherSite: world.WeatherSite with { DayNumber = 18, MinuteOfDay = 685 },
            TurbineFleet: world.TurbineFleet,
            PlantBessGrid: world.PlantBessGrid,
            WorkEmergency: world.WorkEmergency,
            ActiveAlerts: [],
            ActiveMessages: [],
            MasterHistory: [],
            SystemHealth: [],
            PlantKpis: new PlantKpis(12.0, 100, 45, 0, 0));

        WpfTestStaRunner.Run(() =>
        {
            ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark);

            // 1. Gusty RPM scenario (Tab 0, Tab 1, Dark)
            var t0 = baseSnap.TurbineFleet.Turbines[0];
            string rpmId = $"{t0.TurbineId}-GEN-RPM";
            var session = new RichSensorFakeSession(baseSnap);
            session.AddUserAlarmRule(rpmId, SensorAlarmComparisonOp.GREATER_OR_EQUAL, 1600, AlarmSeverity.INFO, "Gust watch");
            int[] rpmSeries =
            [
                1280,1345,1210,1165,1290,1460,1525,1390,1240,1190,1315,1495,1585,1440,1275,1140,
                1225,1380,1540,1628,1510,1350,1215,1295,1435,1605,1662,1545,1370,1180,1125,1265,
                1410,1560,1485,1310,1220,1340,1515,1648,1674,1520,1360,1245,1195,1305,1470,1592,
                1490,1335,1205,1285,1455,1618,1656,1495,1325,1260,1395,1555,1642,1672,1625,1668
            ];
            session.SeedHistory(rpmId, rpmSeries.Select((v, i) => new SensorHistoryPoint(i * 5, 18, 300 + i * 5, v)).ToList());
            session.SetHistoryInterval(rpmId, 5);

            var win = new SensorDetailWindow(session, rpmId);
            try
            {
                var rtb0 = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("01-sensor-telemetry-rpm-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb0, "SensorDetailWindow Tab 0 Gusty RPM Dark");

                // Hover tooltip verification (Dark theme): sample + Cursor (Y) both visible and opaque
                var canvas0 = (Canvas)win.FindName("WP_SENSDET_HIST_CANVAS");
                var tooltip0 = (Border)win.FindName("WP_SENSDET_TOOLTIP");
                var sample0 = (TextBlock)win.FindName("WP_SENSDET_TOOLTIP_SAMPLE");
                var cursor0 = (TextBlock)win.FindName("WP_SENSDET_TOOLTIP_CURSOR");
                Assert.NotNull(canvas0);
                Assert.NotNull(tooltip0);
                Assert.NotNull(sample0);
                Assert.NotNull(cursor0);

                double hoverX = canvas0.ActualWidth * 0.50;
                double hoverY1 = canvas0.ActualHeight * 0.25;
                double hoverY2 = canvas0.ActualHeight * 0.72;
                win.UpdateHistoryHoverAt(new Point(hoverX, hoverY1));
                Assert.Equal(Visibility.Visible, tooltip0.Visibility);
                Assert.StartsWith("Sample (", sample0.Text);
                Assert.Contains("RPM", sample0.Text);
                Assert.StartsWith("Cursor (Y):", cursor0.Text);
                Assert.Contains("RPM", cursor0.Text);
                var sampleBrushDark = Assert.IsType<SolidColorBrush>(sample0.Foreground);
                var cursorBrushDark = Assert.IsType<SolidColorBrush>(cursor0.Foreground);
                Assert.Equal(255, sampleBrushDark.Color.A);
                Assert.Equal(255, cursorBrushDark.Color.A);
                string sampleTextAtY1 = sample0.Text;
                string cursorTextAtY1 = cursor0.Text;

                WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("08-sensor-telemetry-tooltip-hover-dark.png"));

                win.UpdateHistoryHoverAt(new Point(hoverX, hoverY2));
                Assert.Equal(sampleTextAtY1, sample0.Text);
                Assert.NotEqual(cursorTextAtY1, cursor0.Text);
                Assert.StartsWith("Cursor (Y):", cursor0.Text);

                // Anti-jitter stability across 10 consecutive 1px horizontal steps
                double prevLeft = double.NaN;
                double firstTop = double.NaN;
                for (int step = 0; step < 10; step++)
                {
                    double x = hoverX + step;
                    win.UpdateHistoryHoverAt(new Point(x, hoverY1));
                    Assert.Equal(new Thickness(0), tooltip0.Margin);
                    double left = Canvas.GetLeft(tooltip0);
                    double top = Canvas.GetTop(tooltip0);
                    Assert.InRange(left, x + 10.0, x + 18.0);
                    if (step == 0)
                    {
                        firstTop = top;
                    }
                    else
                    {
                        Assert.InRange(Math.Abs((left - prevLeft) - 1.0), 0.0, 1.0);
                        Assert.InRange(Math.Abs(top - firstTop), 0.0, 1.0);
                    }
                    prevLeft = left;
                }

                win.SelectTab(1);
                var rtb1 = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("02-sensor-monitors-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb1, "SensorDetailWindow Tab 1 Monitors Dark");

                win.SelectTab(2);
                var rtb2 = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("03-sensor-alerts-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb2, "SensorDetailWindow Tab 2 Alerts Dark");
            }
            finally
            {
                win.Close();
            }

            // 2. COMMS_LOSS with null/NaN NO DATA gaps
            var commsSnap = baseSnap with
            {
                SystemHealth =
                [
                    new PlayerSystemHealthRecord("BES-101-IO-CELL", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 180, 3, "Lost")
                ]
            };
            var commsSession = new RichSensorFakeSession(commsSnap);
            var gapPts = new List<SensorHistoryPoint>();
            for (int i = 0; i < 64; i++)
            {
                float val = (i is >= 20 and <= 23 || i >= 46) ? float.NaN : 59.3f + ((i % 3) * 0.1f);
                gapPts.Add(new SensorHistoryPoint(i * 15, 18, i * 15, val));
            }
            commsSession.SeedHistory("BES-101-COOL-FLW", gapPts);
            var commsWin = new SensorDetailWindow(commsSession, "BES-101-COOL-FLW");
            try
            {
                var rtbC = WpfVisualCaptureHelper.ShowAndCaptureWindow(commsWin, Out("04-sensor-comms-loss-gaps-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbC, "SensorDetailWindow COMMS_LOSS NO DATA Gaps");

                // Hover inside trailing NO DATA gap: Sample shows UNKN (No Data), Cursor (Y) still shows numeric value
                var canvasC = (Canvas)commsWin.FindName("WP_SENSDET_HIST_CANVAS");
                var sampleC = (TextBlock)commsWin.FindName("WP_SENSDET_TOOLTIP_SAMPLE");
                var cursorC = (TextBlock)commsWin.FindName("WP_SENSDET_TOOLTIP_CURSOR");
                commsWin.UpdateHistoryHoverAt(new Point(canvasC.ActualWidth * 0.78, canvasC.ActualHeight * 0.40));
                Assert.Contains("UNKN (No Data)", sampleC.Text);
                Assert.StartsWith("Cursor (Y):", cursorC.Text);
                Assert.DoesNotContain("UNKN", cursorC.Text);
            }
            finally
            {
                commsWin.Close();
            }

            // 3. Parent Asset LOTO state (valid 0.0% flow polling)
            var lotoAssets = (baseSnap.PlantBessGrid.ElectricalAssets ?? DispatchPricingPolicy.CreateDefaultElectricalAssets())
                .Select(a => a.AssetId == "BES-001" ? a with { BreakerClosed = false, LotoLocked = true } : a)
                .ToList();
            var lotoRacks = baseRacks.Select(r => r with { CoolantFlowPct = 0.0 }).ToList();
            var lotoSnap = baseSnap with
            {
                PlantBessGrid = baseSnap.PlantBessGrid with
                {
                    BessThermalLoopState = BessThermalLoopState.OFF,
                    ElectricalAssets = lotoAssets,
                    BessSubstationTelemetry = baseSnap.PlantBessGrid.SafeSubstationTelemetry with { BessRacks = lotoRacks }
                }
            };
            var lotoSession = new RichSensorFakeSession(lotoSnap);
            lotoSession.SeedHistory("BES-101-COOL-FLW", Enumerable.Range(0, 64)
                .Select(i => new SensorHistoryPoint(i * 15, 18, i * 15, i < 32 ? 59.4f : (i == 32 ? 24.5f : 0.0f)))
                .ToList());
            var lotoWin = new SensorDetailWindow(lotoSession, "BES-101-COOL-FLW");
            try
            {
                var rtbL = WpfVisualCaptureHelper.ShowAndCaptureWindow(lotoWin, Out("05-sensor-parent-loto-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbL, "SensorDetailWindow Parent Asset LOTO");
            }
            finally
            {
                lotoWin.Close();
            }

            // 4. CopyUserRulePreviewDialog (fleet-scale scrollable list)
            var targets = Enumerable.Range(2, 23)
                .Select(i => ($"TUR-{i:000}-GEN-RPM", "Generator Shaft Speed Tachometer", i is 5 or 12 or 19))
                .ToList();
            var copyDlg = new CopyUserRulePreviewDialog("USR-1 (INFO when >= 1600 RPM) from TUR-001-GEN-RPM", targets);
            try
            {
                var rtbP = WpfVisualCaptureHelper.ShowAndCaptureWindow(copyDlg, Out("06-copy-rule-preview-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbP, "CopyUserRulePreviewDialog Dark");
            }
            finally
            {
                copyDlg.Close();
            }

            // 5. Light theme sanity capture
            ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight);
            var lightWin = new SensorDetailWindow(session, rpmId);
            try
            {
                WpfVisualCaptureHelper.ShowAndCaptureWindow(lightWin, Out("07-sensor-telemetry-rpm-light.png"));

                // Hover tooltip verification (Light theme)
                var canvasL = (Canvas)lightWin.FindName("WP_SENSDET_HIST_CANVAS");
                var tooltipL = (Border)lightWin.FindName("WP_SENSDET_TOOLTIP");
                var sampleL = (TextBlock)lightWin.FindName("WP_SENSDET_TOOLTIP_SAMPLE");
                var cursorL = (TextBlock)lightWin.FindName("WP_SENSDET_TOOLTIP_CURSOR");
                lightWin.UpdateHistoryHoverAt(new Point(canvasL.ActualWidth * 0.50, canvasL.ActualHeight * 0.25));
                Assert.Equal(Visibility.Visible, tooltipL.Visibility);
                Assert.StartsWith("Cursor (Y):", cursorL.Text);
                Assert.Contains("RPM", cursorL.Text);
                var sampleBrushLight = Assert.IsType<SolidColorBrush>(sampleL.Foreground);
                var cursorBrushLight = Assert.IsType<SolidColorBrush>(cursorL.Foreground);
                Assert.Equal(255, sampleBrushLight.Color.A);
                Assert.Equal(255, cursorBrushLight.Color.A);
                WpfVisualCaptureHelper.CaptureRenderedWindow(lightWin, Out("09-sensor-telemetry-tooltip-hover-light.png"));

                lightWin.SelectTab(1);
                WpfVisualCaptureHelper.CaptureRenderedWindow(lightWin, Out("12-sensor-monitors-light.png"));
            }
            finally
            {
                lightWin.Close();
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark);
            }

            // 6. Zero-point (empty ring buffer) chart & hover state
            var emptySession = new RichSensorFakeSession(baseSnap);
            emptySession.SeedHistory(rpmId, Array.Empty<SensorHistoryPoint>());
            var emptyWin = new SensorDetailWindow(emptySession, rpmId);
            try
            {
                WpfVisualCaptureHelper.ShowAndCaptureWindow(emptyWin);
                var canvasE = (Canvas)emptyWin.FindName("WP_SENSDET_HIST_CANVAS");
                var tooltipE = (Border)emptyWin.FindName("WP_SENSDET_TOOLTIP");
                var sampleE = (TextBlock)emptyWin.FindName("WP_SENSDET_TOOLTIP_SAMPLE");
                var cursorE = (TextBlock)emptyWin.FindName("WP_SENSDET_TOOLTIP_CURSOR");
                emptyWin.UpdateHistoryHoverAt(new Point(canvasE.ActualWidth * 0.45, canvasE.ActualHeight * 0.35));
                Assert.Equal(Visibility.Visible, tooltipE.Visibility);
                Assert.Equal("Sample: No samples recorded", sampleE.Text);
                Assert.StartsWith("Cursor (Y):", cursorE.Text);
                Assert.Contains("RPM", cursorE.Text);
                var rtbE = WpfVisualCaptureHelper.CaptureRenderedWindow(emptyWin, Out("10-sensor-zero-points-hover-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbE, "SensorDetailWindow Zero Points Hover Dark");
            }
            finally
            {
                emptyWin.Close();
            }

            // 7. One-point chart & hover state (far from Now vs near Now)
            var onePtSession = new RichSensorFakeSession(baseSnap);
            onePtSession.SeedHistory(rpmId, [new SensorHistoryPoint(200, 18, 685, 1490f)]);
            var onePtWin = new SensorDetailWindow(onePtSession, rpmId);
            try
            {
                WpfVisualCaptureHelper.ShowAndCaptureWindow(onePtWin);
                var canvasO = (Canvas)onePtWin.FindName("WP_SENSDET_HIST_CANVAS");
                var tooltipO = (Border)onePtWin.FindName("WP_SENSDET_TOOLTIP");
                var sampleO = (TextBlock)onePtWin.FindName("WP_SENSDET_TOOLTIP_SAMPLE");
                var cursorO = (TextBlock)onePtWin.FindName("WP_SENSDET_TOOLTIP_CURSOR");

                onePtWin.UpdateHistoryHoverAt(new Point(canvasO.ActualWidth * 0.40, canvasO.ActualHeight * 0.35));
                Assert.Equal(Visibility.Visible, tooltipO.Visibility);
                Assert.Equal("Sample: -- (1/64 at Now)", sampleO.Text);
                Assert.StartsWith("Cursor (Y):", cursorO.Text);
                Assert.Contains("RPM", cursorO.Text);

                onePtWin.UpdateHistoryHoverAt(new Point(canvasO.ActualWidth - 98.0, canvasO.ActualHeight * 0.35));
                Assert.Equal(Visibility.Visible, tooltipO.Visibility);
                Assert.Equal("Sample (Now): 1490 RPM", sampleO.Text);
                Assert.StartsWith("Cursor (Y):", cursorO.Text);
                Assert.Contains("RPM", cursorO.Text);

                var rtbO = WpfVisualCaptureHelper.CaptureRenderedWindow(onePtWin, Out("11-sensor-one-point-hover-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbO, "SensorDetailWindow One Point Hover Dark");
            }
            finally
            {
                onePtWin.Close();
            }

            // 8. Discrete & analog multi-alert sensor Monitors & Thresholds tab (Dark & Light themes)
            var discreteWin = new SensorDetailWindow(session, "FNC-001-PIDS");
            try
            {
                WpfVisualCaptureHelper.ShowAndCaptureWindow(discreteWin);
                discreteWin.SelectTab(1);
                var rtbD = WpfVisualCaptureHelper.CaptureRenderedWindow(discreteWin, Out("13-sensor-monitors-discrete-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbD, "SensorDetailWindow Discrete Monitors Dark");
            }
            finally
            {
                discreteWin.Close();
            }

            var analogDarkWin = new SensorDetailWindow(session, $"{baseSnap.TurbineFleet.Turbines[0].TurbineId}-CMS-VIB");
            try
            {
                WpfVisualCaptureHelper.ShowAndCaptureWindow(analogDarkWin);
                analogDarkWin.SelectTab(1);
                var rtbAd = WpfVisualCaptureHelper.CaptureRenderedWindow(analogDarkWin, Out("14-sensor-monitors-analog-dark.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbAd, "SensorDetailWindow Analog Monitors Dark");
            }
            finally
            {
                analogDarkWin.Close();
            }

            ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight);
            var analogLightWin = new SensorDetailWindow(session, "SUB-001-POI-KV");
            try
            {
                WpfVisualCaptureHelper.ShowAndCaptureWindow(analogLightWin);
                analogLightWin.SelectTab(1);
                WpfVisualCaptureHelper.CaptureRenderedWindow(analogLightWin, Out("15-sensor-monitors-analog-light.png"));
            }
            finally
            {
                analogLightWin.Close();
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark);
            }
        });
    }
}
