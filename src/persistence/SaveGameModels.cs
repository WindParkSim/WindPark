using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Persistence;

public sealed record SaveHistorianSummary(
    int MaxRetainedTicks,
    int RetainedSampleCount);

/// <summary>
/// 7-lane priority-isolated event retention queues persisted in save slots (BL-184).
/// Guarantees high-frequency OP_LOG commands can never evict OPERATIONAL transitions, MILESTONE_NOTE shift notes, Alerts, or Messages.
/// </summary>
public sealed record SaveEventQueueBuffers(
    long NextEventSequenceId,
    IReadOnlyList<EventEnvelope> ActiveAlerts,
    IReadOnlyList<EventEnvelope> HistoricalAlerts,
    IReadOnlyList<EventEnvelope> ActiveMessages,
    IReadOnlyList<EventEnvelope> ArchivedMessages,
    IReadOnlyList<EventEnvelope> NoticeOpLogQueue,
    IReadOnlyList<EventEnvelope> NoticeOperationalQueue,
    IReadOnlyList<EventEnvelope> NoticeMilestoneQueue)
{
    public static readonly SaveEventQueueBuffers Empty = new(
        NextEventSequenceId: 1L,
        ActiveAlerts: Array.Empty<EventEnvelope>(),
        HistoricalAlerts: Array.Empty<EventEnvelope>(),
        ActiveMessages: Array.Empty<EventEnvelope>(),
        ArchivedMessages: Array.Empty<EventEnvelope>(),
        NoticeOpLogQueue: Array.Empty<EventEnvelope>(),
        NoticeOperationalQueue: Array.Empty<EventEnvelope>(),
        NoticeMilestoneQueue: Array.Empty<EventEnvelope>());
}

public sealed record SaveSessionBuffers(
    IReadOnlyList<HistorianSample> Historian,
    IReadOnlyList<EventEnvelope> ActiveAlarms,
    IReadOnlyList<AcknowledgedAlarmRecord> AcknowledgedAlarms,
    IReadOnlyList<OperationalLogEntry> OperationalLog,
    int UserAlarmNextSequence,
    IReadOnlyList<UserSensorAlarmRule> UserAlarmRules,
    IReadOnlyList<WatchlistEntry> WatchlistEntries,
    IReadOnlyDictionary<string, List<SensorHistoryPoint>> SensorHistory,
    IReadOnlyDictionary<string, SensorAlertHistorySummary> SensorAlerts,
    IReadOnlyList<DailyFinancialSummary>? DailyFinancials = null,
    IReadOnlyList<string>? SilencedSensorAlerts = null,
    double? LedgerOpeningCashBalanceUsd = null,
    IReadOnlyList<HistorianSample>? Historian15Min = null,
    IReadOnlyList<HistorianSample>? HistorianHourly = null,
    int CustomInspectionNextSequence = 1,
    IReadOnlyList<CustomInspectionTracker>? CustomInspectionTrackers = null,
    IReadOnlyDictionary<string, List<CrewJobHistoryEntry>>? CrewJobHistory = null,
    IReadOnlyList<CrewDailyUtilizationRecord>? CrewDailyUtilization = null,
    IReadOnlyDictionary<string, CrewSpendRecord>? CrewSpendTotals = null,
    double AuthorityFinesTotalUsd = 0.0,
    IReadOnlyDictionary<string, int>? SensorSampleIntervals = null,
    SaveEventQueueBuffers? EventQueues = null);

/// <summary>
/// Canonical versioned save-slot document aligned with schemas/runtime/save-game.schema.json (0.9.0, BL-184).
/// Persists full 5-engine SimulationWorldState (including INTERNAL_ONLY ChaosInternalState)
/// plus 7-lane bounded operator session buffers for seamless resume.
/// </summary>
public sealed record SaveGameDocument(
    string SchemaVersion,
    string SaveId,
    string MapId,
    string SavedAtIso,
    ulong MasterSeed,
    long CurrentTick,
    SimulationWorldState State,
    SaveHistorianSummary HistorianSummary,
    string? MapTitle = null,
    int SimulatedMinutesPerTick = 1,
    SaveSessionBuffers? SessionBuffers = null,
    string? CustomPlantName = null);

public sealed record SaveSlotMetadata(
    string SlotId,
    int SlotNumber,
    bool IsOccupied,
    string MapId,
    string MapTitle,
    string SavedAtIso,
    int DayNumber,
    int MinuteOfDay,
    long CurrentTick,
    double CashBalanceUsd,
    double PlantAvailabilityPct,
    int TurbineCount,
    string? CustomPlantName = null);
