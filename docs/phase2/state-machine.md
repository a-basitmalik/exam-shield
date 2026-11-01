# Phase 2 security state machine

`ExamSecurityStateMachine` is the only component that accepts security-session transitions. A UI label or Windows setting alone cannot set `RestrictedSessionVerified`.

## Main path

```text
Unenrolled → Inspected → ProvisioningPreviewed → Provisioned → PreflightReady
                                                              ↓
Released ← Ending ← Running ← WaitingForStart ← RestrictedSessionVerified ← Prepared
```

Additional guarded paths are `Inspected → Unsupported`, `Provisioned → NeedsRemediation`, active states → `Degraded` or `RecoveryRequired`, and eligible states → `AuthorizedRecovery`. A release from `Running` is illegal; it must pass through `Ending`, or use the explicitly authorized recovery path.

## Transition guards

Every request includes a non-empty command ID and idempotency key, expected state, requested state, actor, target device, optional session ID, UTC timestamp, and reason. A request is rejected when:

- it is older than five minutes or over one minute in the future;
- its expected state differs from current state;
- the transition pair is not allowlisted;
- the command ID or required identity fields are absent;
- a `RestrictedSessionVerified` transition lacks fresh evidence;
- evidence belongs to a different device or session; or
- one of `exam-account`, `shell-launcher`, or `recovery` is absent or not configured, active, and restriction-tested.

Processed command responses are persisted by the Device Agent. A replay returns `Duplicate` without adding a second transition event.

## Evidence semantics

The three dimensions are never collapsed:

1. `Configuration`: the intended policy exists.
2. `Activation`: Windows reports it active in the relevant scope/session.
3. `RestrictionTest`: the documented manual/automated action produced the expected observed result.

Evidence older than ten minutes cannot enter the verified state. A disconnected agent changes the operational view to unknown/degraded rather than retaining a stale “locked” label.

## Test evidence

The executable contract suite covers legal/illegal transitions, expected-state mismatch, duplicate replay, stale/future commands, device/session evidence matching, missing required controls, recovery, and distinct profiles:

```bash
dotnet run --project tests/ExamShield.WindowsPolicies.Tests/ExamShield.WindowsPolicies.Tests.csproj
```
