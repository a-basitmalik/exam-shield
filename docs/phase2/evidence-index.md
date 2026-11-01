# Phase 2 evidence index

## Evidence produced in this workspace

| Evidence | Location | Result |
|---|---|---|
| Phase 1 integration audit | `docs/phase2/phase1-integration-audit.md` | Baseline 10/10 tests before Phase 2 changes |
| Exact supplied reference | `assets/reference/ExamShield_Visual_Reference.png` | SHA-256 `a3fe49de1f6582b011b13cfdfea98420295b0e256823e1753ccb7f0988f334d3` |
| State/evidence contract tests | `tests/ExamShield.WindowsPolicies.Tests` | 9 pass on macOS after required-control test added |
| Device Agent boundary tests | `tests/ExamShield.DeviceAgent.Tests` | 10 pass; bounded local client/service pipe round trip included |
| Provisioning safety tests | `tests/ExamShield.Provisioning.Tests` | 6 pass on macOS |
| Local failure/recovery tests | `tests/ExamShield.LocalPilot.Tests` | 10 pass on macOS |
| Full solution build | `ExamShield.slnx` | All 13 projects build; native execution not implied |
| Non-Windows inspector proof | Provisioning `inspect` output | Explicit `Unsupported`, blocking, not ready |
| Browser route/visual QA | Admin, Examiner and Invigilator Phase 2 routes in Safari | Styled assets loaded; Dashboard → Devices → Dashboard → Pilot Readiness switched successfully; no server exception |

Build/test console output is ephemeral in this environment; rerun commands in `phase2-acceptance.md` to reproduce it. The local suite totals 45 passing checks. No native Windows screenshots, event logs, WMI exports, login videos, shortcut results, or rollback sign-off exist yet.

## Native evidence destinations

On the authorized test device:

- agent state: `%ProgramData%\ExamShield\agent\state-v1.json`;
- redacted agent events: `%ProgramData%\ExamShield\agent\events-v1.jsonl`;
- provisioning audit: `%ProgramData%\ExamShield\provisioning\audit-v1.jsonl`;
- immutable backup manifests: `%ProgramData%\ExamShield\backups\backup-*.json`;
- latest backup pointer: `%ProgramData%\ExamShield\backups\latest.json`;
- manual observed evidence: `%ProgramData%\ExamShield\evidence\manual-tests.json`;
- diagnostics exports: operator-selected folder or `%ProgramData%\ExamShield\diagnostics`;
- Windows event evidence: Shell/Keyboard provider read-back plus AppLocker and Code Integrity logs exported by IT.

Evidence references must be non-secret, hashed where applicable, source-labeled (`simulated`, `device`, `Windows OS`, `provisioning`, `student app`, `local pilot`), and must not contain answers, credentials, all typed text, or keyboard streams.
