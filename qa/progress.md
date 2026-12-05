# ExamShield commercial QA

Branch `qa/commercial-20261203` carries the existing workspace edits. The commercial release remains gated on native Windows and macOS evidence and the mandatory examination runs.

| Check | Expected result | Actual result | Status | Evidence |
| --- | --- | --- | --- | --- |
| Public staff sign-in | Empty alert collapses and invalid sign-in feedback stays visible | Both checks passed at 390 px and 1440 px on the live site | FIXED — VERIFIED | `evidence/login-alert.json`, `evidence/login-alert-after.png`, release `20261203-login-alert-v1` |
| Production backup | Database, active release, application data and deployment configuration are backed up and the database can be restored | Manifest checksums, archive reads and a separate SQLite restore passed | PASSED | Private server backup under `/var/backups/examshield/commercial-qa-20261203` |
| Production data provenance | Identify records eligible for cleanup and account dependencies | Six exams. Two seeded, one manual QA, one app practice and two unclassified. All three operational staff use the legacy seed domain. | BLOCKED | Read-only classification and backup succeeded. Review the two unclassified exams and replace the legacy operational accounts before removing accounts. |
| Private staging accounts | Create exactly three staff and two students using the application's password hashing | All five authenticated on loopback. Initial database integrity check passed with five accounts, zero exams and zero questions. | PASSED | Owner-only credentials in `~/Library/Application Support/ExamShield/Commercial QA 20261203/logins.json` |
| Private exam code and student results | Student views omit private entry codes and answer keys and retain marks and feedback | Backend regression tests passed. Browser verification is tracked separately. | PASSED | `PrivateCodeAndDecline`, `CandidateResult` in the backend suite |
| Start rejection | Invigilator can give a reason and the student can explicitly retry | Backend regression tests passed. Browser verification is tracked separately. | PASSED | `PrivateCodeAndDecline` in the backend suite |
| Law midterm import | Preserve 18 ordered questions, 60 marks, and the essay rubrics | ExamShield imported all 18 questions in order and retained both essay rubrics. All six PDF form fields remain editable. | PASSED | `../output/pdf/law-midterm.pdf` |
| Native Windows exam | Two connected native clients complete the same sitting with verified Windows controls | The existing WPF client uses demo data. An authorized Windows desktop or VM is still required. | BLOCKED | `src/ExamShield.Student.Wpf/ViewModels/MainViewModel.cs`, local environment inventory |
| Managed macOS exam | Signed assessment build verifies lockdown and emergency recovery | The Mac has zero valid signing identities. It has installed local builds 1.2 and 1.3. | BLOCKED | Local signing identity check, `clients/macos/build.sh` |

## Resume sequence

1. Run the QA initializer in a new private directory and start the web service in Staging on a loopback port. Verify clean empty states and the five logins. Keep credentials outside Git.
2. Run the access-code, answer-key and rejection tests against isolated staging. Publish the next discrete release after verification and the production active-exam check.
3. Run the PDF, DOCX and manual examination lifecycles across the real portals. Record signed native acceptance separately from browser and container evidence.
4. Plan production cleanup with the verified backup and record provenance. Preserve the two unclassified exams until their ownership and purpose are confirmed.
