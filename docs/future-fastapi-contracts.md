# Future FastAPI Integration Contracts

This document proposes Phase 3+ seams only. No endpoint, token, socket, database or hidden backend is implemented in Phase 1.

## Required production properties

Every future operation must use signed authentication and authorization, institutional tenant isolation, server-generated audit events, idempotency for commands/submissions, an authoritative server clock, per-device acknowledgements, expiry/replay protection, transport encryption and safe retry semantics. A browser success toast must never be treated as proof of a device command or durable submission.

## REST resources

All examples are under `/api/v1`. IDs are UUIDs and timestamps are ISO-8601 with offsets.

### Authentication and identity

- `POST /auth/login` — credentials or institution SSO exchange; returns short-lived access and refresh material.
- `POST /auth/refresh`
- `POST /auth/logout`
- `GET /me` — user, role, permissions, institution and server time.
- `GET|POST|PATCH /users`
- `POST /users/{id}/deactivate`

### Halls and rooms

- `GET|POST /halls`
- `GET|PATCH /halls/{id}`
- `POST /halls/{id}/archive`
- `GET /halls/{id}/seat-assignments`
- `PUT /halls/{id}/seat-assignments/{seat}`

### Device registration and state

- `POST /devices/register` — signed bootstrap and institution approval.
- `POST /devices/{id}/heartbeat` — agent version, health, active session and server-clock sample.
- `GET /devices?hall_id=&status=&search=`
- `GET /devices/{id}`
- `POST /devices/preflight` with `{ exam_id, device_ids, policy_id }`.
- `POST /device-commands` with `{ kind, exam_id, device_ids, idempotency_key, requested_deadline }`.
- `GET /device-commands/{id}` — aggregate plus per-device signed acknowledgements.

Command kinds: `prepare`, `apply_policy`, `start_session`, `end_session`, `release`, and explicitly authorized recovery commands. The agent must report accepted, rejected, timed out and rolled-back states; the server must not infer success from socket delivery.

### Exams, questions and assignments

- `GET|POST /exams`
- `GET|PATCH /exams/{id}`
- `POST /exams/{id}/publish`
- `POST /exams/{id}/cancel`
- `GET|POST|PATCH /questions`
- `POST /questions/{id}/duplicate`
- `PUT /exams/{id}/questions`
- `GET|PUT /exams/{id}/assignments`
- `POST /exams/{id}/sessions`
- `POST /exam-sessions/{id}/start`
- `POST /exam-sessions/{id}/end`
- `POST /exam-sessions/{id}/release`

Exam-session responses must include `server_now`, `official_start`, `official_deadline`, lifecycle version and authorization evidence. Clients calculate a display timer from a measured clock offset but the server decides expiry.

### Candidate attempts and answers

- `POST /attempts` — creates or resumes the authorized candidate attempt.
- `GET /attempts/{id}` — sanitized question set, state, timing and save cursor.
- `PUT /attempts/{id}/answers/{question_id}` with `{ answer, client_revision, client_saved_at, idempotency_key }`.
- `POST /attempts/{id}/sync` — batch offline drafts with conflict metadata.
- `POST /attempts/{id}/submit` — idempotent durable submission.
- `GET /attempts/{id}/receipt` — signed receipt state.

Answer responses must distinguish `accepted`, `conflict`, `expired`, `saved_pending_processing`, and `rejected`. A locally stored draft is never labeled submitted.

### Incidents and assistance

- `GET|POST /exam-sessions/{id}/incidents`
- `PATCH /incidents/{id}` — note, severity or status with optimistic version.
- `POST /incidents/{id}/escalate`
- `POST /incidents/{id}/resolve`
- `GET|POST /exam-sessions/{id}/assistance-requests`
- `POST /assistance-requests/{id}/acknowledge`
- `POST /assistance-requests/{id}/resolve`

### Notifications and announcements

- `GET /notifications`
- `POST /notifications/{id}/read`
- `GET|POST /announcements`
- `POST /announcements/{id}/publish`
- `POST /exam-sessions/{id}/messages` — exact audience and text, confirmation token and delivery receipts.

### Reports and audit

- `GET /reports/exam-completion`
- `GET /reports/device-reliability`
- `GET /reports/incidents`
- `POST /reports/exports` followed by expiring signed download URL.
- `GET /audit-events?actor=&action=&target=&from=&to=`

## WebSocket channels

The authenticated socket endpoint is `/ws/v1`. A client subscribes only to authorized scopes.

Events should use an envelope:

```json
{
  "event_id": "uuid",
  "type": "device.status.changed",
  "scope": { "institution_id": "uuid", "hall_id": "uuid", "exam_session_id": "uuid" },
  "occurred_at": "2026-11-01T10:17:42+05:00",
  "sequence": 481,
  "payload": {},
  "signature": "server-signature"
}
```

Proposed event types:

- `server.clock.sample`
- `device.heartbeat`, `device.status.changed`, `device.preflight.completed`
- `device.command.accepted`, `device.command.acknowledged`, `device.command.failed`, `device.command.timed_out`
- `exam.session.lifecycle.changed`, `exam.session.deadline.changed`
- `attempt.started`, `attempt.progress.changed`, `answer.accepted`, `answer.sync.required`
- `incident.created`, `incident.updated`
- `assistance.created`, `assistance.updated`
- `announcement.published`, `message.delivery.updated`
- `submission.accepted`, `submission.receipt.signed`

Clients must resume by last sequence/event ID, fetch a REST snapshot after gaps, and tolerate duplicates. Visibility/reduced-motion settings may pause visual animation, but not correctness processing.

## Replacement mapping

| Phase 1 interface | Future client |
|---|---|
| `IAuthenticationService` | `/auth/*`, `/me` |
| `IUserService` | `/users` |
| `IDeviceService` | `/devices`, `/devices/preflight`, `/device-commands` |
| `IHallService` | `/halls` |
| `IExamService` | `/exams`, `/exam-sessions` |
| `IQuestionBankService` | `/questions` |
| `IAttemptService` | `/attempts`, answer and submission endpoints |
| `IIncidentService` | incident and assistance endpoints |
| `INotificationService` | notifications, announcements and messages |
| `IReportingService` | report and export endpoints |
| `IClock` | measured server-clock provider |
| `IDemoScenarioService` | removed outside development/demo environments |
