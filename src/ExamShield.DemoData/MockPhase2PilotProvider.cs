using ExamShield.Contracts;

namespace ExamShield.DemoData;

/// <summary>
/// Deterministic Phase 2 UI fixture. Every returned object is explicitly simulation-sourced and can never
/// satisfy the native restricted-session verification gate.
/// </summary>
public sealed class MockPhase2PilotProvider(IClock clock) : IPhase2PilotProvider
{
    private const string DeviceId = "mock-pilot-01";

    public async Task<IReadOnlyList<PilotDeviceSnapshot>> GetDevicesAsync(CancellationToken cancellationToken = default) =>
        [await GetDeviceAsync(DeviceId, cancellationToken) ?? throw new InvalidOperationException("Missing fixture.")];

    public async Task<PilotDeviceSnapshot?> GetDeviceAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        if (!deviceId.Equals(DeviceId, StringComparison.OrdinalIgnoreCase)) return null;
        var capabilities = await InspectAsync(deviceId, cancellationToken);
        var evidence = await VerifyAsync(deviceId, SecurityProfileKind.StrictLabPilot, cancellationToken);
        return new PilotDeviceSnapshot(DeviceId, "PC-01", PilotDeviceSource.Simulation, SecuritySessionState.Inspected,
            null, capabilities, evidence,
            new AgentHealth(DeviceId, "simulation-fixture", false, false, clock.Now, clock.Now,
                SecuritySessionState.Inspected, "No native Windows Device Agent is connected."),
            "Simulation provider · not securely locked · native Windows tests remain not tested.");
    }

    public Task<DeviceCapabilityReport> InspectAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        EnsureDevice(deviceId);
        cancellationToken.ThrowIfCancellationRequested();
        var checks = new[]
        {
            Check("windows-sku", "Windows edition and build", CapabilityDisposition.Supported, PreflightSeverity.Pass, "SIMULATED Windows 11 Education 24H2 · build 26100."),
            Check("device-enrolled", "Institution enrollment", CapabilityDisposition.Supported, PreflightSeverity.Pass, "SIMULATED managed-device manifest."),
            Check("exam-account-standard", "Restricted exam account", CapabilityDisposition.Supported, PreflightSeverity.Pass, "SIMULATED standard account fixture."),
            Check("shell-launcher", "Shell Launcher", CapabilityDisposition.NeedsAdminProvisioning, PreflightSeverity.ActionRequired, "No native WESL_UserSetting evidence was collected.", true),
            Check("keyboard-filter", "Keyboard Filter", CapabilityDisposition.NotTested, PreflightSeverity.NotTested, "Shortcut matrix has not run on Windows.", true),
            Check("application-policy-audit", "Application policy audit", CapabilityDisposition.NotTested, PreflightSeverity.NotTested, "No Code Integrity or AppLocker audit events were collected.", true),
            Check("single-display", "Display topology", CapabilityDisposition.Supported, PreflightSeverity.Pass, "SIMULATED single display."),
            Check("local-console", "Local console session", CapabilityDisposition.Supported, PreflightSeverity.Pass, "SIMULATED local console."),
            Check("agent-health", "Device Agent", CapabilityDisposition.NotTested, PreflightSeverity.Blocking, "Native agent is disconnected.", true),
            Check("rescue-login", "Independent rescue administrator", CapabilityDisposition.NotTested, PreflightSeverity.Blocking, "Must be witnessed on an authorized Windows device.", true),
            Check("rollback-bundle", "Rollback bundle", CapabilityDisposition.NotTested, PreflightSeverity.Blocking, "No verified native backup manifest exists.", true),
            Check("app-signature", "Student app signature and hash", CapabilityDisposition.NotTested, PreflightSeverity.Blocking, "No native executable was inspected.", true)
        };
        return Task.FromResult(new DeviceCapabilityReport(DeviceId, "SIMULATED-PC-01", "Windows 11 (fixture)", "Education",
            "26100", "x64", true, true, PilotDeviceSource.Simulation, clock.Now, checks,
            "Simulation only — blocking native evidence is incomplete; this device is not securely locked."));
    }

    public Task<LockdownEvidence> VerifyAsync(string deviceId, SecurityProfileKind profile, CancellationToken cancellationToken = default)
    {
        EnsureDevice(deviceId);
        cancellationToken.ThrowIfCancellationRequested();
        var controls = SecurityProfiles.Get(profile).IntendedControls.Select(key => new PolicyControlEvidence(key, Humanize(key),
            EvidenceDisposition.NotTested, EvidenceDisposition.NotTested, EvidenceDisposition.NotTested,
            "Simulation fixture; configured, active and tested evidence is unavailable.", clock.Now, SecurityEventSource.Simulated)).ToArray();
        return Task.FromResult(new LockdownEvidence(DeviceId, null, profile, "SIMULATED-SID", false, clock.Now, controls,
            ["No Windows enforcement was inspected.", "Do not use this status to admit a candidate."],
            "Not secure yet — required native evidence is not tested."));
    }

    public Task<OperationResult> DryRunPrepareAsync(string deviceId, SecurityProfileKind profile, CancellationToken cancellationToken = default)
    {
        EnsureDevice(deviceId);
        var commandId = Guid.NewGuid();
        return Task.FromResult(new OperationResult(true, OperationOutcome.Succeeded, SecuritySessionState.Inspected,
            "Dry run completed against simulation data. No OS policy, account or process was changed.", commandId, clock.Now));
    }

    public Task<DiagnosticsArtifact> ExportDiagnosticsAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        EnsureDevice(deviceId);
        return Task.FromResult(new DiagnosticsArtifact("simulation://mock-pilot-01/redacted-diagnostics.json",
            "SIMULATED-NO-NATIVE-HASH", clock.Now, true, 4));
    }

    public Task<IReadOnlyList<StructuredDeviceEvent>> GetRecentEventsAsync(string deviceId, CancellationToken cancellationToken = default)
    {
        EnsureDevice(deviceId);
        IReadOnlyList<StructuredDeviceEvent> events =
        [
            Event("CapabilityInspection", OperationOutcome.Succeeded, "Read-only simulated capability fixture loaded."),
            Event("PolicyEvidence", OperationOutcome.Failed, "Native Windows controls are not tested."),
            Event("AgentHealth", OperationOutcome.TimedOut, "No local Windows agent connection exists in this web demo."),
            Event("AdmissionGate", OperationOutcome.Rejected, "Restricted Session Verified was withheld.")
        ];
        return Task.FromResult(events);
    }

    private CapabilityCheck Check(string key, string title, CapabilityDisposition status, PreflightSeverity severity, string evidence, bool blocking = false) =>
        new(key, title, status, severity, evidence, "Run the documented pilot step on an authorized Windows Enterprise/Education test device.",
            clock.Now, SecurityEventSource.Simulated, blocking);

    private StructuredDeviceEvent Event(string type, OperationOutcome result, string detail) =>
        new(Guid.NewGuid(), DeviceId, null, clock.Now, SecurityEventSource.Simulated, type,
            result is OperationOutcome.Failed or OperationOutcome.Rejected or OperationOutcome.TimedOut ? IncidentSeverity.Attention : IncidentSeverity.Information,
            SecuritySessionState.Inspected, SecuritySessionState.Inspected, null, result, null, detail);

    private static void EnsureDevice(string deviceId)
    {
        if (!deviceId.Equals(DeviceId, StringComparison.OrdinalIgnoreCase)) throw new KeyNotFoundException("Unknown pilot device.");
    }

    private static string Humanize(string value) => string.Join(' ', value.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
}
