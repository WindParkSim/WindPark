using System.Text.Json.Serialization;
using WindPark.Contracts.Domains;

namespace WindPark.Contracts.Runtime;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum CrewJobOutcome
{
    COMPLETED,
    PREEMPTED,
    ABORTED,
    FAILED
}

/// <summary>
/// Persisted per-crew completed/ended work order record (capped at 50 entries per crew, BL-087).
/// Strictly player-visible SCADA data; zero Chaos INTERNAL_ONLY leakage.
/// </summary>
public sealed record CrewJobHistoryEntry(
    string WorkOrderId,
    string CrewId,
    string TargetEntityId,
    string Description,
    DispatchPriority Priority,
    int CompletedDay,
    int CompletedMinuteOfDay,
    int DurationMinutes,
    double BilledCostUsd,
    CrewJobOutcome Outcome,
    bool IsEmergency);

/// <summary>
/// Bounded per-day workforce utilization bucket retained over a rolling 7-day window (BL-087).
/// </summary>
public sealed record CrewDailyUtilizationRecord(
    int DayNumber,
    int PlantActiveMinutes,
    int PlantCapacityMinutes,
    IReadOnlyDictionary<string, int> ActiveMinutesByCrewId,
    IReadOnlyDictionary<string, int> TrackedMinutesByCrewId);

/// <summary>
/// Cumulative career financial spend tracked per resource crew or emergency unit (BL-087).
/// </summary>
public sealed record CrewSpendRecord(
    string CrewId,
    double OnboardingUsd = 0.0,
    double ShiftPayrollUsd = 0.0,
    double WorkOrderSpendUsd = 0.0,
    double FinesUsd = 0.0)
{
    [JsonIgnore]
    public double TotalSpendUsd => OnboardingUsd + ShiftPayrollUsd + WorkOrderSpendUsd + FinesUsd;
}

/// <summary>
/// Projected per-crew cumulative performance, 7-day utilization, financial spend, and 50-job history (BL-087).
/// </summary>
public sealed record CrewPerformanceSummary(
    string CrewId,
    int CompletedJobsCount,
    int EmergencyResponseCount,
    int TotalFieldMinutes,
    double Rolling7DayLoadPct,
    IReadOnlyList<double> Daily7DayLoadPct,
    IReadOnlyList<string> Daily7DayLabels,
    CrewSpendRecord Spend,
    IReadOnlyList<CrewJobHistoryEntry> JobHistory);

/// <summary>
/// Projected plant-wide rolling 7-day crew utilization and accrued 911 + OSHA authority fines total (BL-087).
/// </summary>
public sealed record PlantCrewLoadSummary(
    double Rolling7DayLoadPct,
    IReadOnlyList<double> Daily7DayLoadPct,
    IReadOnlyList<string> Daily7DayLabels,
    double AuthorityFinesTotalUsd);
