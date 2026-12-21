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

        if (command.TargetEngine == EngineId.CHAOS_ENGINE)
        {
            return new CommandValidationResult(false, "CHAOS_ENGINE is hidden and cannot be commanded.");
        }

        if (!string.IsNullOrWhiteSpace(command.ActionBtnTag)
            && !ActionButtonTagValidator.IsValid(command.ActionBtnTag))
        {
            return new CommandValidationResult(false, $"Invalid ActionBtnTag format '{command.ActionBtnTag}'.");
        }

        return new CommandValidationResult(true);
    }
}
