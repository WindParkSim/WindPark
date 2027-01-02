using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;

namespace WindPark.Contracts.Runtime;

/// <summary>
/// Player-safe supervision status surfaced in SCADA UI.
/// Chaos Engine entries are structurally excluded by ScadaSnapshotProjector.
/// </summary>
public sealed record PlayerSystemHealthRecord(
    string ModuleId,
    EngineId OwnerEngine,
    SupervisionHealthState HealthState,
    int SimulatedLatencyTicks,
    long LastHeartbeatTick,
    int ConsecutiveFaultCount,
    string? LastFaultSummary);

public sealed record PlantKpis(
    double TotalOutputMw,
    double PlantAvailabilityPct,
    double CapacityFactorPct,
    int ActiveAlarmCount,
    int CriticalAlarmCount,
    int ActiveMessageCount = 0,
    int UnreadAlertCount = 0,
    int UnreadMessageCount = 0,
    int UnreadUrgentMessageCount = 0);

public sealed record HistorianSample(
    long Tick,
    double FreeStreamWindSpeedMps,
    double PrecipitationMmph,
    double PoiExportMw,
    double CashBalanceUsd,
    double TotalGenerationMw = 0.0,
    double GridDemandMw = 0.0,
    double SpotPriceUsdPerMwh = 0.0,
    double BessPowerMw = 0.0,
    double BessSocPct = 0.0,
    double CurtailedMw = 0.0,
    double EffectivePoiCeilingMw = 0.0,
    double NetHourlyCashflowUsd = 0.0);

public sealed record AcknowledgedAlarmRecord(
    EventEnvelope Alarm,
    long AcknowledgedAtTick);

public enum OperationalLogCategory
{
    COMMAND,
    ADJUSTMENT,
    WORK_ORDER,
    PLANT_POSTURE,
    EMERGENCY,
    SYSTEM_MILESTONE,
    OPERATOR_NOTE
}

public sealed record OperationalLogEntry(
    string EntryId,
    long Tick,
    int DayNumber,
    int MinuteOfDay,
    OperationalLogCategory Category,
    string Actor,
    string TargetEntityId,
    string Summary);

/// <summary>
/// Projected read-only snapshot emitted to WindPark.UI.
/// Enforces the Chaos Visibility Firewall by structurally omitting ChaosInternalState.
/// Includes monotonic <see cref="HistoryVersion"/> and copy-on-write 3-channel projections (<see cref="ActiveAlerts"/>,
/// <see cref="ActiveMessages"/>, and <see cref="MasterHistory"/>) so quiet simulation ticks allocate zero list clones.
/// </summary>
public sealed record ScadaSnapshot(
    string SchemaVersion,
    long Tick,
    WeatherSiteState WeatherSite,
    TurbineFleetState TurbineFleet,
    PlantBessGridState PlantBessGrid,
    WorkEmergencyState WorkEmergency,
    IReadOnlyList<EventEnvelope> ActiveAlarms,
    IReadOnlyList<PlayerSystemHealthRecord> SystemHealth,
    PlantKpis PlantKpis,
    IReadOnlyList<HistorianSample>? RecentHistorian = null,
    IReadOnlyList<AcknowledgedAlarmRecord>? AcknowledgedAlarms = null,
    IReadOnlyList<OperationalLogEntry>? OperationalLog = null,
    IReadOnlyList<ActiveActuatorRecord>? ActiveActuators = null,
    long HistoryVersion = 0,
    IReadOnlyList<EventEnvelope>? ActiveAlerts = null,
    IReadOnlyList<EventEnvelope>? ActiveMessages = null,
    IReadOnlyList<EventEnvelope>? MasterHistory = null)
{
    public IReadOnlyList<EventEnvelope> SafeActiveAlerts => ActiveAlerts ?? ActiveAlarms;
    public IReadOnlyList<EventEnvelope> SafeActiveMessages => ActiveMessages ?? Array.Empty<EventEnvelope>();
    public IReadOnlyList<EventEnvelope> SafeMasterHistory => MasterHistory ?? Array.Empty<EventEnvelope>();
}
