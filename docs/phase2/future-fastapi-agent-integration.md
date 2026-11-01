# Future FastAPI / Device Agent integration boundary

This is a contract note only. It does not implement Phase 3.

The Phase 2 UI and policy engine depend on typed interfaces (`IPilotDeviceProvider`, `ILocalAgentClient`, `IWindowsCapabilityProbe`, `IExamLockdownVerifier`) rather than a transport. A later authenticated FastAPI/WebSocket adapter can replace the local pilot provider without changing the evidence model, state machine or portal components.

Future work must add server-authenticated device enrollment, operator authorization, signed commands, replay protection, key rotation, durable acknowledgements, server-side audit storage and an authoritative deadline. The current schema-versioned command envelope is only a local data contract; its actor string and identifiers are not an authentication mechanism.

The browser must never connect directly to arbitrary device endpoints. A future server adapter should submit only predefined typed operations to enrolled devices, preserve command IDs/idempotency and continue to reject state transitions without fresh device/session-matched evidence.

No server secret belongs in this repository. Later credentials must be rotated if previously shared, injected through an approved secret store and redacted from diagnostics.
