# Component Library

## Blazor primitives

- `ShieldMark`: reusable vector brand treatment.
- `GlassCard`: layered surface, optional eyebrow/title/header content.
- `GlassButton`: primary, secondary, ghost and destructive states; busy and disabled behavior.
- `GlassModal`: accessible dialog structure, warning/critical/neutral emblem and explicit actions.
- `ToastHost`: polite live-region feedback with dismiss action.
- `StatusBadge`: text plus dot status treatment.
- `StatTile`: icon, stable numeric value, label and semantic tone.
- `PageHeader`: breadcrumb, heading, description and page actions.
- `MainLayout`: role shell, stable sidebar, profile/sign-out, notifications, help and simulation banner.

Complex patterns built from these primitives include the device grid, preflight review, command receipts, lifecycle stepper, neutral charts, question bank rows, six-step builder, student-style exam preview, session rows, incident queue, audit timeline and empty/error states.

## WPF equivalents

`Resources/LiquidObsidian.xaml` defines shared colors, brushes, typography, focus, glass/inset borders and button/input states. `MainWindow.xaml` composes these into nine `DataTemplate` screens. `MainViewModel` owns all navigation, answer state, save state, warnings, recovery, countdown and submission transitions. UI logic is not shared with Blazor; models and deterministic timer logic are shared through `ExamShield.Contracts`.

## Interaction rules

- Primary buttons are reserved for the next safe action.
- Impactful operations require a modal confirmation.
- Disabled role-restricted actions remain visible with explanatory text.
- Every successful save changes local state before showing feedback.
- Status is expressed by explicit text and icon in addition to tone.
- All security behavior is labeled configuration, simulation, or demo receipt.
