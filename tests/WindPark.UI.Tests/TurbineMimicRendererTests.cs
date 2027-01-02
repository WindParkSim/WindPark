using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Presets;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Rendering;
using WindPark.UI.Theme;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Wave 4 Step 8 (BL-138 / 3B): Verifies TurbineModelVisualCatalog (14 models across 9 hull families),
/// dirty-check rebuild caching, clickable callout card drill-down, conditional YAW BACKUP BATT
/// rendering on the Switching one-line, and captures real 96-DPI WPF PNGs across both themes.
/// </summary>
[Collection("WpfUi")]
public sealed class TurbineMimicRendererTests
{
    private static readonly string[] AllSevenRetrofits =
    [
        "SERRATED_BLADES",
        "PROBLADE_LEP",
        "ULTRASONIC_BAT",
        "HIGH_TEMP_COOLING",
        "RADAR_AVIATION_STROBE",
        "YAW_BACKUP_BATTERY",
        "OIL_DEBRIS_CMS"
    ];

    private static (ScadaSnapshot Snap, IReadOnlyDictionary<string, TurbineModelPreset> Models) LoadSampleWorld()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
        var orch = new SimulationOrchestrator(138032UL, 1, world, [], enforceWallClockWatchdog: false);
        var session = new WindPark.Adapters.Session.SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: false);
        try
        {
            var snap = session.CurrentSnapshot;
            return (snap, bundle.TurbineModels);
        }
        finally
        {
            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static TurbineMimicModel BuildModel(
        ScadaSnapshot baseSnap,
        TurbineModelPreset preset,
        string turbineId = "TUR-001",
        string feederId = "FEEDER F-02",
        bool fire = false,
        bool gbxTrip = false,
        bool loto = false,
        bool yawSlew = false,
        IReadOnlyList<string>? retrofits = null)
    {
        var baseUnit = baseSnap.TurbineFleet.Turbines[0];
        bool isOffshore = string.Equals(preset.SiteAccessMode, "OFFSHORE", StringComparison.OrdinalIgnoreCase);
        var lockouts = TurbineLockoutReason.None;
        if (fire) lockouts |= TurbineLockoutReason.NacelleFire | TurbineLockoutReason.EmergencyStop;
        if (gbxTrip) lockouts |= TurbineLockoutReason.CatastrophicFailure;
        if (loto) lockouts |= TurbineLockoutReason.Loto;

        bool online = !fire && !gbxTrip && !loto;
        double activeMw = online ? preset.RatedPowerMw * 0.81 : 0.0;
        var tel = baseUnit.SafeTelemetry with
        {
            RotorRpm = online ? (preset.RotorDiameterM > 180 ? 8.2 : (preset.RotorDiameterM > 140 ? 11.4 : (preset.RotorDiameterM > 100 ? 14.8 : 22.4))) : 0.0,
            PitchAngleDeg = online ? 2.1 : 88.0,
            GearboxOilTempC = gbxTrip ? 104.0 : (online ? 62.0 : 34.0),
            StatorWindingTempC = fire ? 148.0 : (online ? 74.0 : 32.0),
            HoldingBrakeEngaged = !online,
            YawErrorDeg = yawSlew ? 14.0 : 0.8,
            TransformerTempC = online ? 51.0 : 29.0
        };

        var unit = baseUnit with
        {
            TurbineId = turbineId,
            ModelId = preset.ModelId,
            Archetype = preset.Archetype,
            FeederId = isOffshore ? "ARRAY A-01" : feederId,
            RatedPowerMw = preset.RatedPowerMw,
            RotorDiameterM = preset.RotorDiameterM,
            OperationalState = loto
                ? TurbineOperationalState.LOTO_MAINTENANCE
                : (fire || gbxTrip ? TurbineOperationalState.FAULT_TRIP : TurbineOperationalState.NOMINAL),
            ActivePowerMw = activeMw,
            BreakerClosed = online,
            LockoutReasons = lockouts,
            InstalledRetrofits = retrofits ?? Array.Empty<string>(),
            YawBackupBatterySocPct = 100.0,
            Telemetry = tel
        };

        return TurbineMimicModel.FromSnapshot(unit, preset, baseSnap);
    }

    private static IEnumerable<string> CollectText(Canvas canvas)
    {
        foreach (UIElement child in canvas.Children)
        {
            if (child is TextBlock tb && !string.IsNullOrEmpty(tb.Text))
            {
                yield return tb.Text;
            }
            else if (child is Canvas sub)
            {
                foreach (var t in CollectText(sub))
                {
                    yield return t;
                }
            }
        }
    }

    [Fact]
    public void Catalog_MapsAllFourteenDataPresetsAcrossNineHullFamilies()
    {
        var (_, models) = LoadSampleWorld();
        Assert.Equal(14, models.Count);
        var covered = new HashSet<TurbineHullFamily>();
        foreach (var preset in models.Values)
        {
            Assert.True(
                TurbineModelVisualCatalog.TryGet(preset.ModelId, out var spec),
                $"Missing visual catalog entry for turbine model '{preset.ModelId}'.");
            covered.Add(spec.HullFamily);
        }
        Assert.Equal(9, covered.Count);
    }

    [Fact]
    public void Renderer_DirtyCheckCache_SkipsRebuildWhenUnchangedAndRebuildsOnDelta()
    {
        WpfTestStaRunner.Run(() =>
        {
            var prevTheme = ScadaThemeManager.CurrentMode;
            try
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark);
                var (snap, models) = LoadSampleWorld();
                var preset = models["geared-dfig-3mw"];
                var m1 = BuildModel(snap, preset);
                var mChanged = m1 with { ActivePowerText = "1.50 MW" };
                var mRetrofit = m1 with { HasHighTempCooling = true };

                var mimic = new TurbineMimicRenderer();
                var canvas = new Canvas();

                Assert.True(mimic.TryRender(canvas, m1, showCalloutCards: true));
                Assert.False(mimic.TryRender(canvas, m1, showCalloutCards: true));
                Assert.True(mimic.TryRender(canvas, mChanged, showCalloutCards: true));
                Assert.False(mimic.TryRender(canvas, mChanged, showCalloutCards: true));
                Assert.True(mimic.TryRender(canvas, mRetrofit, showCalloutCards: true));
                Assert.True(mimic.TryRender(canvas, mRetrofit, showCalloutCards: false));

                ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight);
                Assert.True(mimic.TryRender(canvas, mRetrofit, showCalloutCards: false));
                Assert.False(mimic.TryRender(canvas, mRetrofit, showCalloutCards: false));

                var sw = new TurbineSwitchingRenderer();
                var swCanvas = new Canvas();
                Assert.True(sw.TryRender(swCanvas, m1));
                Assert.False(sw.TryRender(swCanvas, m1));
                Assert.True(sw.TryRender(swCanvas, m1 with { BreakerClosed = false, GridConnected = false }));
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(prevTheme);
            }
        });
    }

    [Fact]
    public void Renderer_ClickableCalloutCards_RouteToExpectedSubsystemTabs()
    {
        WpfTestStaRunner.Run(() =>
        {
            var (snap, models) = LoadSampleWorld();
            var m = BuildModel(snap, models["cold-climate-dfig-3p6mw"]);
            var clicked = new List<string>();
            var canvas = new Canvas();
            var mimic = new TurbineMimicRenderer();

            Assert.True(mimic.TryRender(canvas, m, showCalloutCards: true, onDrillDownTab: tab => clicked.Add(tab)));

            var cardTargets = new HashSet<string>(StringComparer.Ordinal);
            foreach (UIElement el in canvas.Children)
            {
                if (el is Canvas card && card.Tag is string target)
                {
                    cardTargets.Add(target);
                    card.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    {
                        RoutedEvent = UIElement.MouseLeftButtonUpEvent
                    });
                }
            }

            Assert.Contains("Dynamics", cardTargets);
            Assert.Contains("Position", cardTargets);
            Assert.Contains("ECS", cardTargets);
            Assert.DoesNotContain("Cooling & Thermal", cardTargets);
            Assert.DoesNotContain("Drivetrain & Bearings", cardTargets);
            Assert.Contains("Switching", cardTargets);
            Assert.Equal(9, clicked.Count);
        });
    }

    [Fact]
    public void SwitchingRenderer_ConditionallyShowsYawBackupBatteryBranch()
    {
        WpfTestStaRunner.Run(() =>
        {
            var (snap, models) = LoadSampleWorld();
            var sw = new TurbineSwitchingRenderer();
            var canvas = new Canvas();

            // DFIG onshore without battery
            var dfigNoBatt = BuildModel(snap, models["legacy-geared-1p5mw"]);
            sw.TryRender(canvas, dfigNoBatt);
            var t1 = CollectText(canvas).ToList();
            Assert.Contains("480V INTERNAL AUX BUS", t1);
            Assert.DoesNotContain("YAW BACKUP BATT", t1);
            Assert.Contains("34.5 kV", t1);

            // Geared FC with battery retrofit
            var fcWithBatt = BuildModel(snap, models["desert-high-temp-4mw"], retrofits: ["YAW_BACKUP_BATTERY"]);
            sw.TryRender(canvas, fcWithBatt);
            var t2 = CollectText(canvas).ToList();
            Assert.Contains("FULL-SCALE CONV (100%)", t2);
            Assert.Contains("YAW BACKUP BATT", t2);

            // Offshore direct-drive with factory battery
            var ddOffshore = BuildModel(snap, models["offshore-mega-15mw"]);
            sw.TryRender(canvas, ddOffshore);
            var t3 = CollectText(canvas).ToList();
            Assert.Contains("CONV-A (50%)", t3);
            Assert.Contains("CONV-B (50%)", t3);
            Assert.Contains("66 kV GIS", t3);
            Assert.Contains("YAW BACKUP BATT", t3);
        });
    }

    [Fact]
    public void VisualCapture_AllNineHullFamilies_BothThemes_RetrofitsAndSwitching()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, name);

        WpfTestStaRunner.Run(() =>
        {
            var prevTheme = ScadaThemeManager.CurrentMode;
            try
            {
                var (snap, models) = LoadSampleWorld();
                var mimic = new TurbineMimicRenderer();
                var sw = new TurbineSwitchingRenderer();

                var darkHulls = new (string ModelId, string FileName)[]
                {
                    ("cold-climate-dfig-3p6mw", "01-vestas4mw-v136-dark.png"),
                    ("direct-drive-6mw", "02-ge-cypress-dark.png"),
                    ("offshore-mega-15mw", "03-ge-haliadex-dark.png"),
                    ("legacy-geared-1p5mw", "04-ge-geared-1p5-dark.png"),
                    ("offshore-starter-6mw", "05-sg-offshore-dd-dark.png"),
                    ("desert-high-temp-4mw", "06-sg-onshore-4x-dark.png"),
                    ("mega-onshore-7p5mw", "07-vestas-enventus-dark.png"),
                    ("compact-starter-0p85mw", "08-vestas-v52-dark.png"),
                    ("offshore-direct-drive-10mw", "09-vestas-v164-dark.png")
                };

                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark);
                foreach (var (modelId, file) in darkHulls)
                {
                    var canvas = new Canvas();
                    mimic.TryRender(canvas, BuildModel(snap, models[modelId]), showCalloutCards: true, forceRebuild: true);
                    var win = WrapCanvas(canvas, isLight: false);
                    try
                    {
                        var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out(file));
                        WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, file);
                    }
                    finally { win.Close(); }
                }

                // Switching DFIG onshore (dark)
                {
                    var canvas = new Canvas();
                    sw.TryRender(canvas, BuildModel(snap, models["cold-climate-dfig-3p6mw"]), forceRebuild: true);
                    var win = WrapCanvas(canvas, isLight: false);
                    try
                    {
                        var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("12-switching-dfig-onshore-dark.png"));
                        WpfVisualCaptureHelper.AssertDarkScadaSurface(rtb, "12-switching-dfig-onshore-dark.png");
                    }
                    finally { win.Close(); }
                }

                // WinCC Light + Fault / Fire + All Retrofits + Offshore Switching
                ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight);
                {
                    var canvas = new Canvas();
                    mimic.TryRender(canvas, BuildModel(snap, models["offshore-mega-15mw"], fire: true, retrofits: AllSevenRetrofits), showCalloutCards: true, forceRebuild: true);
                    var win = WrapCanvas(canvas, isLight: true);
                    try
                    {
                        var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("10-haliadex-fire-retrofits-light.png"));
                        WpfVisualCaptureHelper.AssertLightScadaSurface(rtb, "10-haliadex-fire-retrofits-light.png");
                    }
                    finally { win.Close(); }
                }
                {
                    var canvas = new Canvas();
                    mimic.TryRender(canvas, BuildModel(snap, models["desert-high-temp-4mw"], gbxTrip: true, retrofits: AllSevenRetrofits), showCalloutCards: true, forceRebuild: true);
                    var win = WrapCanvas(canvas, isLight: true);
                    try
                    {
                        var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("11-sg4x-trip-retrofits-light.png"));
                        WpfVisualCaptureHelper.AssertLightScadaSurface(rtb, "11-sg4x-trip-retrofits-light.png");
                    }
                    finally { win.Close(); }
                }
                {
                    var canvas = new Canvas();
                    sw.TryRender(canvas, BuildModel(snap, models["offshore-mega-15mw"], retrofits: ["YAW_BACKUP_BATTERY"]), forceRebuild: true);
                    var win = WrapCanvas(canvas, isLight: true);
                    try
                    {
                        var rtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("13-switching-dd-offshore-batt-light.png"));
                        WpfVisualCaptureHelper.AssertLightScadaSurface(rtb, "13-switching-dd-offshore-batt-light.png");
                    }
                    finally { win.Close(); }
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(prevTheme);
            }
        });
    }

    [Fact]
    public void LiveTurbineDetailWindow_MountsMimicAndSwitching_RoutesClicksAndTogglesCallouts()
    {
        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = WindPark.UI.Helpers.DialogSizeMemory.IsSuspended;
            WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = true;
            string dataDir = MapPresetLoader.LocateDataDirectory();
            var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
            var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
            var orch = new SimulationOrchestrator(138035UL, 1, world, [], enforceWallClockWatchdog: false);
            var session = new WindPark.Adapters.Session.SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: false);
            try
            {
                string turId = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
                var win = new TurbineDetailWindow(session, turId);
                try
                {
                    var vm = Assert.IsType<WindPark.UI.ViewModels.TurbineDetailViewModel>(win.DataContext);
                    Assert.Null(win.FindName("WP_TDET_MIMIC_PLACEHOLDER"));

                    var mimicCanvas = Assert.IsType<Canvas>(win.FindName("WP_TDET_MIMIC_CANVAS"));
                    var swCanvas = Assert.IsType<Canvas>(win.FindName("WP_TDET_SWITCHING_CANVAS"));
                    Assert.NotEmpty(mimicCanvas.Children);
                    Assert.NotEmpty(swCanvas.Children);

                    // Toggle Callout Cards off -> child count decreases cleanly
                    int withCardsCount = mimicCanvas.Children.Count;
                    var chk = Assert.IsType<CheckBox>(win.FindName("WP_TDET_MIMIC_CALLOUTS_CHK"));
                    chk.IsChecked = false;
                    int withoutCardsCount = mimicCanvas.Children.Count;
                    Assert.True(withoutCardsCount < withCardsCount);
                    chk.IsChecked = true;
                    Assert.Equal(withCardsCount, mimicCanvas.Children.Count);

                    // Click Switching callout card -> navigates to Switching tab (index 1)
                    var swCard = mimicCanvas.Children.OfType<Canvas>().First(c => Equals(c.Tag, "Switching"));
                    swCard.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    {
                        RoutedEvent = UIElement.MouseLeftButtonUpEvent
                    });
                    Assert.Equal(WindPark.UI.ViewModels.TurbineDetailViewModel.SwitchingTabIndex, vm.SelectedTabIndex);

                    // Click Position callout card -> navigates to Position tab (index 3)
                    var posCard = mimicCanvas.Children.OfType<Canvas>().First(c => Equals(c.Tag, "Position"));
                    posCard.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
                    {
                        RoutedEvent = UIElement.MouseLeftButtonUpEvent
                    });
                    Assert.Equal(WindPark.UI.ViewModels.TurbineDetailViewModel.PositionTabIndex, vm.SelectedTabIndex);
                }
                finally { win.Close(); }
            }
            finally
            {
                WindPark.UI.Helpers.DialogSizeMemory.IsSuspended = prevSuspended;
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void TurbineMimicModel_TripAndWarningThresholds_AlignWithCanonicalSensorsAndAlarms()
    {
        var (snap, models) = LoadSampleWorld();
        var preset = models["desert-high-temp-4mw"];
        var baseUnit = snap.TurbineFleet.Turbines[0];

        TurbineMimicModel BuildWith(
            TurbineComponentTelemetry? tel = null,
            bool catastrophic = false,
            IReadOnlyList<EventEnvelope>? alarms = null)
        {
            var unit = baseUnit with
            {
                ModelId = preset.ModelId,
                Archetype = preset.Archetype,
                CatastrophicFailure = catastrophic,
                Telemetry = tel ?? (baseUnit.SafeTelemetry with { GearboxOilTempC = 62.0, ConverterTempC = 62.0, YawBrakePadDepthMm = 12.0 })
            };
            var s = alarms is null ? snap : snap with { ActiveAlerts = alarms };
            return TurbineMimicModel.FromSnapshot(unit, preset, s);
        }

        // Gearbox oil temp 95.0 C alone (no trip or critical gearbox alarm) must not show phantom TRIP.
        var gbxWarm = BuildWith(baseUnit.SafeTelemetry with { GearboxOilTempC = 95.0 });
        Assert.False(gbxWarm.GearboxTrip);
        Assert.True(BuildWith(catastrophic: true).GearboxTrip);
        var gbxAlarm = TestEventFactory.Create("ev-gbx", 1, EngineId.TURBINE_SUBSYSTEMS, baseUnit.TurbineId, "TURBINE_CATASTROPHIC_FAILURE", AlarmSeverity.EMERGENCY, EventVisibility.PLAYER_SCADA, "GEAR-501", "Gearbox failure");
        Assert.True(BuildWith(alarms: [gbxAlarm]).GearboxTrip);

        // Converter trip aligns with CONV-401 (>= 96.0 C), not 92.0 C.
        Assert.False(BuildWith(baseUnit.SafeTelemetry with { ConverterTempC = 92.0 }).ConverterTrip);
        Assert.False(BuildWith(baseUnit.SafeTelemetry with { ConverterTempC = 95.9 }).ConverterTrip);
        Assert.True(BuildWith(baseUnit.SafeTelemetry with { ConverterTempC = 96.0 }).ConverterTrip);
        var convAlarm = TestEventFactory.Create("ev-conv", 1, EngineId.TURBINE_SUBSYSTEMS, baseUnit.TurbineId, "TURBINE_CONVERTER_OVERTEMP_TRIP", AlarmSeverity.CRITICAL, EventVisibility.PLAYER_SCADA, "CONV-401", "Converter overtemp");
        Assert.True(BuildWith(baseUnit.SafeTelemetry with { ConverterTempC = 70.0 }, alarms: [convAlarm]).ConverterTrip);

        // Yaw brake caliper warning aligns with YawBrakePadWarningDepthMm (4.5 mm), not 2.5 mm.
        Assert.NotEqual(MimicYawCaliperState.Warning, BuildWith(baseUnit.SafeTelemetry with { YawBrakePadDepthMm = 4.6 }).YawCaliperState);
        Assert.Equal(MimicYawCaliperState.Warning, BuildWith(baseUnit.SafeTelemetry with { YawBrakePadDepthMm = 4.5 }).YawCaliperState);
    }

    private static Window WrapCanvas(Canvas canvas, bool isLight) => new()
    {
        Width = TurbineMimicRenderer.LogicalWidth,
        Height = TurbineMimicRenderer.LogicalHeight,
        WindowStyle = WindowStyle.None,
        ResizeMode = ResizeMode.NoResize,
        Background = isLight
            ? new SolidColorBrush(Color.FromRgb(0xFF, 0xFF, 0xFF))
            : new SolidColorBrush(Color.FromRgb(0x0E, 0x11, 0x14)),
        Content = canvas
    };
}
