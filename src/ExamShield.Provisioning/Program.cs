using System.Text.Json;
using ExamShield.Contracts;
using ExamShield.Provisioning;
using ExamShield.WindowsPolicies;

return await ProvisioningCli.RunAsync(args);

internal static class ProvisioningCli
{
    public static async Task<int> RunAsync(string[] args)
    {
        if (args.Length == 0 || args[0] is "help" or "--help" or "-h") { PrintHelp(); return 0; }
        try
        {
            var parsed = Arguments.Parse(args.Skip(1));
            var clock = new SystemClock();
            var defaults = WindowsPolicyOptions.CreateDefault();
            var policy = defaults with
            {
                DeviceId = parsed.Get("device-id") ?? defaults.DeviceId,
                ExamAccountName = parsed.Get("account") ?? defaults.ExamAccountName,
                ExamAccountSid = parsed.Get("account-sid") ?? defaults.ExamAccountSid,
                ExamApplicationPath = parsed.Get("app") ?? defaults.ExamApplicationPath,
                DataRoot = parsed.Get("data-root") ?? defaults.DataRoot
            };
            var probe = new NativeWindowsCapabilityProbe(clock, policy);
            var verifier = new NativeWindowsLockdownVerifier(clock, policy, probe);
            var audit = new ProvisioningAuditSink(policy.DataRoot);
            IProvisioningPolicyAdapter[] adapters =
            [
                new ShellLauncherPolicyAdapter(clock),
                new KeyboardFilterPolicyAdapter(clock),
                new AppLockerAuditPolicyAdapter(clock)
            ];
            IProvisioningService service = new ProvisioningCoordinator(clock, policy, probe, verifier,
                new NativeProvisioningEnvironment(), adapters, audit);

            return args[0] switch
            {
                "inspect" => await InspectAsync(service),
                "preview" => await PreviewAsync(service, parsed, policy, clock),
                "apply-to-test-account" => await ApplyAsync(service, parsed),
                "verify" => await VerifyAsync(service, parsed, policy),
                "rollback" => await RollbackAsync(service, parsed),
                "export-diagnostics" => await ExportAsync(service, parsed),
                _ => Unknown(args[0])
            };
        }
        catch (Exception error)
        {
            Console.Error.WriteLine($"FAILED SAFELY: {Bound(error.Message)}");
            return 2;
        }
    }

    private static async Task<int> InspectAsync(IProvisioningService service)
    {
        Write(await service.InspectAsync());
        return 0;
    }

    private static async Task<int> PreviewAsync(IProvisioningService service, Arguments parsed,
        WindowsPolicyOptions policy, IClock clock)
    {
        var authorization = new DeviceAuthorization(
            Require(parsed, "device-id"),
            parsed.Has("institution-owned"),
            Require(parsed, "it-approval"),
            Require(parsed, "rescue-sid"),
            Require(parsed, "rescue-login-evidence"),
            Require(parsed, "snapshot-ref"),
            Require(parsed, "operator"),
            clock.Now);
        var preview = await service.PreviewAsync(policy.ExamAccountName, Profile(parsed), authorization);
        var output = parsed.Get("output") ?? Path.Combine(policy.DataRoot, "provisioning", "previews", $"preview-{preview.OperationId:N}.json");
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(output))!);
        await File.WriteAllBytesAsync(output, JsonSerializer.SerializeToUtf8Bytes(preview, AgentPipeProtocol.JsonOptions));
        Write(preview);
        Console.WriteLine($"Preview receipt: {output}");
        Console.WriteLine(preview.CanApply ? "ELIGIBLE FOR EXPLICIT APPLY (no change has been made)." : "BLOCKED (no change has been made)." );
        return preview.CanApply ? 0 : 3;
    }

    private static async Task<int> ApplyAsync(IProvisioningService service, Arguments parsed)
    {
        var preview = await ReadAsync<ProvisioningPreview>(Require(parsed, "preview"));
        var result = await service.ApplyAsync(preview, parsed.Get("confirm") ?? string.Empty);
        Write(result);
        if (result.Backup is not null) Console.WriteLine($"Rollback manifest: {result.Backup.ManifestPath}");
        return result.Succeeded ? 0 : 4;
    }

    private static async Task<int> VerifyAsync(IProvisioningService service, Arguments parsed, WindowsPolicyOptions policy)
    {
        var result = await service.VerifyAsync(parsed.Get("account") ?? policy.ExamAccountName, Profile(parsed));
        Write(result);
        return result.Succeeded ? 0 : 5;
    }

    private static async Task<int> RollbackAsync(IProvisioningService service, Arguments parsed)
    {
        var manifest = await ReadAsync<PolicyBackupManifest>(Require(parsed, "manifest"));
        var result = await service.RollbackAsync(manifest, parsed.Get("confirm") ?? string.Empty);
        Write(result);
        return result.Succeeded ? 0 : 6;
    }

    private static async Task<int> ExportAsync(IProvisioningService service, Arguments parsed)
    {
        var artifact = await service.ExportDiagnosticsAsync(Require(parsed, "output"));
        Write(artifact);
        return 0;
    }

    private static SecurityProfileKind Profile(Arguments parsed) => (parsed.Get("profile") ?? "strict").ToLowerInvariant() switch
    {
        "baseline" => SecurityProfileKind.BaselineLab,
        "strict" => SecurityProfileKind.StrictLabPilot,
        "accommodation" => SecurityProfileKind.AccessibleAccommodation,
        _ => throw new ArgumentException("--profile must be baseline, strict or accommodation.")
    };

    private static string Require(Arguments args, string key) => args.Get(key) is { Length: > 0 } value
        ? value : throw new ArgumentException($"--{key} is required.");
    private static async Task<T> ReadAsync<T>(string path) => JsonSerializer.Deserialize<T>(
        await File.ReadAllBytesAsync(Path.GetFullPath(path)), AgentPipeProtocol.JsonOptions)
        ?? throw new InvalidDataException($"{typeof(T).Name} receipt is empty.");
    private static void Write<T>(T value) => Console.WriteLine(JsonSerializer.Serialize(value, AgentPipeProtocol.JsonOptions));
    private static int Unknown(string command) { Console.Error.WriteLine($"Unknown operation '{command}'."); PrintHelp(); return 1; }
    private static string Bound(string value) => value.Length <= 500 ? value : value[..500];

    private static void PrintHelp()
    {
        Console.WriteLine("""
            ExamShield.Provisioning — separate IT-only Phase 2 utility

              inspect [--data-root PATH] [--account NAME] [--app PATH] [--device-id ID]
              preview --device-id ID --account NAME --app PATH --institution-owned --it-approval REF
                      --rescue-sid SID --rescue-login-evidence REF --snapshot-ref REF --operator NAME
                      [--profile strict|baseline|accommodation] [--output FILE]
              apply-to-test-account --preview FILE --confirm "CONFIRM MANAGED TEST DEVICE"
              verify --account NAME [--profile strict|baseline|accommodation]
              rollback --manifest FILE --confirm "ROLLBACK MANAGED TEST DEVICE"
              export-diagnostics --output DIRECTORY

            inspect and preview are read-only. Apply and rollback refuse non-Windows/non-elevated execution.
            No operation forces a restart, sign-out or reboot. AppLocker configuration is audit-only.
            """);
    }

    internal sealed class Arguments
    {
        private readonly Dictionary<string, string?> _values = new(StringComparer.OrdinalIgnoreCase);
        public string? Get(string key) => _values.GetValueOrDefault(key);
        public bool Has(string key) => _values.ContainsKey(key);
        public static Arguments Parse(IEnumerable<string> values)
        {
            var result = new Arguments();
            var tokens = values.ToArray();
            for (var index = 0; index < tokens.Length; index++)
            {
                var token = tokens[index];
                if (!token.StartsWith("--", StringComparison.Ordinal)) throw new ArgumentException($"Unexpected argument '{token}'.");
                var key = token[2..];
                if (index + 1 < tokens.Length && !tokens[index + 1].StartsWith("--", StringComparison.Ordinal))
                    result._values[key] = tokens[++index];
                else result._values[key] = null;
            }
            return result;
        }
    }
}
