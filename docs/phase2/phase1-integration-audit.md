# Phase 2 Checkpoint 0 — Phase 1 Integration Audit

Audit date: 2026-11-01 (Asia/Karachi)

## Repository inventory

The repository contains the complete Phase 1 C# solution and no alternate frontend framework:

| Project | Target | Existing responsibility | Phase 2 disposition |
|---|---|---|---|
| `ExamShield.Contracts` | `net10.0` | Immutable domain records, service interfaces, design tokens and deterministic countdown | Extend with security states, capability evidence and constrained command contracts. |
| `ExamShield.DemoData` | `net10.0` | Deterministic in-memory users, halls, 40 devices, exams, attempts, incidents and reports | Preserve all fixtures; add an explicitly labeled Phase 2 mock pilot provider. |
| `ExamShield.Web` | `net10.0` | Interactive-server Blazor staff app for Super Admin, Examiner and Invigilator | Preserve all 29 staff routes and shared Liquid Obsidian components; add evidence-backed pilot views only. |
| `ExamShield.Student.Wpf` | `net10.0-windows` | Nine-state Phase 1 student flow with local demo timer, recovery and receipt | Preserve every state; add a provider-driven readiness/secure-session bridge and in-app clipboard controls. |
| `ExamShield.Tests` | `net10.0` | Dependency-free Phase 1 contract, state and route test runner | Preserve and run as a regression gate. |

Shared UI assets present: `GlassCard`, `GlassButton`, `GlassModal`, `ToastHost`, `StatusBadge`, `StatTile`, `AppIcon`, `PageHeader`, sidebars, tables, device tiles and the exact blue-black/cream Liquid Obsidian CSS system.

The source ZIP contains the exact Phase 2 reference image. The workspace had only an explanatory reference README, so the image must be copied into `assets/reference/` without altering it.

## Baseline evidence

Baseline build command:

```text
dotnet msbuild ExamShield.slnx /t:Build /p:Restore=false /p:UseSharedCompilation=false /p:BuildInParallel=false /m:1 /nodeReuse:false
```

Observed result on the macOS development host:

- Contracts, DemoData, Blazor Web, WPF Windows target and Phase 1 tests compiled successfully.
- Phase 1 executable tests: **10 passed, 0 failed**.
- Existing browser regression: 29 staff routes and 84 repeated role transitions previously passed with no browser exceptions.
- WPF was cross-compiled only; it cannot be executed or visually validated on this host.

## Existing integration seams

- `IDeviceService` already owns Phase 1 device inventory, preflight and simulated command receipts.
- The new Phase 2 contracts will be additive rather than changing the meaning of Phase 1's simulated service.
- `IClock` already provides deterministic time and will be reused by security state and replay/expiry checks.
- Web services are circuit-scoped. A real pilot provider will be selected only by explicit configuration and will never silently replace demo data.
- The WPF app already separates view models from UI and can consume an injected secure-session bridge.
- `Routes.razor` is keyed by URI, preserving correct transitions when several URLs share one component type.

## Safety and scope findings

- No Windows-native agent, policy probe, provisioning tool, local pilot harness or Phase 2 security state machine exists yet.
- No authorized Windows test device or recovery snapshot is available from this macOS environment.
- Therefore Windows enforcement, recovery and accessibility checks remain `PENDING ON AUTHORIZED WINDOWS MACHINE`; none may be marked passed from cross-compilation or mocks.
- Phase 3 Python, databases, deployment, production authentication and bulk device orchestration are excluded.
- Browser roles do not confer Windows administrative permission. All invasive configuration belongs to a separate, elevated, preview-first tool.

## Dependency plan

The implementation will use .NET 10 and Microsoft-supported APIs:

- `Microsoft.Extensions.Hosting.WindowsServices` for Windows Service hosting.
- `System.IO.Pipes.AccessControl` for an ACL-restricted named pipe.
- `System.Management` for read-only WMI capability inspection and tightly scoped Shell Launcher / Keyboard Filter provisioning adapters.
- Built-in registry, event log, cryptography, identity, display and WTS P/Invoke APIs for evidence collection.
- No arbitrary command RPC, general-purpose shell, inbound TCP listener, Python service, database package or secret store.

All packages must be official Microsoft packages, pinned in project files and restored through the repository NuGet configuration.

## Checkpoint 0 result

`PASS` for repository audit, visual asset discovery, baseline build and Phase 1 regression. Native Windows pilot evidence is not part of this checkpoint and remains pending.
