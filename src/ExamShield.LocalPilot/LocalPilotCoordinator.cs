using ExamShield.Contracts;

namespace ExamShield.LocalPilot;

public enum LocalPilotScenario
{
    DroppedAgentConnection,
    DuplicateRequest,
    DelayedAcknowledgement,
    UnsupportedOs,
    PolicyMismatch,
    AppCrashRestart,
    RejectedRelease,
    RollbackFailure
}

public sealed record LocalPilotScenarioResult(
    LocalPilotScenario Scenario,
    OperationOutcome Outcome,
    SecuritySessionState State,
    string UserFacingStatus,
    bool CandidateAdmissionAllowed,
    TimeSpan SimulatedAcknowledgementDelay,
    IReadOnlyList<StructuredDeviceEvent> Events);

/// <summary>
/// Deterministic, in-process failure harness. It opens no socket, creates no inbound listener and never calls
/// Windows policy APIs. Its evidence is always tagged LocalPilot or Simulated.
/// </summary>
public sealed class LocalPilotCoordinator(IClock clock)
{
    private const string DeviceId = "local-pilot-simulation-01";

    public Task<LocalPilotScenarioResult> RunAsync(LocalPilotScenario scenario, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        return Task.FromResult(scenario switch
        {
            LocalPilotScenario.DroppedAgentConnection => Result(scenario, OperationOutcome.TimedOut, SecuritySessionState.Degraded,
                "Unknown / Disconnected — verification cannot be obtained.", false,
                Event("AgentConnectionDropped", OperationOutcome.TimedOut, SecuritySessionState.Running, SecuritySessionState.Degraded,
                    "Bounded IPC timeout; stale locked status was removed.")),
            LocalPilotScenario.DuplicateRequest => DuplicateScenario(),
            LocalPilotScenario.DelayedAcknowledgement => Result(scenario, OperationOutcome.TimedOut, SecuritySessionState.PreflightReady,
                "Acknowledgement delayed beyond the command timeout; do not assume preparation succeeded.", false,
                Event("AcknowledgementTimeout", OperationOutcome.TimedOut, SecuritySessionState.PreflightReady, SecuritySessionState.PreflightReady,
                    "A simulated six-second acknowledgement exceeded a five-second UI timeout."), TimeSpan.FromSeconds(6)),
            LocalPilotScenario.UnsupportedOs => Result(scenario, OperationOutcome.Unsupported, SecuritySessionState.Unsupported,
                "Unsupported OS — Simulation Mode / Not Securely Locked.", false,
                Event("CompatibilityRejected", OperationOutcome.Unsupported, SecuritySessionState.Inspected, SecuritySessionState.Unsupported,
                    "Simulated Windows Home fixture lacks the required pilot controls.")),
            LocalPilotScenario.PolicyMismatch => Result(scenario, OperationOutcome.Failed, SecuritySessionState.NeedsRemediation,
                "Policy configured but active/test evidence does not match the selected profile.", false,
                Event("PolicyEvidenceMismatch", OperationOutcome.Failed, SecuritySessionState.Prepared, SecuritySessionState.NeedsRemediation,
                    "Configured, active and tested states differed; verification was withheld.")),
            LocalPilotScenario.AppCrashRestart => Result(scenario, OperationOutcome.Accepted, SecuritySessionState.RecoveryRequired,
                "Application exited unexpectedly; Shell Launcher restart and loop behavior require native Windows evidence.", false,
                Event("ExamAppCrash", OperationOutcome.Failed, SecuritySessionState.Running, SecuritySessionState.Degraded,
                    "Simulated process exit; no claim about native Shell Launcher restart."),
                Event("RecoveryRequired", OperationOutcome.Accepted, SecuritySessionState.Degraded, SecuritySessionState.RecoveryRequired,
                    "A separate administrator recovery path is required.")),
            LocalPilotScenario.RejectedRelease => RejectedReleaseScenario(),
            LocalPilotScenario.RollbackFailure => Result(scenario, OperationOutcome.Failed, SecuritySessionState.RecoveryRequired,
                "Rollback verification failed — stop pilot activity and use the independent rescue administrator.", false,
                Event("RollbackReadbackMismatch", OperationOutcome.Failed, SecuritySessionState.AuthorizedRecovery, SecuritySessionState.RecoveryRequired,
                    "Simulated policy read-back mismatch; no success toast is permitted.")),
            _ => throw new ArgumentOutOfRangeException(nameof(scenario))
        });
    }

    public async Task<IReadOnlyList<LocalPilotScenarioResult>> RunAllAsync(CancellationToken cancellationToken = default)
    {
        var results = new List<LocalPilotScenarioResult>();
        foreach (var scenario in Enum.GetValues<LocalPilotScenario>())
            results.Add(await RunAsync(scenario, cancellationToken));
        return results;
    }

    private LocalPilotScenarioResult DuplicateScenario()
    {
        var machine = new ExamSecurityStateMachine(clock);
        var id = Guid.NewGuid();
        var request = Request(id, SecuritySessionState.Unenrolled, SecuritySessionState.Inspected, "duplicate replay fixture");
        machine.Apply(request);
        var duplicate = machine.Apply(request);
        return Result(LocalPilotScenario.DuplicateRequest, duplicate.Outcome, duplicate.State,
            "Duplicate command returned the original result without a second transition.", false,
            machine.Events.Select(item => item with { Source = SecurityEventSource.LocalPilot }).ToArray());
    }

    private LocalPilotScenarioResult RejectedReleaseScenario()
    {
        var machine = new ExamSecurityStateMachine(clock, SecuritySessionState.Running);
        var transition = machine.Apply(Request(Guid.NewGuid(), SecuritySessionState.Running, SecuritySessionState.Released,
            "release without ending or authorized recovery"));
        return Result(LocalPilotScenario.RejectedRelease, transition.Outcome, transition.State,
            "Release rejected — the request did not follow ending or authorized recovery.", false,
            machine.Events.Select(item => item with { Source = SecurityEventSource.LocalPilot }).ToArray());
    }

    private LocalPilotScenarioResult Result(LocalPilotScenario scenario, OperationOutcome outcome, SecuritySessionState state,
        string status, bool admission, StructuredDeviceEvent item, TimeSpan? delay = null) =>
        new(scenario, outcome, state, status, admission, delay ?? TimeSpan.Zero, [item]);

    private LocalPilotScenarioResult Result(LocalPilotScenario scenario, OperationOutcome outcome, SecuritySessionState state,
        string status, bool admission, StructuredDeviceEvent first, StructuredDeviceEvent second) =>
        new(scenario, outcome, state, status, admission, TimeSpan.Zero, [first, second]);

    private LocalPilotScenarioResult Result(LocalPilotScenario scenario, OperationOutcome outcome, SecuritySessionState state,
        string status, bool admission, IReadOnlyList<StructuredDeviceEvent> events) =>
        new(scenario, outcome, state, status, admission, TimeSpan.Zero, events);

    private StructuredDeviceEvent Event(string type, OperationOutcome outcome, SecuritySessionState prior,
        SecuritySessionState next, string detail) => new(Guid.NewGuid(), DeviceId, null, clock.Now, SecurityEventSource.LocalPilot,
            type, outcome is OperationOutcome.Succeeded or OperationOutcome.Accepted or OperationOutcome.Duplicate
                ? IncidentSeverity.Information : IncidentSeverity.Attention,
            prior, next, null, outcome, null, detail);

    private SecurityTransitionRequest Request(Guid id, SecuritySessionState expected, SecuritySessionState requested, string reason) =>
        new(id, expected, requested, "ExamShield.LocalPilot", DeviceId, null, clock.Now, reason, id.ToString("N"));
}
