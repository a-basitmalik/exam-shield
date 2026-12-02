# ExamShield — Phase 1 UI + Phase 2 Windows Lockdown Pilot

ExamShield contains the complete Phase 1 C# frontend and the Phase 2 local Windows lockdown-pilot implementation. It preserves the role-aware Blazor portals and WPF student app, and adds a Windows Device Agent, read-only capability inspection, independently classified lockdown evidence, preview-first provisioning/rollback tooling, and an isolated deterministic pilot harness.

The implementation follows the supplied visual reference and the user’s restrained palette:

| Token | Value |
|---|---|
| Background | `#0B0D10` |
| Surface | `#171A1E` |
| Glass | `#30343A` |
| Muted text | `#A6A8AA` |
| Primary text | `#F0EFEC` |

The browser defaults to an explicitly labeled simulation provider. Real policy inspection and provisioning are local Windows-only paths and must run only on an institution-owned, explicitly authorized test device. The examination itself (tests, candidate answers, timing, submission and marking) now has a real backend with a database and server-authoritative timing; see the candidate section below. Device lockdown is still a local pilot with no remote-control service, and staff sign-in remains the demo login.

**Acceptance status:** Phase 2 is not complete and is a no-go for candidate use until the native Windows security and independent recovery rows in [phase2-test-matrix.csv](docs/phase2/phase2-test-matrix.csv) pass. See [phase2-acceptance.md](docs/phase2/phase2-acceptance.md).

## Prerequisites

- .NET 10 SDK
- Any modern browser for the staff app
- Windows 10/11 for running the WPF student app
- A supported Enterprise/Education Windows test device for Shell Launcher and Keyboard Filter pilot work
- A separately verified rescue administrator and VM snapshot/out-of-band backup before any policy apply
- macOS or Linux can compile the web app and can cross-compile WPF with `EnableWindowsTargeting`, but cannot run or visually validate WPF

## Candidate exam client (browser) and examination backend

Candidates sit their tests in Chrome at **`/candidate/`**. The test player works the way students know from common online exam systems:

- a header with the candidate number, the connection and save status, the timer (click it to hide or show), messages from the invigilator, and an options menu with text size, contrast and the table of contents;
- a numbered navigation bar along the bottom with an introduction page, the questions and the submission page. Answered questions are underlined, the current one is highlighted, and flagged ones carry a flag;
- question types: single choice, multiple choice, true/false, numeric, short answer and essay. The essay editor has formatting, lists, special characters, undo/redo, a word count, full screen and 15-minute backup snapshots;
- the submission page shows "All questions / Not attempted / Flagged" with **Submit and return to Dashboard**. Candidates can keep working after submitting until the test closes;
- answers autosave. If the connection drops, they are kept on the device and sent when it returns. When time runs out, the server submits the test automatically;
- browser exam security: full screen is required, leaving it or switching away is recorded, pasting from outside the test is blocked, and restricted shortcuts are blocked. All of these events reach the invigilator.

The backend is part of `ExamShield.Web`: an SQLite database (`src/ExamShield.Web/App_Data/examshield.db`, created and seeded on first run), the JSON API under `/api/candidate`, and a background service that submits attempts when the time is up. The staff pages now use it:

- `/invigilator` is the live monitor. It shows real candidates, progress and events, and lets staff message one candidate or everyone, give extra time, submit or reopen a test, and open or close the test now;
- `/examiner/results` covers marking and results. Objective questions are marked automatically. Staff mark essays and unkeyed short answers, release results, and export CSV;
- the question bank, the question editor (with the new Numeric type and answer keys), the exam builder (questions, roster, rules and test code are saved) and the incident center all run on the database.

Candidate demo logins: candidate numbers **001–040**, PIN **1234**. Candidate 024 is Ali Khan. The *Data Structures — Midterm* opens immediately on first run. The *Algorithms — Quiz 4* opens 20 minutes later and needs the test code **ALG4**. Delete `App_Data/examshield.db` to start again from fresh data.

```bash
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/ExamShield.Web/ExamShield.Web.csproj
# then open http://localhost:<port>/candidate/ in Chrome
dotnet run --project tests/ExamShield.Backend.Tests/ExamShield.Backend.Tests.csproj
```

## Run the staff app

```bash
dotnet restore src/ExamShield.Web/ExamShield.Web.csproj
dotnet run --project src/ExamShield.Web/ExamShield.Web.csproj
```

Open the local URL printed by ASP.NET Core. The public style review surface is at `/style-showcase`.

Phase 2 views:

- `/admin/pilot` — capability and configured/active/tested evidence;
- `/examiner/security-profile` — read-only profile availability;
- `/invigilator/pilot-health` — permission-limited health and assistance.

When running directly from the build tree, use the Development environment so Blazor development assets are served:

```bash
ASPNETCORE_ENVIRONMENT=Development dotnet run --project src/ExamShield.Web/ExamShield.Web.csproj
```

Demo password for every staff role: `demo123`.

| Role | Email |
|---|---|
| Super Admin | `admin@examshield.demo` |
| Examiner | `examiner@examshield.demo` |
| Invigilator | `invigilator@examshield.demo` |

Role selection occurs on the login screen. Route gating is a Phase 1 UI boundary, not production authorization.

## Run the Windows student app

On Windows:

```powershell
dotnet restore src/ExamShield.Student.Wpf/ExamShield.Student.Wpf.csproj
dotnet run --project src/ExamShield.Student.Wpf/ExamShield.Student.Wpf.csproj
```

Student demo credentials:

- Candidate ID: `024`
- PIN: `1234`

The waiting room includes a normal demonstration and a deterministic 60-second timer-expiry scene.

## Build and test

```bash
dotnet build ExamShield.slnx
dotnet run --project tests/ExamShield.Tests/ExamShield.Tests.csproj
dotnet run --project tests/ExamShield.WindowsPolicies.Tests/ExamShield.WindowsPolicies.Tests.csproj
dotnet run --project tests/ExamShield.DeviceAgent.Tests/ExamShield.DeviceAgent.Tests.csproj
dotnet run --project tests/ExamShield.Provisioning.Tests/ExamShield.Provisioning.Tests.csproj
dotnet run --project tests/ExamShield.LocalPilot.Tests/ExamShield.LocalPilot.Tests.csproj
```

The executable test suites have no third-party test dependency. The current local evidence is 45 passing checks and a zero-warning build. This proves contracts and local behavior only; it does not substitute for native Windows acceptance.

## Architecture

```text
ExamShield.Contracts       shared DTOs, enums, service interfaces, design tokens, timer logic
ExamShield.DemoData        deterministic fixtures and asynchronous in-memory mock services
ExamShield.Web             interactive-server Blazor staff app and Liquid Obsidian CSS system
ExamShield.Student.Wpf     Windows MVVM student client and ResourceDictionary theme
ExamShield.WindowsPolicies native read-only probes and lockdown evidence verifier
ExamShield.DeviceAgent     ACL-protected, local-only typed command service
ExamShield.Provisioning    elevated preview/apply/verify/rollback/diagnostics CLI
ExamShield.LocalPilot      non-enforcing deterministic failure harness
tests/*                    regression, boundary, safety and recovery checks
```

The shared interfaces keep transport separate from policy/evidence logic. A future FastAPI adapter can implement the same boundaries without replacing page models or visual components, but that work is intentionally excluded from Phase 2. See [future-fastapi-agent-integration.md](docs/phase2/future-fastapi-agent-integration.md).

## Authorized Windows pilot

Start with the [operator runbook](docs/phase2/pilot-operator-runbook.md) and [provisioning/rollback guide](docs/phase2/provision-and-rollback.md). Installation scripts live under `scripts/windows/`. The provisioning CLI is preview-first, refuses unsupported/non-elevated applies, requires explicit device/rescue evidence and confirmation, captures all backups before mutation, and attempts reverse-order rollback on a partial failure.

Do not place server/API keys in the repository. Phase 2 does not consume one.

## Key demo paths

1. Admin: sign in → Devices → Select first 20 ready → Run mock preflight → Exclude two failed → Confirm preparation → Release selected.
2. Examiner: sign in → Question Editor → save an item → Exam Builder → complete six steps → publish → confirm it appears under Scheduling.
3. Invigilator: sign in → Incident Center → select incident → add note → escalate or resolve → review Session Report.
4. Student: readiness → sign in → instructions → waiting → active exam → warning → recovery → review → confirm submit → DEMO receipt.

See [screens-and-routes.md](docs/screens-and-routes.md), [mock-scenarios.md](docs/mock-scenarios.md), and [phase1-acceptance-report.md](docs/phase1-acceptance-report.md) for the full inventory and verification record.

## Current phase boundaries

Not implemented by design:

- accepted production lockdown or candidate deployment (native pilot tests are still pending);
- backend authentication, access tokens, signed device registration, or production authorization;
- PostgreSQL or any production database;
- server-mediated cross-device commands, acknowledgements or remote browser-to-agent control;
- authoritative server time, answer upload, durable submission receipts, or result delivery;
- SSH, cloud infrastructure, domain configuration, or deployment.

The future integration proposal is documented in [future-fastapi-contracts.md](docs/future-fastapi-contracts.md).
