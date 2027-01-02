using System.Collections.Immutable;
using System.Text.Json.Nodes;
using WindPark.Adapters.Catalog;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;
using WindPark.Contracts.Supervision;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.Engines.Chaos;
using WindPark.Engines.PlantBessGrid;
using WindPark.Engines.TurbineSubsystems;
using WindPark.Engines.WeatherSite;
using WindPark.Engines.WorkFleetEmergency;
using WindPark.Persistence;
using Xunit;

namespace WindPark.Tests;

public sealed class EventTaxonomyAndMasterHistoryTests
{
    private static SimulationSessionHost CreateLiveSession(SaveSessionBuffers? restoredBuffers = null)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 9.0, startupSeed: 424242UL);
        ISimulationEngine[] engines =
        [
            new WeatherSiteEngine(),
            new ChaosEngine(),
            new TurbineSubsystemsEngine(),
            new WorkFleetEmergencyEngine(),
            new PlantBessGridEngine()
        ];
        var orch = new SimulationOrchestrator(424242UL, 1, world, engines, enforceWallClockWatchdog: false);
        return new SimulationSessionHost(
            bundle.Map.DisplayName,
            orch,
            bundle.Map.MapId,
            restoredBuffers: restoredBuffers,
            autosaveIntervalTicks: 0);
    }

    [Fact]
    public async Task SevenLaneRetention_IsolatesOpLogFloods_PreservesShiftNotesAlertsAndMessages_AndMaintainsMonotonicSequenceIds()
    {
        await using var session = CreateLiveSession();

        // 1. Add 5 protected operator shift notes (Lane 7: MILESTONE_NOTE)
        for (int i = 1; i <= 5; i++)
        {
            var noteRes = session.SubmitCommand(new CommandEnvelope(
                CommandId: $"cmd-note-{i}",
                IssuedAtTick: session.CurrentSnapshot.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.PLANT_BESS_GRID,
                TargetEntityId: "TUR-001",
                CommandType: CommandType.ADD_OPERATIONAL_LOG_NOTE,
                Payload: new Dictionary<string, string> { ["note"] = $"Protected Shift Handover Note #{i}" }));
            Assert.True(noteRes.IsValid);
        }

        // 2. Inject a startup welcome Alert (Lane 1) and an active Message (Lane 3)
        var injectedAlert = session.TryInjectStartupWelcomeAlarm(
            ScadaEventEmitter.SessionUi.EmitAltSysWelcomeWalkthrough(
                sourceEngine: EngineId.PLANT_BESS_GRID,
                eventId: "welcome-scada-100",
                tick: 0,
                targetEntityId: "PLANT-WIDE",
                plantName: "Texas High Plains"));
        Assert.NotNull(injectedAlert);

        // 3. Flood 650 simulation-state-mutating commands (Lane 5: NoticePriority.OP_LOG, cap 300)
        for (int i = 1; i <= 650; i++)
        {
            int pct = 70 + (i % 30);
            var cmdRes = session.SubmitCommand(new CommandEnvelope(
                CommandId: $"cmd-derate-{i}",
                IssuedAtTick: session.CurrentSnapshot.Tick,
                Issuer: CommandIssuer.PLAYER_OPERATOR,
                TargetEngine: EngineId.TURBINE_SUBSYSTEMS,
                TargetEntityId: "TUR-001",
                CommandType: CommandType.SET_TURBINE_DERATE_CAP,
                Payload: new Dictionary<string, string> { ["derateCapPct"] = pct.ToString() }));
            Assert.True(cmdRes.IsValid);
        }

        var snap = session.CurrentSnapshot;
        var history = snap.SafeMasterHistory;

        // OpLog lane wrapped at MaxNoticeOpLog (300), while ALL 5 protected shift notes + session init milestone + active alert survived!
        int opLogCount = history.Count(static e => e.Channel == EventChannel.NOTICE && e.Notice?.NoticePriority == NoticePriority.OP_LOG);
        Assert.Equal(SimulationSessionHost.MaxNoticeOpLog, opLogCount);

        var milestoneNotes = history
            .Where(static e => e.Channel == EventChannel.NOTICE && e.Notice?.NoticeTag == NoticeTag.OPERATOR_NOTE)
            .ToList();
        Assert.Equal(5, milestoneNotes.Count);
        Assert.Contains(snap.SafeActiveAlerts, static a => a.EventId == "welcome-scada-100");

        // MasterHistory is strictly sorted by monotonic SequenceId descending with zero duplicates.
        for (int i = 1; i < history.Count; i++)
        {
            Assert.True(
                history[i - 1].SequenceId > history[i].SequenceId,
                $"Expected descending monotonic SequenceId at index {i}: {history[i - 1].SequenceId} vs {history[i].SequenceId}");
        }
    }

    [Fact]
    public async Task SilentInboxShelveArchiveAndRestore_UpdateInboxStateAndTimestamps_WithoutEmittingOpLogNoise()
    {
        var seedAlert = ScadaEventEmitter.SessionUi.EmitAltSysLegacyMigrated(
            sourceEngine: EngineId.TURBINE_SUBSYSTEMS,
            eventId: "alt-test-1",
            tick: 5,
            targetEntityId: "TUR-001",
            rawText: "TUR-001: Gearbox oil temperature warning.",
            severity: AlarmSeverity.WARNING,
            alarmCodeOverride: "GEAR-201") with { SequenceId = 10 };

        var seedMsg = ScadaEventEmitter.SessionUi.EmitMsgSysLegacyMigrated(
            sourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            eventId: "msg-test-1",
            tick: 6,
            targetEntityId: "TUR-001",
            rawText: "PLT-01 staged at TUR-001 requesting LOTO-200.",
            urgency: MessageUrgency.PRIORITY,
            senderIdOverride: "PLT-01",
            referenceCodeOverride: "LOTO-200") with { SequenceId = 11 };

        var buffers = SaveGameMigrator.CreateEmptySessionBuffers() with
        {
            EventQueues = SaveEventQueueBuffers.Empty with
            {
                NextEventSequenceId = 12,
                ActiveAlerts = [seedAlert],
                ActiveMessages = [seedMsg]
            }
        };

        await using var session = CreateLiveSession(buffers);
        int initialOpLogCount = session.CurrentSnapshot.SafeMasterHistory.Count(
            static e => e.Channel == EventChannel.NOTICE && e.Notice?.NoticePriority == NoticePriority.OP_LOG);
        Assert.Equal(0, initialOpLogCount);

        // Shelve alert + archive message
        Assert.True(session.SubmitCommand(new CommandEnvelope(
            "ack-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, null,
            CommandType.ACKNOWLEDGE_ALARM, new Dictionary<string, string> { ["eventIds"] = "alt-test-1,msg-test-1" })).IsValid);

        var afterShelve = session.CurrentSnapshot;
        Assert.Empty(afterShelve.SafeActiveAlerts);
        Assert.Empty(afterShelve.SafeActiveMessages);

        var histAlert = Assert.Single(afterShelve.SafeMasterHistory, static e => e.EventId == "alt-test-1");
        Assert.Equal(EventInboxState.SHELVED, histAlert.InboxState);
        Assert.Equal(0L, histAlert.Alert?.ShelvedAtTick);
        Assert.Equal(10L, histAlert.SequenceId); // SequenceId preserved!

        var archMsg = Assert.Single(afterShelve.SafeMasterHistory, static e => e.EventId == "msg-test-1");
        Assert.Equal(EventInboxState.ARCHIVED, archMsg.InboxState);
        Assert.Equal(0L, archMsg.Message?.ArchivedAtTick);
        Assert.Equal(11L, archMsg.SequenceId);

        // Zero OP_LOG entries emitted by inbox shelving/archiving!
        Assert.Equal(0, afterShelve.SafeMasterHistory.Count(
            static e => e.Channel == EventChannel.NOTICE && e.Notice?.NoticePriority == NoticePriority.OP_LOG));

        // Restore both from Master History
        Assert.True(session.SubmitCommand(new CommandEnvelope(
            "rest-1", 0, CommandIssuer.PLAYER_OPERATOR, EngineId.PLANT_BESS_GRID, null,
            CommandType.REACTIVATE_ALARM, new Dictionary<string, string> { ["restoreAll"] = "true" })).IsValid);

        var afterRestore = session.CurrentSnapshot;
        var restoredAlert = Assert.Single(afterRestore.SafeActiveAlerts);
        Assert.Equal(EventInboxState.ACTIVE, restoredAlert.InboxState);
        Assert.Null(restoredAlert.Alert?.ShelvedAtTick);

        var restoredMsg = Assert.Single(afterRestore.SafeActiveMessages);
        Assert.Equal(EventInboxState.ACTIVE, restoredMsg.InboxState);
        Assert.Null(restoredMsg.Message?.ArchivedAtTick);

        Assert.Equal(0, afterRestore.SafeMasterHistory.Count(
            static e => e.Channel == EventChannel.NOTICE && e.Notice?.NoticePriority == NoticePriority.OP_LOG));
    }

    [Fact]
    public async Task UrgentUnreadMessages_PinAboveNewerRoutineMessages_UntilMarkedRead()
    {
        var urgentOlder = ScadaEventEmitter.SessionUi.EmitMsgSysLegacyMigrated(
            sourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            eventId: "msg-urgent-older",
            tick: 10,
            targetEntityId: "TUR-007",
            rawText: "PLT-02 emergency harness rescue radio call at TUR-007.",
            urgency: MessageUrgency.URGENT,
            senderIdOverride: "PLT-02",
            referenceCodeOverride: "EMS-911") with { SequenceId = 5, IsRead = false };

        var routineNewer = ScadaEventEmitter.SessionUi.EmitMsgSysLegacyMigrated(
            sourceEngine: EngineId.WORK_FLEET_EMERGENCY,
            eventId: "msg-routine-newer",
            tick: 25,
            targetEntityId: "TUR-002",
            rawText: "PLT-01 completed routine inspection at TUR-002.",
            urgency: MessageUrgency.ROUTINE,
            senderIdOverride: "PLT-01",
            referenceCodeOverride: "INSP-106") with { SequenceId = 20, IsRead = false };

        var buffers = SaveGameMigrator.CreateEmptySessionBuffers() with
        {
            EventQueues = SaveEventQueueBuffers.Empty with
            {
                NextEventSequenceId = 21,
                ActiveMessages = [routineNewer, urgentOlder]
            }
        };

        await using var session = CreateLiveSession(buffers);
        var msgsBeforeRead = session.CurrentSnapshot.SafeActiveMessages;
        Assert.Equal(2, msgsBeforeRead.Count);
        Assert.Equal("msg-urgent-older", msgsBeforeRead[0].EventId); // Pinned first while unread!
        Assert.Equal(1, session.CurrentSnapshot.PlantKpis.UnreadUrgentMessageCount);

        // Once operator reads the URGENT message, chronological SequenceId order resumes.
        Assert.True(session.MarkEventRead("msg-urgent-older"));
        var msgsAfterRead = session.CurrentSnapshot.SafeActiveMessages;
        Assert.Equal("msg-routine-newer", msgsAfterRead[0].EventId);
        Assert.Equal("msg-urgent-older", msgsAfterRead[1].EventId);
        Assert.Equal(0, session.CurrentSnapshot.PlantKpis.UnreadUrgentMessageCount);
    }

    [Fact]
    public void Legacy080SaveJson_MigratesAlarmsMessagesAndOperationalLog_IntoSevenLanesLosslessly()
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, "texas-high-plains");
        var world = MapPresetLoader.CreateInitialWorld(bundle, initialWindSpeedMps: 8.5, startupSeed: 99UL);

        var currentDoc = new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "legacy-080-events",
            MapId: bundle.Map.MapId,
            SavedAtIso: "2027-01-01T00:00:00Z",
            MasterSeed: 99UL,
            CurrentTick: 120,
            State: world,
            HistorianSummary: new SaveHistorianSummary(120, 0),
            SessionBuffers: SaveGameMigrator.CreateEmptySessionBuffers());

        var root = JsonNode.Parse(SaveGameSerializer.Serialize(currentDoc))!.AsObject();
        root["schemaVersion"] = "0.8.0";
        var sb = root["sessionBuffers"]!.AsObject();
        sb.Remove("eventQueues");

        sb["activeAlarms"] = JsonNode.Parse("""
            [
              {
                "eventId": "ev-loto-msg",
                "tick": 95,
                "sourceEngine": "WORK_FLEET_EMERGENCY",
                "targetEntityId": "TUR-002",
                "eventType": "CREW_LOTO_REQUESTED",
                "severity": "INFO",
                "visibility": "PLAYER_SCADA",
                "alarmCode": "LOTO-200",
                "summary": "PLT-01 staged at TUR-002 requesting Turbine LOTO."
              },
              {
                "eventId": "ev-gear-warn",
                "tick": 80,
                "sourceEngine": "TURBINE_SUBSYSTEMS",
                "targetEntityId": "TUR-001",
                "eventType": "TURBINE_THERMAL_WARNING",
                "severity": "WARNING",
                "visibility": "PLAYER_SCADA",
                "alarmCode": "GEAR-201",
                "summary": "TUR-001: Gearbox oil temperature 91.5 C."
              }
            ]
            """);

        sb["acknowledgedAlarms"] = JsonNode.Parse("""
            [
              {
                "acknowledgedAtTick": 70,
                "alarm": {
                  "eventId": "ev-acked-1",
                  "tick": 50,
                  "sourceEngine": "PLANT_BESS_GRID",
                  "targetEntityId": "SUB-001",
                  "eventType": "FEEDER_ALERT",
                  "severity": "ADVISORY",
                  "visibility": "PLAYER_SCADA",
                  "alarmCode": "AUX-208",
                  "summary": "SUB-001: Auxiliary bus transfer advisory."
                }
              }
            ]
            """);

        sb["operationalLog"] = JsonNode.Parse("""
            [
              {
                "entryId": "oplog-2",
                "tick": 110,
                "dayNumber": 1,
                "minuteOfDay": 110,
                "category": "OPERATOR_NOTE",
                "actor": "Operator Note",
                "targetEntityId": "TUR-001",
                "summary": "Keep eye on TUR-001 sump oil trend."
              },
              {
                "entryId": "oplog-1",
                "tick": 30,
                "dayNumber": 1,
                "minuteOfDay": 30,
                "category": "COMMAND",
                "actor": "Operator",
                "targetEntityId": "TUR-001",
                "summary": "TUR-001: Spin-Up / Start Activated."
              }
            ]
            """);

        var migrated = SaveGameSerializer.Deserialize(root.ToJsonString());
        Assert.Equal("0.9.0", migrated.SchemaVersion);
        var q = migrated.SessionBuffers!.EventQueues!;
        Assert.NotNull(q);

        var activeAlert = Assert.Single(q.ActiveAlerts);
        Assert.Equal("ev-gear-warn", activeAlert.EventId);
        Assert.Equal("GEAR-201", activeAlert.AlarmCode);
        Assert.Equal("TUR-001: Gearbox oil temperature 91.5 C.", MessageCatalog.Default.FormatSummary(activeAlert));

        var activeMsg = Assert.Single(q.ActiveMessages);
        Assert.Equal("ev-loto-msg", activeMsg.EventId);
        Assert.Equal(MessageUrgency.PRIORITY, activeMsg.Message?.Urgency);
        Assert.Equal("PLT-01 staged at TUR-002 requesting Turbine LOTO.", MessageCatalog.Default.FormatSummary(activeMsg));

        var histAlert = Assert.Single(q.HistoricalAlerts);
        Assert.Equal("ev-acked-1", histAlert.EventId);
        Assert.Equal(EventInboxState.SHELVED, histAlert.InboxState);
        Assert.Equal(70L, histAlert.Alert?.ShelvedAtTick);

        var opLog = Assert.Single(q.NoticeOpLogQueue);
        Assert.Equal("TUR-001: Spin-Up / Start Activated.", MessageCatalog.Default.FormatSummary(opLog));

        var note = Assert.Single(q.NoticeMilestoneQueue);
        Assert.Equal(NoticeTag.OPERATOR_NOTE, note.Notice?.NoticeTag);
        Assert.Equal("Keep eye on TUR-001 sump oil trend.", MessageCatalog.Default.FormatSummary(note));
    }
}
