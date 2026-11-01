namespace ExamShield.Contracts;

public enum SecuritySessionState
{
    Unenrolled,
    Inspected,
    Unsupported,
    ProvisioningPreviewed,
    Provisioned,
    NeedsRemediation,
    PreflightReady,
    Prepared,
    RestrictedSessionVerified,
    WaitingForStart,
    Running,
    Ending,
    Released,
    Degraded,
    RecoveryRequired,
    AuthorizedRecovery
}

public enum CapabilityDisposition { Supported, Unsupported, NeedsAdminProvisioning, NotTested, Unknown }
public enum EvidenceDisposition { Unknown, Configured, Active, Verified, Failed, Unsupported, NotTested, Stale }
public enum PreflightSeverity { Blocking, ActionRequired, Warning, Informational, Pass, NotTested }
public enum PilotDeviceSource { Simulation, PilotDevice }
public enum SecurityEventSource { Simulated, DeviceAgent, WindowsOs, Provisioning, StudentApp, LocalPilot }
public enum OperationOutcome { Accepted, Rejected, Succeeded, Failed, TimedOut, Duplicate, Stale, Unauthorized, Unsupported }
public enum SecurityProfileKind { BaselineLab, StrictLabPilot, AccessibleAccommodation }

public enum AgentVerb
{
    GetCapabilities,
    GetHealth,
    RunPreflight,
    GetStatus,
    RequestPrepare,
    GetPolicyEvidence,
    ReportExamAppStarted,
    ReportExamAppStopped,
    RequestAuthorizedRelease,
    GetRecentEvents
}

public static class Phase2Protocol
{
    public const int SchemaVersion = 1;
    public const int MaximumMessageBytes = 64 * 1024;
    public static readonly TimeSpan CommandFreshness = TimeSpan.FromMinutes(5);
    public static readonly TimeSpan EvidenceFreshness = TimeSpan.FromMinutes(10);
}

public sealed record EvidenceReference(string Kind, string Reference, string? Sha256 = null, bool IsRedacted = true);

public sealed record CapabilityCheck(
    string Key,
    string Title,
    CapabilityDisposition Status,
    PreflightSeverity Severity,
    string Evidence,
    string Recommendation,
    DateTimeOffset ObservedAtUtc,
    SecurityEventSource Source,
    bool IsBlocking = false,
    EvidenceReference? EvidenceReference = null);

public sealed record DeviceCapabilityReport(
    string DeviceId,
    string MachineName,
    string OperatingSystem,
    string Edition,
    string Build,
    string Architecture,
    bool IsWindows,
    bool IsEnrolled,
    PilotDeviceSource Source,
    DateTimeOffset ObservedAtUtc,
    IReadOnlyList<CapabilityCheck> Checks,
    string Summary)
{
    public bool HasBlockingFailure => Checks.Any(check => check.IsBlocking && check.Status != CapabilityDisposition.Supported);
    public bool IsPreflightReady => IsWindows && IsEnrolled && !HasBlockingFailure && Checks.All(check => check.Severity != PreflightSeverity.Blocking);
}

public sealed record PolicyControlEvidence(
    string Key,
    string Label,
    EvidenceDisposition Configuration,
    EvidenceDisposition Activation,
    EvidenceDisposition RestrictionTest,
    string Detail,
    DateTimeOffset ObservedAtUtc,
    SecurityEventSource Source,
    EvidenceReference? Reference = null)
{
    public bool IsVerified => Configuration is EvidenceDisposition.Configured or EvidenceDisposition.Active or EvidenceDisposition.Verified
        && Activation is EvidenceDisposition.Active or EvidenceDisposition.Verified
        && RestrictionTest == EvidenceDisposition.Verified;
}

public sealed record LockdownEvidence(
    string DeviceId,
    Guid? SessionId,
    SecurityProfileKind Profile,
    string ExamAccountSid,
    bool CorrectUserSession,
    DateTimeOffset ObservedAtUtc,
    IReadOnlyList<PolicyControlEvidence> Controls,
    IReadOnlyList<string> Limitations,
    string Summary)
{
    private static readonly string[] RequiredControlKeys = ["exam-account", "shell-launcher", "recovery"];
    public bool IsVerified => CorrectUserSession && RequiredControlKeys.All(key =>
        Controls.FirstOrDefault(control => control.Key.Equals(key, StringComparison.OrdinalIgnoreCase))?.IsVerified == true);
    public bool IsFresh(IClock clock) => clock.Now - ObservedAtUtc <= Phase2Protocol.EvidenceFreshness;
}

public sealed record SecurityProfileDefinition(
    SecurityProfileKind Id,
    string DisplayName,
    string Description,
    IReadOnlyList<string> RequiredCapabilities,
    IReadOnlyList<string> IntendedControls,
    IReadOnlyList<string> RequiredManualTests,
    IReadOnlyList<string> Limitations);

public sealed record AgentCommandEnvelope(
    int SchemaVersion,
    Guid CommandId,
    AgentVerb Action,
    string DeviceId,
    Guid? SessionId,
    DateTimeOffset RequestedAtUtc,
    SecuritySessionState ExpectedState,
    SecurityProfileKind SecurityProfile,
    string Reason,
    string Actor,
    string IdempotencyKey);

public sealed record AgentResponseEnvelope(
    int SchemaVersion,
    Guid CommandId,
    bool Accepted,
    OperationOutcome Outcome,
    SecuritySessionState State,
    string Message,
    DateTimeOffset RespondedAtUtc,
    object? Payload = null,
    string? EventId = null);

public sealed record SecurityTransitionRequest(
    Guid CommandId,
    SecuritySessionState ExpectedState,
    SecuritySessionState RequestedState,
    string Actor,
    string TargetDeviceId,
    Guid? SessionId,
    DateTimeOffset RequestedAtUtc,
    string Reason,
    string IdempotencyKey);

public sealed record SecurityTransitionResult(
    bool Accepted,
    OperationOutcome Outcome,
    SecuritySessionState PriorState,
    SecuritySessionState State,
    string Message,
    StructuredDeviceEvent Event,
    bool IsDuplicate = false);

public sealed record StructuredDeviceEvent(
    Guid EventId,
    string DeviceId,
    Guid? SessionId,
    DateTimeOffset OccurredAtUtc,
    SecurityEventSource Source,
    string EventType,
    IncidentSeverity Severity,
    SecuritySessionState PriorState,
    SecuritySessionState NewState,
    Guid? CommandId,
    OperationOutcome Result,
    EvidenceReference? EvidenceReference,
    string RedactedDetails);

public sealed record AgentHealth(
    string DeviceId,
    string Version,
    bool IsRunning,
    bool IpcAvailable,
    DateTimeOffset StartedAtUtc,
    DateTimeOffset ObservedAtUtc,
    SecuritySessionState State,
    string Detail);

public sealed record OperationResult(
    bool Succeeded,
    OperationOutcome Outcome,
    SecuritySessionState State,
    string Message,
    Guid CommandId,
    DateTimeOffset AtUtc,
    EvidenceReference? Evidence = null);

public sealed record PrepareExamRequest(AgentCommandEnvelope Command, string ExamAccountSid, string ExamApplicationPath);
public sealed record StartExamRequest(AgentCommandEnvelope Command, Guid ExamId, Guid CandidateId);
public sealed record EndExamRequest(AgentCommandEnvelope Command, Guid AttemptId, string Reason);
public sealed record ReleaseRequest(AgentCommandEnvelope Command, string AuthorizationReference);

public sealed record DeviceAuthorization(
    string DeviceId,
    bool InstitutionOwned,
    string ItApprovalReference,
    string RescueAdministratorSid,
    string RescueLoginEvidenceReference,
    string SnapshotOrBackupReference,
    string Operator,
    DateTimeOffset AuthorizedAtUtc)
{
    public bool IsComplete => InstitutionOwned
        && !string.IsNullOrWhiteSpace(ItApprovalReference)
        && !string.IsNullOrWhiteSpace(RescueAdministratorSid)
        && !string.IsNullOrWhiteSpace(RescueLoginEvidenceReference)
        && !string.IsNullOrWhiteSpace(SnapshotOrBackupReference)
        && !string.IsNullOrWhiteSpace(Operator);
}

public sealed record ProvisioningChange(string Control, string Scope, string Before, string After, bool RequiresRestart, bool RequiresSignIn);

public sealed record ProvisioningPreview(
    Guid OperationId,
    string DeviceId,
    string ExamAccountName,
    string ExamAccountSid,
    SecurityProfileKind Profile,
    DateTimeOffset CreatedAtUtc,
    DeviceAuthorization Authorization,
    IReadOnlyList<ProvisioningChange> Changes,
    IReadOnlyList<string> BlockingIssues,
    string RollbackCommand,
    bool IsReadOnly = true)
{
    public bool CanApply => Authorization.IsComplete && BlockingIssues.Count == 0 && Changes.Count > 0;
}

public sealed record PolicyBackupManifest(
    Guid BackupId,
    string DeviceId,
    string ExamAccountSid,
    DateTimeOffset CreatedAtUtc,
    string ManifestPath,
    string Sha256,
    IReadOnlyDictionary<string, string> PreviousValues,
    bool RescueLoginVerified);

public sealed record ProvisioningResult(
    Guid OperationId,
    bool Succeeded,
    OperationOutcome Outcome,
    string Message,
    PolicyBackupManifest? Backup,
    IReadOnlyList<PolicyControlEvidence> Evidence,
    bool RestartRequired,
    bool SignInRequired);

public sealed record DiagnosticsArtifact(string Path, string Sha256, DateTimeOffset CreatedAtUtc, bool Redacted, int EventCount);

public sealed record PilotDeviceSnapshot(
    string DeviceId,
    string Code,
    PilotDeviceSource Source,
    SecuritySessionState State,
    DateTimeOffset? LastVerifiedAtUtc,
    DeviceCapabilityReport? Capabilities,
    LockdownEvidence? Evidence,
    AgentHealth? Health,
    string StatusExplanation);
