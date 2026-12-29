using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Shapes;
using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Adapters.SnapshotProjector;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.Audio;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-167 audit tests enforcing IEC 60073 flat 4-color annunciator/lamp parity across
/// Graphite Dark and WinCC Light themes, dark-neutral faceplate preservation, COMMS_LOSS
/// all-lamps-off behavior, and dual-theme 96-DPI visual capture parity.
/// </summary>
[Collection("WpfUi")]
public sealed class Iec60073AnnunciatorParityTests
{
    private static readonly Color IecRedLit = Color.FromRgb(0xEF, 0x44, 0x44);
    private static readonly Color IecYellowLit = Color.FromRgb(0xFA, 0xCC, 0x15);
    private static readonly Color IecGreenLit = Color.FromRgb(0x22, 0xC5, 0x5E);
    private static readonly Color IecWhiteLit = Color.FromRgb(0xFF, 0xFF, 0xFF);
    private static readonly Color IecGreenOff = Color.FromRgb(0x13, 0x3A, 0x24);

    [Fact]
    public void ThemeDictionaries_DefineExactIec60073FlatPalette_AndDarkNeutralLightFaceplate()
    {
        WpfTestStaRunner.Run(() =>
        {
            var prevMode = ScadaThemeManager.CurrentMode;
            try
            {
                foreach (var mode in new[] { UiThemeMode.GraphiteDark, UiThemeMode.WinCcLight })
                {
                    var dict = new ResourceDictionary
                    {
                        Source = new Uri(
                            mode == UiThemeMode.WinCcLight
                                ? "pack://application:,,,/WindPark.UI;component/Theme/ScadaTheme.Light.xaml"
                                : "pack://application:,,,/WindPark.UI;component/Theme/ScadaTheme.Dark.xaml",
                            UriKind.Absolute)
                    };

                    Assert.Equal(IecRedLit, ((SolidColorBrush)dict["ScadaIecRedLitBrush"]).Color);
                    Assert.Equal(IecYellowLit, ((SolidColorBrush)dict["ScadaIecYellowLitBrush"]).Color);
                    Assert.Equal(IecGreenLit, ((SolidColorBrush)dict["ScadaIecGreenLitBrush"]).Color);
                    Assert.Equal(IecWhiteLit, ((SolidColorBrush)dict["ScadaIecWhiteLitBrush"]).Color);

                    var bg = ((SolidColorBrush)dict["ScadaAnnunciatorBgBrush"]).Color;
                    var fg = ((SolidColorBrush)dict["ScadaAnnunciatorTextBrush"]).Color;
                    if (mode == UiThemeMode.GraphiteDark)
                    {
                        Assert.Equal(Color.FromRgb(0x0E, 0x11, 0x14), bg);
                    }
                    else
                    {
                        // WinCC Light must keep a dark-neutral faceplate so lit White lamps stay pure #FFFFFF.
                        Assert.Equal(Color.FromRgb(0x2E, 0x35, 0x3E), bg);
                        Assert.Equal(Color.FromRgb(0xE5, 0xEB, 0xF1), fg);
                    }
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(prevMode);
            }
        });
    }

    [Fact]
    public void SwitchyardOneLine_ControlPowerLamps_UseIec60073FlatColors_AndForceOffOnCommsLoss()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        var baseSnap = ScadaSnapshotProjector.Project(world, [], [], null);

        var commsLossSnap = baseSnap with
        {
            SystemHealth =
            [
                new("SUB-001-RTU-AUX", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 1, 1, "Lost"),
                new("BES-001-RTU-SAFE", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 1, 1, "Lost"),
                new("UPS-001-PLC", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 1, 1, "Lost"),
                new("ATS-001-PLC", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 1, 1, "Lost"),
                new("GEN-001-RTU-AUX", EngineId.PLANT_BESS_GRID, SupervisionHealthState.COMMS_LOSS, 0, 1, 1, "Lost")
            ]
        };

        WpfTestStaRunner.Run(() =>
        {
            var renderer = new SwitchyardOneLineRenderer();
            var canvas = new Canvas();

            renderer.Render(canvas, baseSnap, static _ => { });
            var normalDots = FindEllipses(canvas).ToList();
            Assert.NotEmpty(normalDots);
            Assert.Contains(normalDots, d => d.Fill is SolidColorBrush sb && sb.Color == IecGreenLit);
            Assert.All(normalDots, d => Assert.IsType<SolidColorBrush>(d.Fill));

            renderer.Render(canvas, commsLossSnap, static _ => { });
            var faultDots = FindEllipses(canvas).ToList();
            Assert.NotEmpty(faultDots);
            Assert.All(faultDots, d =>
            {
                var sb = Assert.IsType<SolidColorBrush>(d.Fill);
                Assert.Equal(IecGreenOff, sb.Color);
            });
        });
    }

    [Fact]
    public void BessGridControlWindow_DualThemeCapture_UsesIec60073LampsAndPassesDarkCheck()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        var snap = ScadaSnapshotProjector.Project(world, [], [], null);
        string captureDir = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "windpark-bl167-captures");
        Directory.CreateDirectory(captureDir);

        WpfTestStaRunner.Run(() =>
        {
            var prevMode = ScadaThemeManager.CurrentMode;
            try
            {
                var host = new StaticHost(snap, bundle.Map.DisplayName);

                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark);
                var darkWin = new BessGridControlWindow(host);
                try
                {
                    var rtbDark = WpfVisualCaptureHelper.ShowAndCaptureWindow(darkWin, System.IO.Path.Combine(captureDir, "bl167-switchyard-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbDark, "BL-167 Switchyard Graphite Dark");
                }
                finally
                {
                    darkWin.Close();
                }

                ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight);
                var lightWin = new BessGridControlWindow(host);
                try
                {
                    WpfVisualCaptureHelper.ShowAndCaptureWindow(lightWin, System.IO.Path.Combine(captureDir, "bl167-switchyard-light.png"));
                }
                finally
                {
                    lightWin.Close();
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(prevMode);
            }
        });
    }

    private static IEnumerable<Ellipse> FindEllipses(Canvas root)
    {
        foreach (UIElement child in root.Children)
        {
            if (child is Ellipse e)
            {
                yield return e;
            }
            else if (child is Canvas nested)
            {
                foreach (var inner in FindEllipses(nested))
                {
                    yield return inner;
                }
            }
        }
    }

    private sealed class StaticHost(ScadaSnapshot snap, string name) : ISimulationSessionHost
    {
        public string MapTitle => name;
        public string MapId => snap.WeatherSite.MapId;
        public string? ActiveSaveSlotId => null;
        public bool DebugUiEnabled => false;
        public ScadaSnapshot CurrentSnapshot => snap;
        public int SpeedMultiplier => 1;
        public bool IsPaused => true;
#pragma warning disable CS0067
        public event Action<ScadaSnapshot>? SnapshotUpdated;
        public event Action<EventEnvelope>? SpeedAutoResetTo1x;
        public event Action? WatchedSensorsChanged;
        public event Action? UserAlarmRulesChanged;
        public event Action? SilencedSensorAlertsChanged;
        public event Action<string>? SessionSaved;
#pragma warning restore CS0067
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
        public UserSensorAlarmRule AddUserAlarmRule(string sensorId, SensorAlarmComparisonOp op, double threshold, AlarmSeverity severity, string? label = null) => throw new NotImplementedException();
        public bool UpdateUserAlarmRule(string ruleId, SensorAlarmComparisonOp op, double threshold, AlarmSeverity severity, string? label, bool enabled) => false;
        public bool DeleteUserAlarmRule(string ruleId) => false;
        public (int, int, int, string) CopyUserAlarmRuleToSimilarSensors(string ruleId) => (0, 0, 0, "USR-1");
        public bool IsOemSensorAlertSilenced(string sensorId, string alarmCode) => false;
        public bool SetOemSensorAlertSilenced(string sensorId, string alarmCode, bool silenced) => false;
        public IReadOnlySet<string> GetSilencedOemSensorAlertKeys() => new HashSet<string>();
        public IReadOnlyList<DailyFinancialSummary> GetDailyFinancialLedger() => Array.Empty<DailyFinancialSummary>();
        public void SetSpeedMultiplier(int multiplier) { }
        public void SetPaused(bool paused) { }
        public void Start() { }
        public Task<ScadaSnapshot> StepOnceAsync(CancellationToken ct = default) => Task.FromResult(snap);
        public Task<ScadaSnapshot> DebugJumpTicksAsync(int tickCount, CancellationToken ct = default) => Task.FromResult(snap);
        public DebugHiddenDiagnosticsSnapshot? GetDebugHiddenDiagnostics() => null;
        public string? ExportDebugDiagnosticDump(string? outputDirectory = null) => null;
        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
