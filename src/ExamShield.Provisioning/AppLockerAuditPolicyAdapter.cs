using System.Diagnostics;
using System.Management;
using System.Runtime.Versioning;
using System.Security;
using System.Text;
using System.Xml.Linq;
using ExamShield.Contracts;

namespace ExamShield.Provisioning;

public sealed class AppLockerAuditPolicyAdapter(IClock clock) : IProvisioningPolicyAdapter
{
    private const string Marker = "ExamShield Phase 2 Strict Lab audit-only";
    private const string ExportScript = "& { param($p) Get-AppLockerPolicy -Local -Xml | Set-Content -LiteralPath $p -Encoding UTF8 }";
    private const string ApplyScript = "& { param($p) Set-AppLockerPolicy -XmlPolicy $p -ErrorAction Stop }";
    public string Key => "application-control";

    public async Task<AdapterPreview> PreviewAsync(ProvisioningContext context, CancellationToken cancellationToken = default)
    {
        if (context.Profile.Id != SecurityProfileKind.StrictLabPilot)
            return new AdapterPreview(Key, [], []);
        if (!OperatingSystem.IsWindows())
            return new AdapterPreview(Key, [], ["AppLocker audit policy requires an authorized Windows pilot device."]);
        try
        {
            var current = await ExportLocalPolicyAsync(context.DataRoot, cancellationToken);
            var document = XDocument.Parse(current);
            var rules = document.Descendants("FilePathRule").Concat(document.Descendants("FilePublisherRule")).Concat(document.Descendants("FileHashRule")).Count();
            var blockers = new List<string>();
            if (document.Descendants("RuleCollection").Any(item =>
                    string.Equals(item.Attribute("EnforcementMode")?.Value, "Enabled", StringComparison.OrdinalIgnoreCase)))
                blockers.Add("An enforced local AppLocker collection already exists; automated replacement is refused. Perform an IT-reviewed merge.");
            if (rules > 0 && !current.Contains(Marker, StringComparison.Ordinal))
                blockers.Add("Existing local AppLocker rules were detected; automated replacement is refused. Perform an IT-reviewed merge.");
            var changes = new[]
            {
                new ProvisioningChange("AppLocker executable collection", $"Exam account SID {context.ExamAccountSid}",
                    rules == 0 ? "Not configured" : $"{rules} existing local rules", "AuditOnly · ExamShield tagged rules", false, false)
            };
            return new AdapterPreview(Key, changes, blockers);
        }
        catch (Exception error)
        {
            return new AdapterPreview(Key, [], [$"AppLocker policy inspection failed: {Safe(error.Message)}"]);
        }
    }

    public async Task<string> CaptureAsync(ProvisioningContext context, CancellationToken cancellationToken = default)
    {
        if (context.Profile.Id != SecurityProfileKind.StrictLabPilot) return "<not-applicable />";
        EnsureWindows();
        return await ExportLocalPolicyAsync(context.DataRoot, cancellationToken);
    }

    public async Task<AdapterOperationResult> ApplyAsync(ProvisioningContext context, CancellationToken cancellationToken = default)
    {
        if (context.Profile.Id != SecurityProfileKind.StrictLabPilot)
            return new AdapterOperationResult(true, "Application control is not part of this profile.", []);
        EnsureWindows();
        try
        {
            var xml = CreateAuditPolicy(context);
            AssertAuditOnly(xml);
            var path = await WriteWorkFileAsync(context.DataRoot, "applocker-audit-apply.xml", xml, cancellationToken);
            var command = await RunPowerShellAsync(ApplyScript, path, cancellationToken);
            if (!command.Succeeded) throw new InvalidOperationException(command.Error);
            var actual = await ExportLocalPolicyAsync(context.DataRoot, cancellationToken);
            var configured = actual.Contains(Marker, StringComparison.Ordinal) && IsAuditOnly(actual);
            var active = AppIdentityServiceRunning();
            return new AdapterOperationResult(configured,
                configured ? "Audit-only AppLocker policy applied. Review Microsoft-Windows-AppLocker events before any separately approved enforcement decision."
                    : "AppLocker apply returned but audit-only read-back did not match; stop and rollback.",
                [Evidence(configured, active, "Audit policy read back; unauthorized-launch matrix remains not tested.")]);
        }
        catch (Exception error)
        {
            return new AdapterOperationResult(false, $"AppLocker audit apply failed: {Safe(error.Message)}",
                [Evidence(false, false, $"Apply failed: {Safe(error.Message)}")]);
        }
    }

    public async Task<AdapterOperationResult> RollbackAsync(ProvisioningContext context, string capturedState,
        CancellationToken cancellationToken = default)
    {
        if (context.Profile.Id != SecurityProfileKind.StrictLabPilot || capturedState == "<not-applicable />")
            return new AdapterOperationResult(true, "No AppLocker change belonged to this profile.", []);
        EnsureWindows();
        try
        {
            var prior = string.IsNullOrWhiteSpace(capturedState) ? EmptyPolicy() : capturedState;
            var path = await WriteWorkFileAsync(context.DataRoot, "applocker-rollback.xml", prior, cancellationToken);
            var command = await RunPowerShellAsync(ApplyScript, path, cancellationToken);
            if (!command.Succeeded) throw new InvalidOperationException(command.Error);
            var actual = await ExportLocalPolicyAsync(context.DataRoot, cancellationToken);
            var restored = NormalizeXml(actual) == NormalizeXml(prior);
            return new AdapterOperationResult(restored,
                restored ? "Previous local AppLocker policy restored and read back." : "AppLocker rollback read-back mismatch.",
                [Evidence(restored, AppIdentityServiceRunning(), "Rollback comparison completed; normal launches still require operator testing.")]);
        }
        catch (Exception error)
        {
            return new AdapterOperationResult(false, $"AppLocker rollback failed: {Safe(error.Message)}",
                [Evidence(false, false, $"Rollback failed: {Safe(error.Message)}")]);
        }
    }

    private async Task<string> ExportLocalPolicyAsync(string dataRoot, CancellationToken cancellationToken)
    {
        var path = Path.Combine(dataRoot, "provisioning", "work", $"applocker-export-{Guid.NewGuid():N}.xml");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        var result = await RunPowerShellAsync(ExportScript, path, cancellationToken);
        if (!result.Succeeded || !File.Exists(path)) throw new InvalidOperationException(result.Error.Length == 0 ? "AppLocker export did not create a file." : result.Error);
        var value = await File.ReadAllTextAsync(path, cancellationToken);
        File.Delete(path);
        return string.IsNullOrWhiteSpace(value) ? EmptyPolicy() : value;
    }

    private static string CreateAuditPolicy(ProvisioningContext context)
    {
        var escapedSid = SecurityElement.Escape(context.ExamAccountSid)!;
        var appDirectory = SecurityElement.Escape(Path.GetDirectoryName(Path.GetFullPath(context.ExamApplicationPath)) + @"\*")!;
        return $"""
            <?xml version="1.0" encoding="utf-8"?>
            <AppLockerPolicy Version="1">
              <RuleCollection Type="Exe" EnforcementMode="AuditOnly">
                <FilePathRule Id="d2ad7606-612c-4cb0-9af3-0c48cfbf2d04" Name="{Marker} · Windows" Description="Audit baseline for the authorized restricted account" UserOrGroupSid="{escapedSid}" Action="Allow"><Conditions><FilePathCondition Path="%WINDIR%\*" /></Conditions></FilePathRule>
                <FilePathRule Id="5a2566b8-a038-46f8-906f-e2fd3edc4651" Name="{Marker} · ExamShield" Description="Audit baseline for signed ExamShield files" UserOrGroupSid="{escapedSid}" Action="Allow"><Conditions><FilePathCondition Path="{appDirectory}" /></Conditions></FilePathRule>
              </RuleCollection>
              <RuleCollection Type="Msi" EnforcementMode="AuditOnly" />
              <RuleCollection Type="Script" EnforcementMode="AuditOnly" />
              <RuleCollection Type="Dll" EnforcementMode="AuditOnly" />
              <RuleCollection Type="Appx" EnforcementMode="AuditOnly" />
            </AppLockerPolicy>
            """;
    }

    private static string EmptyPolicy() => """
        <?xml version="1.0" encoding="utf-8"?>
        <AppLockerPolicy Version="1">
          <RuleCollection Type="Exe" EnforcementMode="NotConfigured" />
          <RuleCollection Type="Msi" EnforcementMode="NotConfigured" />
          <RuleCollection Type="Script" EnforcementMode="NotConfigured" />
          <RuleCollection Type="Dll" EnforcementMode="NotConfigured" />
          <RuleCollection Type="Appx" EnforcementMode="NotConfigured" />
        </AppLockerPolicy>
        """;

    private static void AssertAuditOnly(string xml)
    {
        var document = XDocument.Parse(xml);
        if (document.Descendants("RuleCollection").Any(item => !string.Equals(item.Attribute("EnforcementMode")?.Value, "AuditOnly", StringComparison.OrdinalIgnoreCase)))
            throw new InvalidOperationException("Generated policy contains a non-audit collection.");
    }
    private static bool IsAuditOnly(string xml)
    {
        var collections = XDocument.Parse(xml).Descendants("RuleCollection").ToArray();
        return collections.Length > 0 && collections.All(item => string.Equals(item.Attribute("EnforcementMode")?.Value, "AuditOnly", StringComparison.OrdinalIgnoreCase));
    }
    private static string NormalizeXml(string xml) => XDocument.Parse(xml).ToString(SaveOptions.DisableFormatting);

    [SupportedOSPlatform("windows")]
    private static bool AppIdentityServiceRunning()
    {
        using var searcher = new ManagementObjectSearcher("SELECT State FROM Win32_Service WHERE Name='AppIDSvc'");
        return searcher.Get().Cast<ManagementObject>().Any(item => string.Equals(item["State"]?.ToString(), "Running", StringComparison.OrdinalIgnoreCase));
    }

    private PolicyControlEvidence Evidence(bool configured, bool active, string detail) => new(Key, "AppLocker audit policy",
        configured ? EvidenceDisposition.Configured : EvidenceDisposition.NotTested,
        active && configured ? EvidenceDisposition.Active : EvidenceDisposition.NotTested,
        EvidenceDisposition.NotTested, detail, clock.Now, SecurityEventSource.Provisioning);

    private static async Task<string> WriteWorkFileAsync(string dataRoot, string name, string content, CancellationToken cancellationToken)
    {
        var directory = Path.Combine(dataRoot, "provisioning", "work");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, name);
        await File.WriteAllTextAsync(path, content, new UTF8Encoding(false), cancellationToken);
        return path;
    }

    private static async Task<CommandResult> RunPowerShellAsync(string fixedScript, string path, CancellationToken cancellationToken)
    {
        var start = new ProcessStartInfo
        {
            FileName = "powershell.exe",
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true
        };
        start.ArgumentList.Add("-NoLogo"); start.ArgumentList.Add("-NoProfile"); start.ArgumentList.Add("-NonInteractive");
        start.ArgumentList.Add("-Command"); start.ArgumentList.Add(fixedScript); start.ArgumentList.Add(path);
        using var process = Process.Start(start) ?? throw new InvalidOperationException("PowerShell could not be started.");
        var outputTask = process.StandardOutput.ReadToEndAsync(cancellationToken);
        var errorTask = process.StandardError.ReadToEndAsync(cancellationToken);
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(45));
        try { await process.WaitForExitAsync(timeout.Token); }
        catch { if (!process.HasExited) process.Kill(true); throw; }
        var output = await outputTask;
        var error = await errorTask;
        return new CommandResult(process.ExitCode == 0, Bound(output), Bound(error));
    }

    private static string Bound(string value) => value.Length <= 3000 ? value : value[..3000];
    private static string Safe(string value) => value.Length <= 300 ? value : value[..300];
    private static void EnsureWindows() { if (!OperatingSystem.IsWindows()) throw new PlatformNotSupportedException("Windows is required."); }
    private sealed record CommandResult(bool Succeeded, string Output, string Error);
}
