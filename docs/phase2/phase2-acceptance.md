# Phase 2 acceptance status

## Current decision: NO-GO / NOT COMPLETE

The Phase 2 source, local safety harness, browser integration and operator documentation are implemented. Phase 2 is **not accepted as complete** because the native Windows security and independent recovery tests have not run on an explicitly authorized Windows Enterprise/Education pilot device.

The project must not display `Restricted Session Verified` from simulation data, configured policy alone, an apply return code, or a browser screenshot. A candidate must not be admitted until fresh evidence belongs to the exact device, account, session and security profile.

## Local evidence completed on 2026-11-01

- `dotnet build ExamShield.slnx --no-restore`: 13 projects, 0 warnings, 0 errors.
- Phase 1 regression/routes/components: 10 passed.
- Phase 2 contracts/state/evidence: 9 passed.
- Device Agent protocol, validation, persistence, redaction and real local pipe round trip: 10 passed.
- Provisioning preview/confirmation/backup/rollback/redaction safety: 6 passed.
- Deterministic local failure and recovery harness: 10 passed.
- Total automated checks: **45 passed, 0 failed**.
- Safari live QA: Admin Dashboard, Devices and Pilot Readiness switched on every click; Examiner Security Profile and Invigilator Pilot Health rendered correctly; server log contained no application exception after the versioned-asset fix.

## Reproduce local checks

```bash
dotnet build ExamShield.slnx
dotnet run --project tests/ExamShield.Tests/ExamShield.Tests.csproj
dotnet run --project tests/ExamShield.WindowsPolicies.Tests/ExamShield.WindowsPolicies.Tests.csproj
dotnet run --project tests/ExamShield.DeviceAgent.Tests/ExamShield.DeviceAgent.Tests.csproj
dotnet run --project tests/ExamShield.Provisioning.Tests/ExamShield.Provisioning.Tests.csproj
dotnet run --project tests/ExamShield.LocalPilot.Tests/ExamShield.LocalPilot.Tests.csproj
```

Run the browser app in Development while testing from the build tree:

```bash
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/ExamShield.Web/ExamShield.Web.csproj
```

## Acceptance still required on Windows

All P0/P1 native rows marked `NOT TESTED` in `phase2-test-matrix.csv` require real evidence. At minimum:

1. record ownership/change authorization, exact device identity, rescue-login witness and snapshot/backup reference;
2. inspect a supported Enterprise/Education build and verify the exam account is standard and scoped;
3. preview, explicitly confirm and apply only to the dedicated test account;
4. sign in as that account and separately verify configured, active and restriction-tested evidence;
5. test physical/virtual keyboards, layouts, accessibility, display changes, local/remote sessions and unauthorized application launches;
6. test app close/crash/restart, service loss/restart, stale/duplicate commands and unallowlisted pipe callers;
7. perform rollback without the student app, then verify the rescue administrator's normal desktop and prior policies;
8. export redacted evidence and obtain an independent IT go/no-go sign-off.

Follow `pilot-operator-runbook.md` and `provision-and-rollback.md`. Any failed rescue-login or rollback test is an automatic no-go.

## Explicit exclusions

Phase 3 was not started. There is no Python backend, production database, remote command service, server deployment, production identity system or authoritative server deadline. No server credential is required or consumed by this phase.
