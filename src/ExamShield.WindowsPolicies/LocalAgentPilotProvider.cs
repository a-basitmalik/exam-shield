using System.Security.Cryptography;
using System.Text.Json;
using ExamShield.Contracts;

namespace ExamShield.WindowsPolicies;

/// <summary>Local single-device pilot provider. It has no remote transport and performs no provisioning.</summary>
public sealed class LocalAgentPilotProvider(
    IClock clock,
    WindowsPolicyOptions options,
    ILocalAgentClient agentClient,
    IWindowsCapabilityProbe capabilityProbe,
    IExamLockdownVerifier lockdownVerifier) : IPhase2PilotProvider
{
    public async Task<IReadOnlyList<PilotDeviceSnapshot>> GetDevicesAsync(CancellationToken cancellationToken = default) =>
        [await BuildSnapshotAsync(cancellationToken)];

    public async Task<PilotDeviceSnapshot?> GetDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        if (!deviceId.Equals(options.DeviceId, StringComparison.OrdinalIgnoreCase)) return null;
        return await BuildSnapshotAsync(cancellationToken);
    }

    public async Task<DeviceCapabilityReport> InspectAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        EnsureDevice(deviceId);
        try
        {
            var response = await agentClient.SendAsync(Command(AgentVerb.GetCapabilities), TimeSpan.FromSeconds(5), cancellationToken);
            return Payload<DeviceCapabilityReport>(response) ?? await capabilityProbe.InspectAsync(cancellationToken);
        }
        catch { return await capabilityProbe.InspectAsync(cancellationToken); }
    }

    public async Task<LockdownEvidence> VerifyAsync(string deviceId, SecurityProfileKind profile,
        CancellationToken cancellationToken = default)
    {
        EnsureDevice(deviceId);
        try
        {
            var response = await agentClient.SendAsync(Command(AgentVerb.GetPolicyEvidence, profile), TimeSpan.FromSeconds(8), cancellationToken);
            return Payload<LockdownEvidence>(response) ?? await lockdownVerifier.VerifyAsync(SecurityProfiles.Get(profile), cancellationToken);
        }
        catch { return await lockdownVerifier.VerifyAsync(SecurityProfiles.Get(profile), cancellationToken); }
    }

    public async Task<OperationResult> DryRunPrepareAsync(string deviceId, SecurityProfileKind profile,
        CancellationToken cancellationToken = default)
    {
        EnsureDevice(deviceId);
        var capabilities = await InspectAsync(deviceId, cancellationToken);
        var evidence = await VerifyAsync(deviceId, profile, cancellationToken);
        var eligible = capabilities.IsPreflightReady && evidence.IsVerified && evidence.IsFresh(clock);
        return new OperationResult(eligible, eligible ? OperationOutcome.Succeeded : OperationOutcome.Rejected,
            eligible ? SecuritySessionState.RestrictedSessionVerified : SecuritySessionState.NeedsRemediation,
            eligible ? "Read-only dry run found fresh matching evidence; no state or policy was changed."
                : "Dry run blocked: capability or fresh restriction evidence is incomplete; no state or policy was changed.",
            Guid.NewGuid(), clock.Now);
    }

    public async Task<DiagnosticsArtifact> ExportDiagnosticsAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        EnsureDevice(deviceId);
        var directory = Path.Combine(options.DataRoot, "diagnostics");
        Directory.CreateDirectory(directory);
        var events = await GetRecentEventsAsync(deviceId, cancellationToken);
        var payload = new { SchemaVersion = Phase2Protocol.SchemaVersion, DeviceId = deviceId, GeneratedAtUtc = clock.Now, Events = events };
        var bytes = JsonSerializer.SerializeToUtf8Bytes(payload, AgentPipeProtocol.JsonOptions);
        var path = Path.Combine(directory, $"pilot-{clock.Now:yyyyMMdd-HHmmss}.json");
        await File.WriteAllBytesAsync(path, bytes, cancellationToken);
        return new DiagnosticsArtifact(path, Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant(), clock.Now, true, events.Count);
    }

    public async Task<IReadOnlyList<StructuredDeviceEvent>> GetRecentEventsAsync(string deviceId,
        CancellationToken cancellationToken = default)
    {
        EnsureDevice(deviceId);
        try
        {
            var response = await agentClient.SendAsync(Command(AgentVerb.GetRecentEvents), TimeSpan.FromSeconds(5), cancellationToken);
            return Payload<StructuredDeviceEvent[]>(response) ?? [];
        }
        catch { return []; }
    }

    private async Task<PilotDeviceSnapshot> BuildSnapshotAsync(CancellationToken cancellationToken)
    {
        var capabilities = await InspectAsync(options.DeviceId, cancellationToken);
        AgentHealth? health = null;
        SecuritySessionState state = SecuritySessionState.Degraded;
        var connected = false;
        try
        {
            var healthResponse = await agentClient.SendAsync(Command(AgentVerb.GetHealth), TimeSpan.FromSeconds(3), cancellationToken);
            health = Payload<AgentHealth>(healthResponse);
            var status = await agentClient.SendAsync(Command(AgentVerb.GetStatus), TimeSpan.FromSeconds(3), cancellationToken);
            state = status.State;
            connected = healthResponse.Accepted && status.Accepted;
        }
        catch { }
        var evidence = await VerifyAsync(options.DeviceId, SecurityProfileKind.StrictLabPilot, cancellationToken);
        if (!connected) state = SecuritySessionState.Degraded;
        return new PilotDeviceSnapshot(options.DeviceId, Environment.MachineName, PilotDeviceSource.PilotDevice, state,
            connected && evidence.IsVerified ? evidence.ObservedAtUtc : null, capabilities, evidence, health,
            connected ? $"Native local provider · current state {state}." : "Unknown / Disconnected — native agent verification is unavailable.");
    }

    private AgentCommandEnvelope Command(AgentVerb verb, SecurityProfileKind profile = SecurityProfileKind.StrictLabPilot)
    {
        var id = Guid.NewGuid();
        return new AgentCommandEnvelope(Phase2Protocol.SchemaVersion, id, verb, options.DeviceId, null, clock.Now,
            SecuritySessionState.Unenrolled, profile, "Read-only local pilot provider request", "ExamShield.Web.LocalPilot", id.ToString("N"));
    }

    private static T? Payload<T>(AgentResponseEnvelope response)
    {
        if (response.Payload is T typed) return typed;
        return response.Payload is JsonElement json ? json.Deserialize<T>(AgentPipeProtocol.JsonOptions) : default;
    }

    private void EnsureDevice(string deviceId)
    {
        if (!deviceId.Equals(options.DeviceId, StringComparison.OrdinalIgnoreCase)) throw new KeyNotFoundException("Unknown local pilot device.");
    }
}
