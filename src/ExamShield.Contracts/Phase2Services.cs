namespace ExamShield.Contracts;

public interface IWindowsCapabilityProbe
{
    Task<DeviceCapabilityReport> InspectAsync(CancellationToken cancellationToken = default);
}
public interface IExamLockdownVerifier
{
    Task<LockdownEvidence> VerifyAsync(SecurityProfileDefinition profile, CancellationToken cancellationToken = default);
}

public interface IExamSessionController
{
    Task<OperationResult> PrepareAsync(PrepareExamRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult> StartAsync(StartExamRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult> EndAsync(EndExamRequest request, CancellationToken cancellationToken = default);
    Task<OperationResult> ReleaseAsync(ReleaseRequest request, CancellationToken cancellationToken = default);
}

public interface ILocalAgentClient
{
    Task<AgentResponseEnvelope> SendAsync(AgentCommandEnvelope command, TimeSpan timeout, CancellationToken cancellationToken = default);
}

public interface IPhase2PilotProvider
{
    Task<IReadOnlyList<PilotDeviceSnapshot>> GetDevicesAsync(CancellationToken cancellationToken = default);
    Task<PilotDeviceSnapshot?> GetDeviceAsync(string deviceId, CancellationToken cancellationToken = default);
    Task<DeviceCapabilityReport> InspectAsync(string deviceId, CancellationToken cancellationToken = default);
    Task<LockdownEvidence> VerifyAsync(string deviceId, SecurityProfileKind profile, CancellationToken cancellationToken = default);
    Task<OperationResult> DryRunPrepareAsync(string deviceId, SecurityProfileKind profile, CancellationToken cancellationToken = default);
    Task<DiagnosticsArtifact> ExportDiagnosticsAsync(string deviceId, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StructuredDeviceEvent>> GetRecentEventsAsync(string deviceId, CancellationToken cancellationToken = default);
}

public interface ISecurityEventSink
{
    Task AppendAsync(StructuredDeviceEvent deviceEvent, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<StructuredDeviceEvent>> ReadRecentAsync(int maximumCount, CancellationToken cancellationToken = default);
}

public interface IProvisioningService
{
    Task<DeviceCapabilityReport> InspectAsync(CancellationToken cancellationToken = default);
    Task<ProvisioningPreview> PreviewAsync(string examAccount, SecurityProfileKind profile, DeviceAuthorization authorization, CancellationToken cancellationToken = default);
    Task<ProvisioningResult> ApplyAsync(ProvisioningPreview preview, string typedConfirmation, CancellationToken cancellationToken = default);
    Task<ProvisioningResult> VerifyAsync(string examAccount, SecurityProfileKind profile, CancellationToken cancellationToken = default);
    Task<ProvisioningResult> RollbackAsync(PolicyBackupManifest backup, string typedConfirmation, CancellationToken cancellationToken = default);
    Task<DiagnosticsArtifact> ExportDiagnosticsAsync(string destinationDirectory, CancellationToken cancellationToken = default);
}
