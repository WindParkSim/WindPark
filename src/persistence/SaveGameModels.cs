using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;
using WindPark.Contracts.Runtime;

namespace WindPark.Persistence;

public sealed record SaveHistorianSummary(
    int MaxRetainedTicks,
    int RetainedSampleCount);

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
    IReadOnlyDictionary<string, int>? SensorSampleIntervals = null);

/// <summary>
/// Canonical versioned save-slot document aligned with schemas/runtime/save-game.schema.json (0.4.0 clean break, BL-046).
/// Persists full 5-engine SimulationWorldState (including INTERNAL_ONLY ChaosInternalState)
/// plus bounded operator session buffers for seamless resume.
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
