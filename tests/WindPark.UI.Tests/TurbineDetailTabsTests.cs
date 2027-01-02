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

/// <summary>
/// Focused tests for TurbineDetailWindow's 8-tab layout (BL-098), alarm/work-order tab headers,
/// Alarm pill jump navigation, single-row 880px tab rendering, and Hide History chronological filtering.
/// </summary>
[Collection("WpfUi")]
public sealed class TurbineDetailTabsTests
{
    private static (SimulationOrchestrator Orch, SimulationSessionHost Session, string TurbineId, ScadaSnapshot PopulatedSnap)
        CreatePopulatedFixture()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "nebraska-great-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 10.5);
        var orch = new SimulationOrchestrator(bundle.Map.DefaultSeed, 1, world, [], enforceWallClockWatchdog: false);
        var session = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId);

        string uid = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
        var baseSnap = session.CurrentSnapshot;

        var alarms = new List<EventEnvelope>
        {
            TestEventFactory.Create(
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
            TestEventFactory.Create(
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
            ActiveAlerts = alarms,
            WorkEmergency = baseSnap.WorkEmergency with
            {
                WorkOrders = [openWo],
                ActiveWorkOrderCount = 1
            }
        };

        return (orch, session, uid, populatedSnap);
    }

    private static string? CapturePath(string name)
    {
        string? dir = Environment.GetEnvironmentVariable("WINDPARK_BL098_CAPTURE_DIR");
        return string.IsNullOrWhiteSpace(dir) ? null : Path.Combine(dir, name);
    }

    [Fact]
    public async Task InitialEmptyState_ShowsCleanHeadersAndEmptyPlaceholders()
    {
        var (orch, session, uid, _) = CreatePopulatedFixture();
        await using var _s = session;
        await using var _o = orch;

        WpfTestStaRunner.Run(() =>
        {
            var vm = new TurbineDetailViewModel(session, uid);
            try
            {
                Assert.Equal("Alarms", vm.AlarmsTabHeader);
                Assert.Equal("Work Orders", vm.WorkOrdersTabHeader);
                Assert.Equal(Visibility.Visible, vm.UnitAlarmsEmptyVisibility);
                Assert.Equal(Visibility.Visible, vm.UnitWorkOrdersEmptyVisibility);
                Assert.Equal(Visibility.Collapsed, vm.AlarmsTabAlertVisibility);
            }
            finally
            {
                vm.Cleanup();
            }
        });
    }

    [Fact]
    public async Task PopulatedSnapshot_UpdatesTabCountersBadges_AndAlarmPillJumpsToAlarmsTab()
    {
        var (orch, session, uid, populatedSnap) = CreatePopulatedFixture();
        await using var _s = session;
        await using var _o = orch;

        WpfTestStaRunner.Run(() =>
        {
            var vm = new TurbineDetailViewModel(session, uid);
            try
            {
                vm.ApplySnapshot(populatedSnap);

                Assert.Equal("Alarms (2)", vm.AlarmsTabHeader);
                Assert.Equal("Work Orders (1)", vm.WorkOrdersTabHeader);
                Assert.Equal("2 ALARMS", vm.ActiveUnitAlarmBadgeText);
                Assert.Equal(Visibility.Collapsed, vm.UnitAlarmsEmptyVisibility);
                Assert.Equal(Visibility.Collapsed, vm.UnitWorkOrdersEmptyVisibility);
                Assert.Equal(Visibility.Visible, vm.AlarmsTabAlertVisibility);

                vm.SelectedTabIndex = TurbineDetailViewModel.OverviewTabIndex;
                vm.JumpToAlarmsOverviewCommand.Execute(null);
                Assert.Equal(TurbineDetailViewModel.AlarmsTabIndex, vm.SelectedTabIndex);
            }
            finally
            {
                vm.Cleanup();
            }
        });
    }

    [Fact]
    public async Task MinWidth880Window_RendersAllEightTabsOnSingleRowWithZeroClipping()
    {
        var (orch, session, uid, populatedSnap) = CreatePopulatedFixture();
        await using var _s = session;
        await using var _o = orch;

        WpfTestStaRunner.Run(() =>
        {
            var win = new TurbineDetailWindow(session, uid) { Width = 880, Height = 680 };
            try
            {
                var vm = (TurbineDetailViewModel)win.DataContext;
                var tabs = Assert.IsType<TabControl>(win.FindName("WP_TDET_TABS"));
                Assert.Equal(9, tabs.Items.Count);

                vm.ApplySnapshot(populatedSnap);
                vm.SelectedTabIndex = TurbineDetailViewModel.AlarmsTabIndex;
                var rtbAlarms = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, CapturePath("bl098-880-alarms-tab.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbAlarms, "TurbineDetailWindow 880px Alarms Tab");

                var tabItems = tabs.Items.OfType<TabItem>().ToList();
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

                vm.SelectedTabIndex = TurbineDetailViewModel.WorkOrdersTabIndex;
                var rtbWos = WpfVisualCaptureHelper.ShowAndCaptureWindow(win, CapturePath("bl098-880-workorders-tab.png"));
                WpfVisualCaptureHelper.AssertDarkScadaSurface(rtbWos, "TurbineDetailWindow 880px Work Orders Tab");
            }
            finally
            {
                win.Close();
            }
        });
    }

    [Fact]
    public async Task HideAlarmHistoryToggle_ShowsChronologicalTimelineWithoutInflatingActiveBadges()
    {
        var (orch, session, uid, populatedSnap) = CreatePopulatedFixture();
        await using var _s = session;
        await using var _o = orch;

        var baseTick = populatedSnap.Tick;
        var histOlder = ScadaEventEmitter.SessionUi.EmitAltSysLegacyMigrated(
            sourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            eventId: "ev-hist-old",
            tick: Math.Max(0, baseTick - 20),
            targetEntityId: uid,
            rawText: "Down-tower cable untwist started.",
            severity: AlarmSeverity.INFO,
            alarmCodeOverride: "YAW-103",
            eventTypeOverride: "YAW_CABLE_UNTWIST_STARTED") with
        {
            InboxState = EventInboxState.SHELVED,
            IsRead = true
        };
        var histNewest = ScadaEventEmitter.SessionUi.EmitAltSysLegacyMigrated(
            sourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            eventId: "ev-hist-new",
            tick: baseTick + 10,
            targetEntityId: uid,
            rawText: "Down-tower cable untwist complete (0.00 turns).",
            severity: AlarmSeverity.INFO,
            alarmCodeOverride: "YAW-104",
            eventTypeOverride: "YAW_CABLE_UNTWIST_COMPLETED") with
        {
            InboxState = EventInboxState.SHELVED,
            IsRead = true
        };

        var mixedSnap = populatedSnap with
        {
            Tick = baseTick + 15,
            HistoryVersion = populatedSnap.HistoryVersion + 1,
            MasterHistory = [histNewest, histOlder]
        };

        WpfTestStaRunner.Run(() =>
        {
            var vm = new TurbineDetailViewModel(session, uid);
            try
            {
                Assert.True(vm.HideAlarmHistory);
                vm.ApplySnapshot(mixedSnap);

                // Default (HideAlarmHistory=true): only active unacknowledged alarms
                Assert.Equal(2, vm.UnitActiveAlarms.Count);
                Assert.Equal(2, vm.ActiveUnitAlarmCount);
                Assert.Equal("Alarms (2)", vm.AlarmsTabHeader);
                Assert.Equal(Visibility.Visible, vm.AlarmsTabAlertVisibility);

                // Unchecked: chronological order (newest first), badge & pip stay strictly on active count (2)
                vm.HideAlarmHistory = false;
                Assert.Equal(4, vm.UnitActiveAlarms.Count);
                Assert.Equal(["YAW-104", "GEAR-201", "YAW-401", "YAW-103"], vm.UnitActiveAlarms.Select(a => a.AlarmCode).ToArray());
                Assert.Equal(2, vm.ActiveUnitAlarmCount);
                Assert.Equal("Alarms (2)", vm.AlarmsTabHeader);
                Assert.Equal(Visibility.Visible, vm.AlarmsTabAlertVisibility);

                // History-only snapshot: 0 active alarms -> pip hidden & header "Alarms", while history remains visible
                vm.ApplySnapshot(mixedSnap with { ActiveAlerts = [] });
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
                vm.Cleanup();
            }
        });
    }
}
