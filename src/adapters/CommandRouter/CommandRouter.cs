using WindPark.Contracts.Common;

namespace WindPark.Adapters.CommandRouter;

public sealed record CommandValidationResult(bool IsValid, string? RejectionReason = null);

/// <summary>
/// Validates operator and automation commands before they enter the simulation Command Queue.
/// </summary>
public static class CommandRouter
{
    public static CommandValidationResult Validate(CommandEnvelope command)
    {
        if (string.IsNullOrWhiteSpace(command.CommandId))
        {
            return new CommandValidationResult(false, "CommandId is required.");
        }

        if (command.IssuedAtTick < 0)
        {
            return new CommandValidationResult(false, "IssuedAtTick must be non-negative.");
        }

        if (command.TargetEngine == EngineId.CHAOS_ENGINE)
        {
            return new CommandValidationResult(false, "CHAOS_ENGINE is hidden and cannot be commanded.");
        }

        if (!string.IsNullOrWhiteSpace(command.ActionBtnTag)
            && !ActionButtonTagValidator.IsValid(command.ActionBtnTag))
        {
            return new CommandValidationResult(false, $"Invalid ActionBtnTag format '{command.ActionBtnTag}'.");
        }

        if (command.CommandType == CommandType.UPDATE_WORK_ORDER_METADATA)
        {
            bool hasPayloadId = command.Payload.TryGetValue("workOrderId", out var pid) && !string.IsNullOrWhiteSpace(pid);
            if (!hasPayloadId && string.IsNullOrWhiteSpace(command.TargetEntityId))
            {
                return new CommandValidationResult(false, "workOrderId or TargetEntityId is required for UPDATE_WORK_ORDER_METADATA.");
            }
        }

        if (command.CommandType is CommandType.REBOOT_OT_CONTROLLER
            or CommandType.RUN_CONTROLLER_DIAGNOSTIC
            or CommandType.FORCE_POLL_RTU
            or CommandType.RESET_IED_86_LOCKOUT
            or CommandType.SET_PIDS_ZONE_BYPASS
            or CommandType.SET_PACS_ACCESS_CONTROL
            or CommandType.SET_OT_IDS_ISOLATION
            or CommandType.DEBUG_SET_CONTROLLER_STATE)
        {
            bool hasCtrlId = command.Payload.TryGetValue("controllerModuleId", out var cid) && !string.IsNullOrWhiteSpace(cid);
            if (!hasCtrlId && string.IsNullOrWhiteSpace(command.TargetEntityId))
            {
                return new CommandValidationResult(false, $"controllerModuleId or TargetEntityId is required for {command.CommandType}.");
            }
        }

        return new CommandValidationResult(true);
    }
}
