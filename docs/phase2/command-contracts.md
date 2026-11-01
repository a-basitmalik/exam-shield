# Device Agent command contract

The agent exposes one local named pipe, `ExamShield.DeviceAgent.v1`. It does not listen on a TCP/UDP port. Frames are a four-byte little-endian length followed by strict UTF-8 JSON, capped at 64 KiB. Unknown JSON members, integer enum values, unknown enum names, mismatched schema versions, stale timestamps, wrong device IDs, and unauthorized callers are rejected.

## Caller authorization

On Windows the pipe DACL allows Local System, local Administrators, and SIDs explicitly installed through `EXAMSHIELD_AGENT_CLIENT_SIDS`. The server also impersonates the connected client and checks its SID/admin membership before deserializing or dispatching a command. The WPF client is non-privileged.

## Allowlisted verbs

| Verb | Effect |
|---|---|
| `GetCapabilities` | Read-only native capability report. |
| `GetHealth` | Service version, IPC and current state. |
| `RunPreflight` | Read-only checks plus guarded agent-state update; no OS policy write. |
| `GetStatus` | Current typed state. |
| `RequestPrepare` | Guarded session preparation; fails closed unless verifier returns fresh matching evidence. |
| `GetPolicyEvidence` | Read-only configured/active/tested evidence. |
| `ReportExamAppStarted` | Guarded WPF lifecycle report. |
| `ReportExamAppStopped` | Guarded WPF lifecycle report. |
| `RequestAuthorizedRelease` | Ending or explicit recovery path only. |
| `GetRecentEvents` | Bounded redacted structured events. |

There is no `RunCommand`, `ExecutePowerShell`, `WriteRegistry`, `KillProcess`, script, path-to-execute, or arbitrary policy RPC.

## Retry and failure behavior

- Command IDs and responses are saved atomically in `%ProgramData%\ExamShield\agent\state-v1.json`.
- The retained replay ledger is bounded to 2,000 responses.
- The client applies a caller-supplied timeout capped at two minutes.
- The WPF readiness call uses three-to-five-second timeouts and renders `Unknown / Disconnected` on failure.
- Event details are bounded and common credential/token patterns are redacted.
- State and event files use versioned schemas; unsupported versions fail rather than silently migrate.

Run the boundary suite:

```bash
dotnet run --project tests/ExamShield.DeviceAgent.Tests/ExamShield.DeviceAgent.Tests.csproj
```

This suite is protocol/dispatcher evidence. Windows DACL impersonation and service restart evidence must still be collected on the authorized pilot device.
