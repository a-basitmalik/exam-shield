using System.Management;
using System.Text.Json;
using ExamShield.Contracts;

namespace ExamShield.WindowsPolicies;

public sealed class NativeWindowsLockdownVerifier(IClock clock, WindowsPolicyOptions options, IWindowsCapabilityProbe probe) : IExamLockdownVerifier
{
    public async Task<LockdownEvidence> VerifyAsync(SecurityProfileDefinition profile, CancellationToken cancellationToken = default)
    {
        var report = await probe.InspectAsync(cancellationToken);
        if (!OperatingSystem.IsWindows())
            return new LockdownEvidence(report.DeviceId, null, profile.Id, options.ExamAccountSid ?? "unknown", false, clock.Now, [],
                ["Native Windows verification cannot run on this host."], "Not secure yet — Windows evidence was not collected.");

        var manual = await ReadManualEvidenceAsync(cancellationToken);
        var controls = new List<PolicyControlEvidence>();
        foreach (var key in profile.IntendedControls)
        {
            var capability = MapCapability(key, report.Checks);
            var configured = capability?.Status == CapabilityDisposition.Supported ? EvidenceDisposition.Configured : EvidenceDisposition.NotTested;
            var active = EvidenceDisposition.NotTested;
            var detail = capability?.Evidence ?? "No capability evidence is available.";

            if (key == "shell-launcher")
            {
                var shell = InspectShellLauncher();
                configured = shell.Configured ? EvidenceDisposition.Configured : EvidenceDisposition.NotTested;
                active = shell.Active ? EvidenceDisposition.Active : EvidenceDisposition.NotTested;
                detail = shell.Detail;
            }
            else if (key == "exam-account" && capability?.Status == CapabilityDisposition.Supported)
            {
                active = EvidenceDisposition.Active;
            }
            else if (key == "recovery")
            {
                configured = File.Exists(Path.Combine(options.DataRoot, "backups", "latest.json")) ? EvidenceDisposition.Configured : EvidenceDisposition.NotTested;
                active = manual.TryGetValue("rescue-login", out var rescue) && rescue.Passed ? EvidenceDisposition.Active : EvidenceDisposition.NotTested;
            }

            var test = manual.TryGetValue(key, out var item) && item.Passed && clock.Now - item.ObservedAtUtc <= Phase2Protocol.EvidenceFreshness
                ? EvidenceDisposition.Verified
                : EvidenceDisposition.NotTested;
            controls.Add(new PolicyControlEvidence(key, Humanize(key), configured, active, test, detail, clock.Now, SecurityEventSource.WindowsOs,
                item?.EvidenceReference));
        }

        var correctSession = manual.TryGetValue("correct-user-session", out var session) && session.Passed;
        var evidence = new LockdownEvidence(report.DeviceId, session?.SessionId, profile.Id, options.ExamAccountSid ?? "unknown", correctSession,
            clock.Now, controls, profile.Limitations, "Configured, active and manually tested states are reported separately.");
        return evidence with { Summary = evidence.IsVerified ? "Restricted session verified with fresh matching evidence." : "Not secure yet — required active/manual evidence is incomplete." };
    }

    private (bool Configured, bool Active, string Detail) InspectShellLauncher()
    {
        if (string.IsNullOrWhiteSpace(options.ExamAccountSid)) return (false, false, "Exam account SID is not configured.");
        try
        {
            var scope = new ManagementScope(@"\\.\root\standardcimv2\embedded");
            scope.Connect();
            using var settings = new ManagementClass(scope, new ManagementPath("WESL_UserSetting"), null);
            var enabledResult = settings.InvokeMethod("IsEnabled", null, null);
            var enabled = Convert.ToBoolean(enabledResult?["Enabled"] ?? false);
            var input = settings.GetMethodParameters("GetCustomShell");
            input["Sid"] = options.ExamAccountSid;
            var output = settings.InvokeMethod("GetCustomShell", input, null);
            var shell = output?["Shell"]?.ToString();
            var configured = !string.IsNullOrWhiteSpace(shell);
            var expected = !string.IsNullOrWhiteSpace(options.ExamApplicationPath) && configured && Path.GetFullPath(shell!).Equals(Path.GetFullPath(options.ExamApplicationPath), StringComparison.OrdinalIgnoreCase);
            return (configured, enabled && expected, $"Shell Launcher enabled: {enabled}; account shell matches configured WPF path: {expected}.");
        }
        catch (Exception error)
        {
            return (false, false, $"Shell Launcher WMI verification failed: {Safe(error.Message)}");
        }
    }

    private async Task<Dictionary<string, ManualEvidence>> ReadManualEvidenceAsync(CancellationToken cancellationToken)
    {
        var path = Path.Combine(options.DataRoot, "evidence", "manual-tests.json");
        if (!File.Exists(path)) return new(StringComparer.OrdinalIgnoreCase);
        try
        {
            await using var stream = File.OpenRead(path);
            var items = await JsonSerializer.DeserializeAsync<List<ManualEvidence>>(stream, cancellationToken: cancellationToken) ?? [];
            return items.ToDictionary(item => item.Key, StringComparer.OrdinalIgnoreCase);
        }
        catch { return new(StringComparer.OrdinalIgnoreCase); }
    }

    private static CapabilityCheck? MapCapability(string key, IReadOnlyList<CapabilityCheck> checks)
    {
        var capabilityKey = key switch
        {
            "exam-account" => "exam-account-standard",
            "application-control" => "application-policy-audit",
            "display-policy" => "single-display",
            "remote-session" => "local-console",
            "recovery" => "rescue-login",
            _ => key
        };
        return checks.FirstOrDefault(check => check.Key.Equals(capabilityKey, StringComparison.OrdinalIgnoreCase));
    }

    private static string Humanize(string value) => string.Join(' ', value.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
    private static string Safe(string value) => value.Length <= 240 ? value : value[..240];

    private sealed record ManualEvidence(string Key, bool Passed, DateTimeOffset ObservedAtUtc, Guid? SessionId, EvidenceReference? EvidenceReference);
}
