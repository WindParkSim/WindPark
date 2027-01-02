using System.Text.Json.Serialization;
using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Persistence;

public sealed record SaveHistorianSummary(
    int MaxRetainedTicks,
    int RetainedSampleCount);

/// <summary>
/// Legacy 0.4.0..0.8.0 save deserialization DTO retained strictly for <see cref="SaveGameMigrator"/> forward migration.
/// </summary>
public sealed record LegacySaveAcknowledgedAlarm(
    EventEnvelope Alarm,
    long AcknowledgedAtTick);

/// <summary>
/// Legacy 0.4.0..0.8.0 save deserialization enum retained strictly for <see cref="SaveGameMigrator"/> forward migration.
/// </summary>
public enum LegacySaveOperationalLogCategory
{
    COMMAND,
    ADJUSTMENT,
    WORK_ORDER,
    PLANT_POSTURE,
    EMERGENCY,
    SYSTEM_MILESTONE,
    OPERATOR_NOTE
}

/// <summary>
/// Legacy 0.4.0..0.8.0 save deserialization DTO retained strictly for <see cref="SaveGameMigrator"/> forward migration.
/// </summary>
public sealed record LegacySaveOperationalLogEntry(
    string EntryId,
    long Tick,
    int DayNumber,
    int MinuteOfDay,
    LegacySaveOperationalLogCategory Category,
    string Actor,
    string TargetEntityId,
    string Summary);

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
    SaveEventQueueBuffers? EventQueues = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<EventEnvelope>? ActiveAlarms = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<LegacySaveAcknowledgedAlarm>? AcknowledgedAlarms = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<LegacySaveOperationalLogEntry>? OperationalLog = null);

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
