using System.Security.Cryptography;
using System.Text.Json;
using ExamShield.Contracts;
using ExamShield.WindowsPolicies;

namespace ExamShield.Provisioning;

public sealed class ProvisioningCoordinator(
    IClock clock,
    WindowsPolicyOptions options,
    IWindowsCapabilityProbe capabilityProbe,
    IExamLockdownVerifier lockdownVerifier,
    IProvisioningEnvironment environment,
    IEnumerable<IProvisioningPolicyAdapter> policyAdapters,
    IProvisioningAuditSink auditSink) : IProvisioningService
{
    public const string ApplyConfirmation = "CONFIRM MANAGED TEST DEVICE";
    public const string RollbackConfirmation = "ROLLBACK MANAGED TEST DEVICE";
    private readonly IReadOnlyList<IProvisioningPolicyAdapter> _adapters = policyAdapters.ToArray();

    public Task<DeviceCapabilityReport> InspectAsync(CancellationToken cancellationToken = default) => capabilityProbe.InspectAsync(cancellationToken);

    public async Task<ProvisioningPreview> PreviewAsync(string examAccount, SecurityProfileKind profile,
        DeviceAuthorization authorization, CancellationToken cancellationToken = default)
    {
        var report = await capabilityProbe.InspectAsync(cancellationToken);
        var operationId = Guid.NewGuid();
        var blockers = new List<string>();
        if (!authorization.IsComplete) blockers.Add("Device authorization, rescue-login evidence and snapshot/backup references are all required.");
        if (!string.Equals(authorization.DeviceId, report.DeviceId, StringComparison.OrdinalIgnoreCase)) blockers.Add("Authorization device ID does not match the inspected device.");
        if (!report.IsWindows || !environment.IsWindows) blockers.Add("Real provisioning is Windows-only.");
        RequireSupported(report, "windows-sku", blockers);
        RequireSupported(report, "device-enrolled", blockers);
        RequireSupported(report, "exam-account-standard", blockers);
        RequireSupported(report, "app-integrity", blockers);

        var sid = await environment.ResolveLocalAccountSidAsync(examAccount, cancellationToken);
        if (string.IsNullOrWhiteSpace(sid)) blockers.Add($"Dedicated local account '{examAccount}' was not found.");
        var examIsAdmin = sid is not null && await environment.IsAdministratorSidAsync(sid, cancellationToken);
        if (examIsAdmin) blockers.Add("The dedicated exam account is an administrator; provisioning is refused.");
        var rescueIsAdmin = await environment.IsAdministratorSidAsync(authorization.RescueAdministratorSid, cancellationToken);
        if (!rescueIsAdmin) blockers.Add("The rescue SID is not a member of local Administrators.");
        if (string.Equals(sid, authorization.RescueAdministratorSid, StringComparison.OrdinalIgnoreCase)) blockers.Add("Exam and rescue accounts must be independent.");

        var context = new ProvisioningContext(report.DeviceId, examAccount, sid ?? "unresolved", options.ExamApplicationPath,
            options.DataRoot, SecurityProfiles.Get(profile), authorization);
        var changes = new List<ProvisioningChange>();
        if (sid is not null)
        {
            foreach (var adapter in _adapters)
            {
                var preview = await adapter.PreviewAsync(context, cancellationToken);
                changes.AddRange(preview.Changes);
                blockers.AddRange(preview.BlockingIssues.Select(item => $"{adapter.Key}: {item}"));
            }
        }

        var previewResult = new ProvisioningPreview(operationId, report.DeviceId, examAccount, sid ?? "unresolved", profile, clock.Now,
            authorization, changes, blockers.Distinct(StringComparer.OrdinalIgnoreCase).ToArray(),
            "ExamShield.Provisioning rollback --manifest <backup-manifest.json> --confirm \"ROLLBACK MANAGED TEST DEVICE\"", true);
        await AuditAsync("preview", report.DeviceId, previewResult.ExamAccountSid,
            previewResult.CanApply ? OperationOutcome.Succeeded : OperationOutcome.Rejected,
            previewResult.CanApply ? "Read-only preview is eligible for explicit apply." : string.Join(" | ", previewResult.BlockingIssues), cancellationToken);
        return previewResult;
    }

    public async Task<ProvisioningResult> ApplyAsync(ProvisioningPreview preview, string typedConfirmation,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(typedConfirmation, ApplyConfirmation, StringComparison.Ordinal))
            return Failure(preview.OperationId, "Typed confirmation did not match; no state was captured or changed.", OperationOutcome.Rejected);
        if (!preview.CanApply)
            return Failure(preview.OperationId, "Preview contains blocking issues; no state was captured or changed.", OperationOutcome.Rejected);
        if (!environment.IsWindows || !environment.IsElevatedAdministrator)
            return Failure(preview.OperationId, "Apply requires an elevated Windows administrator process.", OperationOutcome.Unauthorized);
        if (clock.Now - preview.CreatedAtUtc > TimeSpan.FromMinutes(30))
            return Failure(preview.OperationId, "Preview expired; inspect and preview again.", OperationOutcome.Stale);

        var report = await capabilityProbe.InspectAsync(cancellationToken);
        if (!string.Equals(report.DeviceId, preview.DeviceId, StringComparison.OrdinalIgnoreCase))
            return Failure(preview.OperationId, "Device identity changed after preview.", OperationOutcome.Rejected);
        var context = ContextFromPreview(preview);
        var captured = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["__profile"] = preview.Profile.ToString(),
            ["__account-name"] = context.ExamAccountName,
            ["__app-path"] = context.ExamApplicationPath,
            ["__authorization"] = JsonSerializer.Serialize(preview.Authorization, AgentPipeProtocol.JsonOptions)
        };
        try
        {
            foreach (var adapter in _adapters)
                captured[adapter.Key] = await adapter.CaptureAsync(context, cancellationToken);
        }
        catch (Exception error)
        {
            await AuditAsync("capture-backup", preview.DeviceId, preview.ExamAccountSid, OperationOutcome.Failed,
                $"Backup capture failed before mutation: {Safe(error.Message)}", cancellationToken);
            return Failure(preview.OperationId, "Pre-change backup capture failed; no apply operation was attempted.", OperationOutcome.Failed);
        }

        var backup = await SaveBackupAsync(context, captured, cancellationToken);
        var appliedEvidence = new List<PolicyControlEvidence>();
        var results = new List<string>();
        try
        {
            foreach (var adapter in _adapters)
            {
                var result = await adapter.ApplyAsync(context, cancellationToken);
                appliedEvidence.AddRange(result.Evidence);
                results.Add($"{adapter.Key}: {result.Message}");
                if (!result.Succeeded) throw new ProvisioningStepException(adapter.Key, result.Message);
            }
            await SaveAuthorizationAsync(preview.Authorization, cancellationToken);
            await AuditAsync("apply", preview.DeviceId, preview.ExamAccountSid, OperationOutcome.Succeeded,
                string.Join(" | ", results), cancellationToken);
            return new ProvisioningResult(preview.OperationId, true, OperationOutcome.Succeeded,
                "Provisioning changes were written and read back. This is not Restricted Session Verified; sign-in, restriction and recovery tests remain mandatory.",
                backup, appliedEvidence, true, true);
        }
        catch (Exception error)
        {
            var rollback = await RollbackAdaptersAsync(context, backup, cancellationToken);
            await AuditAsync("apply-failed", preview.DeviceId, preview.ExamAccountSid, OperationOutcome.Failed,
                $"Apply failed at {Safe(error.Message)}; automatic restore attempted: {rollback.Message}", cancellationToken);
            return new ProvisioningResult(preview.OperationId, false, OperationOutcome.Failed,
                $"Provisioning failed and stopped. Automatic restore result: {rollback.Message}", backup,
                appliedEvidence.Concat(rollback.Evidence).ToArray(), true, true);
        }
    }

    public async Task<ProvisioningResult> VerifyAsync(string examAccount, SecurityProfileKind profile,
        CancellationToken cancellationToken = default)
    {
        var evidence = await lockdownVerifier.VerifyAsync(SecurityProfiles.Get(profile), cancellationToken);
        var succeeded = evidence.IsVerified && evidence.IsFresh(clock);
        await AuditAsync("verify", evidence.DeviceId, evidence.ExamAccountSid,
            succeeded ? OperationOutcome.Succeeded : OperationOutcome.Failed, evidence.Summary, cancellationToken);
        return new ProvisioningResult(Guid.NewGuid(), succeeded, succeeded ? OperationOutcome.Succeeded : OperationOutcome.Failed,
            evidence.Summary, null, evidence.Controls, false, false);
    }

    public async Task<ProvisioningResult> RollbackAsync(PolicyBackupManifest backup, string typedConfirmation,
        CancellationToken cancellationToken = default)
    {
        if (!string.Equals(typedConfirmation, RollbackConfirmation, StringComparison.Ordinal))
            return Failure(backup.BackupId, "Typed rollback confirmation did not match; no policy was changed.", OperationOutcome.Rejected);
        if (!environment.IsWindows || !environment.IsElevatedAdministrator)
            return Failure(backup.BackupId, "Rollback requires an elevated Windows administrator process.", OperationOutcome.Unauthorized);
        var context = ContextFromBackup(backup);
        var result = await RollbackAdaptersAsync(context, backup, cancellationToken);
        await AuditAsync("rollback", backup.DeviceId, backup.ExamAccountSid,
            result.Succeeded ? OperationOutcome.Succeeded : OperationOutcome.Failed, result.Message, cancellationToken);
        return new ProvisioningResult(backup.BackupId, result.Succeeded,
            result.Succeeded ? OperationOutcome.Succeeded : OperationOutcome.Failed,
            result.Succeeded
                ? "Policy settings were restored and read back. A separate operator must still verify rescue login and the normal desktop."
                : $"Rollback is incomplete: {result.Message}", backup, result.Evidence, true, true);
    }

    public async Task<DiagnosticsArtifact> ExportDiagnosticsAsync(string destinationDirectory,
        CancellationToken cancellationToken = default)
    {
        Directory.CreateDirectory(destinationDirectory);
        var report = await capabilityProbe.InspectAsync(cancellationToken);
        var evidence = await lockdownVerifier.VerifyAsync(SecurityProfiles.StrictLabPilot, cancellationToken);
        var audit = await auditSink.ReadAsync(cancellationToken);
        var payload = new { SchemaVersion = Phase2Protocol.SchemaVersion, GeneratedAtUtc = clock.Now, Capabilities = report, Lockdown = evidence, Audit = audit };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, AgentPipeProtocol.JsonOptions);
        var path = Path.Combine(destinationDirectory, $"examshield-diagnostics-{clock.Now:yyyyMMdd-HHmmss}.json");
        await File.WriteAllBytesAsync(path, bytes, cancellationToken);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        return new DiagnosticsArtifact(path, hash, clock.Now, true, audit.Count);
    }

    private async Task<PolicyBackupManifest> SaveBackupAsync(ProvisioningContext context,
        IReadOnlyDictionary<string, string> values, CancellationToken cancellationToken)
    {
        var backupId = Guid.NewGuid();
        var directory = Path.Combine(options.DataRoot, "backups");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, $"backup-{backupId:N}.json");
        var stateBytes = JsonSerializer.SerializeToUtf8Bytes(values, AgentPipeProtocol.JsonOptions);
        var hash = Convert.ToHexString(SHA256.HashData(stateBytes)).ToLowerInvariant();
        var manifest = new PolicyBackupManifest(backupId, context.DeviceId, context.ExamAccountSid, clock.Now,
            path, hash, values, true);
        await File.WriteAllBytesAsync(path, JsonSerializer.SerializeToUtf8Bytes(manifest, AgentPipeProtocol.JsonOptions), cancellationToken);
        File.Copy(path, Path.Combine(directory, "latest.json"), true);
        return manifest;
    }

    private async Task SaveAuthorizationAsync(DeviceAuthorization authorization, CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(options.DataRoot);
        var bytes = JsonSerializer.SerializeToUtf8Bytes(authorization, AgentPipeProtocol.JsonOptions);
        await File.WriteAllBytesAsync(Path.Combine(options.DataRoot, "authorization.json"), bytes, cancellationToken);
    }

    private async Task<AdapterOperationResult> RollbackAdaptersAsync(ProvisioningContext context, PolicyBackupManifest backup,
        CancellationToken cancellationToken)
    {
        var evidence = new List<PolicyControlEvidence>();
        var messages = new List<string>();
        var succeeded = true;
        foreach (var adapter in _adapters.Reverse())
        {
            if (!backup.PreviousValues.TryGetValue(adapter.Key, out var state)) { succeeded = false; messages.Add($"{adapter.Key}: missing backup state"); continue; }
            var result = await adapter.RollbackAsync(context, state, cancellationToken);
            succeeded &= result.Succeeded;
            evidence.AddRange(result.Evidence);
            messages.Add($"{adapter.Key}: {result.Message}");
        }
        return new AdapterOperationResult(succeeded, string.Join(" | ", messages), evidence);
    }

    private ProvisioningContext ContextFromPreview(ProvisioningPreview preview) => new(preview.DeviceId, preview.ExamAccountName,
        preview.ExamAccountSid, options.ExamApplicationPath, options.DataRoot, SecurityProfiles.Get(preview.Profile), preview.Authorization);

    private ProvisioningContext ContextFromBackup(PolicyBackupManifest backup)
    {
        var profile = Enum.Parse<SecurityProfileKind>(backup.PreviousValues["__profile"]);
        var authorization = JsonSerializer.Deserialize<DeviceAuthorization>(backup.PreviousValues["__authorization"], AgentPipeProtocol.JsonOptions)
            ?? throw new InvalidDataException("Backup authorization context is missing.");
        return new ProvisioningContext(backup.DeviceId, backup.PreviousValues["__account-name"], backup.ExamAccountSid,
            backup.PreviousValues["__app-path"], options.DataRoot, SecurityProfiles.Get(profile), authorization);
    }

    private static void RequireSupported(DeviceCapabilityReport report, string key, ICollection<string> blockers)
    {
        var item = report.Checks.FirstOrDefault(check => check.Key.Equals(key, StringComparison.OrdinalIgnoreCase));
        if (item?.Status != CapabilityDisposition.Supported) blockers.Add($"{key} must be Supported before apply; observed {item?.Status.ToString() ?? "missing"}.");
    }

    private ProvisioningResult Failure(Guid id, string message, OperationOutcome outcome) =>
        new(id, false, outcome, message, null, [], false, false);

    private Task AuditAsync(string operation, string deviceId, string sid, OperationOutcome outcome, string detail,
        CancellationToken cancellationToken) => auditSink.AppendAsync(new ProvisioningAuditEvent(Guid.NewGuid(), clock.Now,
            operation, deviceId, sid, outcome, detail), cancellationToken);
    private static string Safe(string value) => value.Length <= 300 ? value : value[..300];
    private sealed class ProvisioningStepException(string step, string message) : Exception($"{step}: {message}");
}
