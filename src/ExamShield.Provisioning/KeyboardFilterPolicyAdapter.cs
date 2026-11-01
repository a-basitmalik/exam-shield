using System.Management;
using System.Runtime.Versioning;
using System.Text.Json;
using ExamShield.Contracts;

namespace ExamShield.Provisioning;

public sealed class KeyboardFilterPolicyAdapter(IClock clock) : IProvisioningPolicyAdapter
{
    private static readonly string[] DesiredKeys = ["Alt+Tab", "Ctrl+Esc", "Ctrl+Shift+Esc", "Windows", "Windows+R", "Windows+Tab"];
    public string Key => "keyboard-filter";

    public Task<AdapterPreview> PreviewAsync(ProvisioningContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.Profile.Id != SecurityProfileKind.StrictLabPilot)
            return Task.FromResult(new AdapterPreview(Key, [], []));
        if (!OperatingSystem.IsWindows())
            return Task.FromResult(new AdapterPreview(Key, [], ["Keyboard Filter provisioning requires supported Windows Enterprise/Education/IoT Enterprise."]));
        try
        {
            var state = ReadState();
            var missing = DesiredKeys.Where(key => !state.Keys.Keys.Any(actual => Normalize(actual) == Normalize(key))).ToArray();
            var blockers = new List<string>();
            if (missing.Length > 0) blockers.Add($"Keyboard Filter provider did not expose required predefined keys: {string.Join(", ", missing)}.");
            if (state.BreakoutKeyScanCode is null or 0) blockers.Add("Keyboard Filter administrator breakout scan code is not configured.");
            var changes = new List<ProvisioningChange>
            {
                new("Keyboard Filter", "All non-administrator accounts on this dedicated test device", state.Enabled.ToString(), "Enabled", true, true),
                new("Administrator exclusion", "Local administrators", state.DisableForAdministrators.ToString(), "True", true, true),
                new("Predefined keys", "Strict Lab Pilot", string.Join(", ", state.Keys.Where(item => item.Value).Select(item => item.Key)),
                    string.Join(", ", DesiredKeys), true, true)
            };
            return Task.FromResult(new AdapterPreview(Key, changes, blockers));
        }
        catch (Exception error)
        {
            return Task.FromResult(new AdapterPreview(Key, [], [$"Keyboard Filter WMI is unavailable: {Safe(error.Message)}"]));
        }
    }

    public Task<string> CaptureAsync(ProvisioningContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.Profile.Id != SecurityProfileKind.StrictLabPilot) return Task.FromResult("{}");
        EnsureWindows();
        return Task.FromResult(JsonSerializer.Serialize(ReadState(), AgentPipeProtocol.JsonOptions));
    }

    public Task<AdapterOperationResult> ApplyAsync(ProvisioningContext context, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.Profile.Id != SecurityProfileKind.StrictLabPilot)
            return Task.FromResult(new AdapterOperationResult(true, "Keyboard Filter is not part of this profile.", []));
        EnsureWindows();
        try
        {
            var before = ReadState();
            if (before.BreakoutKeyScanCode is null or 0)
                throw new InvalidOperationException("An administrator breakout scan code must already be configured.");
            foreach (var desired in DesiredKeys) SetPredefinedKey(desired, true);
            SetSettings(true, true, before.BreakoutKeyScanCode.Value);
            var actual = ReadState();
            var configured = actual.Enabled && actual.DisableForAdministrators
                && DesiredKeys.All(key => FindKey(actual.Keys, key));
            return Task.FromResult(new AdapterOperationResult(configured,
                configured ? "Keyboard Filter was configured for the dedicated test device; reboot/sign-in and physical-key testing remain required."
                    : "Keyboard Filter read-back did not match; stop and rollback.", [Evidence(actual, configured)]));
        }
        catch (Exception error)
        {
            return Task.FromResult(new AdapterOperationResult(false, $"Keyboard Filter apply failed: {Safe(error.Message)}",
                [UnknownEvidence($"Apply failed: {Safe(error.Message)}")]));
        }
    }

    public Task<AdapterOperationResult> RollbackAsync(ProvisioningContext context, string capturedState,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (context.Profile.Id != SecurityProfileKind.StrictLabPilot || capturedState == "{}")
            return Task.FromResult(new AdapterOperationResult(true, "No Keyboard Filter change belonged to this profile.", []));
        EnsureWindows();
        try
        {
            var before = JsonSerializer.Deserialize<KeyboardState>(capturedState, AgentPipeProtocol.JsonOptions)
                ?? throw new InvalidDataException("Keyboard Filter backup was empty.");
            foreach (var key in before.Keys) SetPredefinedKey(key.Key, key.Value);
            SetSettings(before.Enabled, before.DisableForAdministrators, before.BreakoutKeyScanCode ?? 0);
            var actual = ReadState();
            var matches = actual.Enabled == before.Enabled
                && actual.DisableForAdministrators == before.DisableForAdministrators
                && actual.BreakoutKeyScanCode == before.BreakoutKeyScanCode
                && before.Keys.All(item => FindKey(actual.Keys, item.Key) == item.Value);
            return Task.FromResult(new AdapterOperationResult(matches,
                matches ? "Previous Keyboard Filter settings restored and read back." : "Keyboard Filter rollback read-back mismatch.",
                [Evidence(actual, matches)]));
        }
        catch (Exception error)
        {
            return Task.FromResult(new AdapterOperationResult(false, $"Keyboard Filter rollback failed: {Safe(error.Message)}",
                [UnknownEvidence($"Rollback failed: {Safe(error.Message)}")]));
        }
    }

    [SupportedOSPlatform("windows")]
    private static KeyboardState ReadState()
    {
        using var settings = Query(@"SELECT * FROM WEKF_Settings").Cast<ManagementObject>().FirstOrDefault()
            ?? throw new InvalidOperationException("WEKF_Settings was not found.");
        var keys = Query(@"SELECT * FROM WEKF_PredefinedKey").Cast<ManagementObject>()
            .Where(item => item["Id"] is not null)
            .ToDictionary(item => item["Id"].ToString()!, item => Convert.ToBoolean(item["Enabled"] ?? false), StringComparer.OrdinalIgnoreCase);
        return new KeyboardState(Convert.ToBoolean(settings["Enabled"] ?? false),
            Convert.ToBoolean(settings["DisableKeyboardFilterForAdministrators"] ?? false),
            settings["BreakoutKeyScanCode"] is null ? null : Convert.ToInt32(settings["BreakoutKeyScanCode"]), keys);
    }

    [SupportedOSPlatform("windows")]
    private static void SetPredefinedKey(string requestedId, bool enabled)
    {
        using var collection = Query(@"SELECT * FROM WEKF_PredefinedKey");
        var item = collection.Cast<ManagementObject>().FirstOrDefault(candidate =>
            Normalize(candidate["Id"]?.ToString() ?? string.Empty) == Normalize(requestedId))
            ?? throw new InvalidOperationException($"Keyboard Filter key '{requestedId}' was not exposed by this OS build.");
        item["Enabled"] = enabled;
        item.Put();
    }

    [SupportedOSPlatform("windows")]
    private static void SetSettings(bool enabled, bool disableForAdministrators, int breakoutScanCode)
    {
        using var settings = Query(@"SELECT * FROM WEKF_Settings").Cast<ManagementObject>().FirstOrDefault()
            ?? throw new InvalidOperationException("WEKF_Settings was not found.");
        settings["Enabled"] = enabled;
        settings["DisableKeyboardFilterForAdministrators"] = disableForAdministrators;
        if (breakoutScanCode > 0) settings["BreakoutKeyScanCode"] = breakoutScanCode;
        settings.Put();
    }

    [SupportedOSPlatform("windows")]
    private static ManagementObjectCollection Query(string query)
    {
        var scope = new ManagementScope(@"\\.\root\standardcimv2\embedded");
        scope.Connect();
        using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery(query));
        return searcher.Get();
    }

    private PolicyControlEvidence Evidence(KeyboardState state, bool matches) => new(Key, "Keyboard Filter",
        DesiredKeys.All(key => FindKey(state.Keys, key)) ? EvidenceDisposition.Configured : EvidenceDisposition.NotTested,
        state.Enabled ? EvidenceDisposition.Active : EvidenceDisposition.NotTested, EvidenceDisposition.NotTested,
        $"Enabled: {state.Enabled}; administrators excluded: {state.DisableForAdministrators}; read-back match: {matches}; shortcut matrix not yet tested.",
        clock.Now, SecurityEventSource.Provisioning);
    private PolicyControlEvidence UnknownEvidence(string detail) => new(Key, "Keyboard Filter", EvidenceDisposition.Unknown,
        EvidenceDisposition.Unknown, EvidenceDisposition.NotTested, detail, clock.Now, SecurityEventSource.Provisioning);
    private static bool FindKey(IReadOnlyDictionary<string, bool> keys, string requested) =>
        keys.FirstOrDefault(item => Normalize(item.Key) == Normalize(requested)).Value;
    private static string Normalize(string value) => new(value.Where(char.IsLetterOrDigit).Select(char.ToUpperInvariant).ToArray());
    private static void EnsureWindows() { if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows is required."); }
    private static string Safe(string value) => value.Length <= 300 ? value : value[..300];
    private sealed record KeyboardState(bool Enabled, bool DisableForAdministrators, int? BreakoutKeyScanCode,
        IReadOnlyDictionary<string, bool> Keys);
}
