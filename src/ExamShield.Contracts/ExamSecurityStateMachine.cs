namespace ExamShield.Contracts;

public sealed class ExamSecurityStateMachine
{
    private readonly IClock _clock;
    private readonly Dictionary<Guid, SecurityTransitionResult> _processed = [];
    private readonly List<StructuredDeviceEvent> _events = [];

    public ExamSecurityStateMachine(IClock clock, SecuritySessionState initialState = SecuritySessionState.Unenrolled)
    {
        _clock = clock;
        State = initialState;
    }

    public SecuritySessionState State { get; private set; }
    public IReadOnlyList<StructuredDeviceEvent> Events => _events;

    public SecurityTransitionResult Apply(SecurityTransitionRequest request, LockdownEvidence? evidence = null)
    {
        if (_processed.TryGetValue(request.CommandId, out var previous))
        {
            return previous with { Outcome = OperationOutcome.Duplicate, IsDuplicate = true, Message = "Duplicate command returned the original transition result." };
        }

        var prior = State;
        var rejection = Validate(request, evidence);
        if (rejection is not null)
        {
            var rejected = CreateResult(request, prior, prior, false, rejection.Value.Outcome, rejection.Value.Message, evidence);
            _processed[request.CommandId] = rejected;
            _events.Add(rejected.Event);
            return rejected;
        }

        State = request.RequestedState;
        var accepted = CreateResult(request, prior, State, true, OperationOutcome.Succeeded, $"Transitioned from {prior} to {State}.", evidence);
        _processed[request.CommandId] = accepted;
        _events.Add(accepted.Event);
        return accepted;
    }

    private (OperationOutcome Outcome, string Message)? Validate(SecurityTransitionRequest request, LockdownEvidence? evidence)
    {
        if (request.CommandId == Guid.Empty || string.IsNullOrWhiteSpace(request.IdempotencyKey))
            return (OperationOutcome.Rejected, "A command ID and idempotency key are required.");

        if (string.IsNullOrWhiteSpace(request.Actor) || string.IsNullOrWhiteSpace(request.TargetDeviceId) || string.IsNullOrWhiteSpace(request.Reason))
            return (OperationOutcome.Rejected, "Actor, target device and reason are required.");

        if (request.RequestedAtUtc > _clock.Now.AddMinutes(1) || _clock.Now - request.RequestedAtUtc > Phase2Protocol.CommandFreshness)
            return (OperationOutcome.Stale, "Command timestamp is outside the accepted freshness window.");

        if (request.ExpectedState != State)
            return (OperationOutcome.Rejected, $"Expected state {request.ExpectedState} does not match current state {State}.");

        if (!CanTransition(State, request.RequestedState))
            return (OperationOutcome.Rejected, $"Transition from {State} to {request.RequestedState} is not allowed.");

        if (request.RequestedState == SecuritySessionState.RestrictedSessionVerified)
        {
            if (evidence is null || !evidence.IsVerified || !evidence.IsFresh(_clock))
                return (OperationOutcome.Rejected, "Fresh independently verified lockdown evidence is required.");
            if (!string.Equals(evidence.DeviceId, request.TargetDeviceId, StringComparison.OrdinalIgnoreCase) || evidence.SessionId != request.SessionId)
                return (OperationOutcome.Rejected, "Evidence does not belong to the requested device and session.");
        }

        return null;
    }

    private static bool CanTransition(SecuritySessionState from, SecuritySessionState to)
    {
        if (to == SecuritySessionState.AuthorizedRecovery && from is not SecuritySessionState.Unenrolled and not SecuritySessionState.Unsupported)
            return true;
        if (to == SecuritySessionState.Degraded && from is SecuritySessionState.Prepared or SecuritySessionState.RestrictedSessionVerified or SecuritySessionState.WaitingForStart or SecuritySessionState.Running or SecuritySessionState.Ending)
            return true;
        if (to == SecuritySessionState.RecoveryRequired && from is SecuritySessionState.Provisioned or SecuritySessionState.Prepared or SecuritySessionState.RestrictedSessionVerified or SecuritySessionState.WaitingForStart or SecuritySessionState.Running or SecuritySessionState.Ending or SecuritySessionState.Degraded)
            return true;

        return (from, to) switch
        {
            (SecuritySessionState.Unenrolled, SecuritySessionState.Inspected) => true,
            (SecuritySessionState.Inspected, SecuritySessionState.Unsupported) => true,
            (SecuritySessionState.Inspected, SecuritySessionState.ProvisioningPreviewed) => true,
            (SecuritySessionState.Unsupported, SecuritySessionState.Inspected) => true,
            (SecuritySessionState.ProvisioningPreviewed, SecuritySessionState.Provisioned) => true,
            (SecuritySessionState.ProvisioningPreviewed, SecuritySessionState.Inspected) => true,
            (SecuritySessionState.Provisioned, SecuritySessionState.NeedsRemediation) => true,
            (SecuritySessionState.Provisioned, SecuritySessionState.PreflightReady) => true,
            (SecuritySessionState.NeedsRemediation, SecuritySessionState.Inspected) => true,
            (SecuritySessionState.NeedsRemediation, SecuritySessionState.ProvisioningPreviewed) => true,
            (SecuritySessionState.PreflightReady, SecuritySessionState.Prepared) => true,
            (SecuritySessionState.Prepared, SecuritySessionState.RestrictedSessionVerified) => true,
            (SecuritySessionState.Prepared, SecuritySessionState.NeedsRemediation) => true,
            (SecuritySessionState.RestrictedSessionVerified, SecuritySessionState.WaitingForStart) => true,
            (SecuritySessionState.WaitingForStart, SecuritySessionState.Running) => true,
            (SecuritySessionState.Running, SecuritySessionState.Ending) => true,
            (SecuritySessionState.Ending, SecuritySessionState.Released) => true,
            (SecuritySessionState.Released, SecuritySessionState.Inspected) => true,
            (SecuritySessionState.Degraded, SecuritySessionState.Inspected) => true,
            (SecuritySessionState.Degraded, SecuritySessionState.RecoveryRequired) => true,
            (SecuritySessionState.RecoveryRequired, SecuritySessionState.AuthorizedRecovery) => true,
            (SecuritySessionState.AuthorizedRecovery, SecuritySessionState.Inspected) => true,
            (SecuritySessionState.AuthorizedRecovery, SecuritySessionState.Released) => true,
            _ => false
        };
    }

    private SecurityTransitionResult CreateResult(
        SecurityTransitionRequest request,
        SecuritySessionState prior,
        SecuritySessionState next,
        bool accepted,
        OperationOutcome outcome,
        string message,
        LockdownEvidence? evidence)
    {
        var deviceEvent = new StructuredDeviceEvent(
            Guid.NewGuid(), request.TargetDeviceId, request.SessionId, _clock.Now,
            SecurityEventSource.DeviceAgent, "SecurityStateTransition",
            accepted ? IncidentSeverity.Information : IncidentSeverity.Attention,
            prior, next, request.CommandId, outcome,
            evidence is null ? null : new EvidenceReference("lockdown-evidence", $"device:{evidence.DeviceId};observed:{evidence.ObservedAtUtc:O}"),
            message);
        return new SecurityTransitionResult(accepted, outcome, prior, next, message, deviceEvent);
    }
}
