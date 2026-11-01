namespace ExamShield.WindowsPolicies;

public sealed record WindowsPolicyOptions(
    string DeviceId,
    string ExamAccountName,
    string? ExamAccountSid,
    string ExamApplicationPath,
    string DataRoot,
    string AgentServiceName = "ExamShieldDeviceAgent",
    bool EnrollmentRequired = true)
{
    public static WindowsPolicyOptions CreateDefault()
    {
        var dataRoot = Environment.GetEnvironmentVariable("EXAMSHIELD_DATA_ROOT");
        if (string.IsNullOrWhiteSpace(dataRoot))
            dataRoot = OperatingSystem.IsWindows()
                ? Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.CommonApplicationData), "ExamShield")
                : Path.Combine(Path.GetTempPath(), "examshield-phase2");

        return new WindowsPolicyOptions(
            Environment.GetEnvironmentVariable("EXAMSHIELD_DEVICE_ID") ?? "unenrolled-local-device",
            Environment.GetEnvironmentVariable("EXAMSHIELD_EXAM_ACCOUNT") ?? "ExamShieldStudent",
            Environment.GetEnvironmentVariable("EXAMSHIELD_EXAM_ACCOUNT_SID"),
            Environment.GetEnvironmentVariable("EXAMSHIELD_STUDENT_APP") ?? string.Empty,
            dataRoot);
    }
}
