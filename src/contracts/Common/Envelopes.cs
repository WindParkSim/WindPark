using System.Collections.Immutable;
using System.Text.Json.Serialization;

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

/// <summary>
/// Extensible 3-channel event record (Alert, Message, Notice, plus Internal Bus).
/// Simulation engines emit structured (MessageId, Args) via ScadaEventEmitter with zero English prose formatting;
/// localized text is rendered on demand at the adapter/UI edge via MessageCatalog + MessageTemplateRenderer.
/// </summary>
public sealed record EventEnvelope
{
    [JsonConstructor]
    public EventEnvelope(
        string eventId,
        long tick,
        EngineId sourceEngine,
        string? targetEntityId,
        string eventType,
        EventVisibility visibility,
        EventChannel channel,
        string? messageId = null,
        ImmutableArray<MessageArg> args = default,
        long sequenceId = 0,
        long? lastUpdatedTick = null,
        int occurrenceCount = 1,
        string? conditionKey = null,
        string? groupKey = null,
        EventInboxState inboxState = EventInboxState.ACTIVE,
        bool isRead = false,
        ImmutableArray<EventEntityLink> links = default,
        ImmutableArray<EventAttribute> attributes = default,
        AlertFacet? alert = null,
        MessageFacet? message = null,
        NoticeFacet? notice = null,
        IReadOnlyDictionary<string, string>? metadata = null)
    {
        EventId = eventId;
        SequenceId = Math.Max(0L, sequenceId);
        Tick = tick;
        LastUpdatedTick = lastUpdatedTick;
        OccurrenceCount = Math.Max(1, occurrenceCount);
        SourceEngine = sourceEngine;
        TargetEntityId = targetEntityId;
        EventType = eventType;
        Visibility = visibility;
        Channel = channel;
        MessageId = messageId;
        Args = args.IsDefault ? ImmutableArray<MessageArg>.Empty : args;
        ConditionKey = conditionKey;
        GroupKey = groupKey;
        InboxState = inboxState;
        IsRead = isRead;
        Links = links.IsDefault ? ImmutableArray<EventEntityLink>.Empty : links;
        Attributes = attributes.IsDefault ? ImmutableArray<EventAttribute>.Empty : attributes;
        Alert = alert;
        Message = message;
        Notice = notice;
        Metadata = metadata;
    }

    public string EventId { get; init; }
    public long SequenceId { get; init; }
    public long Tick { get; init; }
    public long? LastUpdatedTick { get; init; }
    public int OccurrenceCount { get; init; }
    public EngineId SourceEngine { get; init; }
    public string? TargetEntityId { get; init; }
    public string EventType { get; init; }
    public EventVisibility Visibility { get; init; }
    public EventChannel Channel { get; init; }
    public string? MessageId { get; init; }
    public ImmutableArray<MessageArg> Args { get; init; }
    public string? ConditionKey { get; init; }
    public string? GroupKey { get; init; }
    public EventInboxState InboxState { get; init; }
    public bool IsRead { get; init; }
    public ImmutableArray<EventEntityLink> Links { get; init; }
    public ImmutableArray<EventAttribute> Attributes { get; init; }
    public AlertFacet? Alert { get; init; }
    public MessageFacet? Message { get; init; }
    public NoticeFacet? Notice { get; init; }
    public IReadOnlyDictionary<string, string>? Metadata { get; init; }

    [JsonIgnore]
    public AlarmSeverity Severity => Alert?.Severity ?? AlarmSeverity.INFO;

    [JsonIgnore]
    public string? AlarmCode => Alert?.AlarmCode ?? Message?.ReferenceCode;

    /// <summary>
    /// Diagnostic identifier or raw-arg fallback; UI edge renders localized prose via MessageCatalog.
    /// </summary>
    [JsonIgnore]
    public string Summary => TryExtractRawArgFallback() ?? MessageId ?? EventType;

    public bool TryGetArg(string key, out MessageArg arg)
    {
        for (int i = 0; i < Args.Length; i++)
        {
            if (string.Equals(Args[i].Key, key, StringComparison.Ordinal))
            {
                arg = Args[i];
                return true;
            }
        }

        arg = default;
        return false;
    }

    public bool TryGetAttribute(string key, out EventAttribute attribute)
    {
        for (int i = 0; i < Attributes.Length; i++)
        {
            if (string.Equals(Attributes[i].Key, key, StringComparison.Ordinal))
            {
                attribute = Attributes[i];
                return true;
            }
        }

        attribute = default;
        return false;
    }

    /// <summary>
    /// Factory for INTERNAL_BUS_ONLY / DEV_DIAGNOSTIC_ONLY cross-engine handoff envelopes (zero player prose).
    /// </summary>
    public static EventEnvelope CreateInternal(
        string eventId,
        long tick,
        EngineId sourceEngine,
        string? targetEntityId,
        string eventType,
        IReadOnlyDictionary<string, string>? metadata = null,
        EventVisibility visibility = EventVisibility.INTERNAL_BUS_ONLY)
    {
        if (visibility == EventVisibility.PLAYER_SCADA)
        {
            throw new ArgumentException("CreateInternal cannot be used with PLAYER_SCADA visibility.", nameof(visibility));
        }

        return new EventEnvelope(
            eventId: eventId,
            tick: tick,
            sourceEngine: sourceEngine,
            targetEntityId: targetEntityId,
            eventType: eventType,
            visibility: visibility,
            channel: EventChannel.INTERNAL,
            messageId: null,
            args: ImmutableArray<MessageArg>.Empty,
            inboxState: EventInboxState.LOG_ONLY,
            isRead: true,
            metadata: metadata);
    }

    private string? TryExtractRawArgFallback()
    {
        for (int i = 0; i < Args.Length; i++)
        {
            var a = Args[i];
            if (a.Key is "rawText" or "noteText" && !string.IsNullOrEmpty(a.StringValue))
            {
                return a.StringValue;
            }
        }

        if (Channel == EventChannel.INTERNAL
            && Metadata is not null
            && Metadata.TryGetValue("statusMessage", out string? statusMsg)
            && !string.IsNullOrEmpty(statusMsg))
        {
            return statusMsg;
        }

        return null;
    }
}
