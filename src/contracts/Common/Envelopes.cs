namespace WindPark.Contracts.Common;

public sealed record CommandEnvelope(
    string CommandId,
    long IssuedAtTick,
    CommandIssuer Issuer,
    EngineId TargetEngine,
    string? TargetEntityId,
    CommandType CommandType,
    IReadOnlyDictionary<string, string> Payload,
    string? ActionBtnTag = null,
    string? ActionBtnControlId = null);

public sealed record EventEnvelope(
    string EventId,
    long Tick,
    EngineId SourceEngine,
    string? TargetEntityId,
    string EventType,
    AlarmSeverity Severity,
    EventVisibility Visibility,
    string? AlarmCode,
    string Summary,
    IReadOnlyDictionary<string, string>? Metadata = null);
