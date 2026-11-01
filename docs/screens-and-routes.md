# Screen and Route Inventory

## Super Admin — 12 screens

| ID | Screen | Route | Stateful behavior |
|---|---|---|---|
| A1 | Dashboard | `/admin` | Exact status counts, schedule, incidents, hall overview, navigation |
| A2 | Device Management | `/admin/devices` | Hall/search/status filters, keyboard selection, first-20/all/clear, preflight, exclusion, prepare, receipts, release |
| A3 | Device Detail | `/admin/devices/{id}` | Metadata, readiness, assignment, timeline, simulated repair |
| A4 | Exam Control Center | `/admin/exam-control` | Scheduled → Prepared → Ready → Running → Completed → Released with confirmation |
| A5 | Examination Halls | `/admin/halls` | Capacity, seat maps, add/edit, archive eligibility |
| A6 | Examinations | `/admin/exams` | Search, state filter, details dialog |
| A7 | Users & Roles | `/admin/users` | Search, role filter, create, activate/deactivate, access matrix |
| A8 | Security Policies | `/admin/policies` | Editable configuration-only toggles and read-only summary |
| A9 | Live Monitoring | `/admin/monitor` | Candidate cards, status counts, selected session detail |
| A10 | Reports & Analytics | `/admin/reports` | Neutral charts and generated mock CSV download |
| A11 | Notifications & Announcements | `/admin/notices` | Inbox, compose, validate, preview, publish to mock store |
| A12 | Settings & Audit Log | `/admin/settings` | Preferences, audit detail, confirmed demo reset |

## Examiner — 10 screens

| ID | Screen | Route | Stateful behavior |
|---|---|---|---|
| E1 | Dashboard | `/examiner` | Exam counts, timetable, grading, authoring shortcuts |
| E2 | Question Bank | `/examiner/questions` | Search, type/difficulty/topic filters, preview, duplicate |
| E3 | Question Editor | `/examiner/question-editor` | Five types, options/key, marks, validation, live preview, save |
| E4 | Exam Builder Wizard | `/examiner/builder` | Six connected steps, validation, marks/time summary, publish |
| E5 | Exam Preview | `/examiner/preview` | Student-style question navigator and controls |
| E6 | Scheduling | `/examiner/schedule` | Calendar/list, visible PKT, conflict, published exam feedback |
| E7 | Student Assignment | `/examiner/assignments` | Search, individual/bulk select, ready-seat/capacity summary |
| E8 | Marking & Grading | `/examiner/marking` | Candidate navigation, marks, feedback, draft/finalized state |
| E9 | Results & Analysis | `/examiner/results` | Distribution, difficulty, CSV action, confirmed result release |
| E10 | Notices & Instructions | `/examiner/notices` | Edit, preview, save, history |

## Invigilator — 7 screens

| ID | Screen | Route | Stateful behavior |
|---|---|---|---|
| I1 | Live Hall Monitor | `/invigilator` | Counters, time, filters, candidate selection, incident feed |
| I2 | Candidate Detail | `/invigilator/candidate` | Identity, progress, timeline, notice, approved/restricted actions |
| I3 | Incident Center | `/invigilator/incidents` | Severity/status filters, note, resolve, escalate, audit update |
| I4 | Exam Timeline | `/invigilator/timeline` | Search and source filters over chronological events |
| I5 | Announcements & Warnings | `/invigilator/announcements` | Audience/type, exact preview, confirmation, history |
| I6 | Assistance Requests | `/invigilator/assistance` | Queue, acknowledge, reasoned resolution |
| I7 | Session Report | `/invigilator/report` | Attendance/completion/incidents, print and export actions |

## Student WPF — 9 states

| ID | State | Trigger |
|---|---|---|
| S1 | Welcome & Device Readiness | App launch / Return to welcome |
| S2 | Candidate Sign-in | Continue; validates ID `024`, PIN `1234` |
| S3 | Exam Instructions | Successful sign-in |
| S4 | Waiting Room | Acknowledge instructions |
| S5 | Active Exam | Start normal or 60-second demo attempt |
| S6 | Warning Modal | In-app warning trigger or time reminder |
| S7 | Connectivity & Recovery | Simulate connection loss, then reconnect |
| S8 | Review & Submission | Review action, question return, confirmation dialog |
| S9 | Submission Result | Confirm submit or deterministic timer expiry |

Additional overlays/states include help, 10/5/1-minute reminders through the warning pattern, generic fatal UI error, local save status and submission confirmation.

## Shared routes

- `/login` and `/`: role selection and mock sign-in.
- `/notifications`: shared staff inbox.
- `/help`: demo boundary, keyboard help and feedback.
- `/style-showcase`: public Liquid Obsidian comparison surface.
- `/error`: recoverable global error screen.
- Unknown routes: styled 404.
