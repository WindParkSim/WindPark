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
    private int _cachedUnreadAlerts;
    private int _cachedCriticalAlerts;
    private int _cachedUnreadMessages;
    private int _cachedUnreadUrgentMessages;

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
    /// Ingests a canonical PLAYER_SCADA EventEnvelope emitted via ScadaEventEmitter
    /// into its isolated retention lane, stamping monotonic SequenceId and returning true if safety auto-1X should fire.
    /// </summary>
    private EventEnvelope IngestPlayerEventLocked(EventEnvelope canonical, out bool triggersAutoSlowdown)
    {
        triggersAutoSlowdown = false;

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
                        bool escalated = canonical.Severity > prev.Severity;
                        var nextAlert = canonical.Alert is not null
                            ? canonical.Alert with
                            {
                                Severity = escalated ? canonical.Severity : prev.Severity,
                                ShelvedAtTick = null
                            }
                            : prev.Alert is not null
                                ? prev.Alert with { Severity = escalated ? canonical.Severity : prev.Severity }
                                : null;
                        var refreshed = prev with
                        {
                            IsRead = escalated ? false : prev.IsRead,
                            LastUpdatedTick = canonical.Tick,
                            OccurrenceCount = nextCount,
                            Args = canonical.Args,
                            Links = canonical.Links.IsEmpty ? prev.Links : canonical.Links,
                            Attributes = canonical.Attributes.IsEmpty ? prev.Attributes : canonical.Attributes,
                            Alert = nextAlert,
                            Metadata = canonical.Metadata ?? prev.Metadata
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
            _activeMessages.Sort(static (a, b) => b.SequenceId.CompareTo(a.SequenceId));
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

        _cachedUnreadAlerts = unreadAlerts;
        _cachedCriticalAlerts = critAlerts;
        _cachedUnreadMessages = unreadMsgs;
        _cachedUnreadUrgentMessages = unreadUrgentMsgs;

        _cachedMasterHistory = MergeSevenLanesDescendingBySequenceId(
            _activeAlerts,
            _historicalAlerts,
            _activeMessages,
            _archivedMessages,
            _noticeOpLogQueue,
            _noticeOperationalQueue,
            _noticeMilestoneQueue);
        _cachedProjectionVersion = _historyVersion;
    }

    private static List<EventEnvelope> MergeSevenLanesDescendingBySequenceId(
        List<EventEnvelope> l0,
        List<EventEnvelope> l1,
        List<EventEnvelope> l2,
        List<EventEnvelope> l3,
        List<EventEnvelope> l4,
        List<EventEnvelope> l5,
        List<EventEnvelope> l6)
    {
        int total = l0.Count + l1.Count + l2.Count + l3.Count + l4.Count + l5.Count + l6.Count;
        var merged = new List<EventEnvelope>(total);
        if (total == 0)
        {
            return merged;
        }

        if (!IsSortedDescendingBySequenceId(l0)
            || !IsSortedDescendingBySequenceId(l1)
            || !IsSortedDescendingBySequenceId(l2)
            || !IsSortedDescendingBySequenceId(l3)
            || !IsSortedDescendingBySequenceId(l4)
            || !IsSortedDescendingBySequenceId(l5)
            || !IsSortedDescendingBySequenceId(l6))
        {
            merged.AddRange(l0);
            merged.AddRange(l1);
            merged.AddRange(l2);
            merged.AddRange(l3);
            merged.AddRange(l4);
            merged.AddRange(l5);
            merged.AddRange(l6);
            merged.Sort(static (a, b) => b.SequenceId.CompareTo(a.SequenceId));
            return merged;
        }

        int i0 = 0, i1 = 0, i2 = 0, i3 = 0, i4 = 0, i5 = 0, i6 = 0;
        for (int emitted = 0; emitted < total; emitted++)
        {
            int bestLane = -1;
            long bestSeq = long.MinValue;

            if (i0 < l0.Count && l0[i0].SequenceId > bestSeq) { bestSeq = l0[i0].SequenceId; bestLane = 0; }
            if (i1 < l1.Count && l1[i1].SequenceId > bestSeq) { bestSeq = l1[i1].SequenceId; bestLane = 1; }
            if (i2 < l2.Count && l2[i2].SequenceId > bestSeq) { bestSeq = l2[i2].SequenceId; bestLane = 2; }
            if (i3 < l3.Count && l3[i3].SequenceId > bestSeq) { bestSeq = l3[i3].SequenceId; bestLane = 3; }
            if (i4 < l4.Count && l4[i4].SequenceId > bestSeq) { bestSeq = l4[i4].SequenceId; bestLane = 4; }
            if (i5 < l5.Count && l5[i5].SequenceId > bestSeq) { bestSeq = l5[i5].SequenceId; bestLane = 5; }
            if (i6 < l6.Count && l6[i6].SequenceId > bestSeq) { bestLane = 6; }

            merged.Add(bestLane switch
            {
                0 => l0[i0++],
                1 => l1[i1++],
                2 => l2[i2++],
                3 => l3[i3++],
                4 => l4[i4++],
                5 => l5[i5++],
                _ => l6[i6++]
            });
        }

        return merged;
    }

    private static bool IsSortedDescendingBySequenceId(List<EventEnvelope> lane)
    {
        for (int i = 1; i < lane.Count; i++)
        {
            if (lane[i].SequenceId > lane[i - 1].SequenceId)
            {
                return false;
            }
        }
        return true;
    }

    private ScadaSnapshot ApplyCachedEventQueuesToSnapshotLocked(ScadaSnapshot baseSnapshot)
    {
        EnsureEventProjectionsFreshLocked();

        return baseSnapshot with
        {
            HistoryVersion = _historyVersion,
            ActiveAlerts = _cachedActiveAlerts,
            ActiveMessages = _cachedActiveMessages,
            MasterHistory = _cachedMasterHistory,
            PlantKpis = baseSnapshot.PlantKpis with
            {
                ActiveAlarmCount = _cachedActiveAlerts.Count,
                CriticalAlarmCount = _cachedCriticalAlerts,
                ActiveMessageCount = _cachedActiveMessages.Count,
                UnreadAlertCount = _cachedUnreadAlerts,
                UnreadMessageCount = _cachedUnreadMessages,
                UnreadUrgentMessageCount = _cachedUnreadUrgentMessages
            }
        };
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
}
