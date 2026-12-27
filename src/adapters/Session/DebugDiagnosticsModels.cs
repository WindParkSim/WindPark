using WindPark.Contracts.Domains;

namespace WindPark.Adapters.Session;

/// <summary>
/// Strictly -debug-ui-only read-only diagnostic projection of internal hidden engine &amp; Chaos state.
/// NEVER included in ScadaSnapshot or exposed when DebugUiEnabled is false.
/// </summary>
public sealed record DebugHiddenDiagnosticsSnapshot(
    long Tick,
    int DayNumber,
    int MinuteOfDay,
    int CalmStreakTicks,
    double CurrentStressScore,
    double MaxAllowedStressScore,
    int CooldownTicksRemaining,
    double PublicSentimentScore,
    IReadOnlyList<DebugHiddenRootCauseRow> ActiveRootCauses,
    IReadOnlyList<DebugHiddenPropertyRow> HiddenProperties,
    IReadOnlyList<DebugHiddenSensorRow> HiddenSensors,
    IReadOnlyList<DebugEventTrackerRow> EventTrackers,
    IReadOnlyList<DebugWrenchHistoryRow>? WrenchHistory = null);

public sealed record DebugHiddenRootCauseRow(
    string InstanceId,
    string RuleId,
    string TargetEntityId,
    string RequiredSubsystem,
    string SurfaceAlarmCode,
    double IngressProgress);

public sealed record DebugHiddenPropertyRow(
    string EntityId,
    string PropertyKey,
    string Kind,
    string ValueDisplay);

public sealed record DebugHiddenSensorRow(
    string SensorId,
    string HostEntityId,
    string Category,
    string DisplayName,
    double HealthPct,
    int ExpectedLifespanDays,
    bool HighMechanicalStrain,
    string FaultStateDisplay);

public sealed record DebugEventTrackerRow(
    string EventId,
    string ZoneScope,
    int TriggerCount,
    int CooldownDaysRemaining,
    string LastTriggerSource,
    bool Active);

public sealed record DebugWrenchHistoryRow(
    string WrenchId,
    string TargetEntityId,
    int TriggerCount,
    int CooldownDaysRemaining,
    long LastTriggeredTick);
