using ExamShield.Contracts;

namespace ExamShield.WindowsPolicies;

public sealed class MockWindowsCapabilityProbe(IClock clock, bool supportedFixture = true) : IWindowsCapabilityProbe
{
    public Task<DeviceCapabilityReport> InspectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var status = supportedFixture ? CapabilityDisposition.Supported : CapabilityDisposition.Unsupported;
        var checks = new List<CapabilityCheck>
        {
            Check("windows-sku", "Windows edition and build", status, supportedFixture ? PreflightSeverity.Pass : PreflightSeverity.Blocking, supportedFixture ? "SIMULATED Windows 11 Education 24H2 build 26100." : "SIMULATED unsupported Windows edition.", true),
            Check("device-enrolled", "Managed-device enrollment", status, supportedFixture ? PreflightSeverity.Pass : PreflightSeverity.Blocking, supportedFixture ? "SIMULATED institution-owned pilot manifest." : "No simulated enrollment manifest.", true),
            Check("exam-account-standard", "Restricted exam account", status, supportedFixture ? PreflightSeverity.Pass : PreflightSeverity.Blocking, supportedFixture ? "SIMULATED standard local account; not an administrator." : "Account fixture is not eligible.", true),
            Check("shell-launcher", "Shell Launcher", supportedFixture ? CapabilityDisposition.NeedsAdminProvisioning : CapabilityDisposition.Unsupported, supportedFixture ? PreflightSeverity.ActionRequired : PreflightSeverity.Blocking, "Simulation only; no Windows shell was inspected or changed.", true),
            Check("keyboard-filter", "Keyboard Filter", supportedFixture ? CapabilityDisposition.NeedsAdminProvisioning : CapabilityDisposition.Unsupported, supportedFixture ? PreflightSeverity.ActionRequired : PreflightSeverity.Blocking, "Simulation only; shortcut restrictions are not active.", true),
            Check("application-policy-audit", "Application policy audit", CapabilityDisposition.NotTested, PreflightSeverity.NotTested, "No native Code Integrity/AppLocker events exist in this simulation.", true),
            Check("single-display", "Display topology", status, supportedFixture ? PreflightSeverity.Pass : PreflightSeverity.Blocking, "SIMULATED single display.", true),
            Check("local-console", "Local console session", status, supportedFixture ? PreflightSeverity.Pass : PreflightSeverity.Blocking, "SIMULATED local console.", true),
            Check("agent-health", "Device Agent", CapabilityDisposition.NotTested, PreflightSeverity.NotTested, "Mock provider; native agent not contacted."),
            Check("rescue-login", "Independent rescue administrator", CapabilityDisposition.NotTested, PreflightSeverity.Blocking, "Must be witnessed on the authorized Windows device.", true),
            Check("rollback-bundle", "Rollback bundle", CapabilityDisposition.NotTested, PreflightSeverity.Blocking, "Must be created and verified by the IT provisioning tool.", true)
        };
        var report = new DeviceCapabilityReport(
            "mock-pilot-01", "SIMULATED-PC-01", "Windows 11 (simulated)", supportedFixture ? "Education" : "Home", "26100", "x64",
            true, supportedFixture, PilotDeviceSource.Simulation, clock.Now, checks,
            "Simulation evidence only. Native Windows controls remain not tested.");
        return Task.FromResult(report);
    }

    private CapabilityCheck Check(string key, string title, CapabilityDisposition status, PreflightSeverity severity, string evidence, bool blocking = false) =>
        new(key, title, status, severity, evidence, "Run on an authorized Windows pilot and capture native evidence.", clock.Now, SecurityEventSource.Simulated, blocking);
}
