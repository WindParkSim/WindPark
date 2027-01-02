using WindPark.Adapters.Catalog;
using WindPark.Contracts.Common;
using WindPark.Contracts.Runtime;
using WindPark.Persistence;

namespace WindPark.Adapters.Session;

/// <summary>
/// 7-lane priority-isolated event retention queues, globally monotonic sequenceId stamping,
/// conditionKey in-place deduplication, URGENT unread message top-pinning, and copy-on-write
/// historyVersion snapshot projections (BL-184).
/// </summary>
public sealed partial class SimulationSessionHost
{
    public const int MaxActiveAlerts = 250;
    public const int MaxHistoricalAlerts = 200;
    public const int MaxActiveMessages = 250;
    public const int MaxArchivedMessages = 200;
    public const int MaxNoticeOpLog = 300;
    public const int MaxNoticeOperational = 200;
    public const int MaxNoticeMilestone = 100;

    private readonly List<EventEnvelope> _activeAlerts = new();
    private readonly List<EventEnvelope> _historicalAlerts = new();
    private readonly List<EventEnvelope> _activeMessages = new();
    private readonly List<EventEnvelope> _archivedMessages = new();
    private readonly List<EventEnvelope> _noticeOpLogQueue = new();
    private readonly List<EventEnvelope> _noticeOperationalQueue = new();
    private readonly List<EventEnvelope> _noticeMilestoneQueue = new();

    private long _nextEventSequenceId = 1L;
    private long _historyVersion = 1L;
    private long _cachedProjectionVersion = -1L;

    private IReadOnlyList<EventEnvelope> _cachedActiveAlerts = Array.Empty<EventEnvelope>();
    private IReadOnlyList<EventEnvelope> _cachedActiveMessages = Array.Empty<EventEnvelope>();
    private IReadOnlyList<EventEnvelope> _cachedMasterHistory = Array.Empty<EventEnvelope>();

    // Transitional Wave 1 projections kept synced on mutation only until Wave 2D deletes legacy snapshot properties.
    private IReadOnlyList<EventEnvelope> _cachedLegacyActiveAlarms = Array.Empty<EventEnvelope>();
    private IReadOnlyList<AcknowledgedAlarmRecord> _cachedLegacyAcknowledged = Array.Empty<AcknowledgedAlarmRecord>();
    private IReadOnlyList<OperationalLogEntry> _cachedLegacyOperationalLog = Array.Empty<OperationalLogEntry>();

    private static readonly HashSet<string> LegacyHumanMessageEventTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "CREW_LOTO_REQUESTED",
        "WORK_ORDER_CREW_ENTERED",
        "WORK_ORDER_CREW_CLEAR",
        "DIESEL_GEN_INSPECTION_REPORT",
        "BLADE_DRONE_INSPECTION_REPORT",
        "INSPECTION_REPORT_READY",
        "YAW_BATTERY_TEST_COMPLETED",
        "POST_INCIDENT_INSPECTION_REPORT",
        "SECURITY_TEST_INSPECTION_REPORT",
        "SECURITY_PATROL_ALL_CLEAR",
        "SECURITY_SENTRY_COMPLETED",
        "PARTS_SHIPMENT_ARRIVED",
        "CRANE_MOBILIZED_ON_SITE",
        "CRANE_WEATHER_CLEAR",
        "ROUTINE_INSPECTION_CANCELLED_WEATHER",
        "CREW_TRANSIT_FRICTION"
    };

    private static readonly HashSet<string> LegacyNoticeOnlyEventTypes = new(StringComparer.OrdinalIgnoreCase)
    {
        "TURBINE_LOTO_ENGAGED",
        "TURBINE_LOTO_REMOVED",
        "ELECTRICAL_LOTO_ENGAGED",
        "ELECTRICAL_LOTO_REMOVED",
        "WORK_ORDER_CREATED",
        "WORK_ORDER_APPROVED",
        "WORK_ORDER_PRIORITY_UPDATED",
        "WORK_ORDER_CANCELLED",
        "WORK_ORDER_METADATA_UPDATED",
        "WORK_ORDER_COMPLETED",
        "AUTHORIZED_CREW_PACS_ENTRY",
        "AUTHORIZED_CREW_PACS_EXIT",
        "CREW_PACS_ACCESS",
        "PIDS_ZONE_REARMED",
        "PACS_REMOTE_RELOCK",
        "PACS_ACCESS_LOCKDOWN_CLEARED",
        "AVIAN_CURTAILMENT_POLICY_UPDATED",
        "BAT_CURTAILMENT_POLICY_UPDATED",
        "CRANE_RELEASED",
        "ISO_AGC_CURTAILMENT_NOTICE",
        "TRANSMISSION_CONGESTION_NOTICE"
    };

    public bool MarkEventRead(string eventId)
    {
        if (string.IsNullOrWhiteSpace(eventId))
        {
            return false;
        }

        ScadaSnapshot? updated = null;
        lock (_bufferLock)
        {
            bool changed = false;
            int aIdx = _activeAlerts.FindIndex(a => string.Equals(a.EventId, eventId, StringComparison.Ordinal));
            if (aIdx >= 0 && !_activeAlerts[aIdx].IsRead)
            {
                _activeAlerts[aIdx] = _activeAlerts[aIdx] with { IsRead = true };
                changed = true;
            }

            int mIdx = _activeMessages.FindIndex(m => string.Equals(m.EventId, eventId, StringComparison.Ordinal));
            if (mIdx >= 0 && !_activeMessages[mIdx].IsRead)
            {
                _activeMessages[mIdx] = _activeMessages[mIdx] with { IsRead = true };
                changed = true;
            }

            if (changed)
            {
                BumpHistoryVersionLocked();
                updated = ApplyCachedEventQueuesToSnapshotLocked(_currentSnapshot);
                _currentSnapshot = updated;
            }
        }

        if (updated is not null)
        {
            SnapshotUpdated?.Invoke(updated);
            return true;
        }

        return false;
    }

    private void RestoreEventQueuesLocked(SaveSessionBuffers restoredBuffers)
    {
        var q = restoredBuffers.EventQueues;
        if (q is not null)
        {
            _activeAlerts.AddRange(q.ActiveAlerts.Take(MaxActiveAlerts));
            _historicalAlerts.AddRange(q.HistoricalAlerts.Take(MaxHistoricalAlerts));
            _activeMessages.AddRange(q.ActiveMessages.Take(MaxActiveMessages));
            _archivedMessages.AddRange(q.ArchivedMessages.Take(MaxArchivedMessages));
            _noticeOpLogQueue.AddRange(q.NoticeOpLogQueue.Take(MaxNoticeOpLog));
            _noticeOperationalQueue.AddRange(q.NoticeOperationalQueue.Take(MaxNoticeOperational));
            _noticeMilestoneQueue.AddRange(q.NoticeMilestoneQueue.Take(MaxNoticeMilestone));
            _nextEventSequenceId = Math.Max(1L, q.NextEventSequenceId);
            BumpHistoryVersionLocked();
            return;
        }

        // Fallback when tests construct SaveSessionBuffers directly without running SaveGameMigrator first.
        var migrated = SaveGameMigrator.MigrateToCurrent(new SaveGameDocument(
            SchemaVersion: SaveGameMigrator.CurrentSchemaVersion,
            SaveId: "in-mem",
            MapId: MapId,
            SavedAtIso: "2027-01-01T00:00:00Z",
            MasterSeed: _orchestrator.MasterSeed,
            CurrentTick: _orchestrator.CurrentState.Tick,
            State: _orchestrator.CurrentState,
            HistorianSummary: new SaveHistorianSummary(MaxHistorianSamples, 0),
            SessionBuffers: restoredBuffers)).SessionBuffers!;

        RestoreEventQueuesLocked(migrated);
    }

    private SaveEventQueueBuffers ExportEventQueuesLocked() =>
        new(
            NextEventSequenceId: _nextEventSequenceId,
            ActiveAlerts: _activeAlerts.ToList(),
            HistoricalAlerts: _historicalAlerts.ToList(),
            ActiveMessages: _activeMessages.ToList(),
            ArchivedMessages: _archivedMessages.ToList(),
            NoticeOpLogQueue: _noticeOpLogQueue.ToList(),
            NoticeOperationalQueue: _noticeOperationalQueue.ToList(),
            NoticeMilestoneQueue: _noticeMilestoneQueue.ToList());

    /// <summary>
    /// Ingests any PLAYER_SCADA EventEnvelope (canonical ScadaEventEmitter or Wave 1 strangler-bridge raw summary)
    /// into its isolated retention lane, stamping monotonic SequenceId and returning true if safety auto-1X should fire.
    /// </summary>
    private EventEnvelope IngestPlayerEventLocked(EventEnvelope incoming, out bool triggersAutoSlowdown)
    {
        triggersAutoSlowdown = false;
        var canonical = NormalizeIncomingPlayerEvent(incoming);

        switch (canonical.Channel)
        {
            case EventChannel.ALERT:
            {
                if (!string.IsNullOrWhiteSpace(canonical.ConditionKey))
                {
                    int existingIdx = _activeAlerts.FindIndex(a =>
                        string.Equals(a.ConditionKey, canonical.ConditionKey, StringComparison.Ordinal));
                    if (existingIdx >= 0)
                    {
                        var prev = _activeAlerts[existingIdx];
                        int nextCount = canonical.OccurrenceCount > 1
                            ? canonical.OccurrenceCount
                            : prev.OccurrenceCount + 1;
                        var refreshed = prev with
                        {
                            LastUpdatedTick = canonical.Tick,
                            OccurrenceCount = nextCount,
                            Args = canonical.Args,
                            Links = canonical.Links.IsEmpty ? prev.Links : canonical.Links,
                            Attributes = canonical.Attributes.IsEmpty ? prev.Attributes : canonical.Attributes,
                            Alert = canonical.Alert is not null
                                ? canonical.Alert with { ShelvedAtTick = null }
                                : prev.Alert,
                            Metadata = canonical.Metadata ?? prev.Metadata,
                            LegacyRawSummary = canonical.LegacyRawSummary
                        };
                        _activeAlerts[existingIdx] = refreshed;
                        BumpHistoryVersionLocked();
                        return refreshed;
                    }
                }

                var stamped = canonical with
                {
                    SequenceId = _nextEventSequenceId++,
                    InboxState = EventInboxState.ACTIVE
                };
                _activeAlerts.Insert(0, stamped);
                TrimActiveAlertsToCapLocked();
                BumpHistoryVersionLocked();

                if (stamped.Severity >= AlarmSeverity.WARNING)
                {
                    triggersAutoSlowdown = true;
                }

                return stamped;
            }

            case EventChannel.MESSAGE:
            {
                var stamped = canonical with
                {
                    SequenceId = _nextEventSequenceId++,
                    InboxState = EventInboxState.ACTIVE
                };
                _activeMessages.Insert(0, stamped);
                TrimActiveMessagesToCapLocked();
                BumpHistoryVersionLocked();

                if (stamped.Message?.Urgency == MessageUrgency.URGENT)
                {
                    triggersAutoSlowdown = true;
                }

                return stamped;
            }

            case EventChannel.NOTICE:
            default:
            {
                var stamped = canonical with
                {
                    SequenceId = _nextEventSequenceId++,
                    InboxState = EventInboxState.LOG_ONLY,
                    IsRead = true
                };
                var prio = stamped.Notice?.NoticePriority ?? NoticePriority.OPERATIONAL;
                switch (prio)
                {
                    case NoticePriority.OP_LOG:
                        PushRingFront(_noticeOpLogQueue, stamped, MaxNoticeOpLog);
                        break;
                    case NoticePriority.MILESTONE_NOTE:
                        PushRingFront(_noticeMilestoneQueue, stamped, MaxNoticeMilestone);
                        break;
                    default:
                        PushRingFront(_noticeOperationalQueue, stamped, MaxNoticeOperational);
                        break;
                }

                BumpHistoryVersionLocked();
                return stamped;
            }
        }
    }

    private void ShelveOrArchiveByIdsLocked(HashSet<string>? targetIds, bool shelveAllAlerts, bool archiveAllMessages, long tick)
    {
        bool anyChanged = false;

        for (int i = _activeAlerts.Count - 1; i >= 0; i--)
        {
            var al = _activeAlerts[i];
            if (!shelveAllAlerts && (targetIds is null || !targetIds.Contains(al.EventId)))
            {
                continue;
            }

            _activeAlerts.RemoveAt(i);
            var shelved = al with
            {
                InboxState = EventInboxState.SHELVED,
                IsRead = true,
                Alert = al.Alert is not null ? al.Alert with { ShelvedAtTick = tick } : null
            };
            PushRingFront(_historicalAlerts, shelved, MaxHistoricalAlerts);
            anyChanged = true;
        }

        for (int i = _activeMessages.Count - 1; i >= 0; i--)
        {
            var msg = _activeMessages[i];
            if (!archiveAllMessages && (targetIds is null || !targetIds.Contains(msg.EventId)))
            {
                continue;
            }

            _activeMessages.RemoveAt(i);
            var archived = msg with
            {
                InboxState = EventInboxState.ARCHIVED,
                IsRead = true,
                Message = msg.Message is not null ? msg.Message with { ArchivedAtTick = tick } : null
            };
            PushRingFront(_archivedMessages, archived, MaxArchivedMessages);
            anyChanged = true;
        }

        if (anyChanged)
        {
            BumpHistoryVersionLocked();
        }
    }

    private int RestoreFromHistoryLocked(HashSet<string>? targetIds, bool restoreAll)
    {
        int restored = 0;

        for (int i = _historicalAlerts.Count - 1; i >= 0; i--)
        {
            var al = _historicalAlerts[i];
            if (!restoreAll && (targetIds is null || !targetIds.Contains(al.EventId)))
            {
                continue;
            }

            _historicalAlerts.RemoveAt(i);
            if (_activeAlerts.All(a => !string.Equals(a.EventId, al.EventId, StringComparison.Ordinal)))
            {
                var active = al with
                {
                    InboxState = EventInboxState.ACTIVE,
                    Alert = al.Alert is not null ? al.Alert with { ShelvedAtTick = null } : null
                };
                _activeAlerts.Insert(0, active);
            }
            restored++;
        }

        for (int i = _archivedMessages.Count - 1; i >= 0; i--)
        {
            var msg = _archivedMessages[i];
            if (!restoreAll && (targetIds is null || !targetIds.Contains(msg.EventId)))
            {
                continue;
            }

            _archivedMessages.RemoveAt(i);
            if (_activeMessages.All(m => !string.Equals(m.EventId, msg.EventId, StringComparison.Ordinal)))
            {
                var active = msg with
                {
                    InboxState = EventInboxState.ACTIVE,
                    Message = msg.Message is not null ? msg.Message with { ArchivedAtTick = null } : null
                };
                _activeMessages.Insert(0, active);
            }
            restored++;
        }

        if (restored > 0)
        {
            _activeAlerts.Sort(static (a, b) => b.SequenceId.CompareTo(a.SequenceId));
            TrimActiveAlertsToCapLocked();
            TrimActiveMessagesToCapLocked();
            BumpHistoryVersionLocked();
        }

        return restored;
    }

    private void RemoveEventByIdAcrossActiveLanesLocked(string? eventId)
    {
        if (string.IsNullOrWhiteSpace(eventId))
        {
            return;
        }

        int r1 = _activeAlerts.RemoveAll(a => string.Equals(a.EventId, eventId, StringComparison.Ordinal));
        int r2 = _activeMessages.RemoveAll(m => string.Equals(m.EventId, eventId, StringComparison.Ordinal));
        if (r1 > 0 || r2 > 0)
        {
            BumpHistoryVersionLocked();
        }
    }

    private void BumpHistoryVersionLocked()
    {
        _historyVersion++;
    }

    private void EnsureEventProjectionsFreshLocked()
    {
        if (_cachedProjectionVersion == _historyVersion)
        {
            return; // Zero-alloc quiet-tick reuse!
        }

        _cachedActiveAlerts = _activeAlerts.ToArray();

        // ActiveMessages: Unread URGENT messages pin to the top, followed by newest SequenceId descending.
        var sortedMessages = _activeMessages.ToArray();
        Array.Sort(sortedMessages, static (a, b) =>
        {
            bool aPinned = !a.IsRead && a.Message?.Urgency == MessageUrgency.URGENT;
            bool bPinned = !b.IsRead && b.Message?.Urgency == MessageUrgency.URGENT;
            if (aPinned != bPinned)
            {
                return aPinned ? -1 : 1;
            }

            return b.SequenceId.CompareTo(a.SequenceId);
        });
        _cachedActiveMessages = sortedMessages;

        int totalHistory = _activeAlerts.Count
            + _historicalAlerts.Count
            + _activeMessages.Count
            + _archivedMessages.Count
            + _noticeOpLogQueue.Count
            + _noticeOperationalQueue.Count
            + _noticeMilestoneQueue.Count;

        var merged = new List<EventEnvelope>(totalHistory);
        merged.AddRange(_activeAlerts);
        merged.AddRange(_historicalAlerts);
        merged.AddRange(_activeMessages);
        merged.AddRange(_archivedMessages);
        merged.AddRange(_noticeOpLogQueue);
        merged.AddRange(_noticeOperationalQueue);
        merged.AddRange(_noticeMilestoneQueue);
        merged.Sort(static (a, b) => b.SequenceId.CompareTo(a.SequenceId));
        _cachedMasterHistory = merged;

        // Transitional Wave 1 views so existing UI ViewModels & tests keep passing seamlessly until Wave 2D UI cutover.
        var legacyActive = new List<EventEnvelope>(_activeAlerts.Count + _activeMessages.Count);
        legacyActive.AddRange(_activeAlerts);
        legacyActive.AddRange(_activeMessages);
        legacyActive.Sort(static (a, b) => b.SequenceId.CompareTo(a.SequenceId));
        _cachedLegacyActiveAlarms = legacyActive;

        var legacyAck = new List<AcknowledgedAlarmRecord>(_historicalAlerts.Count + _archivedMessages.Count);
        for (int i = 0; i < _historicalAlerts.Count; i++)
        {
            var al = _historicalAlerts[i];
            legacyAck.Add(new AcknowledgedAlarmRecord(al, al.Alert?.ShelvedAtTick ?? al.Tick));
        }
        for (int i = 0; i < _archivedMessages.Count; i++)
        {
            var msg = _archivedMessages[i];
            legacyAck.Add(new AcknowledgedAlarmRecord(msg, msg.Message?.ArchivedAtTick ?? msg.Tick));
        }
        legacyAck.Sort(static (a, b) =>
        {
            int cmp = b.AcknowledgedAtTick.CompareTo(a.AcknowledgedAtTick);
            return cmp != 0 ? cmp : b.Alarm.SequenceId.CompareTo(a.Alarm.SequenceId);
        });
        _cachedLegacyAcknowledged = legacyAck;

        var catalog = MessageCatalog.Default;
        var currentState = _orchestrator.CurrentState;
        var legacyLogs = new List<OperationalLogEntry>(
            _noticeOpLogQueue.Count + _noticeOperationalQueue.Count + _noticeMilestoneQueue.Count);

        void AppendNoticesAsLegacyLog(List<EventEnvelope> lane)
        {
            for (int i = 0; i < lane.Count; i++)
            {
                var n = lane[i];
                var (day, min) = ResolveDayAndMinuteFromWorldClock(
                    n.Tick,
                    currentState.Tick,
                    currentState.WeatherSite.DayNumber,
                    currentState.WeatherSite.MinuteOfDay);
                var cat = (n.Notice?.NoticeTag) switch
                {
                    NoticeTag.COMMAND => OperationalLogCategory.COMMAND,
                    NoticeTag.ADJUSTMENT => OperationalLogCategory.ADJUSTMENT,
                    NoticeTag.WORK_ORDER => OperationalLogCategory.WORK_ORDER,
                    NoticeTag.PLANT_STATE => OperationalLogCategory.PLANT_POSTURE,
                    NoticeTag.OPERATOR_NOTE => OperationalLogCategory.OPERATOR_NOTE,
                    _ => OperationalLogCategory.SYSTEM_MILESTONE
                };
                string actor = (n.Notice?.ActorKind) switch
                {
                    NoticeActorKind.OPERATOR => cat == OperationalLogCategory.OPERATOR_NOTE ? "Operator Note" : "Operator",
                    NoticeActorKind.FLEET_AUTOMATION => "Fleet Automation",
                    NoticeActorKind.PPC_AUTO => "PPC Auto",
                    NoticeActorKind.DISPATCH_SYSTEM => "Dispatch System",
                    NoticeActorKind.DEBUG_TOOLS => "DEBUG_TOOLS",
                    _ => "SCADA System"
                };
                legacyLogs.Add(new OperationalLogEntry(
                    EntryId: n.EventId,
                    Tick: n.Tick,
                    DayNumber: day,
                    MinuteOfDay: min,
                    Category: cat,
                    Actor: actor,
                    TargetEntityId: string.IsNullOrWhiteSpace(n.TargetEntityId) ? "PLANT-WIDE" : n.TargetEntityId,
                    Summary: catalog.FormatSummary(n)));
            }
        }

        AppendNoticesAsLegacyLog(_noticeOpLogQueue);
        AppendNoticesAsLegacyLog(_noticeOperationalQueue);
        AppendNoticesAsLegacyLog(_noticeMilestoneQueue);
        // Sort newest-first matching sequenceId descending
        legacyLogs.Sort((a, b) => b.Tick.CompareTo(a.Tick));
        _cachedLegacyOperationalLog = legacyLogs;

        _cachedProjectionVersion = _historyVersion;
    }

    private ScadaSnapshot ApplyCachedEventQueuesToSnapshotLocked(ScadaSnapshot baseSnapshot)
    {
        EnsureEventProjectionsFreshLocked();

        int unreadAlerts = 0;
        int critAlerts = 0;
        for (int i = 0; i < _cachedActiveAlerts.Count; i++)
        {
            var a = _cachedActiveAlerts[i];
            if (!a.IsRead) unreadAlerts++;
            if (a.Severity is AlarmSeverity.CRITICAL or AlarmSeverity.EMERGENCY) critAlerts++;
        }

        int unreadMsgs = 0;
        int unreadUrgentMsgs = 0;
        for (int i = 0; i < _cachedActiveMessages.Count; i++)
        {
            var m = _cachedActiveMessages[i];
            if (!m.IsRead)
            {
                unreadMsgs++;
                if (m.Message?.Urgency == MessageUrgency.URGENT)
                {
                    unreadUrgentMsgs++;
                }
            }
        }

        return baseSnapshot with
        {
            HistoryVersion = _historyVersion,
            ActiveAlerts = _cachedActiveAlerts,
            ActiveMessages = _cachedActiveMessages,
            MasterHistory = _cachedMasterHistory,
            ActiveAlarms = _cachedLegacyActiveAlarms,
            AcknowledgedAlarms = _cachedLegacyAcknowledged,
            OperationalLog = _cachedLegacyOperationalLog,
            PlantKpis = baseSnapshot.PlantKpis with
            {
                ActiveAlarmCount = _cachedActiveAlerts.Count,
                CriticalAlarmCount = critAlerts,
                ActiveMessageCount = _cachedActiveMessages.Count,
                UnreadAlertCount = unreadAlerts,
                UnreadMessageCount = unreadMsgs,
                UnreadUrgentMessageCount = unreadUrgentMsgs
            }
        };
    }

    private static (int DayNumber, int MinuteOfDay) ResolveDayAndMinuteFromWorldClock(
        long eventTick,
        long currentTick,
        int currentDay,
        int currentMinute)
    {
        long nowTotalMin = ((long)Math.Max(1, currentDay) - 1L) * 1440L + Math.Clamp(currentMinute, 0, 1439);
        long delta = Math.Max(0L, currentTick - eventTick);
        long evTotalMin = Math.Max(0L, nowTotalMin - delta);
        return (1 + (int)(evTotalMin / 1440L), (int)(evTotalMin % 1440L));
    }

    private static void PushRingFront(List<EventEnvelope> queue, EventEnvelope item, int maxCap)
    {
        queue.Insert(0, item);
        if (queue.Count > maxCap)
        {
            queue.RemoveRange(maxCap, queue.Count - maxCap);
        }
    }

    private void TrimActiveAlertsToCapLocked()
    {
        while (_activeAlerts.Count > MaxActiveAlerts)
        {
            // Evict oldest read lowest-severity alert first; fallback to oldest tail entry.
            int victimIdx = _activeAlerts.Count - 1;
            for (int i = _activeAlerts.Count - 1; i >= 0; i--)
            {
                if (_activeAlerts[i].IsRead && _activeAlerts[i].Severity <= AlarmSeverity.ADVISORY)
                {
                    victimIdx = i;
                    break;
                }
            }
            _activeAlerts.RemoveAt(victimIdx);
        }
    }

    private void TrimActiveMessagesToCapLocked()
    {
        while (_activeMessages.Count > MaxActiveMessages)
        {
            // Never evict an unread URGENT message before routine/read items.
            int victimIdx = _activeMessages.Count - 1;
            for (int i = _activeMessages.Count - 1; i >= 0; i--)
            {
                if (_activeMessages[i].IsRead || _activeMessages[i].Message?.Urgency != MessageUrgency.URGENT)
                {
                    victimIdx = i;
                    break;
                }
            }
            _activeMessages.RemoveAt(victimIdx);
        }
    }

    /// <summary>
    /// Normalizes Wave 1 strangler-bridge raw-summary events into canonical 3-channel envelopes
    /// (ALT_SYS_LEGACY_MIGRATED / MSG_SYS_LEGACY_MIGRATED / NTC_SYS_LEGACY_MIGRATED) at ingestion time.
    /// Already-canonical ScadaEventEmitter envelopes pass straight through untouched.
    /// </summary>
    private static EventEnvelope NormalizeIncomingPlayerEvent(EventEnvelope ev)
    {
        if (!string.IsNullOrWhiteSpace(ev.MessageId))
        {
            return ev;
        }

        string code = (ev.AlarmCode ?? string.Empty).Trim().ToUpperInvariant();
        string evType = (ev.EventType ?? string.Empty).Trim();
        string rawText = ev.LegacyRawSummary ?? ev.Summary;
        EngineId safeEng = ev.SourceEngine == EngineId.CHAOS_ENGINE ? EngineId.PLANT_BESS_GRID : ev.SourceEngine;

        // 1. Startup welcome SCADA-100 stays an Alert.
        if (string.Equals(code, "SCADA-100", StringComparison.OrdinalIgnoreCase))
        {
            return ScadaEventEmitter.SessionUi.EmitAltSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: ev.EventId,
                tick: ev.Tick,
                targetEntityId: ev.TargetEntityId,
                rawText: rawText,
                severity: AlarmSeverity.INFO,
                alarmCodeOverride: "SCADA-100",
                eventTypeOverride: evType,
                metadata: ev.Metadata);
        }

        // 2. Simulated human LOTO radio comms -> MESSAGE (LOTO-200 is awaiting operator action -> PRIORITY).
        if (code is "LOTO-200" or "LOTO-102" or "LOTO-103"
            || string.Equals(evType, "CREW_LOTO_REQUESTED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(evType, "WORK_ORDER_CREW_ENTERED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(evType, "WORK_ORDER_CREW_CLEAR", StringComparison.OrdinalIgnoreCase))
        {
            return ScadaEventEmitter.SessionUi.EmitMsgSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: ev.EventId,
                tick: ev.Tick,
                targetEntityId: ev.TargetEntityId,
                rawText: rawText,
                urgency: code == "LOTO-200" ? MessageUrgency.PRIORITY : MessageUrgency.ROUTINE,
                senderIdOverride: ResolveLegacySender(ev, code),
                referenceCodeOverride: string.IsNullOrEmpty(code) ? null : code,
                eventTypeOverride: evType,
                metadata: ev.Metadata);
        }

        // 3. Non-human LOTO state receipts -> NOTICE (OPERATIONAL).
        if (code is "LOTO-101" or "LOTO-104"
            || string.Equals(evType, "TURBINE_LOTO_ENGAGED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(evType, "TURBINE_LOTO_REMOVED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(evType, "ELECTRICAL_LOTO_ENGAGED", StringComparison.OrdinalIgnoreCase)
            || string.Equals(evType, "ELECTRICAL_LOTO_REMOVED", StringComparison.OrdinalIgnoreCase))
        {
            return ScadaEventEmitter.SessionUi.EmitNtcSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: ev.EventId,
                tick: ev.Tick,
                targetEntityId: ev.TargetEntityId,
                rawText: rawText,
                noticeTag: NoticeTag.PLANT_STATE,
                noticePriority: NoticePriority.OPERATIONAL,
                actorKind: NoticeActorKind.SCADA_SYSTEM,
                eventTypeOverride: evType,
                metadata: ev.Metadata);
        }

        // 4. LOTO interlock blocks / safety violations & P1-P3 severities -> ALERT.
        bool isLotoBlock = code.StartsWith("LOTO-", StringComparison.OrdinalIgnoreCase)
            || (ev.Metadata is not null
                && ev.Metadata.TryGetValue("isLoto", out string? lf)
                && string.Equals(lf, "true", StringComparison.OrdinalIgnoreCase));
        int dashIdx = code.IndexOf('-');
        string prefix = dashIdx > 0 ? code[..dashIdx] : code;

        if (isLotoBlock
            || ev.Severity is AlarmSeverity.EMERGENCY or AlarmSeverity.CRITICAL or AlarmSeverity.WARNING or AlarmSeverity.ADVISORY
            || string.Equals(prefix, "EMERG", StringComparison.OrdinalIgnoreCase))
        {
            return ScadaEventEmitter.SessionUi.EmitAltSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: ev.EventId,
                tick: ev.Tick,
                targetEntityId: ev.TargetEntityId,
                rawText: rawText,
                severity: ev.Severity,
                alarmCodeOverride: string.IsNullOrEmpty(code) ? "EVT-000" : code,
                isLotoOverride: isLotoBlock,
                sensorId: ev.Metadata is not null && ev.Metadata.TryGetValue(EventMetadataKeys.SensorId, out string? sid) ? sid : null,
                controllerModuleId: ev.Metadata is not null && ev.Metadata.TryGetValue(EventMetadataKeys.ControllerModuleId, out string? cid) ? cid : null,
                eventTypeOverride: evType,
                metadata: ev.Metadata);
        }

        // 5. Explicit non-human operational notices (WO open/close, commissioning, contracts, grid notices).
        if (LegacyNoticeOnlyEventTypes.Contains(evType)
            || code is "SEC-101" or "SEC-102" or "SEC-115" or "SEC-116" or "SEC-117" or "WILD-101" or "WILD-103" or "LOG-103" or "LOG-105" or "GRID-115" or "GRID-116"
            || prefix is "WO" or "EXP" or "UPGRD" or "RETROFIT")
        {
            bool isCommissioning = prefix is "EXP" or "UPGRD" or "RETROFIT"
                || evType is "TURBINE_COMMISSIONED" or "TURBINE_REPOWERED" or "BESS_RACK_COMMISSIONED" or "SUBSTATION_UPGRADED" or "PLANT_UPGRADE_COMMISSIONED";
            return ScadaEventEmitter.SessionUi.EmitNtcSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: ev.EventId,
                tick: ev.Tick,
                targetEntityId: ev.TargetEntityId,
                rawText: rawText,
                noticeTag: isCommissioning ? NoticeTag.CONSTRUCTION : (prefix == "WO" || evType.StartsWith("WORK_ORDER", StringComparison.Ordinal) ? NoticeTag.WORK_ORDER : NoticeTag.PLANT_STATE),
                noticePriority: isCommissioning ? NoticePriority.MILESTONE_NOTE : NoticePriority.OPERATIONAL,
                actorKind: safeEng == EngineId.WORK_FLEET_EMERGENCY ? NoticeActorKind.DISPATCH_SYSTEM : NoticeActorKind.SCADA_SYSTEM,
                eventTypeOverride: evType,
                metadata: ev.Metadata);
        }

        // 6. HQ Contract completions/announcements -> MESSAGE (per BL-184 Item 4).
        if (prefix == "CONT")
        {
            return ScadaEventEmitter.SessionUi.EmitMsgSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: ev.EventId,
                tick: ev.Tick,
                targetEntityId: ev.TargetEntityId,
                rawText: rawText,
                urgency: MessageUrgency.ROUTINE,
                senderIdOverride: "CONTRACTS",
                referenceCodeOverride: code,
                eventTypeOverride: evType,
                metadata: ev.Metadata);
        }

        // 7. Human field/inspection/911 reports -> MESSAGE.
        bool isExplicitMsgMeta = ev.Metadata is not null
            && ((ev.Metadata.TryGetValue("route", out string? r) && string.Equals(r, "message", StringComparison.OrdinalIgnoreCase))
                || (ev.Metadata.TryGetValue("eventClass", out string? ec) && string.Equals(ec, "message", StringComparison.OrdinalIgnoreCase)));
        if (LegacyHumanMessageEventTypes.Contains(evType)
            || code is "AUX-105" or "BLD-105" or "CMS-100" or "YAW-105" or "SEC-104" or "SEC-105" or "INSP-106" or "LOG-101" or "LOG-102" or "LOG-104" or "MAINT-103" or "OPS-105"
            || isExplicitMsgMeta
            || prefix is "CREW" or "DISP" or "INSP" or "COM" or "EMS" or "SAFE" or "FIRE")
        {
            return ScadaEventEmitter.SessionUi.EmitMsgSysLegacyMigrated(
                sourceEngine: safeEng,
                eventId: ev.EventId,
                tick: ev.Tick,
                targetEntityId: ev.TargetEntityId,
                rawText: rawText,
                urgency: MessageUrgency.ROUTINE,
                senderIdOverride: ResolveLegacySender(ev, code),
                referenceCodeOverride: string.IsNullOrEmpty(code) ? null : code,
                eventTypeOverride: evType,
                metadata: ev.Metadata);
        }

        return ScadaEventEmitter.SessionUi.EmitNtcSysLegacyMigrated(
            sourceEngine: safeEng,
            eventId: ev.EventId,
            tick: ev.Tick,
            targetEntityId: ev.TargetEntityId,
            rawText: rawText,
            noticeTag: NoticeTag.PLANT_STATE,
            noticePriority: NoticePriority.OPERATIONAL,
            actorKind: NoticeActorKind.SCADA_SYSTEM,
            eventTypeOverride: evType,
            metadata: ev.Metadata);
    }

    private static string ResolveLegacySender(EventEnvelope ev, string code)
    {
        if (ev.Metadata is not null)
        {
            string[] keys = ["unitCode", "crewCallsign", "assignedUnit", "sender", "responderUnit"];
            for (int i = 0; i < keys.Length; i++)
            {
                if (ev.Metadata.TryGetValue(keys[i], out string? val) && !string.IsNullOrWhiteSpace(val))
                {
                    return val.Trim().ToUpperInvariant();
                }
            }
        }

        int dash = code.IndexOf('-');
        string prefix = dash > 0 ? code[..dash] : code;
        string target = (ev.TargetEntityId ?? string.Empty).Trim().ToUpperInvariant();
        return prefix switch
        {
            "EMS" => "EMS (911)",
            "FIRE" => "FIRE (911)",
            "SEC" when code is "SEC-104" or "SEC-105" => "SECURITY TEAM",
            "SEC" => "POLICE (911)",
            "LOTO" => "FIELD CREW",
            "CREW" when target.StartsWith("PLT-", StringComparison.Ordinal) || target.StartsWith("EXT-", StringComparison.Ordinal) => target,
            "CREW" => "SITE HR",
            "LOG" => "LOGISTICS",
            "CONT" => "CONTRACTS",
            _ => !string.IsNullOrWhiteSpace(target) && target is not "PLANT-WIDE" and not "PLANT_WIDE" ? target : "FIELD OPS"
        };
    }
}
