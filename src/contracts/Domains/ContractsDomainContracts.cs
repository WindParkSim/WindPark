using System.Text.Json.Serialization;

namespace WindPark.Contracts.Domains;

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ContractTrack
{
    GOVERNMENT_GRANT,
    MUNICIPAL_AWARD,
    FINANCIAL_AWARD
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ContractRepeatMode
{
    ONE_TIME,
    TIERED,
    REPEATABLE
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ContractSlotStatus
{
    ACTIVE,
    SENSOR_OFFLINE_HOLD
}

[JsonConverter(typeof(JsonStringEnumConverter))]
public enum ContractEvaluatorType
{
    OSHA_SAFETY_STREAK,
    TURBINE_RETROFIT_COVERAGE,
    FAA_STROBE_COVERAGE,
    EPA_ACOUSTIC_COMPLIANCE,
    PLANT_UPGRADE_PLUS_CLEAN_STREAK,
    DOE_BLACKSTART_RESILIENCE,
    ACTIVE_CREW_COUNT,
    PLANT_UPGRADE_COMMISSIONED,
    GRID_RELIABILITY_STREAK,
    CLEAN_ENERGY_DELIVERY,
    STORM_READINESS_HOURS,
    GOOD_NEIGHBOR_STREAK,
    COASTAL_MARITIME_STREAK,
    POSITIVE_REVENUE_GROWTH,
    WORKFORCE_EFFICIENCY_STREAK,
    CAPITAL_INFRASTRUCTURE_COUNT,
    BESS_ARBITRAGE_PROFIT,
    ZERO_UNPLANNED_DOWNTIME_STREAK
}

public sealed record ActiveContractSlotState(
    string ContractId,
    int TargetTier = 1,
    int EnrolledDay = 1,
    long EnrolledTick = 0,
    ContractSlotStatus Status = ContractSlotStatus.ACTIVE,
    double ProgressValue = 0.0,
    double TargetValue = 1.0,
    int StreakDaysCompleted = 0,
    bool WindowQualifiedActivity = false,
    bool DayDisqualified = false,
    double DayStartFaultLostMwh = 0.0,
    double DayAccumulatedActiveCrewMin = 0.0,
    double DayAccumulatedCapacityCrewMin = 0.0,
    double CumulativeStormHours = 0.0,
    double CumulativeExportedMwh = 0.0,
    double CumulativeCapitalProjects = 0.0,
    double CumulativeArbitrageNetUsd = 0.0,
    double WindowOperatingRevenueUsd = 0.0,
    double WindowOperatingCostUsd = 0.0,
    double FirstHalfRevenueSumUsd = 0.0,
    double SecondHalfRevenueSumUsd = 0.0,
    int TrackedHalfDaysFirst = 0,
    int TrackedHalfDaysSecond = 0,
    double CurrentDayOperatingRevenueUsd = 0.0,
    double CurrentDayOperatingCostUsd = 0.0,
    double CurrentDayPeakAcousticDba = 0.0,
    string? CurrentDayPeakAcousticUnitId = null,
    bool CurrentDayAnyUnitGenerating = false,
    bool CleanDieselLoadTestCompleted = false,
    string? StatusDetail = null,
    int LastEvaluatedDay = 0);

public sealed record CompletedContractRecord(
    string ContractId,
    string Title,
    ContractTrack Track,
    int CompletedTier,
    int CompletedDay,
    long CompletedTick,
    double BasePayoutUsd,
    double BonusPayoutUsd,
    double TotalPayoutUsd);

/// <summary>
/// Persisted state for the opt-in 3-slot Contracts, Grants &amp; Awards system (BL-108).
/// Purely player-safe; contains zero hidden Chaos Engine data.
/// </summary>
public sealed record ContractsState(
    IReadOnlyList<ActiveContractSlotState>? ActiveSlots = null,
    IReadOnlyList<string>? CompletedContractIds = null,
    IReadOnlyDictionary<string, int>? CompletedTierByContractId = null,
    IReadOnlyDictionary<string, int>? CooldownUntilDayByContractId = null,
    IReadOnlyList<CompletedContractRecord>? CompletedHistory = null,
    double FleetPeakAcousticDba = 0.0,
    string? FleetPeakAcousticUnitId = null,
    bool AnyAcousticSensorOffline = false,
    double RollingCrewUtilizationPct = 0.0)
{
    public const int MaxConcurrentSlots = 3;
    public const int AbandonCooldownDays = 7;
    public const int MaxCompletedHistory = 100;

    public static readonly ContractsState Empty = new(
        ActiveSlots: Array.Empty<ActiveContractSlotState>(),
        CompletedContractIds: Array.Empty<string>(),
        CompletedTierByContractId: new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
        CooldownUntilDayByContractId: new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase),
        CompletedHistory: Array.Empty<CompletedContractRecord>());

    [JsonIgnore]
    public IReadOnlyList<ActiveContractSlotState> SafeActiveSlots => ActiveSlots ?? Array.Empty<ActiveContractSlotState>();

    [JsonIgnore]
    public IReadOnlyList<string> SafeCompletedContractIds => CompletedContractIds ?? Array.Empty<string>();

    [JsonIgnore]
    public IReadOnlyDictionary<string, int> SafeCompletedTierByContractId =>
        CompletedTierByContractId ?? EmptyIntDict;

    [JsonIgnore]
    public IReadOnlyDictionary<string, int> SafeCooldownUntilDayByContractId =>
        CooldownUntilDayByContractId ?? EmptyIntDict;

    [JsonIgnore]
    public IReadOnlyList<CompletedContractRecord> SafeCompletedHistory =>
        CompletedHistory ?? Array.Empty<CompletedContractRecord>();

    private static readonly IReadOnlyDictionary<string, int> EmptyIntDict =
        new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
}
