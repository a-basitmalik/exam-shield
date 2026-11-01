using ExamShield.Contracts;

var suite = new Phase2ContractTests();
return suite.Run();

internal sealed class Phase2ContractTests
{
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 11, 1, 6, 0, 0, TimeSpan.Zero));
    private int _passed;
    private int _failed;

    public int Run()
    {
        Run("legal state path reaches preflight ready", LegalPath);
        Run("illegal transition is rejected", IllegalTransition);
        Run("expected-state mismatch is rejected", ExpectedStateMismatch);
        Run("duplicate command is idempotent", DuplicateCommand);
        Run("stale and future commands are rejected", StaleCommands);
        Run("verification requires fresh matching evidence", VerificationEvidence);
        Run("verification rejects missing required control evidence", MissingRequiredEvidence);
        Run("recovery transition is available from active states", RecoveryPath);
        Run("profiles preserve distinct prerequisites", Profiles);

        Console.WriteLine();
        Console.WriteLine($"Phase 2 contract tests: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private void Run(string name, Action test)
    {
        try { test(); _passed++; Console.WriteLine($"PASS  {name}"); }
        catch (Exception error) { _failed++; Console.WriteLine($"FAIL  {name}\n      {error.Message}"); }
    }

    private void LegalPath()
    {
        var machine = new ExamSecurityStateMachine(_clock);
        Apply(machine, SecuritySessionState.Unenrolled, SecuritySessionState.Inspected);
        Apply(machine, SecuritySessionState.Inspected, SecuritySessionState.ProvisioningPreviewed);
        Apply(machine, SecuritySessionState.ProvisioningPreviewed, SecuritySessionState.Provisioned);
        var result = Apply(machine, SecuritySessionState.Provisioned, SecuritySessionState.PreflightReady);
        Equal(SecuritySessionState.PreflightReady, result.State, "state");
        Equal(4, machine.Events.Count, "event count");
    }

    private void IllegalTransition()
    {
        var machine = new ExamSecurityStateMachine(_clock);
        var result = Apply(machine, SecuritySessionState.Unenrolled, SecuritySessionState.Running, expectSuccess: false);
        Equal(OperationOutcome.Rejected, result.Outcome, "outcome");
        Equal(SecuritySessionState.Unenrolled, machine.State, "unchanged state");
    }

    private void ExpectedStateMismatch()
    {
        var machine = new ExamSecurityStateMachine(_clock);
        var result = Apply(machine, SecuritySessionState.Inspected, SecuritySessionState.ProvisioningPreviewed, expectSuccess: false);
        True(result.Message.Contains("does not match", StringComparison.Ordinal), "mismatch message");
    }

    private void DuplicateCommand()
    {
        var machine = new ExamSecurityStateMachine(_clock);
        var id = Guid.NewGuid();
        var request = Request(id, SecuritySessionState.Unenrolled, SecuritySessionState.Inspected);
        var first = machine.Apply(request);
        var duplicate = machine.Apply(request);
        True(first.Accepted, "first accepted");
        True(duplicate.IsDuplicate, "duplicate flagged");
        Equal(OperationOutcome.Duplicate, duplicate.Outcome, "duplicate outcome");
        Equal(1, machine.Events.Count, "duplicate does not add an event");
    }

    private void StaleCommands()
    {
        var stale = Request(Guid.NewGuid(), SecuritySessionState.Unenrolled, SecuritySessionState.Inspected) with { RequestedAtUtc = _clock.Now.AddMinutes(-6) };
        var future = Request(Guid.NewGuid(), SecuritySessionState.Unenrolled, SecuritySessionState.Inspected) with { RequestedAtUtc = _clock.Now.AddMinutes(2) };
        Equal(OperationOutcome.Stale, new ExamSecurityStateMachine(_clock).Apply(stale).Outcome, "stale outcome");
        Equal(OperationOutcome.Stale, new ExamSecurityStateMachine(_clock).Apply(future).Outcome, "future outcome");
    }

    private void VerificationEvidence()
    {
        var machine = new ExamSecurityStateMachine(_clock, SecuritySessionState.Prepared);
        var request = Request(Guid.NewGuid(), SecuritySessionState.Prepared, SecuritySessionState.RestrictedSessionVerified);
        var missing = machine.Apply(request);
        True(!missing.Accepted, "missing evidence rejected");

        machine = new ExamSecurityStateMachine(_clock, SecuritySessionState.Prepared);
        var wrongDevice = VerifiedEvidence("other-device", request.SessionId);
        True(!machine.Apply(request with { CommandId = Guid.NewGuid() }, wrongDevice).Accepted, "wrong device rejected");

        machine = new ExamSecurityStateMachine(_clock, SecuritySessionState.Prepared);
        var verified = machine.Apply(request with { CommandId = Guid.NewGuid() }, VerifiedEvidence("pilot-01", request.SessionId));
        True(verified.Accepted, "fresh matching evidence accepted");
    }

    private void RecoveryPath()
    {
        var machine = new ExamSecurityStateMachine(_clock, SecuritySessionState.Running);
        var recovery = Apply(machine, SecuritySessionState.Running, SecuritySessionState.AuthorizedRecovery);
        True(recovery.Accepted, "authorized recovery accepted");
        var inspected = Apply(machine, SecuritySessionState.AuthorizedRecovery, SecuritySessionState.Inspected);
        True(inspected.Accepted, "reinspection accepted");
    }

    private void MissingRequiredEvidence()
    {
        var controls = new[] { "exam-account", "shell-launcher" }.Select(key => new PolicyControlEvidence(key, key,
            EvidenceDisposition.Configured, EvidenceDisposition.Active, EvidenceDisposition.Verified, "fixture", _clock.Now,
            SecurityEventSource.WindowsOs)).ToArray();
        var evidence = new LockdownEvidence("pilot-01", Guid.NewGuid(), SecurityProfileKind.BaselineLab, "S-1-test",
            true, _clock.Now, controls, [], "fixture");
        True(!evidence.IsVerified, "missing recovery control must fail verification");
    }

    private static void Profiles()
    {
        Equal(3, SecurityProfiles.All.Count, "profile count");
        True(SecurityProfiles.StrictLabPilot.RequiredCapabilities.Contains("keyboard-filter"), "strict keyboard requirement");
        True(SecurityProfiles.AccessibleAccommodation.RequiredCapabilities.Contains("approved-assistive-tools"), "accommodation tools");
        True(!SecurityProfiles.BaselineLab.RequiredCapabilities.Contains("keyboard-filter"), "baseline distinction");
    }

    private SecurityTransitionResult Apply(
        ExamSecurityStateMachine machine,
        SecuritySessionState expected,
        SecuritySessionState requested,
        bool expectSuccess = true)
    {
        var result = machine.Apply(Request(Guid.NewGuid(), expected, requested));
        Equal(expectSuccess, result.Accepted, $"{expected}->{requested} accepted");
        return result;
    }

    private SecurityTransitionRequest Request(Guid id, SecuritySessionState expected, SecuritySessionState requested) => new(
        id, expected, requested, "test-operator", "pilot-01", Guid.Parse("10000000-0000-0000-0000-000000000001"),
        _clock.Now, "contract test", id.ToString("N"));

    private LockdownEvidence VerifiedEvidence(string deviceId, Guid? sessionId)
    {
        var controls = new[] { "exam-account", "shell-launcher", "recovery" }
            .Select(key => new PolicyControlEvidence(key, key, EvidenceDisposition.Configured, EvidenceDisposition.Active,
                EvidenceDisposition.Verified, "Verified test fixture.", _clock.Now, SecurityEventSource.WindowsOs))
            .ToArray();
        return new LockdownEvidence(deviceId, sessionId, SecurityProfileKind.StrictLabPilot, "S-1-5-21-demo", true, _clock.Now, controls, [], "Verified fixture.");
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"{label}: expected {expected}, received {actual}.");
    }

    private static void True(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock { public DateTimeOffset Now { get; } = now; }
}
