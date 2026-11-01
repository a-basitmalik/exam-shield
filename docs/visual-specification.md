# Visual Fidelity Specification

## Composition and material

ExamShield uses a nearly black graphite canvas with restrained spatial light rather than a saturated color wash. The reference’s underwater/metallic depth is represented by dim radial blooms, two or three abstract orb/ribbon cues, corner vignettes, and fine low-opacity grain. Background decoration never competes with exam text.

Glass surfaces have four visible layers: a translucent charcoal body, a top-left pearl catchlight, a thin silver rim, and a broad dark outside shadow. Nested controls are recessed into the card. Large cards use 18–24 px corners; controls use 10–14 px corners. Blur is limited to navigation and overlays rather than every table row or device tile.

## Color

- Canvas: `#0B0D10`, with `#07090B` in deep corners.
- Surface: `#171A1E`.
- Glass: `#30343A`, normally with alpha rather than as a flat fill.
- Primary/heading/data: warm ivory `#F0EFEC` and softer `#E5E4E1`.
- Description/helper text: silver gray `#A6A8AA`; disabled text around `#72767B`.
- Attention: muted bronze/amber `#B98756` with translucent fill.
- Critical: restrained crimson `#A94F50` with translucent fill.
- Ready/normal: pewter and silver; never bright green.

## Navigation and density

The web sidebar is fixed and stable. Its selected row is a softly lit recessed metallic capsule with no electric color strip. At tablet width it becomes a fixed bottom icon rail rather than sliding content across the screen. Content changes use a short opacity/4 px entrance. Staff views remain dense enough for 40-device and session monitoring, while labels remain at least 11–14 px.

The WPF student app uses a full-window three-column exam layout: ordered question palette, focused question content, and timer/status rail. The timer uses tabular/monospace numerals and does not resize every second.

## Buttons and controls

Buttons use a rounded glass/chrome face, top specular line, bottom shade and small outer shadow. Hover lifts by 1 px; press moves down by 1 px and replaces the outer shadow with an inset feel. The primary action is ivory/pewter rather than blue. Inputs are inset graphite with a visible silver focus ring.

## Warnings and success

Warnings appear as centered recessed glass dialogs with a circular muted-crimson or amber emblem. Copy identifies the simulated source. Success uses one large silver check with structured receipt details and no confetti or repeated glow.

## Motion and accessibility

- Page/content: 190 ms fade with 4 px vertical offset.
- Modal: 200 ms fade and `0.98 → 1` scale.
- Button: 130–150 ms lift/recess transition.
- Toast: 210 ms fade/7 px rise.
- `prefers-reduced-motion` reduces all nonessential web animation to effectively zero.
- WPF relies on stable state changes and avoids perpetual animation.
- Focus is a high-contrast ivory ring; status always includes text/icon, never hue alone.
- Layouts support browser zoom and Windows scaling. Web reflows at 1180, 860, and 560 px.
