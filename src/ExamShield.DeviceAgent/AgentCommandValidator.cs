using ExamShield.Contracts;

namespace ExamShield.DeviceAgent;

public sealed class AgentCommandValidator(IClock clock, AgentOptions options)
{
    public string? Validate(AgentCommandEnvelope command)
    {
        if (command.SchemaVersion != Phase2Protocol.SchemaVersion)
            return $"Unsupported schema version {command.SchemaVersion}.";
        if (command.CommandId == Guid.Empty)
            return "CommandId is required.";
        if (string.IsNullOrWhiteSpace(command.IdempotencyKey) || command.IdempotencyKey.Length > 160)
            return "A bounded idempotency key is required.";
        if (!string.Equals(command.DeviceId, options.DeviceId, StringComparison.OrdinalIgnoreCase))
            return "The command target does not match this enrolled device.";
        if (string.IsNullOrWhiteSpace(command.Actor) || command.Actor.Length > 160)
            return "A bounded actor is required.";
        if (string.IsNullOrWhiteSpace(command.Reason) || command.Reason.Length > 500)
            return "A bounded reason is required.";
        if (command.RequestedAtUtc > clock.Now.AddMinutes(1) || clock.Now - command.RequestedAtUtc > Phase2Protocol.CommandFreshness)
            return "The command is outside the accepted freshness window.";
        if (!Enum.IsDefined(command.Action) || !Enum.IsDefined(command.ExpectedState) || !Enum.IsDefined(command.SecurityProfile))
            return "The command contains an unknown action, state or security profile.";
        return null;
    }
}
