# Screenshot Evidence

Generated with `node tools/capture-screenshots.mjs` against the locally running interactive Blazor app at a 1440×1000 browser viewport.

- `generated/login.png`
- `generated/admin-dashboard.png`
- `generated/device-management.png`
- `generated/preflight-warning.png`
- `generated/examiner-builder.png`
- `generated/invigilator-monitor.png`
- `generated/style-showcase.png`

The harness signs into each mock role, uses stable sidebar navigation, selects the first 20 ready devices and runs the two-failure preflight before capturing. This proves the images are rendered application states rather than static mockups.

Student screenshots are not included because WPF cannot run on the macOS implementation host. The complete student source cross-compiles to `net10.0-windows`; runtime screenshots must be captured during the documented Windows QA pass.
