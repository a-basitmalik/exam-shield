# Single-device pilot operator runbook

Phase 2 stops at one authorized device until every applicable security and recovery test has real Windows evidence. A Mac build, simulated harness, successful provisioning return code, or UI screenshot is not acceptance evidence.

## Gate A — before policy apply

- [ ] Institution ownership and IT change approval recorded.
- [ ] Exact device ID, Windows edition/build and architecture recorded.
- [ ] Dedicated standard exam account SID recorded.
- [ ] Independent rescue administrator login witnessed and referenced.
- [ ] VM snapshot/out-of-band backup created and referenced.
- [ ] WPF/agent/provisioning executables code-signed and hashes recorded.
- [ ] Shell Launcher and Keyboard Filter feature support confirmed.
- [ ] Existing AppLocker/App Control policy reviewed; no automated overwrite conflict.
- [ ] One display/local console/accessibility requirements confirmed.

Any unchecked item is a no-go.

## Gate B — after apply, before candidate admission

1. Sign in locally as the exact exam account.
2. Confirm WPF is the configured and active shell for that SID.
3. Confirm an administrator still receives normal Explorer.
4. Run the restriction matrix for physical keyboard, supported on-screen/touch input, layouts and approved accessibility profile.
5. Attempt Explorer, browser, Settings, terminal/PowerShell/cmd and unauthorized executable launches. Review AppLocker audit events; do not enforce yet.
6. Verify WPF copy/cut/paste, context-menu, drag/drop and print restrictions without recording answer content.
7. Test single/second display entry, hot add/remove, projector and USB display policy.
8. Confirm local console and governed remote-session behavior.
9. Collect configured/active/tested evidence with hashes/paths and freshness.

Only fresh matching evidence can display `Restricted Session Verified`.

## Gate C — crash and service recovery

1. Save non-sensitive dummy answers.
2. Close via normal X/Alt+F4 and record WPF behavior.
3. From the rescue/admin context, terminate the WPF process; observe Shell Launcher restart and timing.
4. Repeat a bounded number of times and investigate any restart loop. Do not leave the device looping.
5. Stop the Device Agent and confirm staff/student status changes to unknown/degraded.
6. Restart the service and confirm fresh status replaces the degraded state.
7. Send a duplicate command and an expired command; verify no duplicate transition and an explicit stale response.
8. Attempt pipe access from an unallowlisted SID and capture the denial without secrets.

## Gate D — independent recovery

1. Enter the rescue administrator without using the student app.
2. Run the typed rollback from the saved manifest.
3. Reboot/sign in if required by the restored settings.
4. Verify normal desktop, prior shell, normal approved launches and prior Keyboard Filter/AppLocker states.
5. Export redacted diagnostics and hash them.
6. Have a second IT operator sign the go/no-go result.

Failure of rescue login or rollback is an automatic no-go. Do not advance to checkpoint 9’s optional two-to-three-device pilot.

## Local non-destructive harness

The harness provides UI/error-flow evidence only:

```bash
dotnet run --project src/ExamShield.LocalPilot/ExamShield.LocalPilot.csproj -- all
dotnet run --project tests/ExamShield.LocalPilot.Tests/ExamShield.LocalPilot.Tests.csproj
```

It opens no inbound port and never calls Windows policy APIs. Its results are always `LocalPilot`/`Simulated`.
