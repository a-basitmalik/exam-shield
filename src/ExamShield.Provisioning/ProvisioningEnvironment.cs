using System.Management;
using System.Runtime.Versioning;
using System.Security.Principal;

namespace ExamShield.Provisioning;

public interface IProvisioningEnvironment
{
    bool IsWindows { get; }
    bool IsElevatedAdministrator { get; }
    Task<string?> ResolveLocalAccountSidAsync(string accountName, CancellationToken cancellationToken = default);
    Task<bool> IsAdministratorSidAsync(string sid, CancellationToken cancellationToken = default);
}

public sealed class NativeProvisioningEnvironment : IProvisioningEnvironment
{
    public bool IsWindows => OperatingSystem.IsWindows();
    public bool IsElevatedAdministrator
    {
        get
        {
            if (!OperatingSystem.IsWindows()) return false;
            using var identity = WindowsIdentity.GetCurrent();
            return new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        }
    }

    public Task<string?> ResolveLocalAccountSidAsync(string accountName, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return Task.FromResult<string?>(null);
        if (!IsSafeAccountName(accountName)) return Task.FromResult<string?>(null);
        return Task.FromResult(Resolve(accountName));
    }

    public Task<bool> IsAdministratorSidAsync(string sid, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!OperatingSystem.IsWindows()) return Task.FromResult(false);
        return Task.FromResult(IsAdministrator(sid));
    }

    [SupportedOSPlatform("windows")]
    private static string? Resolve(string accountName)
    {
        var escaped = accountName.Replace("'", "''", StringComparison.Ordinal);
        using var searcher = new ManagementObjectSearcher($"SELECT SID FROM Win32_UserAccount WHERE LocalAccount=True AND Name='{escaped}'");
        return searcher.Get().Cast<ManagementObject>().FirstOrDefault()?["SID"]?.ToString();
    }

    [SupportedOSPlatform("windows")]
    private static bool IsAdministrator(string sid)
    {
        var escaped = sid.Replace("'", "''", StringComparison.Ordinal);
        using var accountSearch = new ManagementObjectSearcher($"SELECT Domain,Name FROM Win32_UserAccount WHERE SID='{escaped}'");
        var account = accountSearch.Get().Cast<ManagementObject>().FirstOrDefault();
        if (account is null) return false;
        var domain = account["Domain"]?.ToString()?.Replace("'", "''", StringComparison.Ordinal) ?? string.Empty;
        var name = account["Name"]?.ToString()?.Replace("'", "''", StringComparison.Ordinal) ?? string.Empty;
        using var groupSearch = new ManagementObjectSearcher($"ASSOCIATORS OF {{Win32_UserAccount.Domain='{domain}',Name='{name}'}} WHERE AssocClass=Win32_GroupUser Role=PartComponent");
        return groupSearch.Get().Cast<ManagementObject>().Any(group =>
            string.Equals(group["SID"]?.ToString(), "S-1-5-32-544", StringComparison.OrdinalIgnoreCase));
    }

    private static bool IsSafeAccountName(string value) => value.Length is > 0 and <= 64
        && value.All(character => char.IsLetterOrDigit(character) || character is '.' or '_' or '-');
}
