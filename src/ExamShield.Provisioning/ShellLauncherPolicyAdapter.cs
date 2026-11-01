using System.Management;
using System.Runtime.Versioning;
using System.Text.Json;
using ExamShield.Contracts;

namespace ExamShield.Provisioning;

public sealed class ShellLauncherPolicyAdapter(IClock clock) : IProvisioningPolicyAdapter
{
    public string Key => "shell-launcher";

    public Task<AdapterPreview> PreviewAsync(ProvisioningContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(new AdapterPreview(Key, [], ["Shell Launcher provisioning requires Windows Enterprise/Education/IoT Enterprise."]));
        try
        {
            var before = ReadState(context.ExamAccountSid);
            var changes = new List<ProvisioningChange>
            {
                new("Shell Launcher enabled", "Device feature", before.Enabled.ToString(), "True", false, true),
                new("Custom shell", $"Account SID {context.ExamAccountSid}", before.Shell ?? "Explorer/default shell",
                    context.ExamApplicationPath, false, true),
                new("Shell exit action", $"Account SID {context.ExamAccountSid}", before.DefaultAction?.ToString() ?? "Default",
                    "0 · restart shell", false, true)
            };
            var blockers = new List<string>();
            if (string.IsNullOrWhiteSpace(context.ExamApplicationPath) || !File.Exists(context.ExamApplicationPath))
                blockers.Add("The signed WPF exam application path does not exist.");
            return Task.FromResult(new AdapterPreview(Key, changes, blockers));
        }
        catch (Exception error)
        {
            return Task.FromResult(new AdapterPreview(Key, [], [$"Shell Launcher WMI is unavailable: {Safe(error.Message)}"]));
        }
    }

    public Task<string> CaptureAsync(ProvisioningContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureWindows();
        return Task.FromResult(JsonSerializer.Serialize(ReadState(context.ExamAccountSid), AgentPipeProtocol.JsonOptions));
    }

    public Task<AdapterOperationResult> ApplyAsync(ProvisioningContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureWindows();
        try
        {
            SetCustomShell(context.ExamAccountSid, Path.GetFullPath(context.ExamApplicationPath), [], [], 0);
            SetEnabled(true);
            var actual = ReadState(context.ExamAccountSid);
            var matches = actual.Enabled && PathEquals(actual.Shell, context.ExamApplicationPath) && actual.DefaultAction == 0;
            return Task.FromResult(new AdapterOperationResult(matches,
                matches ? "Account-scoped Shell Launcher configuration written; sign-out/sign-in is required."
                    : "Shell Launcher write returned but read-back did not match; stop and rollback.",
                [Evidence(actual, matches)]));
        }
        catch (Exception error)
        {
            return Task.FromResult(new AdapterOperationResult(false, $"Shell Launcher apply failed: {Safe(error.Message)}",
                [UnknownEvidence($"Apply failed: {Safe(error.Message)}")]));
        }
    }

    public Task<AdapterOperationResult> RollbackAsync(ProvisioningContext context, string capturedState,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        EnsureWindows();
        try
        {
            var before = JsonSerializer.Deserialize<ShellState>(capturedState, AgentPipeProtocol.JsonOptions)
                ?? throw new InvalidDataException("Shell Launcher backup was empty.");
            if (string.IsNullOrWhiteSpace(before.Shell)) RemoveCustomShell(context.ExamAccountSid);
            else SetCustomShell(context.ExamAccountSid, before.Shell, before.CustomReturnCodes ?? [],
                before.CustomReturnCodeActions ?? [], before.DefaultAction ?? 0);
            SetEnabled(before.Enabled);
            var actual = ReadState(context.ExamAccountSid);
            var matches = actual.Enabled == before.Enabled && PathEquals(actual.Shell, before.Shell)
                && actual.DefaultAction == before.DefaultAction;
            return Task.FromResult(new AdapterOperationResult(matches,
                matches ? "Previous Shell Launcher state restored and read back." : "Shell Launcher rollback read-back mismatch.",
                [Evidence(actual, matches)]));
        }
        catch (Exception error)
        {
            return Task.FromResult(new AdapterOperationResult(false, $"Shell Launcher rollback failed: {Safe(error.Message)}",
                [UnknownEvidence($"Rollback failed: {Safe(error.Message)}")]));
        }
    }

    [SupportedOSPlatform("windows")]
    private static ShellState ReadState(string sid)
    {
        using var settings = SettingsClass();
        var enabledOutput = settings.InvokeMethod("IsEnabled", null, null);
        var enabled = Convert.ToBoolean(enabledOutput?["Enabled"] ?? false);
        try
        {
            var input = settings.GetMethodParameters("GetCustomShell");
            input["Sid"] = sid;
            var output = settings.InvokeMethod("GetCustomShell", input, null);
            var result = Convert.ToUInt32(output?["ReturnValue"] ?? 1u);
            if (result != 0) return new ShellState(enabled, null, null, null, null);
            return new ShellState(enabled, output?["Shell"]?.ToString(), ToInts(output?["CustomReturnCodes"]),
                ToInts(output?["CustomReturnCodesAction"]), Convert.ToInt32(output?["DefaultAction"] ?? 0));
        }
        catch (ManagementException) { return new ShellState(enabled, null, null, null, null); }
    }

    [SupportedOSPlatform("windows")]
    private static void SetCustomShell(string sid, string shell, int[] returnCodes, int[] returnActions, int defaultAction)
    {
        using var settings = SettingsClass();
        var input = settings.GetMethodParameters("SetCustomShell");
        input["Sid"] = sid;
        input["Shell"] = shell;
        input["CustomReturnCodes"] = returnCodes;
        input["CustomReturnCodesAction"] = returnActions;
        input["DefaultAction"] = defaultAction;
        EnsureSuccess(settings.InvokeMethod("SetCustomShell", input, null), "SetCustomShell");
    }

    [SupportedOSPlatform("windows")]
    private static void RemoveCustomShell(string sid)
    {
        using var settings = SettingsClass();
        var input = settings.GetMethodParameters("RemoveCustomShell");
        input["Sid"] = sid;
        EnsureSuccess(settings.InvokeMethod("RemoveCustomShell", input, null), "RemoveCustomShell");
    }

    [SupportedOSPlatform("windows")]
    private static void SetEnabled(bool enabled)
    {
        using var settings = SettingsClass();
        var input = settings.GetMethodParameters("SetEnabled");
        input["Enabled"] = enabled;
        EnsureSuccess(settings.InvokeMethod("SetEnabled", input, null), "SetEnabled");
    }

    [SupportedOSPlatform("windows")]
    private static ManagementClass SettingsClass()
    {
        var scope = new ManagementScope(@"\\.\root\standardcimv2\embedded");
        scope.Connect();
        return new ManagementClass(scope, new ManagementPath("WESL_UserSetting"), null);
    }

    private PolicyControlEvidence Evidence(ShellState state, bool matches) => new(Key, "Shell Launcher",
        string.IsNullOrWhiteSpace(state.Shell) ? EvidenceDisposition.NotTested : EvidenceDisposition.Configured,
        state.Enabled && !string.IsNullOrWhiteSpace(state.Shell) ? EvidenceDisposition.Active : EvidenceDisposition.NotTested,
        EvidenceDisposition.NotTested,
        $"Enabled: {state.Enabled}; account shell configured: {!string.IsNullOrWhiteSpace(state.Shell)}; read-back match: {matches}; sign-in test still required.",
        clock.Now, SecurityEventSource.Provisioning);

    private PolicyControlEvidence UnknownEvidence(string detail) => new(Key, "Shell Launcher", EvidenceDisposition.Unknown,
        EvidenceDisposition.Unknown, EvidenceDisposition.NotTested, detail, clock.Now, SecurityEventSource.Provisioning);

    private static void EnsureSuccess(ManagementBaseObject? output, string operation)
    {
        var code = Convert.ToUInt32(output?["ReturnValue"] ?? 1u);
        if (code != 0) throw new InvalidOperationException($"{operation} returned WMI code {code}.");
    }
    private static int[]? ToInts(object? value) => value is Array values ? values.Cast<object>().Select(Convert.ToInt32).ToArray() : null;
    private static bool PathEquals(string? first, string? second) => string.IsNullOrWhiteSpace(first) && string.IsNullOrWhiteSpace(second)
        || !string.IsNullOrWhiteSpace(first) && !string.IsNullOrWhiteSpace(second)
        && Path.GetFullPath(first).Equals(Path.GetFullPath(second), StringComparison.OrdinalIgnoreCase);
    private static void EnsureWindows() { if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows is required."); }
    private static string Safe(string value) => value.Length <= 300 ? value : value[..300];
    private sealed record ShellState(bool Enabled, string? Shell, int[]? CustomReturnCodes, int[]? CustomReturnCodeActions, int? DefaultAction);
}
