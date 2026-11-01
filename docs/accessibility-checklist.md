# Accessibility Checklist

## Implemented

- Semantic web headings, buttons, tables, progress elements, form labels, dialog roles and live-region toasts.
- Visible high-contrast ivory focus treatment on web controls.
- WPF keyboard focus uses a two-pixel ivory control rim.
- Logical sidebar, header, content and action order.
- Enter/Space behavior comes from native buttons and links.
- Critical actions use text confirmation dialogs and cannot be triggered from a decorative element.
- Status badges always contain a text label and icon/dot; color is not the sole signal.
- Primary text is warm off-white, not low-contrast gray.
- Browser layouts reflow at 1180, 860 and 560 px.
- WPF uses layout panels, minimum window size and wrapping text for 100–200% scale scenarios.
- Web `prefers-reduced-motion` removes nonessential transition and animation duration.
- WPF uses discrete state changes and does not run decorative animation.
- Timers use stable tabular/monospace numerals.
- Device and candidate filters have accessible labels or explicit `aria-label`.
- Modal headings, copy and actions are visible; backdrop closing is disabled for consequential confirmation.
- Empty, validation, forbidden, not-found, error and offline states have descriptive recovery copy.
- Help surfaces document keyboard use and simulation boundaries.

## Manual review still required on Windows

- Narrator announcement quality for every WPF state and modal.
- High Contrast theme appearance.
- 125%, 150% and 200% DPI on physical Windows displays.
- Keyboard-only focus restoration after WPF overlays close.
- Exact clipping behavior at 1366×768 under Windows font metrics.

These checks cannot be honestly completed on the macOS implementation host even though the WPF project cross-compiles successfully.
