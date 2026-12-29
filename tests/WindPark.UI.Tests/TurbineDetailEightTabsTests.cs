using System.IO;
using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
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
/// BL-138 Step 3D structural, behavioral, and visual capture tests covering the locked Wave 1
/// 8-tab shell: Overview, Switching, Dynamics, Position (static N 0° yaw compass), ECS,
/// Drivetrain &amp; Bearings, BESS-matched Controllers, 2-card Maintenance, and Alarms.
/// </summary>
[Collection("WpfUi")]
public sealed class TurbineDetailEightTabsTests
{
    private static SimulationSessionHost CreateLiveSession()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.6);
        var orch = new SimulationOrchestrator(138034UL, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, debugUiEnabled: false);
    }

    [Fact]
    public void LockedEightTabs_StructureDrillDownCompassAndMaintenanceParity()
    {
        WpfTestStaRunner.Run(() =>
        {
            bool prevSuspended = DialogSizeMemory.IsSuspended;
            DialogSizeMemory.IsSuspended = true;
            var session = CreateLiveSession();
            try
            {
                var baseSnap = session.CurrentSnapshot;
                var baseUnit = baseSnap.TurbineFleet.Turbines[0];
                string turId = baseUnit.TurbineId;
                var win = new TurbineDetailWindow(session, turId);
                try
                {
                    var vm = Assert.IsType<TurbineDetailViewModel>(win.DataContext);
                    var tabs = Assert.IsType<TabControl>(win.FindName("WP_TDET_TABS"));
                    Assert.Equal(9, tabs.Items.Count);
                    Assert.NotNull(win.FindName("WP_TDET_TAB_DRIVETRAIN"));
                    Assert.NotNull(win.FindName("WP_TDET_MULTILOOP_COOLING_CARD"));
                    Assert.NotNull(win.FindName("WP_TDET_BEARING_ASSEMBLIES_CARD"));
                    Assert.Null(win.FindName("WP_TDET_YAW_HW_CARD"));

                    // Drill-down command navigates cleanly across tabs (by name and index).
                    vm.SelectTabCommand.Execute("Switching");
                    Assert.Equal(TurbineDetailViewModel.SwitchingTabIndex, vm.SelectedTabIndex);
                    vm.SelectTabCommand.Execute("ECS");
                    Assert.Equal(TurbineDetailViewModel.EcsTabIndex, vm.SelectedTabIndex);
                    vm.SelectTabCommand.Execute("Position");
                    Assert.Equal(TurbineDetailViewModel.PositionTabIndex, vm.SelectedTabIndex);
                    Assert.NotNull(win.FindName("WP_TDET_YAW_COMPASS"));
                    Assert.NotNull(win.FindName("WP_TDET_ROTOR_HUB_DIAL"));
                    Assert.NotNull(win.FindName("WP_TDET_BLADE_PITCH_DIAL"));
                    Assert.NotNull(win.FindName("WP_TDET_FEATHER_COMBO"));
                    Assert.NotNull(win.FindName("WP_TDET_YAW_M5_BTN"));
                    Assert.NotNull(win.FindName("WP_TDET_YAW_P5_BTN"));
                    Assert.NotNull(win.FindName("WP_TDET_PIN_ENGAGE_BTN"));
                    Assert.NotNull(win.FindName("WP_TDET_PIN_RELEASE_BTN"));
                    Assert.NotNull(win.FindName("WP_TDET_INDEX_0_BTN"));
                    Assert.NotNull(win.FindName("WP_TDET_AUTO_PITCH_BTN"));
                    Assert.NotNull(win.FindName("WP_TDET_MAN_FEATHER_BTN"));
                    Assert.NotNull(win.FindName("WP_TDET_PITCH_EXERCISE_BTN"));
                    Assert.Null(win.FindName("WP_TDET_CALIPER_SERVICE_BTN"));
                    Assert.Null(win.FindName("WP_TDET_REPLACE_MOTOR_BTN"));

                    // Position yaw compass turn-arrow rules: strictly Untwist or Moving.
                    Assert.Equal(0, TurbineYawCompassControl.ResolveTurnDirection("Holding", 180.0, 180.0, 0.5));
                    Assert.Equal(0, TurbineYawCompassControl.ResolveTurnDirection("Parked", 180.0, null, 0.5));
                    Assert.Equal(0, TurbineYawCompassControl.ResolveTurnDirection("Locked", 180.0, null, 0.5));
                    Assert.Equal(0, TurbineYawCompassControl.ResolveTurnDirection("Thermal Hold", 180.0, null, 0.5));
                    Assert.Equal(-1, TurbineYawCompassControl.ResolveTurnDirection("Untwist", 180.0, null, 1.8));
                    Assert.Equal(1, TurbineYawCompassControl.ResolveTurnDirection("Untwist", 180.0, null, -1.8));
                    Assert.Equal(1, TurbineYawCompassControl.ResolveTurnDirection("Moving", 180.0, 210.0, 0.0));
                    Assert.Equal(-1, TurbineYawCompassControl.ResolveTurnDirection("Moving", 180.0, 150.0, 0.0));

                    // Controllers tab exposes Master PLC + 2 secondary + 6 subsystem rows (zero purple styling).
                    Assert.NotNull(vm.MasterPlcItem);
                    Assert.NotNull(vm.ConverterPlcItem);
                    Assert.NotNull(vm.NacelleEnvIoItem);
                    Assert.Equal(6, vm.SubsystemControllers.Count);

                    // Maintenance tab includes unit-scoped Inspections (including universal 180-day Yaw Brake row).
                    Assert.Contains(vm.UnitInspections, r => r.Data.LinkedTemplateId == "pw-yaw-brake-service");
                    Assert.Contains(vm.UnitInspections, r => r.Data.LinkedTemplateId == "pw-routine-compliance");
                    Assert.All(vm.UnitInspections, r => Assert.Equal(turId, r.Data.RawLocationId));

                    // Position commanded yaw shows clean "—" during Untwist / Locked / Thermal Hold / Parked.
                    var untwistUnit = baseUnit with
                    {
                        OperationalState = TurbineOperationalState.YAW_CABLE_UNTWIST,
                        TransitionPhase = TurbineTransitionPhase.YAW_UNTWISTING,
                        Telemetry = baseUnit.SafeTelemetry with { CableTwistTurns = 2.15, YawAngleDeg = 200.0 }
                    };
                    var untwistSnap = baseSnap with
                    {
                        TurbineFleet = baseSnap.TurbineFleet with { Turbines = [untwistUnit, .. baseSnap.TurbineFleet.Turbines.Skip(1)] }
                    };
                    vm.ApplySnapshot(untwistSnap);
                    Assert.Equal("Untwist", vm.RailYawSystemStateText);
                    Assert.Null(vm.CompassCommandedYawDeg);
                    Assert.Equal("—", vm.PositionCommandedYawText);
                    Assert.Equal(Visibility.Visible, vm.CompassShowTurnLegend);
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
    public void VisualCapture_AllEightLockedTabs_PassDarkSurfaceAudit()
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

                    // 1. Overview (with mounted 2D orthographic mimic)
                    vm.SelectedTabIndex = TurbineDetailViewModel.OverviewTabIndex;
                    Assert.Null(win.FindName("WP_TDET_MIMIC_PLACEHOLDER"));
                    var mimicCanvas = Assert.IsType<Canvas>(win.FindName("WP_TDET_MIMIC_CANVAS"));
                    var swCanvas = Assert.IsType<Canvas>(win.FindName("WP_TDET_SWITCHING_CANVAS"));
                    Assert.NotEmpty(mimicCanvas.Children);
                    Assert.NotEmpty(swCanvas.Children);
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out("01-tdet-overview-dark.png")),
                        "3E Overview Dark");

                    // 1b. Switching (dedicated IEEE/IEC one-line + live controls)
                    vm.SelectedTabIndex = TurbineDetailViewModel.SwitchingTabIndex;
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("02-tdet-switching-dark.png")),
                        "3E Switching Dark");

                    // 2. Dynamics
                    vm.SelectedTabIndex = TurbineDetailViewModel.PowerTabIndex;
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("02-power-aero-dark.png")),
                        "3D Dynamics Dark");

                    // 3. Position (Holding — no turn arrow)
                    vm.SelectedTabIndex = TurbineDetailViewModel.PositionTabIndex;
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("03-position-holding-dark.png")),
                        "3D Position Holding Dark");

                    // 4. Position (Untwist — CCW turn arrow, clean "—" commanded yaw)
                    var untwistSnap = baseSnap with
                    {
                        TurbineFleet = baseSnap.TurbineFleet with
                        {
                            Turbines =
                            [
                                baseUnit with
                                {
                                    OperationalState = TurbineOperationalState.YAW_CABLE_UNTWIST,
                                    TransitionPhase = TurbineTransitionPhase.YAW_UNTWISTING,
                                    Telemetry = baseUnit.SafeTelemetry with { YawAngleDeg = 205.0, CableTwistTurns = 2.15, YawErrorDeg = 35.0 }
                                },
                                .. baseSnap.TurbineFleet.Turbines.Skip(1)
                            ]
                        }
                    };
                    vm.ApplySnapshot(untwistSnap);
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("04-position-untwist-dark.png")),
                        "3D Position Untwist Dark");

                    // Restore nominal snapshot for remaining tabs
                    vm.ApplySnapshot(baseSnap);

                    // 5. ECS (BL-137 Multi-Loop Cooling)
                    vm.SelectedTabIndex = TurbineDetailViewModel.EcsTabIndex;
                    Assert.NotNull(win.FindName("WP_TDET_ECS_HERO_CARD"));
                    Assert.NotNull(win.FindName("WP_TDET_MULTILOOP_COOLING_CARD"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("05-ecs-dark.png")),
                        "BL-137 ECS Dark");

                    // 5b. Drivetrain & Bearings (BL-114 restored 9th tab with moved CMS strip)
                    vm.SelectedTabIndex = TurbineDetailViewModel.DrivetrainTabIndex;
                    Assert.NotNull(win.FindName("WP_TDET_CMS_PREDICTIVE_STRIP"));
                    Assert.NotNull(win.FindName("WP_TDET_BEARING_ASSEMBLIES_CARD"));
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("05b-drivetrain-dark.png")),
                        "BL-114 Drivetrain & Bearings Dark");

                    // 6. Position COMMS_LOSS Dark (neutral '---' + all 20 lamps off)
                    var clSnap = baseSnap with
                    {
                        TurbineFleet = baseSnap.TurbineFleet with
                        {
                            Turbines = [baseUnit with { PlcHeartbeatOk = false }, .. baseSnap.TurbineFleet.Turbines.Skip(1)]
                        }
                    };
                    vm.ApplySnapshot(clSnap);
                    vm.SelectedTabIndex = TurbineDetailViewModel.PositionTabIndex;
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("06-position-commsloss-dark.png")),
                        "BL-166 Position COMMS_LOSS Dark");
                    vm.ApplySnapshot(baseSnap);

                    // 7. Controllers (BESS-matched)
                    vm.SelectedTabIndex = TurbineDetailViewModel.ControllersTabIndex;
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("07-controllers-dark.png")),
                        "3D Controllers Dark");

                    // 8. Maintenance (2-card MainWindow-matched)
                    var woSnap = baseSnap with
                    {
                        WorkEmergency = baseSnap.WorkEmergency with
                        {
                            WorkOrders =
                            [
                                new WorkOrderRecord(
                                    WorkOrderId: "WO-MNT-YBRK-T01-001",
                                    TargetEntityId: turId,
                                    TargetSubsystem: WorkOrderSubsystem.YAW_TOWER_NACELLE,
                                    WorkType: WorkOrderType.PREVENTIVE,
                                    SchedulingMode: WorkSchedulingMode.PLANNED_WINDOW,
                                    Status: WorkOrderStatus.SCHEDULED,
                                    RequiresLoto: true,
                                    RemainingWorkTicks: 90,
                                    EstimatedCostUsd: 950.0,
                                    TemplateId: "pw-yaw-brake-service",
                                    DisplayTitle: "Yaw Brake & Caliper Service")
                            ]
                        }
                    };
                    vm.ApplySnapshot(woSnap);
                    vm.SelectedTabIndex = TurbineDetailViewModel.MaintenanceTabIndex;
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("08-maintenance-dark.png")),
                        "3D Maintenance Dark");

                    // 9. Alarms
                    vm.SelectedTabIndex = TurbineDetailViewModel.AlarmsTabIndex;
                    WpfVisualCaptureHelper.AssertDarkScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("09-alarms-dark.png")),
                        "3D Alarms Dark");

                    // 10. WinCC Light theme (Overview, Switching, Position compass contrast)
                    ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                    vm.SelectedTabIndex = TurbineDetailViewModel.OverviewTabIndex;
                    WpfVisualCaptureHelper.AssertLightScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("03-tdet-overview-light.png")),
                        "3E Overview Light");
                    vm.SelectedTabIndex = TurbineDetailViewModel.SwitchingTabIndex;
                    WpfVisualCaptureHelper.AssertLightScadaSurface(
                        WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("04-tdet-switching-light.png")),
                        "3E Switching Light");
                    vm.ApplySnapshot(untwistSnap);
                    vm.SelectedTabIndex = TurbineDetailViewModel.PositionTabIndex;
                    WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("10-position-light.png"));
                    vm.ApplySnapshot(baseSnap);
                    vm.SelectedTabIndex = TurbineDetailViewModel.EcsTabIndex;
                    WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("11-ecs-light.png"));

                    // 11. 1280x800 Rail Zero-Scroll Check (Dark & Light)
                    win.Width = 1280.0;
                    win.Height = 800.0;
                    vm.SelectedTabIndex = TurbineDetailViewModel.PositionTabIndex;
                    ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("12-rail-1280x800-dark.png"));
                    ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                    WpfVisualCaptureHelper.CaptureRenderedWindow(win, Out("13-rail-1280x800-light.png"));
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
