using System.Collections.Immutable;
using System.Text.Json.Serialization;

namespace WindPark.Contracts.Common;

public enum EventChannel
{
    ALERT = 0,
    MESSAGE = 1,
    NOTICE = 2,
    INTERNAL = 3
}

public enum EventInboxState
{
    ACTIVE = 0,
    SHELVED = 1,
    ARCHIVED = 2,
    CLEARED = 3,
    LOG_ONLY = 4
}

public enum AlertOriginKind
{
    NON_SENSOR_OPERATIONAL = 0,
    OEM_SENSOR_LIMIT = 1,
    USER_SENSOR_RULE = 2,
    CONTROLLER_SUPERVISION = 3,
    SAFETY_INTERLOCK = 4
}

public enum MessageUrgency
{
    ROUTINE = 0,
    PRIORITY = 1,
    URGENT = 2
}

public enum MessageSenderKind
{
    PLANT_CREW = 0,
    EXTERNAL_CONTRACTOR = 1,
    EMERGENCY_911 = 2,
    ISO_GRID_DISPATCH = 3,
    NWS_WEATHER = 4,
    HQ_CONTRACTS = 5,
    LOGISTICS_CRANE = 6,
    SITE_SECURITY = 7,
    SITE_HR = 8
}

public enum NoticeTag
{
    COMMAND = 0,
    ADJUSTMENT = 1,
    WORK_ORDER = 2,
    CONSTRUCTION = 3,
    PLANT_STATE = 4,
    AUTOMATION = 5,
    SYSTEM = 6,
    OPERATOR_NOTE = 7
}

public enum NoticePriority
{
    OP_LOG = 0,
    OPERATIONAL = 1,
    MILESTONE_NOTE = 2
}

public enum NoticeActorKind
{
    OPERATOR = 0,
    FLEET_AUTOMATION = 1,
    PPC_AUTO = 2,
    DISPATCH_SYSTEM = 3,
    SCADA_SYSTEM = 4,
    DEBUG_TOOLS = 5
}

public enum MessageArgKind
{
    STRING = 0,
    NUMBER = 1,
    INT = 2,
    LOCALE_KEY = 3,
    ENTITY_ID = 4
}

/// <summary>
/// Zero-boxing discriminated template parameter emitted by simulation engines instead of pre-formatted English prose.
/// </summary>
public readonly record struct MessageArg(
    string Key,
    MessageArgKind Kind,
    string? StringValue = null,
    double? NumberValue = null,
    long? IntValue = null)
{
    public static MessageArg String(string key, string value) =>
        new(key, MessageArgKind.STRING, StringValue: value ?? string.Empty);

    public static MessageArg Number(string key, double value) =>
        new(key, MessageArgKind.NUMBER, NumberValue: value);

    public static MessageArg Int(string key, long value) =>
        new(key, MessageArgKind.INT, IntValue: value);

    public static MessageArg LocaleKey(string key, string termKey) =>
        new(key, MessageArgKind.LOCALE_KEY, StringValue: termKey ?? string.Empty);

    public static MessageArg EntityId(string key, string entityId) =>
        new(key, MessageArgKind.ENTITY_ID, StringValue: entityId ?? string.Empty);
}

public enum EventAttributeKind
{
    STRING = 0,
    NUMBER = 1,
    INT = 2,
    BOOL = 3
}

/// <summary>
/// Zero-boxing extensible property tag attachable to any Alert, Message, or Notice without breaking schema strictness.
/// </summary>
public readonly record struct EventAttribute(
    string Key,
    EventAttributeKind Kind,
    string? StringValue = null,
    double? NumberValue = null,
    long? IntValue = null,
    bool? BoolValue = null)
{
    public static EventAttribute String(string key, string value) =>
        new(key, EventAttributeKind.STRING, StringValue: value ?? string.Empty);

    public static EventAttribute Number(string key, double value) =>
        new(key, EventAttributeKind.NUMBER, NumberValue: value);

    public static EventAttribute Int(string key, long value) =>
        new(key, EventAttributeKind.INT, IntValue: value);

    public static EventAttribute Bool(string key, bool value) =>
        new(key, EventAttributeKind.BOOL, BoolValue: value);
}

public enum EventEntityLinkKind
{
    ASSET = 0,
    CONTROLLER = 1,
    SENSOR = 2,
    WORK_ORDER = 3,
    CONTRACT = 4,
    CREW = 5,
    CONSOLE = 6
}

/// <summary>
/// Structured contextual UI jump target attached to an Alert, Message, or Notice row.
/// </summary>
public sealed record EventEntityLink(
    EventEntityLinkKind Kind,
    string EntityId,
    string? ParentAssetId = null,
    string? Role = null,
    string? LabelTermKey = null);

public sealed record AlertFacet(
    string AlarmCode,
    AlarmSeverity Severity,
    AlertOriginKind OriginKind,
    bool IsLoto = false,
    bool AutoClearOnNormal = false,
    string? SensorId = null,
    string? ControllerModuleId = null,
    double? ReadingValue = null,
    string? ReadingUnitKey = null,
    long? ShelvedAtTick = null);

public sealed record MessageFacet(
    MessageUrgency Urgency,
    MessageSenderKind SenderKind,
    string SenderId,
    string? ReferenceCode = null,
    bool RequiresAction = false,
    string? ThreadKey = null,
    long? ExpiresAtTick = null,
    long? ArchivedAtTick = null);

public sealed record NoticeFacet(
    NoticeTag NoticeTag,
    NoticePriority NoticePriority,
    NoticeActorKind ActorKind,
    string? ActorId = null);

/// <summary>
/// Declarative Chaos player-output directive defined in event.schema.json / wrench.schema.json
/// and executed exclusively by non-Chaos owning engines via ScadaEventEmitter.EmitFromDirective.
/// </summary>
public sealed record PlayerOutputDirective(
    EngineId TargetEngine,
    string DomainShard,
    string MessageId,
    string? DirectiveId = null,
    string? TriggerPhase = null,
    IReadOnlyList<MessageArg>? StaticArgs = null);

/// <summary>
/// Sanctioned cross-engine handoff protocol for Chaos <see cref="PlayerOutputDirective"/> items.
/// Chaos Engine serializes validated directives onto <see cref="EventVisibility.INTERNAL_BUS_ONLY"/> envelopes;
/// owning non-Chaos engines materialize them via <see cref="ScadaEventEmitter.EmitFromDirective"/>.
/// </summary>
public static class ChaosDirectiveProtocol
{
    public const string InternalDirectiveEventType = "INTERNAL_CHAOS_PLAYER_DIRECTIVE";
    public const string PayloadMetadataKey = "directivePayloadJson";

    private static readonly System.Text.Json.JsonSerializerOptions JsonOptions = new()
    {
        PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.CamelCase,
        PropertyNameCaseInsensitive = true,
        Converters = { new JsonStringEnumConverter() }
    };

    public static EventEnvelope CreateInternalDirectiveHandoff(
        string eventId,
        long tick,
        string? targetEntityId,
        PlayerOutputDirective directive)
    {
        var resolvedArgs = ResolveStaticArgs(directive.StaticArgs, targetEntityId);
        var normalized = directive with { StaticArgs = resolvedArgs };
        string payloadJson = System.Text.Json.JsonSerializer.Serialize(normalized, JsonOptions);
        return EventEnvelope.CreateInternal(
            eventId: eventId,
            tick: tick,
            sourceEngine: EngineId.CHAOS_ENGINE,
            targetEntityId: targetEntityId,
            eventType: InternalDirectiveEventType,
            metadata: new Dictionary<string, string>
            {
                [PayloadMetadataKey] = payloadJson
            });
    }

    public static bool TryEmitMatchingDirective(
        EventEnvelope incoming,
        EngineId owningEngine,
        string expectedDomainShard,
        long tick,
        out EventEnvelope? playerEvent)
    {
        playerEvent = null;
        if (owningEngine == EngineId.CHAOS_ENGINE
            || incoming.Visibility != EventVisibility.INTERNAL_BUS_ONLY
            || !string.Equals(incoming.EventType, InternalDirectiveEventType, StringComparison.Ordinal)
            || incoming.Metadata is null
            || !incoming.Metadata.TryGetValue(PayloadMetadataKey, out string? json)
            || string.IsNullOrWhiteSpace(json))
        {
            return false;
        }

        var directive = System.Text.Json.JsonSerializer.Deserialize<PlayerOutputDirective>(json, JsonOptions);
        if (directive is null
            || directive.TargetEngine != owningEngine
            || !string.Equals(directive.DomainShard, expectedDomainShard, StringComparison.Ordinal))
        {
            return false;
        }

        string directiveKey = string.IsNullOrWhiteSpace(directive.DirectiveId)
            ? directive.MessageId.ToLowerInvariant()
            : directive.DirectiveId!;
        playerEvent = ScadaEventEmitter.EmitFromDirective(
            domainShard: directive.DomainShard,
            sourceEngine: owningEngine,
            eventId: $"dir-{directiveKey}-{incoming.TargetEntityId ?? "site"}-t{tick}",
            tick: tick,
            targetEntityId: incoming.TargetEntityId,
            messageId: directive.MessageId,
            args: directive.StaticArgs);
        return true;
    }

    private static IReadOnlyList<MessageArg>? ResolveStaticArgs(
        IReadOnlyList<MessageArg>? staticArgs,
        string? targetEntityId)
    {
        if (staticArgs is null || staticArgs.Count == 0 || string.IsNullOrWhiteSpace(targetEntityId))
        {
            return staticArgs;
        }

        List<MessageArg>? copy = null;
        for (int i = 0; i < staticArgs.Count; i++)
        {
            var arg = staticArgs[i];
            if (arg.StringValue == "$target")
            {
                copy ??= new List<MessageArg>(staticArgs);
                copy[i] = arg with { StringValue = targetEntityId };
            }
        }

        return copy ?? staticArgs;
    }
}
