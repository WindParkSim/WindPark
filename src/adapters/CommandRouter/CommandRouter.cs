using WindPark.Contracts.Common;
using WindPark.Contracts.Domains;

namespace WindPark.Adapters.CommandRouter;

public sealed record CommandValidationResult(bool IsValid, string? RejectionReason = null);

/// <summary>
/// Validates operator and automation commands before they enter the simulation Command Queue.
/// Enforces Chaos firewall, canonical CommandType -> TargetEngine ownership, and required target keys.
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

        if (!CommandMetadataCatalog.IsValidTargetEngine(command.CommandType, command.TargetEngine))
        {
            var allowed = CommandMetadataCatalog.GetAllowedTargetEngines(command.CommandType);
            string allowedLabel = allowed.Count == 0 ? "NONE" : string.Join(", ", allowed);
            return new CommandValidationResult(
                false,
                $"Command '{command.CommandType}' cannot target '{command.TargetEngine}' (allowed: {allowedLabel}).");
        }

        if (!string.IsNullOrWhiteSpace(command.ActionBtnTag)
            && !ActionButtonTagValidator.IsValid(command.ActionBtnTag))
        {
            return new CommandValidationResult(false, $"Invalid ActionBtnTag format '{command.ActionBtnTag}'.");
        }

        if (command.CommandType == CommandType.UPDATE_WORK_ORDER_METADATA)
        {
            bool hasPayloadId = command.Payload.TryGetValue(CommandPayloadKeys.WorkOrderId, out var pid) && !string.IsNullOrWhiteSpace(pid);
            if (!hasPayloadId && string.IsNullOrWhiteSpace(command.TargetEntityId))
            {
                return new CommandValidationResult(false, "workOrderId or TargetEntityId is required for UPDATE_WORK_ORDER_METADATA.");
            }
        }

        if (OtControllerPolicy.IsControllerCommand(command.CommandType))
        {
            bool hasCtrlId = command.Payload.TryGetValue(CommandPayloadKeys.ControllerModuleId, out var cid) && !string.IsNullOrWhiteSpace(cid);
            if (!hasCtrlId && string.IsNullOrWhiteSpace(command.TargetEntityId))
            {
                return new CommandValidationResult(false, $"controllerModuleId or TargetEntityId is required for {command.CommandType}.");
            }
        }

        return new CommandValidationResult(true);
    }
}
