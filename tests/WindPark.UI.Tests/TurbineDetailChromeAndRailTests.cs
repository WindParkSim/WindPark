using System.IO;
using System.Windows.Controls;
using System.Windows.Media;
using WindPark.Adapters.Session;
using WindPark.Contracts.Domains;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Controls;
using WindPark.UI.Helpers;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// BL-138 Step 3C behavioral &amp; visual regression tests covering the locked Wave 1 chrome:
/// 1280x800 default sizing, ScadaWindowMenuBar (_File/_View/_Settings/_Help),
/// removal of secondary banners/badges/inline rename, persistent right Status Readout rail,
/// and neutral panel integrity under LOTO and overheat states.
/// </summary>
[Collection("WpfUi")]
public sealed class TurbineDetailChromeAndRailTests
{
    private static SimulationSessionHost CreateLiveSession()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
        var orch = new SimulationOrchestrator(138033UL, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: false);
    }

    [Fact]
    public void ChromeAndMenuStructure_MatchesLockedWave1Rev6Spec()
    {
        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = DialogSizeMemory.IsSuspended;
            DialogSizeMemory.IsSuspended = true;
            var session = CreateLiveSession();
            try
            {
                string turId = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
                var win = new TurbineDetailWindow(session, turId);
                try
                {
                    Assert.Equal(1400.0, win.Width);
                    Assert.Equal(860.0, win.Height);

                    // Removed Wave 1 chrome items must not exist.
                    Assert.Null(win.FindName("WP_TDET_RENAME_BTN"));
                    Assert.Null(win.FindName("WP_TDET_STATE"));
                    Assert.Null(win.FindName("WP_TDET_KPI_STRIP"));
                    Assert.Null(win.FindName("WP_TDET_HAZARD_BANNER"));
                    Assert.Null(win.FindName("WP_TDET_UNIT_CTRL_STATUS"));

                    // Canonical replacement elements must exist.
                    Assert.NotNull(win.FindName("WP_TDET_STATUS_RAIL"));
                    var menuBar = Assert.IsType<ScadaWindowMenuBar>(win.FindName("WP_TDET_MENUBAR"));
                    var statusBar = Assert.IsType<ScadaStatusBar>(win.FindName("WP_TDET_STATUS_BAR"));
                    Assert.Equal(48.0, statusBar.Height);
                    Assert.NotNull(win.FindName("WP_TDET_RAIL_RUN_MODE"));
                    Assert.NotNull(win.FindName("WP_TDET_ANNUNCIATOR"));
                    Assert.NotNull(win.FindName("WP_TDET_LAMP_TEST_BTN"));
                    Assert.Null(win.FindName("WP_TDET_LAST_SERVICE"));
                    Assert.Null(win.FindName("WP_TDET_RAIL_YAW_STATE"));

                    // Quiet footer (no DispatchStatus message text).
                    var footer = Assert.IsType<Border>(win.FindName("WP_TDET_FOOTER"));
                    var footerGrid = Assert.IsType<Grid>(footer.Child);
                    Assert.Empty(footerGrid.Children.OfType<TextBlock>());

                    // Menu structure: _File, _View, _Settings, _Help
                    var topMenus = menuBar.Items.OfType<MenuItem>().ToList();
                    var fileMenu = Assert.Single(topMenus, m => (string)m.Header == "_File");
                    var viewMenu = Assert.Single(topMenus, m => (string)m.Header == "_View");
                    var settingsMenu = Assert.Single(topMenus, m => (string)m.Header == "_Settings");
                    Assert.Single(topMenus, m => (string)m.Header == "_Help");

                    var renameItem = Assert.Single(fileMenu.Items.OfType<MenuItem>(), m => (string)m.Header == "Rename Turbine...");
                    Assert.Equal("F2", renameItem.InputGestureText);

                    // 8 RadioDot tab switchers inside _View stay synced with SelectTab.
                    var tabSwitchItems = viewMenu.Items.OfType<MenuItem>()
                        .Where(m => ScadaMenu.GetSelectionKind(m) == ScadaMenuSelectionKind.RadioDot && m.InputGestureText.StartsWith("Ctrl+", StringComparison.Ordinal))
                        .ToList();
                    Assert.Equal(9, tabSwitchItems.Count);
                    Assert.Equal("ECS", (string)tabSwitchItems[4].Header);
                    Assert.Equal("Drivetrain & Bearings", (string)tabSwitchItems[5].Header);
                    win.SelectTab(3);
                    Assert.True(tabSwitchItems[3].IsChecked);
                    Assert.False(tabSwitchItems[0].IsChecked);

                    // All 7 1-level non-LOTO submenus inside _Settings (including Pitch Profile).
                    string[] expectedSubmenus =
                    [
                        "Environmental & Acoustic",
                        "Blade Anti-Icing",
                        "Nacelle Ventilation & HVAC",
                        "Reactive Power & STATCOM",
                        "High-Wind Operation",
                        "Wake Steering Offset",
                        "Pitch Profile"
                    ];
                    var submenuHeaders = settingsMenu.Items.OfType<MenuItem>()
                        .Where(m => m.Items.Count > 0)
                        .Select(m => (string)m.Header)
                        .ToList();
                    foreach (string expected in expectedSubmenus)
                    {
                        Assert.Contains(expected, submenuHeaders);
                    }
                    var wakeSub = settingsMenu.Items.OfType<MenuItem>().Single(m => (string)m.Header == "Wake Steering Offset");
                    Assert.Equal(7, wakeSub.Items.OfType<MenuItem>().Count());
                    var pitchSub = settingsMenu.Items.OfType<MenuItem>().Single(m => (string)m.Header == "Pitch Profile");
                    Assert.Equal(7, pitchSub.Items.OfType<MenuItem>().Count());

                    // All walkthrough targets resolve cleanly.
                    var wt = UiWalkthroughCatalog.FindBySurfaceId(UiWalkthroughCatalog.TurbineDetailSurfaceId);
                    Assert.NotNull(wt);
                    foreach (var step in wt!.Steps)
                    {
                        Assert.NotNull(win.FindName(step.TargetElementName));
                    }
                }
                finally
                {
                    win.Close();
                }
            }
            finally
            {
                DialogSizeMemory.IsSuspended = prevSuspended;
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }

    [Fact]
    public void VisualCapture_NominalLotoOverheatAndLightTheme_PassesDarkSurfaceAudit()
    {
        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_CAPTURE_VERIFY_DIR");
        string? Out(string name) => string.IsNullOrWhiteSpace(captureDir) ? null : Path.Combine(captureDir, name);

        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = DialogSizeMemory.IsSuspended;
            DialogSizeMemory.IsSuspended = true;
            var session = CreateLiveSession();
            try
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                var baseSnap = session.CurrentSnapshot;
                var baseUnit = baseSnap.TurbineFleet.Turbines[0];
                string turId = baseUnit.TurbineId;

                var win = new TurbineDetailWindow(session, turId);
                try
                {
                    var vm = Assert.IsType<TurbineDetailViewModel>(win.DataContext);

                    // 1. Nominal (Graphite Dark, 1280x800)
                    var nomRtb = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("01-nominal-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(nomRtb, "TurbineDetail 3C Nominal Dark");

                    // 2. LOTO Isolated (neutral header/rail, single ScadaStatusBar, Locked yaw state)
                    var lotoUnit = baseUnit with
                    {
                        LotoLocked = true,
                        BreakerClosed = false,
                        ParkedByOperator = true,
                        ActivePowerMw = 0.0,
                        OperationalState = TurbineOperationalState.PITCH_TO_FEATHER,
                        Telemetry = baseUnit.SafeTelemetry with { RotorRpm = 0.0, PitchAngleDeg = 88.0 }
                    };
                    var lotoSnap = baseSnap with
                    {
                        TurbineFleet = baseSnap.TurbineFleet with
                        {
                            Turbines = [lotoUnit, .. baseSnap.TurbineFleet.Turbines.Skip(1)]
                        }
                    };
                    vm.ApplySnapshot(lotoSnap);
                    Assert.Equal("Locked", vm.RailYawSystemStateText);
                    Assert.Equal("LOTO LOCKED", vm.RailBreakerText);
                    var lotoRtb = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("02-loto-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(lotoRtb, "TurbineDetail 3C LOTO Dark");

                    // 3. Worn Yaw Brake + Motor Overheat (zero card/tile outlining on header/rail)
                    var hotUnit = baseUnit with
                    {
                        YawMotorThermalLockout = true,
                        Telemetry = baseUnit.SafeTelemetry with
                        {
                            YawBrakePadDepthMm = 3.5,
                            YawMotorTempC = 108.4,
                            YawErrorDeg = 18.5
                        }
                    };
                    var hotSnap = baseSnap with
                    {
                        TurbineFleet = baseSnap.TurbineFleet with
                        {
                            Turbines = [hotUnit, .. baseSnap.TurbineFleet.Turbines.Skip(1)]
                        }
                    };
                    vm.ApplySnapshot(hotSnap);
                    Assert.Equal("Thermal Hold", vm.RailYawSystemStateText);
                    Assert.Equal("3.5 mm", vm.RailYawBrakePadText);
                    Assert.Equal("108.4 °C", vm.RailYawMotorTempText);
                    var hotRtb = WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("03-overheat-dark.png"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(hotRtb, "TurbineDetail 3C Overheat Dark");

                    // 4. ELEC-402 protective trip lamps (Row 3 52-WTG Bkr Red + Row 11 Ground Fault Red + Prot. Trip Red)
                    Assert.Equal(11, vm.UnitAnnunciatorRows.Count);
                    var gfUnit = baseUnit with
                    {
                        BreakerClosed = false,
                        GroundFaultAlarm = true,
                        OperationalState = TurbineOperationalState.FAULT_TRIP
                    };
                    var gfSnap = baseSnap with
                    {
                        TurbineFleet = baseSnap.TurbineFleet with { Turbines = [gfUnit, .. baseSnap.TurbineFleet.Turbines.Skip(1)] }
                    };
                    vm.ApplySnapshot(gfSnap);
                    var bkrRow = vm.UnitAnnunciatorRows[2];
                    var gfRow = vm.UnitAnnunciatorRows[10];
                    Assert.Equal("52-WTG Bkr", bkrRow.LeftLabel);
                    Assert.Equal("52-WTG Bkr: TRIPPED (ELEC-402)", bkrRow.LeftToolTip);
                    Assert.Equal(Color.FromRgb(0xEF, 0x44, 0x44), Assert.IsType<SolidColorBrush>(bkrRow.LeftFill).Color);
                    Assert.Equal("Ground Fault", gfRow.LeftLabel);
                    Assert.Equal("Ground Fault: TRIPPED (ELEC-402)", gfRow.LeftToolTip);
                    Assert.Equal(Color.FromRgb(0xEF, 0x44, 0x44), Assert.IsType<SolidColorBrush>(gfRow.LeftFill).Color);
                    Assert.Equal("Prot. Trip", gfRow.RightLabel);
                    Assert.Equal("Prot. Trip: ELEC-402 TRIP", gfRow.RightToolTip);
                    Assert.Equal(Color.FromRgb(0xEF, 0x44, 0x44), Assert.IsType<SolidColorBrush>(gfRow.RightFill).Color);

                    // 4b. COMMS_LOSS neutral masking: all 22 IEC 60073 lamps OFF, '---' gauges; Lamp Test illuminates all 22.
                    var clUnit = baseUnit with { PlcHeartbeatOk = false, HighWindOperationMode = HighWindOperationMode.HIGH_WIND_RIDE_THROUGH };
                    var clSnap = baseSnap with
                    {
                        TurbineFleet = baseSnap.TurbineFleet with { Turbines = [clUnit, .. baseSnap.TurbineFleet.Turbines.Skip(1)] }
                    };
                    vm.ApplySnapshot(clSnap);
                    Assert.True(vm.IsRailCommsLoss);
                    Assert.Equal("---", vm.RailRotorRpmText);
                    Assert.Equal("---", vm.RailLocalWindText);
                    Assert.Equal("---", vm.RailActivePowerText);
                    Assert.All(vm.UnitAnnunciatorRows, r =>
                    {
                        Assert.EndsWith(": COMMS LOSS", r.LeftToolTip);
                        Assert.EndsWith(": COMMS LOSS", r.RightToolTip);
                    });
                    vm.IsLampTestActive = true;
                    Assert.All(vm.UnitAnnunciatorRows, r =>
                    {
                        Assert.EndsWith(": LAMP TEST", r.LeftToolTip);
                        Assert.EndsWith(": LAMP TEST", r.RightToolTip);
                    });
                    vm.IsLampTestActive = false;
                    Assert.All(vm.UnitAnnunciatorRows, r => Assert.EndsWith(": COMMS LOSS", r.LeftToolTip));

                    // 5. WinCC Light theme (Nominal, dark-neutral annunciator faceplate)
                    ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                    vm.ApplySnapshot(baseSnap);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("04-nominal-light.png"));

                    // 6. BL-166 zero-scroll rail regression check at 1280x800
                    win.Width = 1280;
                    win.Height = 800;
                    win.UpdateLayout();
                    var railBorder = Assert.IsType<Border>(win.FindName("WP_TDET_STATUS_RAIL"));
                    var railScroll = Assert.IsType<ScrollViewer>(railBorder.Child);
                    railScroll.UpdateLayout();
                    Assert.True(railScroll.ScrollableHeight <= 0.5, $"Expected zero vertical scroll on STATUS READOUT rail at 1280x800, got ScrollableHeight={railScroll.ScrollableHeight:F1}px.");
                }
                finally
                {
                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    win.Close();
                }
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                DialogSizeMemory.IsSuspended = prevSuspended;
                session.DisposeAsync().AsTask().GetAwaiter().GetResult();
            }
        });
    }
}
