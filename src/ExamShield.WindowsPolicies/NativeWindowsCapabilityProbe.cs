using System.Diagnostics;
using System.Management;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Security.Cryptography;
using System.Text;
using ExamShield.Contracts;
using Microsoft.Win32;

namespace ExamShield.WindowsPolicies;

public sealed class NativeWindowsCapabilityProbe(IClock clock, WindowsPolicyOptions options) : IWindowsCapabilityProbe
{
    public Task<DeviceCapabilityReport> InspectAsync(CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return Task.FromResult(NonWindowsReport());

        var os = ReadOperatingSystem();
        var edition = ReadRegistryString(@"SOFTWARE\Microsoft\Windows NT\CurrentVersion", "EditionID") ?? os.Edition;
        var shellSupported = SupportsLockdownEdition(edition);
        var checks = new List<CapabilityCheck>
        {
            Create("windows-sku", "Windows edition and build", shellSupported ? CapabilityDisposition.Supported : CapabilityDisposition.Unsupported,
                shellSupported ? PreflightSeverity.Pass : PreflightSeverity.Blocking,
                $"{os.Caption}; EditionID={edition}; build {os.Build}; {os.Architecture}.", shellSupported ? "Edition is eligible for the preferred pilot controls." : "Use an authorized Enterprise, Education or IoT Enterprise pilot image.", true),
            EnrollmentCheck(),
            OptionalFeatureCheck("shell-launcher", "Shell Launcher", "Client-EmbeddedShellLauncher", shellSupported, true),
            OptionalFeatureCheck("keyboard-filter", "Keyboard Filter", "Client-KeyboardFilter", shellSupported, true),
            ApplicationPolicyCheck(),
            ExamAccountCheck(),
            DisplayCheck(),
            RemoteSessionCheck(),
            AgentCheck(),
            DiskAndCacheCheck(),
            FirewallCheck(),
            AccessibilityCheck(),
            RecoveryCheck(),
            ClockCheck(),
            AntivirusCheck(),
            SignatureCheck(),
            ExternalDeviceCheck()
        };

        var enrolled = checks.First(check => check.Key == "device-enrolled").Status == CapabilityDisposition.Supported;
        var summary = checks.Any(check => check.Severity == PreflightSeverity.Blocking)
            ? "Not secure yet — one or more blocking checks require remediation."
            : "Read-only inspection passed; policy activation and restriction tests are still separate evidence steps.";
        return Task.FromResult(new DeviceCapabilityReport(
            StableDeviceId(), Environment.MachineName, os.Caption, edition, os.Build, os.Architecture,
            true, enrolled, PilotDeviceSource.PilotDevice, clock.Now, checks, summary));
    }

    private DeviceCapabilityReport NonWindowsReport()
    {
        var checks = new[]
        {
            Create("windows-sku", "Windows edition and build", CapabilityDisposition.Unsupported, PreflightSeverity.Blocking,
                $"Current host is {RuntimeInformation.OSDescription}.", "Run this probe on an authorized Windows 11 Enterprise/Education pilot device.", true),
            Create("device-enrolled", "Managed-device enrollment", CapabilityDisposition.NotTested, PreflightSeverity.NotTested,
                "Enrollment was not inspected on a non-Windows host.", "Provide a local pilot enrollment manifest on the authorized device.", true)
        };
        return new DeviceCapabilityReport(
            options.DeviceId, Environment.MachineName, RuntimeInformation.OSDescription, "Not Windows", Environment.OSVersion.VersionString,
            RuntimeInformation.OSArchitecture.ToString(), false, false, PilotDeviceSource.PilotDevice, clock.Now, checks,
            "Unsupported host — Windows controls were not inspected.");
    }

    private CapabilityCheck EnrollmentCheck()
    {
        var path = Path.Combine(options.DataRoot, "enrollment.json");
        var exists = File.Exists(path);
        return Create("device-enrolled", "Managed-device enrollment",
            exists ? CapabilityDisposition.Supported : CapabilityDisposition.NeedsAdminProvisioning,
            exists ? PreflightSeverity.Pass : PreflightSeverity.Blocking,
            exists ? $"Enrollment manifest present at {RedactPath(path)}." : "No local enrollment manifest was found.",
            "The IT operator must create a signed/approved local pilot manifest after recording ownership and authorization.", true,
            exists ? FileReference("enrollment-manifest", path) : null);
    }

    private CapabilityCheck OptionalFeatureCheck(string key, string title, string featureName, bool editionSupported, bool blocking)
    {
        if (!editionSupported)
            return Create(key, title, CapabilityDisposition.Unsupported, PreflightSeverity.Blocking, "The Windows edition does not support this preferred feature.", "Use a supported pilot edition.", blocking);
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT InstallState FROM Win32_OptionalFeature WHERE Name='{featureName}'");
            var item = searcher.Get().Cast<ManagementObject>().FirstOrDefault();
            var installed = Convert.ToUInt32(item?["InstallState"] ?? 0) == 1;
            return Create(key, title,
                installed ? CapabilityDisposition.Supported : CapabilityDisposition.NeedsAdminProvisioning,
                installed ? PreflightSeverity.Pass : PreflightSeverity.ActionRequired,
                installed ? $"Optional feature {featureName} is enabled." : $"Optional feature {featureName} is available but not enabled.",
                installed ? "Verify account-scoped configuration and manual restriction tests." : "Enable only through the authorized preview-first provisioning workflow.", blocking);
        }
        catch (Exception error)
        {
            return Create(key, title, CapabilityDisposition.Unknown, PreflightSeverity.Blocking, $"Feature query failed: {Safe(error.Message)}", "Resolve WMI access before provisioning.", blocking);
        }
    }

    private CapabilityCheck ApplicationPolicyCheck()
    {
        var policyRoot = Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.Windows), "System32", "CodeIntegrity", "CiPolicies", "Active");
        var policies = Directory.Exists(policyRoot) ? Directory.EnumerateFiles(policyRoot, "*.cip").Take(20).Count() : 0;
        var appIdentity = QueryServiceState("AppIDSvc");
        return Create("application-policy-audit", "Application control / AppLocker",
            CapabilityDisposition.Supported, policies > 0 || appIdentity == "Running" ? PreflightSeverity.Warning : PreflightSeverity.ActionRequired,
            $"Active App Control policy files: {policies}; Application Identity service: {appIdentity}.",
            "Begin with audit mode and review Code Integrity/AppLocker events before any enforcement sign-off.", true);
    }

    private CapabilityCheck ExamAccountCheck()
    {
        if (!IsSafeAccountName(options.ExamAccountName))
            return Create("exam-account-standard", "Restricted exam account", CapabilityDisposition.Unknown, PreflightSeverity.Blocking, "Configured account name is invalid.", "Use a simple local account name configured by IT.", true);
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT Name,Domain,SID,Disabled FROM Win32_UserAccount WHERE LocalAccount=True AND Name='{options.ExamAccountName.Replace("'", "''", StringComparison.Ordinal)}'");
            var account = searcher.Get().Cast<ManagementObject>().FirstOrDefault();
            if (account is null)
                return Create("exam-account-standard", "Restricted exam account", CapabilityDisposition.NeedsAdminProvisioning, PreflightSeverity.Blocking, $"Local account {options.ExamAccountName} does not exist.", "Create a dedicated standard account through the IT workflow.", true);
            var sid = account["SID"]?.ToString() ?? "unknown";
            var adminMember = IsAdministratorMember(account["Domain"]?.ToString() ?? Environment.MachineName, options.ExamAccountName);
            return Create("exam-account-standard", "Restricted exam account",
                adminMember ? CapabilityDisposition.Unsupported : CapabilityDisposition.Supported,
                adminMember ? PreflightSeverity.Blocking : PreflightSeverity.Pass,
                $"Account SID {sid}; administrator membership: {adminMember}; disabled: {account["Disabled"]}.",
                adminMember ? "Remove the exam account from Administrators before continuing." : "Retain standard-user scope and verify sign-in.", true);
        }
        catch (Exception error)
        {
            return Create("exam-account-standard", "Restricted exam account", CapabilityDisposition.Unknown, PreflightSeverity.Blocking, $"Account inspection failed: {Safe(error.Message)}", "Resolve local account/WMI access.", true);
        }
    }

    private CapabilityCheck DisplayCheck()
    {
        try
        {
            var count = GetSystemMetrics(80);
            return Create("single-display", "Display topology", count == 1 ? CapabilityDisposition.Supported : CapabilityDisposition.Unsupported,
                count == 1 ? PreflightSeverity.Pass : PreflightSeverity.Blocking, $"Windows reports {count} active monitor(s).",
                count == 1 ? "Test display add/remove handling before the pilot." : "StrictLabPilot requires an approved single-display configuration.", true);
        }
        catch (Exception error)
        {
            return Create("single-display", "Display topology", CapabilityDisposition.Unknown, PreflightSeverity.Blocking, Safe(error.Message), "Resolve display inspection.", true);
        }
    }

    private CapabilityCheck RemoteSessionCheck()
    {
        var protocol = ReadCurrentWtsProtocol();
        var local = protocol == 0;
        return Create("local-console", "Local console / remote session", local ? CapabilityDisposition.Supported : CapabilityDisposition.Unsupported,
            local ? PreflightSeverity.Pass : PreflightSeverity.Blocking,
            protocol switch { 0 => "WTS reports a local console session.", 2 => "WTS reports an RDP session.", _ => $"WTS protocol type is {protocol}." },
            local ? "Retest on the exact pilot sign-in." : "Strict pilot preparation is blocked in a remote session.", true);
    }

    private CapabilityCheck AgentCheck()
    {
        var state = QueryServiceState(options.AgentServiceName);
        return Create("agent-health", "Device Agent service",
            state == "Running" ? CapabilityDisposition.Supported : CapabilityDisposition.NeedsAdminProvisioning,
            state == "Running" ? PreflightSeverity.Pass : PreflightSeverity.ActionRequired,
            $"Service {options.AgentServiceName}: {state}.", "Install and verify the constrained service without changing policies by default.", true);
    }

    private CapabilityCheck DiskAndCacheCheck()
    {
        var root = Path.GetPathRoot(options.DataRoot) ?? options.DataRoot;
        var drive = DriveInfo.GetDrives().FirstOrDefault(item => string.Equals(item.Name, root, StringComparison.OrdinalIgnoreCase));
        var free = drive?.IsReady == true ? drive.AvailableFreeSpace : 0;
        var dataRootExists = Directory.Exists(options.DataRoot);
        var pass = dataRootExists && free >= 1024L * 1024 * 1024;
        return Create("local-cache", "Disk and local cache", pass ? CapabilityDisposition.Supported : CapabilityDisposition.NeedsAdminProvisioning,
            pass ? PreflightSeverity.Pass : PreflightSeverity.ActionRequired,
            $"Data directory exists: {dataRootExists}; free disk: {free / (1024 * 1024)} MiB.",
            "Provision a protected data directory and retain at least 1 GiB free. This read-only probe does not create files.", false);
    }

    private CapabilityCheck FirewallCheck()
    {
        var enabled = ReadRegistryInt(@"SYSTEM\CurrentControlSet\Services\SharedAccess\Parameters\FirewallPolicy\StandardProfile", "EnableFirewall");
        return Create("firewall", "Windows Firewall", enabled == 1 ? CapabilityDisposition.Supported : CapabilityDisposition.Unknown,
            enabled == 1 ? PreflightSeverity.Pass : PreflightSeverity.Warning, $"Standard profile EnableFirewall={enabled?.ToString() ?? "unknown"}.",
            "Do not alter firewall rules during inspection; review any approved destination allowlist separately.");
    }

    private CapabilityCheck AccessibilityCheck() => Create(
        "approved-assistive-tools", "Accessibility and input accommodations", CapabilityDisposition.NotTested, PreflightSeverity.NotTested,
        $"Keyboard layout: {System.Globalization.CultureInfo.CurrentCulture.Name}; assistive tools require operator review.",
        "Test keyboard-only use, Narrator, magnification, touch/on-screen keyboard and candidate-approved tools.", false);

    private CapabilityCheck RecoveryCheck()
    {
        var authorization = Path.Combine(options.DataRoot, "authorization.json");
        var backup = Path.Combine(options.DataRoot, "backups", "latest.json");
        var ready = File.Exists(authorization) && File.Exists(backup);
        return Create("rescue-login", "Rescue administrator and rollback", ready ? CapabilityDisposition.NeedsAdminProvisioning : CapabilityDisposition.NotTested,
            PreflightSeverity.Blocking,
            ready ? "Authorization and backup metadata exist; rescue login still needs witnessed verification." : "Authorization and/or rollback metadata is missing.",
            "Witness independent rescue sign-in, create a policy backup and verify rollback before apply.", true);
    }

    private CapabilityCheck ClockCheck()
    {
        var service = QueryServiceState("W32Time");
        return Create("clock", "Clock and time service", service == "Running" ? CapabilityDisposition.Supported : CapabilityDisposition.Unknown,
            service == "Running" ? PreflightSeverity.Pass : PreflightSeverity.Warning,
            $"UTC now {clock.Now:O}; offset {TimeZoneInfo.Local.GetUtcOffset(clock.Now)}; W32Time={service}.",
            "Phase 2 countdown remains local; compare drift to an approved source during pilot setup.");
    }

    private CapabilityCheck AntivirusCheck()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher(@"root\SecurityCenter2", "SELECT displayName,productState FROM AntiVirusProduct");
            var products = searcher.Get().Cast<ManagementObject>().Select(item => item["displayName"]?.ToString()).Where(value => !string.IsNullOrWhiteSpace(value)).ToArray();
            return Create("antivirus", "Endpoint protection", products.Length > 0 ? CapabilityDisposition.Supported : CapabilityDisposition.Unknown,
                products.Length > 0 ? PreflightSeverity.Pass : PreflightSeverity.Warning,
                products.Length > 0 ? $"Registered security products: {string.Join(", ", products)}." : "No product was reported by SecurityCenter2.",
                "Do not disable antivirus. Resolve product-health evidence with IT.");
        }
        catch (Exception error)
        {
            return Create("antivirus", "Endpoint protection", CapabilityDisposition.Unknown, PreflightSeverity.Warning, $"SecurityCenter2 query failed: {Safe(error.Message)}", "Do not disable antivirus; verify through institutional tooling.");
        }
    }

    private CapabilityCheck SignatureCheck()
    {
        if (string.IsNullOrWhiteSpace(options.ExamApplicationPath) || !File.Exists(options.ExamApplicationPath))
            return Create("app-integrity", "Exam application integrity", CapabilityDisposition.NeedsAdminProvisioning, PreflightSeverity.Blocking, "Configured WPF executable was not found.", "Publish the WPF app, record its hash and validate its signature before policy audit.", true);
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(options.ExamApplicationPath))).ToLowerInvariant();
        var signed = HasValidAuthenticodeSignature(options.ExamApplicationPath);
        return Create("app-integrity", "Exam application integrity", signed ? CapabilityDisposition.Supported : CapabilityDisposition.NeedsAdminProvisioning,
            signed ? PreflightSeverity.Pass : PreflightSeverity.ActionRequired, $"SHA-256 {hash}; Authenticode certificate present: {signed}.",
            signed ? "Retain the hash in the evidence receipt." : "Code-sign the pilot build or document the approved hash for isolated audit testing.", true,
            new EvidenceReference("sha256", "exam-app", hash));
    }

    private CapabilityCheck ExternalDeviceCheck()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT DeviceID FROM Win32_PnPEntity WHERE PNPClass='USB'");
            var count = searcher.Get().Count;
            return Create("external-devices", "USB and external devices", CapabilityDisposition.NotTested, PreflightSeverity.Warning,
                $"Windows reports {count} USB PnP entities; no device was disabled.", "Review the institution policy and test permitted peripherals; do not claim universal hardware blocking.");
        }
        catch (Exception error)
        {
            return Create("external-devices", "USB and external devices", CapabilityDisposition.Unknown, PreflightSeverity.Warning, Safe(error.Message), "Review devices manually.");
        }
    }

    private CapabilityCheck Create(string key, string title, CapabilityDisposition status, PreflightSeverity severity, string evidence, string recommendation, bool blocking = false, EvidenceReference? reference = null) =>
        new(key, title, status, severity, evidence, recommendation, clock.Now, SecurityEventSource.WindowsOs, blocking, reference);

    private string StableDeviceId()
    {
        if (!string.Equals(options.DeviceId, "unenrolled-local-device", StringComparison.OrdinalIgnoreCase))
            return options.DeviceId;
        var machineGuid = ReadRegistryString(@"SOFTWARE\Microsoft\Cryptography", "MachineGuid") ?? Environment.MachineName;
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(machineGuid));
        return $"win-{Convert.ToHexString(digest.AsSpan(0, 8)).ToLowerInvariant()}";
    }

    private static (string Caption, string Edition, string Build, string Architecture) ReadOperatingSystem()
    {
        try
        {
            using var searcher = new ManagementObjectSearcher("SELECT Caption,BuildNumber,OSArchitecture FROM Win32_OperatingSystem");
            var item = searcher.Get().Cast<ManagementObject>().First();
            var caption = item["Caption"]?.ToString() ?? RuntimeInformation.OSDescription;
            return (caption, caption, item["BuildNumber"]?.ToString() ?? Environment.OSVersion.Version.Build.ToString(), item["OSArchitecture"]?.ToString() ?? RuntimeInformation.OSArchitecture.ToString());
        }
        catch { return (RuntimeInformation.OSDescription, "Unknown", Environment.OSVersion.Version.Build.ToString(), RuntimeInformation.OSArchitecture.ToString()); }
    }

    private static bool SupportsLockdownEdition(string edition) => edition.Contains("Enterprise", StringComparison.OrdinalIgnoreCase) || edition.Contains("Education", StringComparison.OrdinalIgnoreCase) || edition.Contains("IoT", StringComparison.OrdinalIgnoreCase);
    private static bool IsSafeAccountName(string value) => value.Length is > 0 and <= 64 && value.All(character => char.IsLetterOrDigit(character) || character is '.' or '_' or '-');

    private static bool IsAdministratorMember(string domain, string name)
    {
        var escapedDomain = domain.Replace("'", "''", StringComparison.Ordinal);
        var escapedName = name.Replace("'", "''", StringComparison.Ordinal);
        using var searcher = new ManagementObjectSearcher($"ASSOCIATORS OF {{Win32_UserAccount.Domain='{escapedDomain}',Name='{escapedName}'}} WHERE AssocClass=Win32_GroupUser Role=PartComponent");
        return searcher.Get().Cast<ManagementObject>().Any(group => string.Equals(group["SID"]?.ToString(), "S-1-5-32-544", StringComparison.OrdinalIgnoreCase));
    }

    private static string QueryServiceState(string name)
    {
        try
        {
            using var searcher = new ManagementObjectSearcher($"SELECT State FROM Win32_Service WHERE Name='{name.Replace("'", "''", StringComparison.Ordinal)}'");
            return searcher.Get().Cast<ManagementObject>().FirstOrDefault()?["State"]?.ToString() ?? "Not installed";
        }
        catch { return "Unknown"; }
    }

    private static string? ReadRegistryString(string path, string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path, false);
        return key?.GetValue(name)?.ToString();
    }

    private static int? ReadRegistryInt(string path, string name)
    {
        using var key = Registry.LocalMachine.OpenSubKey(path, false);
        return key?.GetValue(name) is int value ? value : null;
    }

    private static EvidenceReference FileReference(string kind, string path)
    {
        var hash = Convert.ToHexString(SHA256.HashData(File.ReadAllBytes(path))).ToLowerInvariant();
        return new EvidenceReference(kind, RedactPath(path), hash);
    }

    private static string RedactPath(string path) => Path.Combine("%ProgramData%", "ExamShield", Path.GetFileName(path));
    private static string Safe(string value) => value.Length <= 240 ? value : value[..240];

    private static int ReadCurrentWtsProtocol()
    {
        if (!WTSQuerySessionInformation(IntPtr.Zero, -1, 16, out var buffer, out var bytes) || bytes < 2) return -1;
        try { return Marshal.ReadInt16(buffer); }
        finally { WTSFreeMemory(buffer); }
    }

    [DllImport("user32.dll")]
    private static extern int GetSystemMetrics(int index);

    [DllImport("Wtsapi32.dll", CharSet = CharSet.Unicode)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static extern bool WTSQuerySessionInformation(IntPtr server, int sessionId, int infoClass, out IntPtr buffer, out int bytesReturned);

    [DllImport("Wtsapi32.dll")]
    private static extern void WTSFreeMemory(IntPtr memory);

    [SupportedOSPlatform("windows")]
    private static bool HasValidAuthenticodeSignature(string path)
    {
        var file = new WinTrustFileInfo
        {
            StructSize = (uint)Marshal.SizeOf<WinTrustFileInfo>(),
            FilePath = path,
            FileHandle = IntPtr.Zero,
            KnownSubject = IntPtr.Zero
        };
        var filePointer = Marshal.AllocHGlobal(Marshal.SizeOf<WinTrustFileInfo>());
        try
        {
            Marshal.StructureToPtr(file, filePointer, false);
            var data = new WinTrustData
            {
                StructSize = (uint)Marshal.SizeOf<WinTrustData>(),
                UiChoice = 2, // WTD_UI_NONE
                RevocationChecks = 0,
                UnionChoice = 1, // WTD_CHOICE_FILE
                FileInfo = filePointer,
                StateAction = 0,
                ProviderFlags = 0,
                UiContext = 0
            };
            var action = new Guid("00AAC56B-CD44-11d0-8CC2-00C04FC295EE");
            return WinVerifyTrust(IntPtr.Zero, ref action, ref data) == 0;
        }
        catch { return false; }
        finally { Marshal.FreeHGlobal(filePointer); }
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustFileInfo
    {
        public uint StructSize;
        [MarshalAs(UnmanagedType.LPWStr)] public string FilePath;
        public IntPtr FileHandle;
        public IntPtr KnownSubject;
    }

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct WinTrustData
    {
        public uint StructSize;
        public IntPtr PolicyCallbackData;
        public IntPtr SipClientData;
        public uint UiChoice;
        public uint RevocationChecks;
        public uint UnionChoice;
        public IntPtr FileInfo;
        public uint StateAction;
        public IntPtr StateData;
        public IntPtr UrlReference;
        public uint ProviderFlags;
        public uint UiContext;
    }

    [DllImport("wintrust.dll", ExactSpelling = true, PreserveSig = true)]
    private static extern int WinVerifyTrust(IntPtr windowHandle, ref Guid actionId, ref WinTrustData trustData);
}
