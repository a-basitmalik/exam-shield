# Phase 2 Threat Model

## Assets

- Availability and integrity of the authorized Windows test device.
- A recoverable administrator desktop and prior policy state.
- ExamShield agent identity, command state and evidence logs.
- Locally saved Phase 1 demo answers, which must never enter security logs.
- Integrity of the WPF binary, policy profile and provisioning backup.

## Actors and privilege boundaries

- **IT operator:** local administrator who authorizes, previews, provisions, verifies and rolls back.
- **Exam account:** standard Windows user running the WPF shell; never an administrator.
- **Device Agent:** Windows service accepting only versioned, allowlisted local verbs through a restricted named pipe.
- **Staff web UI:** an informational Phase 2 view. A Super Admin web role is not Windows administrator authority.
- **Local Pilot harness:** same-machine test coordinator, simulation by default; not a production remote-control server.
- **Student/candidate:** trusted to use the exam workflow but not trusted to respect application-switching intent.

## Threats and controls

| Threat | Control | Residual risk / evidence |
|---|---|---|
| Arbitrary OS command through agent | Finite verb enum, strict request schema, no shell/registry/process RPC, unknown verb rejection | Protocol tests and audit event required |
| Unauthorized local caller | Explicit pipe DACL and runtime caller identity/session checks | Exact institutional SID configuration must be tested on Windows |
| Replay, duplicate or stale request | Command ID ledger, timestamp window, expected-state guard and idempotent response | Process restart persistence is bounded by append-only event ledger |
| Browser role escalates Windows privilege | No provisioning endpoint in Blazor; separate elevated CLI | Operator still must protect the Windows admin session |
| Global/default shell replacement | Account-SID-specific Shell Launcher adapter and preview | WMI behavior and actual admin desktop must be verified |
| Lockout / partial apply | Backup manifest, rescue login gate, ordered apply, stop-on-failure and independent rollback | Automatic no-go until rollback login is witnessed |
| False secure status | Configured/active/tested evidence are separate; stale evidence expires | Native tests and timestamps required |
| WPF crash loop | Shell exit action preview, bounded restart guidance and rescue breakout | Crash/restart must be tested on target image |
| App control blocks ExamShield/Windows | Audit-only first, event-log review, explicit enforcement sign-off | Updates can invalidate allow rules; retest required |
| Sensitive logging | Structured redaction and allowlisted fields; no answers, credentials or keystrokes | Export inspection test required |
| Accessibility exclusion | Accommodation profile, assistive-tool inventory and supervised exceptions | Windows Narrator/magnifier/input tests pending |
| External camera, boot media, firmware, hardware capture | Documented physical/operational controls only | Not preventable by this application |

## Abuse-prevention rules

- No network discovery, mass deployment or inbound TCP listener.
- No hidden installation, UAC bypass, antivirus disablement, credential collection or surveillance.
- No policy apply without device ownership/authorization, rescue login, backup and typed confirmation.
- No automatic restart or sign-out.
- No claim that full-screen UI equals lockdown.

## Checkpoint 1 decision

Architecture feasibility: **conditional GO** for source implementation and one authorized Windows 11 Enterprise/Education pilot.

Native deployment: **NO-GO** until P2-001 through P2-003 have real evidence on the selected device. Optional 2–3 device testing remains prohibited until single-device recovery succeeds.
