# Mock Scenarios and Manual Test Matrix

All scenarios are deterministic and process/circuit local. They do not communicate with external devices or services.

## 1. Admin bulk device operation

1. Sign in as Super Admin and open Device Management.
2. Keep Hall A selected and choose **Select first 20 ready**.
3. Run mock preflight.
4. Confirm the review reports 18 ready and 2 deterministic display-policy failures (PC-06 and PC-18).
5. Choose **Exclude failed & continue**.
6. Confirm simulated Prepare & Lock and inspect the toast, grid state, counts, and audit entries.
7. Select locked devices and simulate Release with confirmation.

Expected: state changes precede feedback; offline and attention devices are ineligible; no copy implies real OS enforcement.

## 2. Admin exam operation

1. Open Exam Control Center.
2. Advance Data Structures — Midterm through Prepared, Ready and Running.
3. Inspect acknowledgements and activity.
4. End the exam and release devices.

Expected: every transition is confirmed, reflected in the stepper, and written to the mock audit log.

## 3. Examiner authoring

1. Sign in as Examiner.
2. Create and save a single-choice item, then repeat for multi-select and essay.
3. Confirm validation rejects blank text, zero marks, or choice questions with fewer than two options.
4. Open Exam Builder and complete Basics → Questions → Exam Rules → Candidate Assignment → Schedule → Review & Publish.
5. Acknowledge and publish.
6. Confirm the new exam appears in Scheduling and the admin examination list for that same circuit.

Expected: selections and values persist while moving backward and forward; total marks and pace update live; Hall B conflict blocks continuation.

## 4. Invigilator incident

1. Sign in as Invigilator and open Incident Center.
2. Select the Candidate 024 restricted-action fixture.
3. Enter a factual note and save it.
4. Escalate or resolve the incident.
5. Inspect Session Report.

Expected: note/status persist, toast follows the update, and an audit event is recorded.

## 5. Complete student attempt

1. Run the Windows WPF app and complete Readiness.
2. Sign in with candidate `024`, PIN `1234`.
3. Review instructions and enter Waiting Room.
4. Start normal attempt.
5. Answer single-choice, multi-select, short-answer and essay items; navigate and flag.
6. Trigger **Show warning example** and acknowledge it.
7. Trigger **Simulate connection loss**; verify `Saved locally · sync pending`; reconnect and verify `Mock server confirmed`.
8. Open Review, return to a question, then request submission.
9. Confirm the final modal and inspect the DEMO receipt.

Expected: answers remain when navigating, timer is stable, confirmation prevents accidental submission, and the result clearly distinguishes demo submission from local save.

## 6. Timer expiry

1. From Waiting Room choose **Start 60-second expiry demo**.
2. Leave the attempt running.
3. Acknowledge the one-minute reminder if shown.
4. At zero, confirm editing ends and Submission Result identifies an auto-submission receipt.

Expected: expiry occurs after exactly 60 ticks in the shared deterministic timer test; UI uses local illustrative time only.

## 7. Forms and errors

| Case | Expected behavior |
|---|---|
| Blank or wrong staff password | Inline error; no route transition |
| Blank/zero-mark question | Validation error; no mock-store mutation |
| Hall B builder conflict | Continue blocked with visible explanation |
| More than 36 Hall A candidates | Ready-device warning while preserving selection |
| Offline device | Disabled tile with explanatory title |
| Unauthorized staff route | Styled 403 and dashboard/switch-role actions |
| Empty device/question search | Purposeful empty state |
| Invalid student ID/PIN | Inline WPF validation text |
| Generic fatal student state | Recoverable local restart |

## Automated coverage

Run:

```bash
dotnet run --project tests/ExamShield.Tests/ExamShield.Tests.csproj
```

The executable suite verifies exact seed counts, login, preflight failures, prepare/release state, question validation/save, incident/audit changes, attempt/receipt state, deterministic expiry, compiled route inventory, and component inventory.
