using System.IO;
using System.Text.RegularExpressions;
using System.Windows.Controls;
using System.Windows.Input;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Persistence;
using WindPark.UI;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class OmnibusAlarmAndHelpUiTests
{
    private static async Task<SimulationSessionHost> CreateSessionWithAlarmsAsync(params EventEnvelope[] alarms)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        var orch = new SimulationOrchestrator(199001UL, 1, world, [], enforceWallClockWatchdog: false);
        var buffers = new SaveSessionBuffers(
            Historian: [],
            ActiveAlarms: alarms,
            AcknowledgedAlarms: [],
            OperationalLog: [],
            UserAlarmNextSequence: 1,
            UserAlarmRules: [],
            WatchlistEntries: [],
            SensorHistory: new Dictionary<string, List<SensorHistoryPoint>>(),
            SensorAlerts: new Dictionary<string, SensorAlertHistorySummary>());
        var host = new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId, restoredBuffers: buffers);
        return await Task.FromResult(host);
    }

    private static EventEnvelope MakeAlarm(string id, string code, AlarmSeverity severity, string summary) =>
        TestEventFactory.Create(
            EventId: id,
            Tick: 10,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: "TUR-001",
            EventType: "TEST_ALARM",
            Severity: severity,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: code,
            Summary: summary);

    [Fact]
    public void InspectionTrackerCatalog_RendersPreDayOneDatesAccurately()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "california-coastal-basin");
        var world = MapPresetLoader.CreateInitialWorld(bundle, startupSeed: 77777UL);

        var t0 = world.TurbineFleet.Turbines[0] with
        {
            LastComplianceInspectionDay = -34,
            NextComplianceDueDay = -4,
            LastGearboxOilChangeDay = -199,
            Telemetry = world.TurbineFleet.Turbines[0].SafeTelemetry with
            {
                YawBrakeLastServicedDay = -119
            }
        };
        var patchedWorld = world with
        {
            TurbineFleet = world.TurbineFleet with { Turbines = [t0] },
            PlantBessGrid = world.PlantBessGrid with
            {
                DieselLastTestDay = -114
            }
        };

        var snap = WindPark.Adapters.SnapshotProjector.ScadaSnapshotProjector.Project(patchedWorld, [], []);
        var rows = InspectionTrackerCatalog.BuildRows(snap, [], bundle.TurbineModels);

        var compRow = rows.Single(r => r.RowKey == $"builtin:{t0.TurbineId}:compliance");
        Assert.Equal("35d ago", compRow.LastTestDisplay);
        Assert.Equal("Overdue 5d", compRow.DueDisplay);
        Assert.Equal(InspectionDueUrgency.OVERDUE, compRow.Urgency);

        var yawBrakeRow = rows.Single(r => r.RowKey == $"builtin:{t0.TurbineId}:yaw-brake-service");
        Assert.Equal("120d ago", yawBrakeRow.LastTestDisplay);

        var dieselTestRow = rows.Single(r => r.RowKey == "builtin:GEN-001:diesel-load-test");
        Assert.Equal("115d ago", dieselTestRow.LastTestDisplay);
        Assert.Equal("Overdue 25d", dieselTestRow.DueDisplay);
        Assert.Equal(InspectionDueUrgency.OVERDUE, dieselTestRow.Urgency);
    }

    [Fact]
    public async Task BackspaceShortcut_AcknowledgesSelectedAlarm_AdvancesDown_FallsBackAtBottom_AndRespectsTextInput()
    {
        await using var session = await CreateSessionWithAlarmsAsync(
            MakeAlarm("ev-1", "ADV-1", AlarmSeverity.ADVISORY, "Advisory 1"),
            MakeAlarm("ev-2", "WARN-1", AlarmSeverity.WARNING, "Warn 1"),
            MakeAlarm("ev-3", "CRIT-1", AlarmSeverity.CRITICAL, "Crit 1"));
        using var vm = new ScadaMainViewModel(session, false);
        session.SnapshotUpdated += vm.ApplySnapshot;

        // Restored buffers preserve array order: [ev-1, ev-2, ev-3].
        vm.SelectedAlarm = vm.ActiveAlarms[0];
        Assert.Equal("ev-1", vm.SelectedAlarm.EventId);

        // Verify ControlRoomKeyboardShortcuts ignores Key.Back when a TextBox is focused.
        WpfTestStaRunner.Run(() =>
        {
            var tb = new TextBox();
            bool ackCalled = false;
            var actions = new ControlRoomShortcutActions(
                () => { }, _ => { }, () => { }, () => { }, () => { }, () => { }, () => { },
                TryAcknowledgeSelectedAlarm: () => { ackCalled = true; return true; });
            Assert.False(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.Back, ModifierKeys.None, tb, actions));
            Assert.False(ackCalled);
            Assert.True(ControlRoomKeyboardShortcuts.TryHandleKeyDown(Key.Back, ModifierKeys.None, new Button(), actions));
            Assert.True(ackCalled);
        });

        // Acknowledge middle alarm (ev-2) -> advances to alarm below it (ev-3).
        vm.SelectedAlarm = vm.ActiveAlarms[1];
        Assert.True(vm.TryAcknowledgeSelectedAlarmAndAdvance());
        Assert.NotNull(vm.SelectedAlarm);
        Assert.Equal("ev-3", vm.SelectedAlarm!.EventId);

        // Now acknowledge bottom alarm (ev-3) -> falls back to new bottom alarm (ev-1).
        Assert.True(vm.TryAcknowledgeSelectedAlarmAndAdvance());
        Assert.NotNull(vm.SelectedAlarm);
        Assert.Equal("ev-1", vm.SelectedAlarm!.EventId);

        // Acknowledge last remaining alarm -> selection clears.
        Assert.True(vm.TryAcknowledgeSelectedAlarmAndAdvance());
        Assert.Null(vm.SelectedAlarm);
        Assert.Empty(vm.ActiveAlarms);
        session.SnapshotUpdated -= vm.ApplySnapshot;
    }

    [Fact]
    public async Task AckVisibleAlarms_ClearsOnlyFilteredSubset_WhileMenuAckAllClearsEverything()
    {
        await using var session = await CreateSessionWithAlarmsAsync(
            MakeAlarm("ev-info-1", "ADV-101", AlarmSeverity.ADVISORY, "Advisory message"),
            MakeAlarm("ev-loto-1", "LOTO-202", AlarmSeverity.ADVISORY, "LOTO interlock active"),
            MakeAlarm("ev-warn-1", "YAW-202", AlarmSeverity.WARNING, "Cable twist warning"),
            MakeAlarm("ev-crit-1", "ELEC-402", AlarmSeverity.CRITICAL, "Ground fault"));
        using var vm = new ScadaMainViewModel(session, false);
        session.SnapshotUpdated += vm.ApplySnapshot;

        Assert.Equal("ACK VISIBLE ALARMS (4)", vm.AckVisibleAlarmsButtonLabel);

        // Filter to ADV only -> button shows count (1) and leaves WARN/CRIT/LOTO active.
        vm.ToggleAlarmBucketFilter("ADV");
        Assert.Equal("ACK VISIBLE ALARMS (1)", vm.AckVisibleAlarmsButtonLabel);
        Assert.True(vm.AcknowledgeVisibleAlarmsCommand.CanExecute(null));

        vm.AcknowledgeVisibleAlarmsCommand.Execute(null);
        Assert.Equal(3, vm.ActiveAlarms.Count);
        Assert.DoesNotContain(vm.ActiveAlarms, a => a.EventId == "ev-info-1");
        Assert.Contains(vm.ActiveAlarms, a => a.EventId == "ev-warn-1");
        Assert.Contains(vm.ActiveAlarms, a => a.EventId == "ev-crit-1");
        Assert.Equal("ACK VISIBLE ALARMS", vm.AckVisibleAlarmsButtonLabel);
        Assert.False(vm.AcknowledgeVisibleAlarmsCommand.CanExecute(null));

        // Top-menu AcknowledgeAllAlarmsCommand clears ALL remaining alarms regardless of active filter.
        vm.AcknowledgeAllAlarmsCommand.Execute(null);
        Assert.Empty(vm.ActiveAlarms);
        Assert.Equal(4, session.CurrentSnapshot.MasterHistory.Count(static e => e.InboxState == EventInboxState.SHELVED));
        session.SnapshotUpdated -= vm.ApplySnapshot;
    }

    [Fact]
    public void ControlRoomHelpWindow_AllWebsiteLinksPassAllowlist_AndResolveToExistingSiteFiles()
    {
        Assert.True(ControlRoomHelpWindow.IsAllowedHelpUrl("https://windparksim.com/guide/index.html"));
        Assert.False(ControlRoomHelpWindow.IsAllowedHelpUrl("http://windparksim.com/guide/index.html"));
        Assert.False(ControlRoomHelpWindow.IsAllowedHelpUrl("https://evil.example/guide/index.html"));
        Assert.False(ControlRoomHelpWindow.IsAllowedHelpUrl("javascript:alert(1)"));

        string dataDir = MapPresetLoader.LocateDataDirectory();
        string repoRoot = Directory.GetParent(dataDir)!.FullName;
        string xamlPath = Path.Combine(repoRoot, "src", "ui", "ControlRoomHelpWindow.xaml");
        string xaml = File.ReadAllText(xamlPath);

        var matches = Regex.Matches(xaml, @"Tag=""(https://windparksim\.com/[^""]+)""");
        Assert.True(matches.Count >= 18, $"Expected top bar + per-card links in ControlRoomHelpWindow.xaml, found {matches.Count}.");

        foreach (Match m in matches)
        {
            string url = m.Groups[1].Value;
            Assert.True(ControlRoomHelpWindow.IsAllowedHelpUrl(url), $"Disallowed help URL: {url}");
            var uri = new Uri(url);
            string relPath = uri.AbsolutePath.TrimStart('/').Replace('/', Path.DirectorySeparatorChar);
            string siteFile = Path.Combine(repoRoot, "site", relPath);
            Assert.True(File.Exists(siteFile), $"Help link '{url}' missing backing file '{siteFile}'.");
        }
    }

    [Fact]
    public async Task BessGridControlViewModel_RejectedDieselStart_RevertsAfterHoldWithoutNewTick_AndDoesNotRetrigger()
    {
        await using var session = await CreateSessionWithAlarmsAsync();
        var baseSnap = session.CurrentSnapshot;
        var rejectedReceipt = new ActiveActuatorRecord(
            ActionBtnTag: "ACTION_BTN:AUX:UNIT_MODE:START_RUN",
            CommandType: CommandType.SET_AUX_UNIT_MODE,
            Kind: ActionButtonKind.STATEFUL,
            TargetEntityId: "GEN-001",
            MutexGroupKey: "GEN-001:UNIT_MODE",
            ProgressState: ActuatorProgressState.REJECTED,
            StartedTick: baseSnap.Tick,
            CompletedTick: baseSnap.Tick,
            StatusMessage: "GEN-001 failed to start.");
        var rejectedSnap = baseSnap with
        {
            PlantBessGrid = baseSnap.PlantBessGrid with
            {
                IsDieselBuilt = true,
                DieselOperatingMode = AuxUnitOperatingMode.AUTO_STANDBY
            },
            ActiveActuators = [rejectedReceipt]
        };

        var vm = new BessGridControlViewModel(session);
        vm.RefreshFromSnapshot(rejectedSnap);

        var genRow = vm.Feeders.Single(f => string.Equals(f.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(ActionButtonLifecycleState.REJECTED, genRow.ModeStartActionState);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, genRow.ModeAutoActionState);

        // Wait past the 1.0s IEC 60073 rejection hold with NO new simulation tick.
        await Task.Delay(ScadaActionButtonTracker.RejectionHoldDuration + TimeSpan.FromMilliseconds(200));

        // StatesChanged refreshes automatically (in headless unit tests with no message pump, also verify explicit RefreshFromSnapshot does not re-insert!).
        vm.RefreshFromSnapshot(rejectedSnap);
        genRow = vm.Feeders.Single(f => string.Equals(f.AssetId, "GEN-001", StringComparison.OrdinalIgnoreCase));
        Assert.Equal(ActionButtonLifecycleState.IDLE, genRow.ModeStartActionState);
        Assert.Equal(ActionButtonLifecycleState.CONFIRMED_SELECTED, genRow.ModeAutoActionState);

        // Verify Cleanup() unsubscribes cleanly without throwing.
        vm.Cleanup();
        session.ActionButtons.Reset();
    }
}
