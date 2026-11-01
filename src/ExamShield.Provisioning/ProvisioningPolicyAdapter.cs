using ExamShield.Contracts;

namespace ExamShield.Provisioning;

public sealed record ProvisioningContext(
    string DeviceId,
    string ExamAccountName,
    string ExamAccountSid,
    string ExamApplicationPath,
    string DataRoot,
    SecurityProfileDefinition Profile,
    DeviceAuthorization Authorization);

public sealed record AdapterPreview(
    string Adapter,
    IReadOnlyList<ProvisioningChange> Changes,
    IReadOnlyList<string> BlockingIssues);

public sealed record AdapterOperationResult(
    bool Succeeded,
    string Message,
    IReadOnlyList<PolicyControlEvidence> Evidence);

public interface IProvisioningPolicyAdapter
{
    string Key { get; }
    Task<AdapterPreview> PreviewAsync(ProvisioningContext context, CancellationToken cancellationToken = default);
    Task<string> CaptureAsync(ProvisioningContext context, CancellationToken cancellationToken = default);
    Task<AdapterOperationResult> ApplyAsync(ProvisioningContext context, CancellationToken cancellationToken = default);
    Task<AdapterOperationResult> RollbackAsync(ProvisioningContext context, string capturedState, CancellationToken cancellationToken = default);
}
