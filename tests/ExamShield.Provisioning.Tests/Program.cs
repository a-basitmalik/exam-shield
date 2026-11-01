using ExamShield.Contracts;
using ExamShield.Provisioning;
using ExamShield.WindowsPolicies;

var suite = new ProvisioningTests();
return await suite.RunAsync();

internal sealed class ProvisioningTests
{
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 11, 1, 6, 30, 0, TimeSpan.Zero));
    private int _passed;
    private int _failed;

    public async Task<int> RunAsync()
    {
        await RunAsync("non-Windows preview is read-only and blocked", NonWindowsPreview);
        await RunAsync("wrong apply confirmation performs no capture or mutation", WrongConfirmation);
        await RunAsync("eligible apply captures every backup before mutation", BackupBeforeApply);
        await RunAsync("partial apply failure triggers reverse rollback", PartialFailureRollback);
        await RunAsync("wrong rollback confirmation performs no mutation", WrongRollbackConfirmation);
        await RunAsync("diagnostics export is hashed and redacted", DiagnosticsExport);
        Console.WriteLine();
        Console.WriteLine($"Provisioning safety tests: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private async Task RunAsync(string name, Func<Task> test)
    {
        try { await test(); _passed++; Console.WriteLine($"PASS  {name}"); }
        catch (Exception error) { _failed++; Console.WriteLine($"FAIL  {name}\n      {error.Message}"); }
    }

    private async Task NonWindowsPreview()
    {
        var root = TempRoot();
        try
        {
            var service = Coordinator(root, new FakeEnvironment(false, false), [], out _);
            var preview = await service.PreviewAsync("ExamShieldStudent", SecurityProfileKind.StrictLabPilot, Authorization());
            True(!preview.CanApply, "preview blocked");
            True(preview.BlockingIssues.Any(item => item.Contains("Windows-only", StringComparison.OrdinalIgnoreCase)), "Windows blocker visible");
        }
        finally { Directory.Delete(root, true); }
    }

    private async Task WrongConfirmation()
    {
        var root = TempRoot();
        try
        {
            var adapter = new FakeAdapter("shell-launcher");
            var service = Coordinator(root, new FakeEnvironment(true, true), [adapter], out _);
            var result = await service.ApplyAsync(EligiblePreview(), "yes");
            True(!result.Succeeded, "apply rejected");
            Equal(0, adapter.Log.Count, "adapter untouched");
            True(!Directory.Exists(Path.Combine(root, "backups")), "no backup created");
        }
        finally { if (Directory.Exists(root)) Directory.Delete(root, true); }
    }

    private async Task BackupBeforeApply()
    {
        var root = TempRoot();
        try
        {
            var log = new List<string>();
            var first = new FakeAdapter("shell-launcher", log);
            var second = new FakeAdapter("keyboard-filter", log);
            var service = Coordinator(root, new FakeEnvironment(true, true), [first, second], out _);
            var result = await service.ApplyAsync(EligiblePreview(), ProvisioningCoordinator.ApplyConfirmation);
            True(result.Succeeded, "apply succeeds");
            True(result.Backup is not null && File.Exists(result.Backup.ManifestPath), "manifest exists");
            Equal("capture:shell-launcher", log[0], "first capture");
            Equal("capture:keyboard-filter", log[1], "second capture");
            Equal("apply:shell-launcher", log[2], "first mutation occurs after all captures");
        }
        finally { Directory.Delete(root, true); }
    }

    private async Task PartialFailureRollback()
    {
        var root = TempRoot();
        try
        {
            var log = new List<string>();
            var first = new FakeAdapter("shell-launcher", log);
            var second = new FakeAdapter("keyboard-filter", log, failApply: true);
            var third = new FakeAdapter("application-control", log);
            var service = Coordinator(root, new FakeEnvironment(true, true), [first, second, third], out _);
            var result = await service.ApplyAsync(EligiblePreview(), ProvisioningCoordinator.ApplyConfirmation);
            True(!result.Succeeded, "apply fails");
            var rollback = log.Where(item => item.StartsWith("rollback:", StringComparison.Ordinal)).ToArray();
            Equal("rollback:application-control", rollback[0], "reverse rollback begins with last adapter");
            Equal("rollback:shell-launcher", rollback[^1], "reverse rollback ends with first adapter");
        }
        finally { Directory.Delete(root, true); }
    }

    private async Task WrongRollbackConfirmation()
    {
        var root = TempRoot();
        try
        {
            var adapter = new FakeAdapter("shell-launcher");
            var service = Coordinator(root, new FakeEnvironment(true, true), [adapter], out _);
            var backup = Backup(root);
            var result = await service.RollbackAsync(backup, "rollback now");
            True(!result.Succeeded, "rollback rejected");
            Equal(0, adapter.Log.Count, "adapter untouched");
        }
        finally { Directory.Delete(root, true); }
    }

    private async Task DiagnosticsExport()
    {
        var root = TempRoot();
        try
        {
            var service = Coordinator(root, new FakeEnvironment(false, false), [], out var audit);
            await audit.AppendAsync(new ProvisioningAuditEvent(Guid.NewGuid(), _clock.Now, "test", "pilot-01", "S-1-test",
                OperationOutcome.Succeeded, "token=abc should disappear"));
            var artifact = await service.ExportDiagnosticsAsync(Path.Combine(root, "export"));
            True(File.Exists(artifact.Path), "diagnostics exists");
            True(artifact.Sha256.Length == 64, "sha256 present");
            var text = await File.ReadAllTextAsync(artifact.Path);
            True(!text.Contains("token=abc", StringComparison.Ordinal), "secret redacted");
        }
        finally { Directory.Delete(root, true); }
    }

    private ProvisioningCoordinator Coordinator(string root, IProvisioningEnvironment environment,
        IReadOnlyList<IProvisioningPolicyAdapter> adapters, out IProvisioningAuditSink audit)
    {
        var options = new WindowsPolicyOptions("pilot-01", "ExamShieldStudent", "S-1-exam",
            Path.Combine(root, "ExamShield.Student.Wpf.exe"), root);
        File.WriteAllText(options.ExamApplicationPath, "fixture");
        audit = new ProvisioningAuditSink(root);
        return new ProvisioningCoordinator(_clock, options, new ReadyProbe(_clock), new VerifiedVerifier(_clock),
            environment, adapters, audit);
    }

    private ProvisioningPreview EligiblePreview() => new(Guid.NewGuid(), "pilot-01", "ExamShieldStudent", "S-1-exam",
        SecurityProfileKind.StrictLabPilot, _clock.Now, Authorization(),
        [new ProvisioningChange("test", "account", "before", "after", false, false)], [], "rollback", true);

    private DeviceAuthorization Authorization() => new("pilot-01", true, "IT-APPROVAL-001", "S-1-rescue",
        "WITNESS-RESCUE-LOGIN-001", "VM-SNAPSHOT-001", "test-operator", _clock.Now);

    private PolicyBackupManifest Backup(string root)
    {
        var authorization = System.Text.Json.JsonSerializer.Serialize(Authorization(), AgentPipeProtocol.JsonOptions);
        IReadOnlyDictionary<string, string> values = new Dictionary<string, string>
        {
            ["__profile"] = SecurityProfileKind.StrictLabPilot.ToString(), ["__account-name"] = "ExamShieldStudent",
            ["__app-path"] = Path.Combine(root, "ExamShield.Student.Wpf.exe"), ["__authorization"] = authorization,
            ["shell-launcher"] = "captured"
        };
        return new PolicyBackupManifest(Guid.NewGuid(), "pilot-01", "S-1-exam", _clock.Now,
            Path.Combine(root, "backup.json"), "hash", values, true);
    }

    private static string TempRoot()
    {
        var path = Path.Combine(Path.GetTempPath(), $"examshield-provisioning-test-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"{label}: expected {expected}, received {actual}.");
    }
    private static void True(bool value, string label) { if (!value) throw new InvalidOperationException(label); }

    private sealed class FixedClock(DateTimeOffset now) : IClock { public DateTimeOffset Now { get; } = now; }
    private sealed class FakeEnvironment(bool windows, bool elevated) : IProvisioningEnvironment
    {
        public bool IsWindows => windows;
        public bool IsElevatedAdministrator => elevated;
        public Task<string?> ResolveLocalAccountSidAsync(string accountName, CancellationToken cancellationToken = default) => Task.FromResult<string?>("S-1-exam");
        public Task<bool> IsAdministratorSidAsync(string sid, CancellationToken cancellationToken = default) => Task.FromResult(sid == "S-1-rescue");
    }
    private sealed class FakeAdapter(string key, List<string>? sharedLog = null, bool failApply = false) : IProvisioningPolicyAdapter
    {
        public string Key { get; } = key;
        public List<string> Log { get; } = sharedLog ?? [];
        public Task<AdapterPreview> PreviewAsync(ProvisioningContext context, CancellationToken cancellationToken = default) => Task.FromResult(new AdapterPreview(Key, [new ProvisioningChange(Key, "test", "before", "after", false, false)], []));
        public Task<string> CaptureAsync(ProvisioningContext context, CancellationToken cancellationToken = default) { Log.Add($"capture:{Key}"); return Task.FromResult("captured"); }
        public Task<AdapterOperationResult> ApplyAsync(ProvisioningContext context, CancellationToken cancellationToken = default) { Log.Add($"apply:{Key}"); return Task.FromResult(new AdapterOperationResult(!failApply, failApply ? "failed" : "applied", [])); }
        public Task<AdapterOperationResult> RollbackAsync(ProvisioningContext context, string capturedState, CancellationToken cancellationToken = default) { Log.Add($"rollback:{Key}"); return Task.FromResult(new AdapterOperationResult(true, "rolled back", [])); }
    }
    private sealed class ReadyProbe(IClock clock) : IWindowsCapabilityProbe
    {
        public Task<DeviceCapabilityReport> InspectAsync(CancellationToken cancellationToken = default)
        {
            var checks = new[] { "windows-sku", "device-enrolled", "exam-account-standard", "app-integrity" }
                .Select(key => new CapabilityCheck(key, key, CapabilityDisposition.Supported, PreflightSeverity.Pass,
                    "fixture", "none", clock.Now, SecurityEventSource.WindowsOs, true)).ToArray();
            return Task.FromResult(new DeviceCapabilityReport("pilot-01", "PC-01", "Windows 11", "Education", "26100", "x64",
                true, true, PilotDeviceSource.PilotDevice, clock.Now, checks, "fixture"));
        }
    }
    private sealed class VerifiedVerifier(IClock clock) : IExamLockdownVerifier
    {
        public Task<LockdownEvidence> VerifyAsync(SecurityProfileDefinition profile, CancellationToken cancellationToken = default) =>
            Task.FromResult(new LockdownEvidence("pilot-01", Guid.NewGuid(), profile.Id, "S-1-exam", true, clock.Now,
                profile.IntendedControls.Select(key => new PolicyControlEvidence(key, key, EvidenceDisposition.Configured,
                    EvidenceDisposition.Active, EvidenceDisposition.Verified, "fixture", clock.Now, SecurityEventSource.WindowsOs)).ToArray(), [], "fixture"));
    }
}
