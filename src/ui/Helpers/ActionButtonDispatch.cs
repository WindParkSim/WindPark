using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;

namespace WindPark.UI.Helpers;

/// <summary>
/// Single unified UI helper for submitting canonical ACTION_BTN commands and resolving button
/// visual lifecycle states across all operational windows. Guarantees immediate t = 0 ms tracker
/// registration, quiet 1.4s CONFIRMED_COMPLETE hold, quiet 1.0s dim-amber REJECTED hold, and
/// inverted physical-tag LOTO_SELECTED resolution. Locked to docs/ui/action-btn-reference.html (Rev 7).
/// </summary>
public static class ActionButtonDispatch
{
    public static CommandValidationResult SubmitAction(
        this ISimulationSessionHost session,
        CommandEnvelope command)
    {
        ArgumentNullException.ThrowIfNull(session);
        ArgumentNullException.ThrowIfNull(command);

        var desc = ActionButtonCatalog.Resolve(command);
        long liveTick = Math.Max(command.IssuedAtTick, session.CurrentSnapshot.Tick);
        var tagged = string.IsNullOrWhiteSpace(command.ActionBtnTag)
            ? command with { ActionBtnTag = desc.ActionBtnTag, IssuedAtTick = liveTick }
            : (command.IssuedAtTick < liveTick ? command with { IssuedAtTick = liveTick } : command);

        var res = session.SubmitCommand(tagged);
        if (!res.IsValid)
        {
            session.ActionButtons.RecordImmediateRejection(tagged, res.RejectionReason);
            return res;
        }

        long recordTick = Math.Max(tagged.IssuedAtTick, session.CurrentSnapshot.Tick);
        var recordCmd = recordTick > tagged.IssuedAtTick ? tagged with { IssuedAtTick = recordTick } : tagged;
        if (!session.ActionButtons.TryGetPendingByMutex(desc.MutexGroupKey, out var existing)
            || !string.Equals(existing?.ActionBtnTag, desc.ActionBtnTag, StringComparison.OrdinalIgnoreCase))
        {
            session.ActionButtons.RecordSubmission(recordCmd, session.IsPaused);
        }

        return res;
    }

    public static ActionButtonLifecycleState ResolveStateful(
        this ISimulationSessionHost session,
        string actionBtnTag,
        string? targetEntityId,
        bool isConfirmedOnSnapshot,
        bool isLotoStyle = false)
    {
        return session.ActionButtons.ResolveState(
            actionBtnTag,
            targetEntityId,
            isConfirmedOnSnapshot,
            isLockedRed: false,
            isLotoSelectedStyle: isLotoStyle);
    }

    public static ActionButtonLifecycleState ResolveOneShot(
        this ISimulationSessionHost session,
        string actionBtnTag,
        string? targetEntityId,
        bool isActivelyRunningOnSnapshot = false)
    {
        // Authoritative snapshot transition always wins: never stop pulsing early while the physical actuator is still running!
        if (isActivelyRunningOnSnapshot)
        {
            return session.IsPaused
                ? ActionButtonLifecycleState.QUEUED_PAUSED
                : ActionButtonLifecycleState.EXECUTING;
        }

        var state = session.ActionButtons.ResolveState(
            actionBtnTag,
            targetEntityId,
            isConfirmedOnSnapshot: false,
            isLockedRed: false);

        if (state is ActionButtonLifecycleState.QUEUED_PAUSED
            or ActionButtonLifecycleState.EXECUTING
            or ActionButtonLifecycleState.CONFIRMED_COMPLETE
            or ActionButtonLifecycleState.REJECTED)
        {
            return state;
        }

        return ActionButtonLifecycleState.IDLE;
    }

    public static ActionButtonLifecycleState ResolveInstantToggle(
        bool isSelected,
        bool isEmergencyChoice = false,
        bool isLotoStyle = false)
    {
        if (!isSelected)
        {
            return ActionButtonLifecycleState.IDLE;
        }

        if (isEmergencyChoice)
        {
            return ActionButtonLifecycleState.EMERGENCY_SELECTED;
        }

        return isLotoStyle
            ? ActionButtonLifecycleState.LOTO_SELECTED
            : ActionButtonLifecycleState.CONFIRMED_SELECTED;
    }

    public static ActionButtonLifecycleState ResolveEmergency(
        this ISimulationSessionHost session,
        string emergencyTag,
        string? targetEntityId,
        bool isIsolatingOnSnapshot,
        bool isLockedRed)
    {
        if (isIsolatingOnSnapshot)
        {
            return session.IsPaused
                ? ActionButtonLifecycleState.QUEUED_PAUSED
                : ActionButtonLifecycleState.EXECUTING;
        }

        return session.ActionButtons.ResolveState(
            emergencyTag,
            targetEntityId,
            isConfirmedOnSnapshot: false,
            isLockedRed: isLockedRed);
    }

    public static ActionButtonLifecycleState ResolveSysArm(
        this ISimulationSessionHost session,
        string sysArmTag,
        string? targetEntityId,
        bool isArmingOnSnapshot)
    {
        if (isArmingOnSnapshot)
        {
            return session.IsPaused
                ? ActionButtonLifecycleState.QUEUED_PAUSED
                : ActionButtonLifecycleState.EXECUTING;
        }

        var state = session.ActionButtons.ResolveState(
            sysArmTag,
            targetEntityId,
            isConfirmedOnSnapshot: false,
            isLockedRed: false);

        return state is ActionButtonLifecycleState.QUEUED_PAUSED
            or ActionButtonLifecycleState.EXECUTING
            or ActionButtonLifecycleState.REJECTED
            ? state
            : ActionButtonLifecycleState.IDLE;
    }
}
