# ExamShield Student for Windows

WebView2 shell around `/candidate/` with the same host contract as the macOS app (local JSON journal, workstation heartbeat, logout closes the app).

Build on Windows (.NET 10 SDK): `dotnet publish -c Release -r win-x64 --self-contained` → one `ExamShieldStudent.exe`.
Optional `examshield.json` next to the exe overrides `url`, `kiosk` and `exitCode` (invigilator exit, Ctrl+Alt+Shift+E).

Before an exam the app is a normal window (minimise / close). When a test opens it locks: borderless, always on top, other screens black,
taskbar hidden, Task Manager off for the user, Win / Alt+Tab / Alt+Esc / Ctrl+Esc / Alt+F4 / F11 blocked, no closing. Submitting or logging out releases it.
Ctrl+Alt+Del cannot be intercepted by an app.
