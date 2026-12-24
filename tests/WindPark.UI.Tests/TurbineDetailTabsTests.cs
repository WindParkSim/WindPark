using System.IO;
using System.Windows;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class TurbineDetailTabsTests
{
    [Fact]
    public async Task TurbineDetailWindow_Has8SingleRowTabsAtMinWidth880_AlarmPillNavigates_AndBadgesAndEmptyStatesWork()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);
        var orch = new SimulationOrchestrator(bundle.Map.DefaultSeed, 1, world, [], enforceWallClockWatchdog: false);
        await using var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        string uid = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
        var baseSnap = session.CurrentSnapshot;

        // Snapshot with 2 active unit alarms and 1 open work order targeting uid
        var alarms = new List<EventEnvelope>
        {
            new(
                EventId: "ev-bl098-1",
                Tick: baseSnap.Tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: uid,
                EventType: "GEARBOX_OIL_WARNING",
                Severity: AlarmSeverity.WARNING,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "GEAR-201",
                Summary: "Gearbox oil level at 28.4% (warning <= 30%).",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorId"] = $"{uid}-OIL-LVL",
                    ["controllerModuleId"] = $"{uid}-IO-DRVT",
                    ["readingDisplay"] = "28.4% (warn <= 30%)"
                }),
            new(
                EventId: "ev-bl098-2",
                Tick: baseSnap.Tick,
                SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: uid,
                EventType: "YAW_CABLE_TWIST_WARNING",
                Severity: AlarmSeverity.CRITICAL,
                Visibility: EventVisibility.PLAYER_SCADA,
                AlarmCode: "YAW-401",
                Summary: "Yaw cable twist limit reached (+3.02 turns). Automated untwist in progress.",
                Metadata: new Dictionary<string, string>
                {
                    ["sensorId"] = $"{uid}-YAW-TWIST",
                    ["controllerModuleId"] = $"{uid}-PLC-YAWN",
                    ["readingDisplay"] = "+3.02 turns (crit >= 3.00)"
                })
        };

        var openWo = new WorkOrderRecord(
            WorkOrderId: "WO-0981",
            TargetEntityId: uid,
            TargetSubsystem: WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            WorkType: WorkOrderType.CORRECTIVE,
            SchedulingMode: WorkSchedulingMode.EMERGENCY_EXPEDITED,
            Status: WorkOrderStatus.IN_PROGRESS,
            RequiresLoto: true,
            RemainingWorkTicks: 30,
            EstimatedCostUsd: 2400.0,
            ResourceType: DispatchResourceType.PLANT_WORKFORCE,
            DisplayTitle: "Gearbox Oil Top-Up & Filter Inspection",
            AssignedCrewId: "CREW-001",
            AssignedCrewName: "Crew Alpha");

        var populatedSnap = baseSnap with
        {
            ActiveAlarms = alarms,
            WorkEmergency = baseSnap.WorkEmergency with
            {
                WorkOrders = [openWo],
                ActiveWorkOrderCount = 1
            }
        };

        string? captureDir = Environment.GetEnvironmentVariable("WINDPARK_BL098_CAPTURE_DIR");
        static string? Out(string? dir, string name) => string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, name);

        WpfTestStaRunner.Run(() =>
        {
            var win = new TurbineDetailWindow(session, uid)
            {
                Width = 880,
                Height = 680
            };
            try
            {
                var vm = (TurbineDetailViewModel)win.DataContext;
                var tabs = Assert.IsType<TabControl>(win.FindName("WP_TDET_TABS"));
                Assert.Equal(8, tabs.Items.Count);

                // 1. Empty state on initial snapshot (0 alarms, 0 work orders)
                Assert.Equal("Alarms", vm.AlarmsTabHeader);
                Assert.Equal("Work Orders", vm.WorkOrdersTabHeader);
                Assert.Equal(Visibility.Visible, vm.UnitAlarmsEmptyVisibility);
                Assert.Equal(Visibility.Visible, vm.UnitWorkOrdersEmptyVisibility);
                Assert.Equal(Visibility.Collapsed, vm.AlarmsTabAlertVisibility);

                // 2. Populated snapshot updates counts, headers, and clears empty states
                vm.ApplySnapshot(populatedSnap);
                Assert.Equal("Alarms (2)", vm.AlarmsTabHeader);
                Assert.Equal("Work Orders (1)", vm.WorkOrdersTabHeader);
                Assert.Equal("2 ALARMS", vm.ActiveUnitAlarmBadgeText);
                Assert.Equal(Visibility.Collapsed, vm.UnitAlarmsEmptyVisibility);
                Assert.Equal(Visibility.Collapsed, vm.UnitWorkOrdersEmptyVisibility);
                Assert.Equal(Visibility.Visible, vm.AlarmsTabAlertVisibility);

                // 3. Alarm pill click jumps straight to the dedicated Alarms tab (index 6)
                vm.SelectedTabIndex = TurbineDetailViewModel.OverviewTabIndex;
                vm.JumpToAlarmsOverviewCommand.Execute(null);
                Assert.Equal(TurbineDetailViewModel.AlarmsTabIndex, vm.SelectedTabIndex);

                // 4. Visual layout verification at MinWidth=880: all 8 tab headers stay on a single row with zero clipping
                var rtbAlarms = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out(captureDir, "bl098-880-alarms-tab.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbAlarms, "TurbineDetailWindow 880px Alarms Tab");

                var tabItems = tabs.Items.OfType<TabItem>().ToList();
                Assert.Equal(8, tabItems.Count);
                double firstY = tabItems[0].TranslatePoint(new Point(0, 0), tabs).Y;
                foreach (var tab in tabItems)
                {
                    var topLeft = tab.TranslatePoint(new Point(0, 0), tabs);
                    Assert.True(
                        Math.Abs(topLeft.Y - firstY) <= 2.5,
                        $"Tab '{tab.Name}' wrapped onto a second row at Width=880 (Y={topLeft.Y:F1} vs firstY={firstY:F1}).");
                    Assert.True(
                        topLeft.X + tab.ActualWidth <= tabs.ActualWidth + 1.0,
                        $"Tab '{tab.Name}' clipped past TabControl right edge at Width=880 ({topLeft.X + tab.ActualWidth:F1} > {tabs.ActualWidth:F1}).");
                }

                // 5. Switch to Work Orders tab and verify dark SCADA surface + non-empty list
                vm.SelectedTabIndex = TurbineDetailViewModel.WorkOrdersTabIndex;
                var rtbWos = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out(captureDir, "bl098-880-workorders-tab.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbWos, "TurbineDetailWindow 880px Work Orders Tab");

                // 6. Hide History checkbox behavior: checked by default (unacknowledged only); unchecked shows true timeline
                // while tab pip and counter strictly reflect active unacknowledged alarms only.
                Assert.True(vm.HideAlarmHistory);
                var histOlder = new AcknowledgedAlarmRecord(
                    Alarm: new EventEnvelope(
                        EventId: "ev-hist-old",
                        Tick: Math.Max(0, baseSnap.Tick - 20),
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: uid,
                        EventType: "YAW_CABLE_UNTWIST_STARTED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "YAW-103",
                        Summary: "Down-tower cable untwist started."),
                    AcknowledgedAtTick: Math.Max(0, baseSnap.Tick - 15));
                var histNewest = new AcknowledgedAlarmRecord(
                    Alarm: new EventEnvelope(
                        EventId: "ev-hist-new",
                        Tick: baseSnap.Tick + 10,
                        SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
                        TargetEntityId: uid,
                        EventType: "YAW_CABLE_UNTWIST_COMPLETED",
                        Severity: AlarmSeverity.INFO,
                        Visibility: EventVisibility.PLAYER_SCADA,
                        AlarmCode: "YAW-104",
                        Summary: "Down-tower cable untwist complete (0.00 turns)."),
                    AcknowledgedAtTick: baseSnap.Tick + 12);

                var mixedSnap = populatedSnap with
                {
                    Tick = baseSnap.Tick + 15,
                    AcknowledgedAlarms = [histOlder, histNewest]
                };
                vm.ApplySnapshot(mixedSnap);

                // Checked (default): only the 2 active unacknowledged alarms appear
                Assert.Equal(2, vm.UnitActiveAlarms.Count);
                Assert.Equal(2, vm.ActiveUnitAlarmCount);
                Assert.Equal("Alarms (2)", vm.AlarmsTabHeader);
                Assert.Equal(Visibility.Visible, vm.AlarmsTabAlertVisibility);

                // Unchecked: all 4 alarms appear in chronological order (newest tick first), but tab badge & pip stay at 2!
                vm.HideAlarmHistory = false;
                Assert.Equal(4, vm.UnitActiveAlarms.Count);
                Assert.Equal(["YAW-104", "GEAR-201", "YAW-401", "YAW-103"], vm.UnitActiveAlarms.Select(a => a.AlarmCode).ToArray());
                Assert.Equal(2, vm.ActiveUnitAlarmCount);
                Assert.Equal("Alarms (2)", vm.AlarmsTabHeader);
                Assert.Equal(Visibility.Visible, vm.AlarmsTabAlertVisibility);

                vm.SelectedTabIndex = TurbineDetailViewModel.AlarmsTabIndex;
                var rtbHistory = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, Out(captureDir, "bl098-880-alarms-with-history.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbHistory, "TurbineDetailWindow 880px Alarms Tab With History");

                // 0 active alarms + 2 historical alarms: tab pip stays hidden and header stays "Alarms" even when history is shown!
                var historyOnlySnap = mixedSnap with { ActiveAlarms = [] };
                vm.ApplySnapshot(historyOnlySnap);
                Assert.Equal(0, vm.ActiveUnitAlarmCount);
                Assert.Equal("Alarms", vm.AlarmsTabHeader);
                Assert.Equal(Visibility.Collapsed, vm.AlarmsTabAlertVisibility);
                Assert.Equal(2, vm.UnitActiveAlarms.Count);
                Assert.Equal(Visibility.Collapsed, vm.UnitAlarmsEmptyVisibility);

                vm.HideAlarmHistory = true;
                Assert.Empty(vm.UnitActiveAlarms);
                Assert.Equal(Visibility.Visible, vm.UnitAlarmsEmptyVisibility);
            }
            finally
            {
                win.Close();
            }
        });
    }
}
