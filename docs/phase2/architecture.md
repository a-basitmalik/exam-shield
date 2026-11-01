# Phase 2 Architecture and Integration Plan

## Trust boundaries

```text
Blazor staff UI (unprivileged demo/local operator view)
                    |
                    | IPhase2PilotProvider (mock by default)
                    v
Local Pilot CLI (same authorized Windows test machine only)
                    |
                    | versioned, bounded, ACL-restricted named pipe
                    v
Device Agent Windows Service (finite allowlisted verbs)
                    |
                    | read-only capability/evidence interfaces
                    v
Windows policy state

Separate boundary:
Elevated IT Provisioning CLI -> preview/back up/apply/verify/rollback
```

The student WPF client uses the same constrained local client interface. The service never displays UI from Session 0. The provisioning tool is the only component permitted to request privileged policy changes and it is not callable through the public agent protocol.

## New projects

1. `ExamShield.WindowsPolicies` — state machine, profile catalog, mock/native read-only probes, verifiers, redaction and scoped Windows policy adapters.
2. `ExamShield.DeviceAgent` — Worker/Windows Service, bounded JSON-over-named-pipe protocol, request validation, idempotency, caller authorization, structured local audit queue and health.
3. `ExamShield.Provisioning` — administrator CLI with `inspect`, `preview`, `apply-to-test-account`, `verify`, `rollback` and `export-diagnostics`; no implicit apply or reboot.
4. `ExamShield.LocalPilot` — deterministic same-machine harness for one enrolled pilot device; simulation is default and native IPC must be explicitly enabled.
5. Dedicated executable test projects for contracts/policies, agent dispatch/validation and pilot failure scenarios.

## Security invariants

- A configured policy is not evidence that it is active or restriction-tested.
- `RestrictedSessionVerified` requires fresh evidence for the intended account/session and profile.
- Unknown, stale, disconnected, unsupported and partially applied states cannot produce a secure label.
- Commands include schema version, unique ID, expected state, device/session/profile, timestamp and reason.
- Unknown verbs, invalid callers, duplicate commands, expired commands and expected-state mismatches are rejected and logged.
- Named-pipe messages have explicit byte limits and timeouts.
- Logs exclude credentials, student answers, typed content and keystroke streams.
- Apply requires authorization record, rescue administrator verification, backup manifest and rollback readiness.
- Application control begins in audit mode. Enforcement is outside automatic flows and requires separate sign-off.

## Windows mechanism choices

- Shell Launcher is scoped by exam-account SID through `WESL_UserSetting`; changes require a later sign-in and do not provide an application allowlist.
- Keyboard Filter is supported only on documented Enterprise/Education/IoT editions. Its breakout and accessibility consequences must be retained and tested.
- App Control/AppLocker state is inspected first; policy generation remains audit-first.
- RDP evidence uses WTS session APIs and is a compatibility input, not a claim to detect every remote-control product.
- Display count/change checks are blocking under strict profiles until manually verified.

Primary implementation references:

- https://learn.microsoft.com/windows/configuration/shell-launcher/configure
- https://learn.microsoft.com/windows/configuration/shell-launcher/wesl-usersetting
- https://learn.microsoft.com/windows/configuration/keyboard-filter/
- https://learn.microsoft.com/windows/security/application-security/application-control/app-control-for-business/
- https://learn.microsoft.com/windows/security/application-security/application-control/app-control-for-business/deployment/audit-appcontrol-policies
- https://learn.microsoft.com/dotnet/core/extensions/windows-service
- https://learn.microsoft.com/dotnet/api/system.io.pipes.namedpipeserverstreamacl

## Checkpoint sequence and gates

- Checkpoint 0: repository audit and baseline — passed.
- Checkpoints 1–5: documentation, contracts, agent, read-only probes, UI and preview-first provisioning — can be implemented and cross-compiled on macOS; Windows execution evidence remains pending.
- Checkpoints 6–7: genuine single-device lockdown, crash/restart, rescue and rollback — blocked until an authorized Windows Enterprise/Education VM or lab PC, independent admin login and snapshot exist.
- Checkpoint 8: safe role UI flows can be verified with mock evidence; native labels remain unavailable until Checkpoints 6–7 pass.
- Checkpoint 9: prohibited until written approval follows one-device success.
- Checkpoint 10: Phase 2 cannot be declared complete until applicable P0/P1 native tests and recovery evidence pass on Windows.
