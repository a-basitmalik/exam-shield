# Security control matrix

| Objective | Control | Scope | What code can verify | Required pilot proof | Current status |
|---|---|---|---|---|---|
| Native WPF shell | Shell Launcher `WESL_UserSetting` | Dedicated exam-account SID | Feature, custom shell, enable state, expected path, default restart-shell action | Sign in as exam account; confirm shell; kill/crash app; exclude restart loop | Source implemented; native test pending |
| Preserve admin desktop | SID-scoped Shell Launcher + independent rescue admin | Exam SID vs rescue SID | Different SIDs, exam non-admin, rescue admin membership | Independent rescue login and normal Explorer desktop | Native test pending |
| Shortcut suppression | Keyboard Filter | All non-admin users on dedicated test device; admins excluded | Feature, breakout presence, configured predefined keys, read-back | Full physical/on-screen/touch/layout/accessibility matrix | Source implemented; native test pending |
| Application launch policy | AppLocker | Exam SID, local policy | Existing-policy collision, audit-only XML, policy read-back, AppIDSvc | Review audit events; attempt browser/terminal/Explorer/Settings; approve before any later enforcement | Audit-only source implemented; native test pending |
| Clipboard/editing | WPF preview command and paste/drag/context handlers | Exam application only | Copy/cut/paste/print/context/drop handlers | Exercise keyboard and context paths; verify no answer content in logs | Builds; Windows UI test pending |
| Display | Native display count | Device/session | Active monitor count | Add/remove monitor, projector and USB adapter | Native test pending |
| Remote session | WTS protocol | Current session | Local console vs RDP | Test local login and governed remote-client scenario | Native test pending |
| Integrity | SHA-256 + WinVerifyTrust | Published WPF executable | Hash and valid Authenticode trust result | Preserve signed binary/hash receipt through update/rollback | Native test pending |
| Recovery | Backup manifest + typed rollback + rescue admin | Device and policies | Backup-before-write, reverse rollback, read-back | Rescue login, rollback, reboot/sign-in, normal desktop and app launch | Safety tests pass; native proof pending |
| Monitoring | ACL pipe, structured events, explicit source | Local device | Version, freshness, caller/device validation, redaction | Unauthorized SID, service stop/restart, event-log export | Cross-platform tests pass; native ACL test pending |

Shell Launcher is not an application allowlist. Keyboard Filter is not universal and Safe Mode bypasses it. AppLocker remains audit-only in Phase 2 source until a separately approved pilot reviews events and recovery. Physical cameras, firmware/boot paths, unmanaged peripherals, and every possible remote/capture tool remain residual risks.
