# Phase 2 Checkpoint 1 — Windows Compatibility

Last reviewed: 2026-11-01

## Pilot target and current decision

Recommended target: an IT-owned Windows 11 Enterprise or Education x64 VM/lab workstation with a snapshot, a separately tested rescue administrator account and a dedicated non-administrator exam account.

Current development host: macOS. Native result: **NO-GO / NOT TESTED** for Windows policy activation. The host can build platform-specific source and run deterministic safety tests but cannot establish Windows security evidence.

## Feature matrix

| Capability | Supported target | Probe result required | Blocking conditions |
|---|---|---|---|
| Shell Launcher | Windows 10/11 Enterprise, Education, IoT Enterprise | SKU/build, optional feature, `WESL_UserSetting.IsEnabled`, exam-account SID shell and active-session confirmation | Unsupported SKU, missing exam SID, global/default-shell substitution, missing prior-shell backup |
| Keyboard Filter | Enterprise/LTSC, Education, IoT Enterprise/LTSC | Feature/service state, admin-account policy, configured predefined/custom rules, breakout configured, manual key tests | Unsupported SKU, recovery breakout absent, accessibility profile conflict, manual tests not performed |
| App Control for Business | Current Windows 10/11 editions with applicable licensing/features | Deployed policies, audit/enforcement option, Code Integrity audit events and required ExamShield binaries | Direct unreviewed enforcement, unknown policy state, WPF dependency audit failures |
| AppLocker | Supported Windows 10/11 builds; current Microsoft guidance says all editions on Windows 10 2004+ and Windows 11 after KB 5024351 | Effective policy, Application Identity service, audit/enforce collection modes and event evidence | Unsupported/old build, no audit observation, required binary blocked |
| Standard exam account | Supported Windows target | SID, existence, local-group memberships, no Administrators membership | Account is administrator, SID unresolved, account scope ambiguous |
| Display / remote session | Windows display APIs and WTS | Current display count, display-change handling, WTS protocol/session evidence | Strict profile with multiple displays, remote session, or unverified change handling |
| Named-pipe IPC | Windows ACL-protected named pipe | Schema/size validation, allowed SID/process identity, timeout and replay tests | Broad ACL, unauthenticated caller, general command verb, stale status |
| Recovery | Independent administrator session | Rescue sign-in witnessed, backup manifest, rollback preview and post-rollback verification | Any missing rescue path, snapshot/backup, or normal-desktop verification |

## Evidence state vocabulary

- `SUPPORTED`: the current edition/build exposes the mechanism.
- `NEEDS_ADMIN_PROVISIONING`: supported but not safely configured.
- `CONFIGURED`: a setting is present; this is not proof it is active.
- `ACTIVE`: effective state was observed in the intended account/session.
- `VERIFIED`: the named restriction was manually tested and evidence recorded.
- `UNSUPPORTED`, `FAILED`, `NOT_TESTED`, `UNKNOWN`: prevent an unqualified secure label.

## Microsoft-derived constraints retained in code

- Shell Launcher configuration is by SID, takes effect at sign-in, and can restart the shell when it exits. A restart loop is a documented risk.
- Shell Launcher is not an application allowlist and cannot be layered casually with Assigned Access kiosk configuration.
- Keyboard Filter supports a five-press breakout to the Welcome screen, can be bypassed in Safe Mode and has accessibility/input-layout implications.
- App Control policies begin in audit mode; Code Integrity and AppLocker event logs are evidence inputs before enforcement.
- RDP classification uses WTS protocol/session data. It does not claim to detect every remote-control or capture tool.

Primary sources:

- https://learn.microsoft.com/windows/configuration/shell-launcher/configure
- https://learn.microsoft.com/windows/configuration/shell-launcher/wesl-usersetting
- https://learn.microsoft.com/windows/configuration/keyboard-filter/
- https://learn.microsoft.com/windows/security/application-security/application-control/app-control-for-business/
- https://learn.microsoft.com/windows/security/application-security/application-control/app-control-for-business/deployment/audit-appcontrol-policies
- https://learn.microsoft.com/windows/security/application-security/application-control/windows-defender-application-control/applocker/requirements-to-use-applocker
- https://learn.microsoft.com/windows/win32/api/wtsapi32/ne-wtsapi32-wts_info_class
