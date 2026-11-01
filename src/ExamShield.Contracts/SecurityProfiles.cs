namespace ExamShield.Contracts;

public static class SecurityProfiles
{
    public static SecurityProfileDefinition Get(SecurityProfileKind profile) => profile switch
    {
        SecurityProfileKind.BaselineLab => BaselineLab,
        SecurityProfileKind.StrictLabPilot => StrictLabPilot,
        SecurityProfileKind.AccessibleAccommodation => AccessibleAccommodation,
        _ => throw new ArgumentOutOfRangeException(nameof(profile))
    };

    public static IReadOnlyList<SecurityProfileDefinition> All => [BaselineLab, StrictLabPilot, AccessibleAccommodation];

    public static SecurityProfileDefinition BaselineLab { get; } = new(
        SecurityProfileKind.BaselineLab,
        "Baseline Lab",
        "A managed standard exam account with a scoped WPF shell, app-level editing controls, protected logs and independent recovery.",
        ["windows-supported", "device-enrolled", "exam-account-standard", "rescue-login", "rollback-bundle"],
        ["exam-account", "shell-launcher", "app-clipboard", "event-logging", "recovery"],
        ["exam account shell launch", "administrator desktop", "copy/cut/paste inside WPF", "app crash and shell restart", "full rollback"],
        ["Does not itself prevent every app launch, OS capture path, physical device or external camera."]);

    public static SecurityProfileDefinition StrictLabPilot { get; } = new(
        SecurityProfileKind.StrictLabPilot,
        "Strict Lab Pilot",
        "Baseline controls plus supported keyboard restrictions, an audit-reviewed application allowlist, approved display/network policy and manual verification.",
        ["windows-enterprise-education", "device-enrolled", "exam-account-standard", "shell-launcher", "keyboard-filter", "application-policy-audit", "single-display", "local-console", "rescue-login", "rollback-bundle"],
        ["exam-account", "shell-launcher", "keyboard-filter", "application-control", "app-clipboard", "display-policy", "remote-session", "event-logging", "recovery"],
        ["all shortcut matrix items", "unauthorized application launches", "display add/remove", "RDP status", "crash/restart", "independent rescue", "rollback and normal desktop"],
        ["Safe Mode bypasses Keyboard Filter; external capture, firmware and physical paths remain operational risks."]);

    public static SecurityProfileDefinition AccessibleAccommodation { get; } = new(
        SecurityProfileKind.AccessibleAccommodation,
        "Accessible Accommodation",
        "A supervised profile preserving approved assistive tools and input paths with explicit exceptions and evidence.",
        ["windows-supported", "device-enrolled", "exam-account-standard", "approved-assistive-tools", "supervisor-approval", "rescue-login", "rollback-bundle"],
        ["exam-account", "shell-launcher", "approved-assistive-allowlist", "app-clipboard", "event-logging", "recovery"],
        ["keyboard-only navigation", "screen reader", "magnification", "approved input device", "administrator desktop", "full rollback"],
        ["Control differences must be approved per candidate and must not be treated as an accidental weakening."]);
}
