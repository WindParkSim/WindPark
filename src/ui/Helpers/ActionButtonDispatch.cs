using WindPark.Adapters.CommandRouter;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.UI.Theme;

namespace WindPark.UI.Helpers;

/// <summary>
/// Unified UI helper for submitting canonical ACTION_BTN commands and resolving button visual states
/// across all operational windows. Ensures immediate t = 0 ms tracker registration on both live
/// SimulationSessionHost and test FakeSessionHost instances.
/// </summary>
public static class ActionButtonDispatch
{
    public static ScadaButtonVisualState ToLegacy(ActionButtonLifecycleState state) => state switch
    {
        ActionButtonLifecycleState.QUEUED_PAUSED or ActionButtonLifecycleState.EXECUTING => ScadaButtonVisualState.Executing,
        ActionButtonLifecycleState.CONFIRMED_SELECTED => ScadaButtonVisualState.Selected,
        ActionButtonLifecycleState.EMERGENCY_SELECTED => ScadaButtonVisualState.EmergencySelected,
        _ => ScadaButtonVisualState.Normal
    };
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
        if (res.IsValid && session.CurrentSnapshot.Tick <= tagged.IssuedAtTick)
        {
            if (!session.ActionButtons.TryGetPendingByMutex(desc.MutexGroupKey, out var existing)
                || !string.Equals(existing?.ActionBtnTag, desc.ActionBtnTag, StringComparison.OrdinalIgnoreCase))
            {
                session.ActionButtons.RecordSubmission(tagged, session.IsPaused);
            }
        }
        else
        {
            session.ActionButtons.RecordImmediateRejection(tagged, res.RejectionReason);
        }

        return res;
    }

    public static ActionButtonLifecycleState ResolveStateful(
        this ISimulationSessionHost session,
        string actionBtnTag,
        string? targetEntityId,
        bool isConfirmedOnSnapshot)
    {
        return session.ActionButtons.ResolveState(
            actionBtnTag,
            targetEntityId,
            isConfirmedOnSnapshot,
            isLockedRed: false);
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
            or ActionButtonLifecycleState.CONFIRMED_COMPLETE)
        {
            return state;
        }

        return ActionButtonLifecycleState.IDLE;
    }
}
