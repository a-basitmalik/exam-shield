# Architecture

## Dependency direction

```text
ExamShield.Contracts
        ↑
ExamShield.DemoData
      ↗   ↖
Web staff  WPF student
      ↖   ↗
   executable tests
```

`ExamShield.Contracts` owns business shapes and interfaces. `ExamShield.DemoData` owns deterministic state, never UI. The Blazor and WPF projects own their own component technologies and share no view markup. Tests execute against contracts, demo services and the compiled web assembly.

## State lifetime

Blazor registers `DemoStore` as scoped, making its changes circuit-local for practical demo isolation. A refresh or new circuit starts from the deterministic seed. WPF owns a separate `MainViewModel`, local question collection and deterministic countdown. There is intentionally no hidden bridge between processes.

## Role routing

The login page chooses a mock role, `DemoStore.CurrentUser` records the local identity, and `MainLayout` blocks role-prefixed routes that do not match. This is UI behavior only. Production must replace it with server-issued identity and policy-based authorization.

## Presentation

The web app uses global interactive-server rendering so every screen can update state without per-page render annotations. CSS variables and shared components provide material consistency. WPF uses one ResourceDictionary and MVVM commands with `DataTemplate` state views.

## Error and simulation boundaries

Input validation occurs before demo-store mutation. Confirmation precedes impactful state transitions. Audit events are appended after mutation. Device, timing, delivery and submission copy includes “demo”, “mock”, “simulated”, “configuration only” or equivalent context.
