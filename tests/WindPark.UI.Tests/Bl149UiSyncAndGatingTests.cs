using System.Collections.Specialized;
using System.Windows.Controls;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI;
using WindPark.UI.Audio;
using WindPark.UI.Helpers;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

[Collection("WpfUi")]
public sealed class Bl149UiSyncAndGatingTests
{
    private static async Task<SimulationSessionHost> CreateSessionAsync(string mapId = "texas-high-plains", ulong seed = 149001UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.5);
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        return await Task.FromResult(new SimulationSessionHost(bundle.Map.DisplayName, orch, bundle.Map.MapId));
    }

    [Fact]
    public async Task HiddenTabs_DeferRefreshesUntilVisible_AndCatchUpSynchronouslyOnSelection()
    {
        await using var session = await CreateSessionAsync();
        using var vm = new ScadaMainViewModel(session, false);

        int initialOpLogCount = vm.OperationalLog.Count;
        int initialWoCount = vm.WorkOrders.Count;
        int initialInspCount = vm.Inspections.Count;
        int initialAckCount = vm.AcknowledgedAlarms.Count;
        Assert.NotEmpty(vm.ScadaSensors);
        Assert.Empty(vm.Watchlist);

        // Hide all 6 gated tabs.
        vm.SetOperationalTabsVisibility(
            sensors: false,
            watchlist: false,
            operationalLog: false,
            workOrders: false,
            inspections: false,
            alarmsHistory: false);

        // Mutate state across all 6 domains.
        session.SetSensorWatched("TUR-001-NAC-ANEM", true);
        session.AddCustomInspectionTracker("TUR-001", "BL-149 Hidden Tracker", InspectionTrackerType.SAFETY, 30);
        var noteEvent = ScadaEventEmitter.SessionUi.EmitNtcUiOperatorNote(
            sourceEngine: EngineId.PLANT_BESS_GRID,
            eventId: "oplog-bl149-hidden",
            tick: 10,
            targetEntityId: "TUR-001",
            noteText: "Hidden-tab test entry",
            actorId: "Operator") with
        {
            SequenceId = 998,
            InboxState = EventInboxState.LOG_ONLY
        };
        var addedWo = new WorkOrderRecord(
            "WO-BL149-1",
            "TUR-001",
            WorkOrderSubsystem.DRIVETRAIN_GEARBOX,
            WorkOrderType.PREVENTIVE,
            WorkSchedulingMode.PLANNED_WINDOW,
            WorkOrderStatus.SCHEDULED,
            true,
            30,
            500,
            ArrivalSequence: 999,
            CreatedAtTick: 10);
        var baseAckAlarm = TestEventFactory.Create(
            EventId: "evt-bl149-ack",
            Tick: 9,
            SourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            TargetEntityId: "TUR-001",
            EventType: "TEST_ACK",
            Severity: AlarmSeverity.ADVISORY,
            Visibility: EventVisibility.PLAYER_SCADA,
            AlarmCode: "INFO-149",
            Summary: "Acknowledged while hidden");

        var shelvedHistoryEvent = baseAckAlarm with
        {
            SequenceId = 999,
            InboxState = EventInboxState.SHELVED,
            LastUpdatedTick = 10,
            Alert = baseAckAlarm.Alert is not null ? baseAckAlarm.Alert with { ShelvedAtTick = 10 } : null
        };

        var updatedSnap = session.CurrentSnapshot with
        {
            Tick = 10,
            HistoryVersion = session.CurrentSnapshot.HistoryVersion + 1,
            WorkEmergency = session.CurrentSnapshot.WorkEmergency with
            {
                WorkOrders = [addedWo, .. (session.CurrentSnapshot.WorkEmergency.WorkOrders ?? [])]
            },
            MasterHistory = [shelvedHistoryEvent, noteEvent, .. session.CurrentSnapshot.SafeMasterHistory]
        };

        vm.ApplySnapshot(updatedSnap);

        // None of the 5 hidden left-rail tabs should have updated yet.
        Assert.False(vm.ScadaSensors.Single(s => s.SensorId == "TUR-001-NAC-ANEM").IsWatched);
        Assert.Empty(vm.Watchlist);
        Assert.Equal(initialOpLogCount, vm.OperationalLog.Count);
        Assert.Equal(initialWoCount, vm.WorkOrders.Count);
        Assert.Equal(initialInspCount, vm.Inspections.Count);
        // Rev 6 / BL-184: Master History (shelved alert + operator note) stays live in the 40px Alerts Browser header at all times.
        Assert.Equal(initialAckCount + 2, vm.AcknowledgedAlarms.Count);

        // Reveal each tab one by one and confirm immediate synchronous catch-up.
        vm.SetOperationalTabsVisibility(true, false, false, false, false, false);
        Assert.True(vm.ScadaSensors.Single(s => s.SensorId == "TUR-001-NAC-ANEM").IsWatched);
        Assert.Empty(vm.Watchlist);

        vm.SetOperationalTabsVisibility(false, true, false, false, false, false);
        Assert.Single(vm.Watchlist);
        Assert.Equal("TUR-001-NAC-ANEM", vm.Watchlist[0].TargetId);

        vm.SetOperationalTabsVisibility(false, false, true, false, false, false);
        Assert.Equal("oplog-bl149-hidden", vm.OperationalLog[0].EntryId);

        vm.SetOperationalTabsVisibility(false, false, false, true, false, false);
        Assert.Contains(vm.WorkOrders, w => w.WorkOrderId == "WO-BL149-1");

        vm.SetOperationalTabsVisibility(false, false, false, false, true, false);
        Assert.Contains(vm.Inspections, i => i.Description == "BL-149 Hidden Tracker");

        vm.SetOperationalTabsVisibility(false, false, false, false, false, true);
        Assert.Equal("evt-bl149-ack", vm.AcknowledgedAlarms[0].EventId);
    }

    [Fact]
    public async Task PrependAwareSync_AtCapacity_EmitsSingleRemoveAndInsertZero_AndHandlesMiddleRemoval()
    {
        await using var session = await CreateSessionAsync();
        using var vm = new ScadaMainViewModel(session, false);

        // 1. OperationalLog: seed 300 operational notices (newest-first: oplog-300 .. oplog-1).
        static EventEnvelope MakeLeftRailNotice(int idx) =>
            ScadaEventEmitter.SessionUi.EmitNtcSysLegacyMigrated(
                sourceEngine: EngineId.PLANT_BESS_GRID,
                eventId: $"oplog-{idx}",
                tick: idx,
                targetEntityId: "TUR-001",
                rawText: $"TUR-001: Entry {idx}",
                noticeTag: NoticeTag.PLANT_STATE,
                noticePriority: NoticePriority.OPERATIONAL,
                actorKind: NoticeActorKind.SCADA_SYSTEM) with
            {
                SequenceId = idx,
                InboxState = EventInboxState.LOG_ONLY
            };

        var initialLog = Enumerable.Range(1, 300)
            .Reverse()
            .Select(MakeLeftRailNotice)
            .ToList();
        long baseVer = session.CurrentSnapshot.HistoryVersion + 1;
        var snap1 = session.CurrentSnapshot with { HistoryVersion = baseVer, MasterHistory = initialLog };
        vm.ApplySnapshot(snap1);
        var retainedRow = vm.OperationalLog[0];

        var opEvents = new List<NotifyCollectionChangedEventArgs>();
        vm.OperationalLog.CollectionChanged += (_, e) => opEvents.Add(e);

        var nextLog = new List<EventEnvelope>(300) { MakeLeftRailNotice(301) };
        nextLog.AddRange(initialLog.Take(299));
        vm.ApplySnapshot(snap1 with { HistoryVersion = baseVer + 1, MasterHistory = nextLog });

        Assert.DoesNotContain(opEvents, e => e.Action is NotifyCollectionChangedAction.Reset or NotifyCollectionChangedAction.Replace);
        Assert.Equal(2, opEvents.Count);
        Assert.Equal(NotifyCollectionChangedAction.Remove, opEvents[0].Action);
        Assert.Equal(299, opEvents[0].OldStartingIndex);
        Assert.Equal(NotifyCollectionChangedAction.Add, opEvents[1].Action);
        Assert.Equal(0, opEvents[1].NewStartingIndex);
        Assert.Equal("oplog-301", vm.OperationalLog[0].EntryId);
        Assert.Same(retainedRow, vm.OperationalLog[1]);

        // 2. AcknowledgedAlarms (MasterHistory): seed 200 entries -> prepend 1 -> 1 Remove(199) + 1 Insert(0), preserving object identity.
        static EventEnvelope MakeShelvedAlert(int idx)
        {
            var al = TestEventFactory.Create($"ack-{idx}", idx, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "TEST", AlarmSeverity.ADVISORY, EventVisibility.PLAYER_SCADA, $"I-{idx}", $"Ack {idx}");
            return al with
            {
                SequenceId = 1000 + idx,
                InboxState = EventInboxState.SHELVED,
                LastUpdatedTick = idx,
                Alert = al.Alert is not null ? al.Alert with { ShelvedAtTick = idx } : null
            };
        }

        var initialAck = Enumerable.Range(1, 200)
            .Reverse()
            .Select(MakeShelvedAlert)
            .ToList();
        var ackSnap1 = session.CurrentSnapshot with { HistoryVersion = baseVer + 2, MasterHistory = initialAck };
        vm.ApplySnapshot(ackSnap1);
        var retainedAckRow = vm.AcknowledgedAlarms[0];

        var ackEvents = new List<NotifyCollectionChangedEventArgs>();
        vm.AcknowledgedAlarms.CollectionChanged += (_, e) => ackEvents.Add(e);

        var nextAck = new List<EventEnvelope>(200) { MakeShelvedAlert(201) };
        nextAck.AddRange(initialAck.Take(199));
        vm.ApplySnapshot(ackSnap1 with { HistoryVersion = baseVer + 3, MasterHistory = nextAck });

        Assert.DoesNotContain(ackEvents, e => e.Action is NotifyCollectionChangedAction.Reset or NotifyCollectionChangedAction.Replace);
        Assert.Equal(2, ackEvents.Count);
        Assert.Equal(NotifyCollectionChangedAction.Remove, ackEvents[0].Action);
        Assert.Equal(199, ackEvents[0].OldStartingIndex);
        Assert.Equal(NotifyCollectionChangedAction.Add, ackEvents[1].Action);
        Assert.Equal(0, ackEvents[1].NewStartingIndex);
        Assert.Same(retainedAckRow, vm.AcknowledgedAlarms[1]);

        // 3. ActiveAlarms: prepend preserves SelectedAlarm & IsRead; middle removal emits 1 Remove without Reset/Replace.
        var a1 = TestEventFactory.Create("act-1", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "TEST", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "W-1", "One");
        var a2 = TestEventFactory.Create("act-2", 2, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "TEST", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "W-2", "Two");
        var a3 = TestEventFactory.Create("act-3", 3, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "TEST", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "W-3", "Three");
        var activeSnap1 = session.CurrentSnapshot with { ActiveAlerts = [a2, a1] };
        vm.ApplySnapshot(activeSnap1);
        var selectedRef = vm.ActiveAlarms[0];
        vm.SelectedAlarm = selectedRef;
        Assert.True(selectedRef.IsRead);

        var actEvents = new List<NotifyCollectionChangedEventArgs>();
        vm.ActiveAlarms.CollectionChanged += (_, e) => actEvents.Add(e);

        vm.ApplySnapshot(activeSnap1 with { ActiveAlerts = [a3, a2, a1] });
        Assert.DoesNotContain(actEvents, e => e.Action is NotifyCollectionChangedAction.Reset or NotifyCollectionChangedAction.Replace);
        Assert.Single(actEvents);
        Assert.Equal(NotifyCollectionChangedAction.Add, actEvents[0].Action);
        Assert.Equal(0, actEvents[0].NewStartingIndex);
        Assert.Same(selectedRef, vm.ActiveAlarms[1]);
        Assert.Same(selectedRef, vm.SelectedAlarm);
        Assert.True(vm.ActiveAlarms[1].IsRead);

        actEvents.Clear();
        vm.ApplySnapshot(activeSnap1 with { ActiveAlerts = [a3, a1] });
        Assert.DoesNotContain(actEvents, e => e.Action is NotifyCollectionChangedAction.Reset or NotifyCollectionChangedAction.Replace);
        Assert.Single(actEvents);
        Assert.Equal(NotifyCollectionChangedAction.Remove, actEvents[0].Action);
        Assert.Equal(1, actEvents[0].OldStartingIndex);
    }

    [Fact]
    public async Task MutableSensorAndWatchlistRows_UpdateInPlaceWithZeroReplaceEvents_AndBatchAlertCounts()
    {
        // Verify SensorAlertHistoryStore batched lookup parity.
        var alertStore = new SensorAlertHistoryStore();
        Assert.Empty(alertStore.GetTotalAlertCounts());
        var ev1 = TestEventFactory.Create("e1", 1, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "GEARBOX_OIL_TEMP", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "GBX-204", "Warm oil");
        var ev2 = TestEventFactory.Create("e2", 2, EngineId.TURBINE_SUBSYSTEMS, "TUR-001", "GEARBOX_OIL_TEMP", AlarmSeverity.WARNING, EventVisibility.PLAYER_SCADA, "GBX-204", "Hotter oil");
        alertStore.RecordEvent(ev1, 1, 60);
        alertStore.RecordEvent(ev2, 1, 61);
        var counts = alertStore.GetTotalAlertCounts();
        Assert.Equal(2, counts["TUR-001-OIL-TEMP"]);
        Assert.Equal(alertStore.GetHistory("TUR-001-OIL-TEMP").TotalAlertCount, counts["TUR-001-OIL-TEMP"]);

        await using var session = await CreateSessionAsync();
        session.SetSensorWatched("TUR-001-OIL-TEMP", true);
        using var vm = new ScadaMainViewModel(session, false);

        var sensorRow = vm.ScadaSensors.Single(s => s.SensorId == "TUR-001-OIL-TEMP");
        var watchRow = vm.Watchlist.Single(w => w.TargetId == "TUR-001-OIL-TEMP");
        string initialReading = watchRow.LiveReadingDisplay;

        var sensorCollectionEvents = new List<NotifyCollectionChangedEventArgs>();
        var watchCollectionEvents = new List<NotifyCollectionChangedEventArgs>();
        vm.ScadaSensors.CollectionChanged += (_, e) => sensorCollectionEvents.Add(e);
        vm.Watchlist.CollectionChanged += (_, e) => watchCollectionEvents.Add(e);

        var sensorPropChanges = new List<string?>();
        var watchPropChanges = new List<string?>();
        sensorRow.PropertyChanged += (_, e) => sensorPropChanges.Add(e.PropertyName);
        watchRow.PropertyChanged += (_, e) => watchPropChanges.Add(e.PropertyName);

        // Enable Alerts / Faults Only filter to verify reactive view refresh when live state flips.
        vm.SensorsAlertsOnly = true;
        Assert.DoesNotContain(sensorRow, vm.ScadaSensorsView.Cast<ScadaSensorRowItem>());

        var t0 = session.CurrentSnapshot.TurbineFleet.Turbines[0];
        var hotTurbine = t0 with
        {
            Telemetry = t0.SafeTelemetry with { GearboxOilTempC = 96.5 }
        };
        var hotSnap = session.CurrentSnapshot with
        {
            Tick = 5,
            TurbineFleet = session.CurrentSnapshot.TurbineFleet with
            {
                Turbines = [hotTurbine, .. session.CurrentSnapshot.TurbineFleet.Turbines.Skip(1)]
            }
        };
        vm.ApplySnapshot(hotSnap);

        // Zero collection churn, preserved object identities, live INotifyPropertyChanged updates.
        Assert.Empty(sensorCollectionEvents);
        Assert.Empty(watchCollectionEvents);
        Assert.Same(sensorRow, vm.ScadaSensors.Single(s => s.SensorId == "TUR-001-OIL-TEMP"));
        Assert.Same(watchRow, vm.Watchlist.Single(w => w.TargetId == "TUR-001-OIL-TEMP"));
        Assert.NotEqual(initialReading, watchRow.LiveReadingDisplay);
        Assert.Contains(nameof(WatchlistRowItem.LiveReadingDisplay), watchPropChanges);
        Assert.Contains(nameof(ScadaSensorRowItem.IsAlertOrFault), sensorPropChanges);
        Assert.True(sensorRow.IsAlertOrFault);
        Assert.Contains(sensorRow, vm.ScadaSensorsView.Cast<ScadaSensorRowItem>());
    }

    [Fact]
    public async Task MainWindow_AttachSession_SyncsOperationalTabVisibility_AndDeepLinkOverridesGate()
    {
        await using var session = await CreateSessionAsync();

        WpfTestStaRunner.Run(() =>
        {
            using var audio = new ScadaAudioService(enableDispatcherTimer: false, suppressAllPlayback: true);
            var standby = new StandbySimulationSessionHost();
            var win = new MainWindow(standby, enableDebugTags: false, audioService: audio);
            try
            {
                var tabs = Assert.IsType<TabControl>(win.FindName("WP_TABS_CONTROL"));
                var sensorsTab = Assert.IsType<TabItem>(win.FindName("WP_TAB_SENSORS"));
                var matrixTab = Assert.IsType<TabItem>(win.FindName("WP_TAB_MATRIX"));
                tabs.SelectedItem = matrixTab;

                win.AttachSession(session, autoStartSession: false);
                var vm = Assert.IsType<ScadaMainViewModel>(win.DataContext);
                Assert.Same(matrixTab, tabs.SelectedItem);

                // Sensors tab is hidden after AttachSession, so watching a sensor defers updating ScadaSensors.
                session.SetSensorWatched("TUR-001-NAC-ANEM", true);
                vm.ApplySnapshot(session.CurrentSnapshot);
                Assert.False(vm.ScadaSensors.Single(s => s.SensorId == "TUR-001-NAC-ANEM").IsWatched);

                // Deep-link filter forces Sensors visible and catches up immediately.
                win.OpenFilteredSensors(new SensorFilterNavigationRequest("TUR-001", "yaw"));
                Assert.Same(sensorsTab, tabs.SelectedItem);
                Assert.True(vm.ScadaSensors.Single(s => s.SensorId == "TUR-001-NAC-ANEM").IsWatched);
            }
            finally
            {
                win.Close();
            }
        });
    }
}
