using System.Text.RegularExpressions;

namespace WindPark.Contracts.Common;

/// <summary>
/// Visual and lifecycle archetype governing click feedback, pulsing behavior, and completion styling.
/// Locked to the frozen master visual reference in docs/ui/action-btn-reference.html.
/// </summary>
public enum ActionButtonKind
{
    STATEFUL,
    ONE_SHOT,
    INSTANT_TOGGLE,
    EMERGENCY_RED,
    SYS_ARM_RED
}

/// <summary>
/// Canonical player-facing visual lifecycle state of an interactive SCADA button.
/// </summary>
public enum ActionButtonLifecycleState
{
    IDLE,
    QUEUED_PAUSED,
    EXECUTING,
    CONFIRMED_SELECTED,
    LOTO_SELECTED,
    CONFIRMED_COMPLETE,
    REJECTED,
    LOCKED_RED,
    EMERGENCY_SELECTED
}

/// <summary>
/// Authoritative engine-projected execution state for a tracked operator command or physical actuator.
/// </summary>
public enum ActuatorProgressState
{
    QUEUED_PAUSED,
    EXECUTING,
    COMPLETED,
    REJECTED,
    SUPERSEDED
}

/// <summary>
/// Player-safe projected actuator execution/receipt record exposed on ScadaSnapshot.ActiveActuators.
/// Strictly zero hidden Chaos fields.
/// </summary>
public sealed record ActiveActuatorRecord(
    string ActionBtnTag,
    CommandType CommandType,
    ActionButtonKind Kind,
    string? TargetEntityId,
    string MutexGroupKey,
    ActuatorProgressState ProgressState,
    long StartedTick,
    long? CompletedTick = null,
    int? EstimatedTicksRemaining = null,
    string? StatusMessage = null);

public static partial class ActionButtonTagValidator
{
    private static readonly Regex TagRegex = CreateTagRegex();

    public static bool IsValid(string? tag) =>
        !string.IsNullOrWhiteSpace(tag) && TagRegex.IsMatch(tag);

    [GeneratedRegex("^ACTION_BTN:[A-Z0-9_]+:[A-Z0-9_]+(:[A-Z0-9_-]+)?$", RegexOptions.CultureInvariant)]
    private static partial Regex CreateTagRegex();
}
