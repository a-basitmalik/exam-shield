using ExamShield.Contracts;
using ExamShield.DemoData;
using ExamShield.Web.Backend;
using Microsoft.EntityFrameworkCore;

// Backend tests: a fresh SQLite file per test and a clock the tests move by hand.
var suite = new BackendTestSuite();
return await suite.RunAsync();

internal sealed class ManualTime : TimeProvider
{
    public DateTimeOffset Now = new(2026, 11, 30, 9, 0, 0, TimeSpan.Zero);
    public override DateTimeOffset GetUtcNow() => Now;
    public void Advance(TimeSpan t) => Now = Now.Add(t);
}

internal sealed class DbFactory(string path) : IDbContextFactory<ExamDbContext>
{
    public ExamDbContext CreateDbContext() => new(new DbContextOptionsBuilder<ExamDbContext>().UseSqlite($"Data Source={path};Pooling=False").Options);
}

internal sealed class BackendTestSuite
{
    private int _passed, _failed;
    private static readonly Guid Ds = DemoIds.DataStructuresExam, Alg = DemoIds.AlgorithmsExam;

    public async Task<int> RunAsync()
    {
        await Run("seed creates the roster, bank and two tests", Seed);
        await Run("login checks the hashed PIN", Login);
        await Run("demo mode shows submitted, auto-submitted, working, offline and absent candidates", DemoShowcase);
        await Run("tests list shows open and upcoming states", TestList);
        await Run("an upcoming test cannot be started; the code is checked", StartRules);
        await Run("staff approval binds a valid start request to the candidate's session", StartApproval);
        await Run("private test codes stay private and a decline needs an explicit retry", PrivateCodeAndDecline);
        await Run("bulk student upload creates logins, enrols subjects and rejects duplicates", BulkStudents);
        await Run("staff upload, examiner-invigilators, exam assignment and the enrolled-student list work", StaffAndAssignment);
        await Run("students see exams of every subject they are enrolled in", SubjectEnrolment);
        await Run("a filled-in fillable PDF imports MCQ, short and long questions from its form boxes", FillablePdf);
        await Run("card and microphone checks are recorded per login session", IdentityCheck);
        await Run("questions reach the client without answer keys", NoKeys);
        await Run("autosave keeps the newest version of each answer", Versioning);
        await Run("submit marks objective answers and leaves essays for marking", Marking);
        await Run("submitting is final unless an invigilator reopens the test", Reopen);
        await Run("time running out submits the attempt automatically", AutoSubmit);
        await Run("extra time moves only that candidate's deadline", ExtraTime);
        await Run("security events and messages travel on the heartbeat", Heartbeat);
        await Run("manual marks complete the score and results can be released", ManualMarks);
        await Run("a candidate cannot read another candidate's attempt", Isolation);
        await Run("the Word template imports all seven questions with their keys", ImportDocx);
        await Run("the PDF template imports the same seven questions", ImportPdf);
        await Run("format mistakes are reported per question", ImportErrors);
        await Run("logging out locks the test until an invigilator approves", LogoutLock);
        await Run("a second browser session locks the test", SecondSession);
        await Run("the originality index finds text shared with another candidate", Originality);
        await Run("released results show marks and feedback while keeping answer keys private", CandidateResult);
        await Run("results support objective adjustments, reject invalid grades and freeze at release", AdjustedResults);
        await Run("submit retries preserve the receipt and close now includes extra time", ClosedAndRetried);
        await Run("account edits and password resets preserve the candidate and revoke the old password", AccountUpdates);
        await Run("edits to published bank questions preserve the exam copy", BankRevisions);
        await Run("materializes an immutable PDF with student name, roll and answers", SubmissionArchive);
        await Run("retains late offline work without overwriting the official submission", OfflineRecovery);
        await Run("links four real heartbeat clients to seats and enforces capacity", WorkstationSeating);
        await Run("deduplicates a question set when the same document is imported twice", RepeatImport);
        await Run("creates an Excel workbook with typed credential fields", AccountWorkbook);
        await Run("the offline package gives the app tests without answer keys, upcoming ones only on approved computers", OfflinePackage);
        await Run("a test taken offline is created and submitted on upload; forged or moved proofs are refused", OfflineAttemptUpload);
        await Run("uploads keep the newest answers and keep late work separately", OfflineUploadMerges);
        await Run("fetch latest is only possible with un-uploaded data and is cleared by the upload", FetchLatest);
        await Run("one student is signed in on one computer at a time; logging out submits the test", SingleSession);
        await Run("attendance and Start exam let only present students in; blocking stops the test", AttendanceGate);
        await Run("a test splits into groups and invigilators see only their group", GroupsAndScope);
        await Run("MCQ marks show at once and one student's marks can be submitted on their own", PerStudentRelease);
        await Run("the end time can be moved earlier or later for one student", EndTime);
        Console.WriteLine();
        Console.WriteLine($"Backend tests: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private async Task Run(string name, Func<Task> test)
    {
        try { await test(); _passed++; Console.WriteLine($"PASS  {name}"); }
        catch (Exception ex) { _failed++; Console.WriteLine($"FAIL  {name}: {ex.Message}"); }
    }

    private static void Assert(bool ok, string message) { if (!ok) throw new Exception(message); }

    private static async Task<(ExamRepository Repo, ManualTime Time)> Fresh()
    {
        var path = Path.Combine(Path.GetTempPath(), $"examshield-test-{Guid.NewGuid():N}.db");
        var factory = new DbFactory(path);
        var time = new ManualTime();
        await Seeder.SeedAsync(factory, time);
        return (new ExamRepository(factory, time), time);
    }

    private static async Task<Guid> LoginId(ExamRepository repo, string number) => (await repo.LoginAsync(number, Seeder.DemoPin))!.Id;

    private static async Task<(Guid Cand, Guid Attempt, ExamRepository.AttemptView View)> Started(ExamRepository repo, string number = "024")
    {
        var cand = await LoginId(repo, number);
        var (attempt, error) = await repo.StartAsync(cand, Ds, "DS-MID-26");
        Assert(attempt is not null, error ?? "no attempt");
        return (cand, attempt!.Value, (await repo.GetAttemptAsync(cand, attempt.Value))!);
    }

    private static ExamRepository.ResponseInput Choose(ExamRepository.QuestionView q, params string[] texts) =>
        new(q.Id, q.Options.Where(o => texts.Contains(o.Text)).Select(o => o.Id).ToArray(), null, false, 10);
    private static ExamRepository.ResponseInput Write(ExamRepository.QuestionView q, string text, long version = 10) => new(q.Id, [], text, false, version);

    private async Task Seed()
    {
        var (repo, _) = await Fresh();
        Assert((await repo.GetCandidatesAsync()).Count == 40, "40 candidates");
        Assert((await repo.GetExamQuestionIdsAsync(Ds)).Count == 12, "12 DS questions");
        Assert((await repo.GetExamQuestionIdsAsync(Alg)).Count == 4, "4 ALG questions");
    }

    private async Task Login()
    {
        var (repo, _) = await Fresh();
        Assert(await repo.LoginAsync("024", "1234") is not null, "right PIN");
        Assert(await repo.LoginAsync("024", "4321") is null, "wrong PIN");
        Assert(await repo.LoginAsync("999", "1234") is null, "unknown number");
    }

    private async Task TestList()
    {
        var (repo, _) = await Fresh();
        var tests = await repo.GetTestsAsync(await LoginId(repo, "024"));
        Assert(tests.Single(t => t.ExamId == Ds).State == "open", "DS open");
        Assert(tests.Single(t => t.ExamId == Alg).State == "upcoming", "ALG upcoming");
        Assert(tests.Single(t => t.ExamId == Alg).NeedsAccessCode, "ALG has a code");
    }

    private async Task StartRules()
    {
        var (repo, time) = await Fresh();
        var cand = await LoginId(repo, "024");
        Assert((await repo.StartAsync(cand, Alg, "ALG-QZ-04")).AttemptId is null, "not open yet");
        time.Advance(TimeSpan.FromMinutes(21));
        Assert((await repo.StartAsync(cand, Alg, "WRONG")).AttemptId is null, "wrong code refused");
        Assert((await repo.StartAsync(cand, Alg, "alg-qz-04")).AttemptId is not null, "code is case-insensitive");
    }

    private async Task NoKeys()
    {
        var (repo, _) = await Fresh();
        var (_, _, view) = await Started(repo);
        var json = System.Text.Json.JsonSerializer.Serialize(view, ExamRepository.Json);
        Assert(!json.Contains("isCorrect", StringComparison.OrdinalIgnoreCase) && !json.Contains("accepted", StringComparison.OrdinalIgnoreCase), "no keys in the payload");
    }

    private async Task StartApproval()
    {
        var (repo, _) = await Fresh();
        var cand = await LoginId(repo, "024");
        Assert((await repo.StartAsync(cand, Ds, "WRONG", "first", true)).Error != ExamRepository.PendingStart, "wrong code creates no request");
        Assert(!await repo.ApproveStartAsync(Ds, cand, "Staff"), "there is nothing to approve");
        Assert((await repo.StartAsync(cand, Ds, "DS-MID-26", "first", true)).Error == ExamRepository.PendingStart, "valid code waits");
        Assert((await repo.GetMonitorAsync(Ds)).Single(r => r.CandidateId == cand).State == "Awaiting start", "staff can see request");
        Assert(await repo.ApproveStartAsync(Ds, cand, "Staff"), "staff approved first session");
        Assert((await repo.StartAsync(cand, Ds, "DS-MID-26", "second", true)).AttemptId is null, "approval cannot be used by a new session");
        Assert(await repo.ApproveStartAsync(Ds, cand, "Staff"), "staff approved second session");
        Assert((await repo.StartAsync(cand, Ds, "DS-MID-26", "second", true)).AttemptId is not null, "approved session starts");
    }

    private async Task BulkStudents()
    {
        var (repo, _) = await Fresh();
        await repo.CreateSubjectsAsync(["Physics", "Maths"], "test");
        var rows = new List<ExamRepository.BulkStudent> { new("BK-001", "Bulk One", null, "Physics; Maths"), new("BK-002", "Bulk Two", "two@example.com", "Physics"), new("BK-001", "Duplicate", null, "Physics"), new("", "No roll", null, "") };
        var result = await repo.BulkCreateStudentsAsync(rows.Take(3).ToList());
        Assert(result.Count == 3 && result[0].Error is null && result[1].Error is null && result[2].Error is not null, "two created, duplicate roll rejected");
        Assert(result[0].Password is { Length: >= 16 } && result[0].Password != result[1].Password, "each student gets a distinct generated password");
        Assert((await repo.LoginAsync("BK-001", result[0].Password!)) is not null, "the bulk-created student can sign in with the generated password");
        var physics = await repo.GetEnrolledAsync("physics");
        Assert(physics.Count(c => c.Number.StartsWith("BK-")) == 2 && (await repo.GetEnrolledAsync("Maths")).Count(c => c.Number.StartsWith("BK-")) == 1, "enrolment by subject is case-insensitive");
        Assert(CredentialWorkbook.CreateMany(result.Where(r => r.Error is null).Select(r => (new ExamShield.Contracts.User(Guid.Empty, r.Name, r.Login, ExamShield.Contracts.Role.Student, CandidateNumber: r.Number), r.Password!, r.Subjects)).ToList(), "https://x").Length > 500, "login workbook is produced");
    }

    private async Task StaffAndAssignment()
    {
        var (repo, _) = await Fresh();
        await repo.CreateSubjectsAsync(["Physics", "Maths"], "test");
        var staff = await repo.BulkCreateStaffAsync([new("Ex One", "ex.one@t.test", "Maths", true), new("Ex Two", "ex.two@t.test", "Physics", false), new("Ex One", "ex.one@t.test", "", false)], ExamShield.Contracts.Role.Examiner);
        Assert(staff.Count(r => r.Error is null) == 2 && staff[2].Error is not null, "two examiners created, duplicate email rejected");
        var inv = await repo.BulkCreateStaffAsync([new("Inv One", "inv.one@t.test", "Physics", false)], ExamShield.Contracts.Role.Invigilator);
        Assert(inv[0].Password is { Length: >= 16 }, "invigilator gets a generated password");
        var clash = await repo.BulkCreateStaffAsync([new("Ex Three", "ex.three@t.test", "Physics", false)], ExamShield.Contracts.Role.Examiner);
        Assert(clash[0].Error is not null, "a subject that already has an examiner cannot go to a second one");
        var infos = await repo.GetSubjectInfosAsync();
        var physics = infos.First(x => x.Name == "Physics");
        await repo.SetSubjectExaminerAsync(physics.Id, null, "test");
        Assert((await repo.BulkCreateStaffAsync([new("Ex Three", "ex.three@t.test", "Physics", false)], ExamShield.Contracts.Role.Examiner))[0].Error is null, "after unassigning, another examiner can take it");
        var list = await repo.GetInvigilatorsAsync();
        Assert(list.Any(x => x.Email == "ex.one@t.test") && !list.Any(x => x.Email == "ex.two@t.test") && list.Any(x => x.Email == "inv.one@t.test"), "only examiners marked as invigilators appear beside invigilators");
        var exam = (await repo.GetExamsAsync()).First();
        var ids = list.Where(x => x.Email is "ex.one@t.test" or "inv.one@t.test").Select(x => x.Id).ToList();
        await repo.SetExamInvigilatorsAsync(exam.Id, ids.Append(Guid.NewGuid()), "test");
        Assert((await repo.GetExamInvigilatorIdsAsync(exam.Id)).Count == 2, "several invigilators are assigned and unknown ids ignored");
        Assert((await repo.GetInvigilatorExamIdsAsync(ids[0])).Contains(exam.Id), "an invigilator can see their exams");
        await repo.TouchStaffAsync(ids[0]);
        Assert((await repo.GetInvigilatorsAsync()).First(x => x.Id == ids[0]).Online, "recent activity shows as online");
        var students = await repo.GetSubjectStudentsAsync(exam.Id);
        Assert(students.Count > 0 && students.All(x => !x.Online), "students enrolled in the exam are listed and start offline");
        await repo.TouchCandidateAsync(students[0].Id);
        Assert((await repo.GetSubjectStudentsAsync(exam.Id)).First(x => x.Id == students[0].Id).Online, "a signed-in student shows as online");
    }

    private async Task SubjectEnrolment()
    {
        var (repo, _) = await Fresh();
        await repo.InitializeSubjectsAsync();
        var subjects = await repo.GetAllSubjectsAsync();
        Assert(subjects.Contains("Computer Science"), "subjects are built from existing data");
        var cand = await LoginId(repo, "024");
        await repo.SetSubjectsAsync(cand, "computer science");
        var cards = await repo.GetTestsAsync(cand);
        Assert(cards.Any(c => c.Subject == "Computer Science"), "an enrolled student sees every exam of the subject");
        var other = await LoginId(repo, "001");
        await repo.SetSubjectsAsync(other, "");
        Assert(!(await repo.GetTestsAsync(other)).Any(c => c.State is "Not started" or "Available"), "a student with no subject and no attempt sees no open exams");
        // exemptions and hand-added students survive later enrolment syncs
        var exam = (await repo.GetExamsAsync()).First(e => e.Subject == "Computer Science");
        var stranger = await LoginId(repo, "002");
        await repo.SetSubjectsAsync(stranger, "");
        await repo.AssignCandidatesAsync(exam.Id, [stranger]);
        await repo.SyncEnrolmentAsync();
        Assert((await repo.GetTestsAsync(stranger)).Any(c => c.ExamId == exam.Id), "a student added by hand keeps the exam after a sync");
        var threw = false;
        try { await repo.SetSubjectsAsync(cand, "No Such Subject"); } catch (ArgumentException) { threw = true; }
        Assert(threw, "unknown subjects are rejected");
    }

    private async Task FillablePdf()
    {
        var path = Path.Combine(Path.GetDirectoryName(Template(".pdf"))!, "..", "..", "..", "..", "tests", "ExamShield.Backend.Tests", "filled-sample.pdf");
        await using var file = File.OpenRead(Path.GetFullPath(path));
        var r = await QuestionImporter.ReadAsync(file, "filled-sample.pdf", "Law");
        Assert(r.FileErrors.Count == 0, string.Join(" ", r.FileErrors));
        Assert(r.Items.Count == 6 && r.Valid == 6, $"6 valid questions, got {r.Valid} of {r.Items.Count}: " + string.Join(" | ", r.Items.SelectMany(i => i.Errors)));
        var q = r.Items.Select(i => i.Question!).ToList();
        Assert(q[0].Options.Single(o => o.IsCorrect).Text == "4" && q[1].Type == QuestionType.MultipleChoice && q[5].Type == QuestionType.Essay, "types and answer keys come from the boxes");
        await using var blank = File.OpenRead(Template(".pdf").Replace("examshield-question-template", "examshield-fillable-template"));
        var empty = await QuestionImporter.ReadAsync(blank, "blank.pdf", "Law");
        Assert(empty.Valid == 0 && empty.FileErrors.Any(e => e.Contains("empty")), "an unfilled form is refused instead of importing its samples");
    }

    private async Task IdentityCheck()
    {
        var (repo, _) = await Fresh();
        var cand = await LoginId(repo, "024");
        var marker = new byte[12_000];
        marker[0] = 0xff; marker[1] = 0xd8; marker[2] = 0xff;
        byte[] sof = [0xff, 0xc0, 0x00, 0x11, 0x08, 0x01, 0xe0, 0x02, 0x80, 0x03, 0x01, 0x22, 0x00, 0x02, 0x11, 0x01, 0x03, 0x11, 0x01];   // 640x480 frame header
        sof.CopyTo(marker, 2);
        Assert(!(await repo.CompleteIdentityCheckAsync(cand, "first", new byte[12_000], 0.1, 700)).Ok, "bytes that are not a JPEG are rejected");
        var tiny = marker.AsSpan(0, 3000).ToArray();
        Assert(!(await repo.CompleteIdentityCheckAsync(cand, "first", tiny, 0.1, 700)).Ok, "a too-small file is rejected");
        var blank = new byte[10_001]; sof.CopyTo(blank, 2); blank[0] = 0xff; blank[1] = 0xd8;
        sof[5] = 0x07; sof[6] = 0x80; sof[7] = 0x04; sof[8] = 0x38; sof.CopyTo(blank, 2);   // 1920x1080 but only 10 KB of data: blank frame
        Assert(!(await repo.CompleteIdentityCheckAsync(cand, "first", blank, 0.1, 700)).Ok, "a blank or covered frame is rejected");
        sof[5] = 0x01; sof[6] = 0xe0; sof[7] = 0x02; sof[8] = 0x80;
        Assert(!(await repo.CompleteIdentityCheckAsync(cand, "first", marker, 0, 0)).Ok, "silence rejected");
        Assert(!(await repo.CompleteIdentityCheckAsync(cand, "first", marker, 0.1, 100)).Ok, "a brief loud sound is not enough");
        Assert(!(await repo.CompleteIdentityCheckAsync(cand, "first", marker, 0.0005, 1000)).Ok, "input below the quiet threshold is rejected");
        Assert((await repo.CompleteIdentityCheckAsync(cand, "first", marker, 0.002, 650)).Ok, "quiet input below the previous threshold is accepted");
        Assert((await repo.CompleteIdentityCheckAsync(cand, "normal", marker, 0.12, 700)).Ok, "normal input is accepted");
        Assert(await repo.IdentityVerifiedAsync(cand, "first") && !await repo.IdentityVerifiedAsync(cand, "second"), "check only applies to one session");
    }

    private async Task PrivateCodeAndDecline()
    {
        var (repo, _) = await Fresh();
        var candidate = await LoginId(repo, "024");
        const string privateCode = "QA-PRIVATE-62";
        await repo.SetRulesAsync(Ds, true, true, true, true, privateCode);
        var listed = (await repo.GetTestsAsync(candidate)).Single(card => card.ExamId == Ds);
        Assert(listed.Code == "DS-MID-26", "the public reference remains visible");
        var incorrect = await repo.StartAsync(candidate, Ds, listed.Code, "first", true);
        Assert(incorrect.AttemptId is null && !incorrect.Error!.Contains(privateCode), "the public reference is not accepted or echoed as the access code");
        Assert((await repo.StartAsync(candidate, Ds, privateCode, "first", true)).Error == ExamRepository.PendingStart, "the private code creates a pending request");
        Assert(await repo.RejectStartAsync(Ds, candidate, "Please adjust your camera.", "Invigilator"), "pending request can be declined");
        Assert((await repo.StartAsync(candidate, Ds, privateCode, "first", true)).Error == ExamRepository.RejectedStartPrefix + "Please adjust your camera.", "polling returns the reason without clearing the decision");
        Assert(!await repo.ApproveStartAsync(Ds, candidate, "Invigilator"), "a declined request cannot be approved until retried");
        Assert((await repo.StartAsync(candidate, Ds, privateCode, "first", true, requestAgain: true)).Error == ExamRepository.PendingStart, "explicit retry creates another pending request");
        Assert(await repo.ApproveStartAsync(Ds, candidate, "Invigilator"), "retried request can be approved");
        Assert((await repo.StartAsync(candidate, Ds, privateCode, "first", true)).AttemptId is not null, "approved candidate can start");
    }

    private async Task Versioning()
    {
        var (repo, _) = await Fresh();
        var (cand, attempt, v) = await Started(repo);
        var q = v.Questions[0];
        await repo.SaveResponsesAsync(cand, attempt, [Choose(q, "Queue") with { ClientVersion = 20 }]);
        await repo.SaveResponsesAsync(cand, attempt, [Choose(q, "Stack") with { ClientVersion = 15 }]);   // older edit arriving late
        var saved = (await repo.GetAttemptAsync(cand, attempt))!.Responses.Single(r => r.QuestionId == q.Id);
        Assert(saved.Selected.Single() == q.Options.Single(o => o.Text == "Queue").Id, "newest answer kept");
    }

    private static ExamRepository.ResponseInput[] AllCorrect(ExamRepository.AttemptView v)
    {
        var q = v.Questions;
        return
        [
            Choose(q[0], "Queue"), Choose(q[1], "O(log n)"), Choose(q[2], "Insert", "Lookup", "Delete"), Choose(q[3], "Array", "Linked list", "Stack"),
            Choose(q[4], "False"), Write(q[5], "15"), Write(q[6], "  The Stack. "), Choose(q[7], "True"), Choose(q[8], "In-order"), Write(q[9], "9"),
            Write(q[10], "Task scheduling"), Write(q[11], "<p>Lists use O(V+E).</p>"),
        ];
    }

    private async Task Marking()
    {
        var (repo, _) = await Fresh();
        var (cand, attempt, v) = await Started(repo);
        await repo.SaveResponsesAsync(cand, attempt, AllCorrect(v));
        var result = await repo.SubmitAsync(attempt, false, cand);
        Assert(result.Ok && result.Answered == 12 && result.ReceiptCode is { Length: 10 }, "submitted with receipt");
        var sheet = (await repo.GetMarkingSheetAsync(attempt))!;
        Assert(sheet.Score == 21, $"auto score 21, got {sheet.Score}");
        Assert(!sheet.FullyMarked, "essay and unkeyed short answer still to mark");
    }

    private async Task Reopen()
    {
        var (repo, _) = await Fresh();
        var (cand, attempt, v) = await Started(repo);
        await repo.SubmitAsync(attempt, false, cand);
        Assert(!(await repo.SaveResponsesAsync(cand, attempt, [Choose(v.Questions[0], "Queue")])).Ok, "refused after submit");
        var (again, error) = await repo.StartAsync(cand, Ds, null);
        Assert(again is null && error!.Contains("already submitted"), "a submitted test cannot be opened again by the candidate");
        var receipt = await repo.GetReceiptAsync(cand, attempt);
        Assert(receipt?.Questions.Count == 12 && !receipt.Questions[0].Answered, "receipt shows statuses for all questions");
        Assert(!await repo.ReopenAsync(attempt, "Invigilator"), "no reopen without a request");
        Assert(await repo.RequestReopenAsync(cand, Ds), "candidate requested a reopen");
        Assert(await repo.ReopenAsync(attempt, "Invigilator"), "staff approved reopen");
        Assert((await repo.StartAsync(cand, Ds, null)).AttemptId == attempt, "an invigilator can reopen it");
        Assert((await repo.SaveResponsesAsync(cand, attempt, [Choose(v.Questions[0], "Queue")])).Ok, "saves allowed again after reopening");
    }

    private async Task AutoSubmit()
    {
        var (repo, time) = await Fresh();
        var (cand, attempt, v) = await Started(repo);
        await repo.SaveResponsesAsync(cand, attempt, [Choose(v.Questions[0], "Queue")]);
        time.Advance(TimeSpan.FromMinutes(87));   // the seeded test opened 2 minutes ago and runs 90
        Assert(await repo.AutoSubmitDueAsync() == 0, "not yet");
        time.Advance(TimeSpan.FromMinutes(2));
        Assert(await repo.AutoSubmitDueAsync() == 1, "submitted at the deadline");
        var card = (await repo.GetTestsAsync(cand)).Single(t => t.ExamId == Ds);
        Assert(card.State == "closed" && card.ReceiptCode is not null, "closed with a receipt");
        Assert((await repo.StartAsync(cand, Ds, null)).AttemptId is null, "cannot restart a closed test");
    }

    private async Task ExtraTime()
    {
        var (repo, time) = await Fresh();
        var (a, attemptA, _) = await Started(repo, "024");
        var (b, attemptB, _) = await Started(repo, "025");
        await repo.SetExtraTimeAsync(Ds, a, 15, "test");
        time.Advance(TimeSpan.FromMinutes(91));
        await repo.AutoSubmitDueAsync();
        var rows = await repo.GetMonitorAsync(Ds);
        Assert(rows.Single(r => r.CandidateId == a).State != "Auto-submitted", "extra-time candidate still working");
        Assert(rows.Single(r => r.CandidateId == b).State == "Auto-submitted", "others submitted");
    }

    private async Task Heartbeat()
    {
        var (repo, _) = await Fresh();
        var (cand, attempt, _) = await Started(repo);
        await repo.SendMessageAsync(Ds, null, "Ten minutes left", "Invigilator");
        var hb = (await repo.HeartbeatAsync(cand, attempt, [new("fullscreen-exit", null, null), new("not-a-kind", "x", null)], 0))!;
        Assert(hb.Messages.Single().Body == "Ten minutes left", "broadcast message delivered");
        var incidents = await repo.GetAsync();
        Assert(incidents.Count == 1 && incidents[0].Type == "Left full screen" && incidents[0].Status == "Open", "one open incident, unknown kinds ignored");
    }

    private async Task ManualMarks()
    {
        var (repo, _) = await Fresh();
        var (cand, attempt, v) = await Started(repo);
        await repo.SaveResponsesAsync(cand, attempt, AllCorrect(v));
        await repo.SubmitAsync(attempt, false, cand);
        await repo.SetMarkAsync(attempt, v.Questions[10].Id, 4, null);
        await repo.SetMarkAsync(attempt, v.Questions[11].Id, 8.5, "Good");
        var sheet = (await repo.GetMarkingSheetAsync(attempt))!;
        Assert(sheet.FullyMarked && sheet.Score == 33.5, $"33.5 fully marked, got {sheet.Score}");
        Assert(await repo.ReleaseResultsAsync(Ds) == 1, "one result released");
        var card = (await repo.GetTestsAsync(cand)).Single(t => t.ExamId == Ds);
        Assert(card.ResultsReleased && card.Score == 33.5, "candidate sees the score");
    }

    private async Task Isolation()
    {
        var (repo, _) = await Fresh();
        var (_, attempt, v) = await Started(repo, "024");
        var other = await LoginId(repo, "025");
        Assert(await repo.GetAttemptAsync(other, attempt) is null, "cannot read");
        Assert(!(await repo.SaveResponsesAsync(other, attempt, [Choose(v.Questions[0], "Queue")])).Ok, "cannot write");
        Assert(!(await repo.SubmitAsync(attempt, false, other)).Ok, "cannot submit");
    }

    private static string Template(string ext)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "ExamShield.slnx"))) dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir!, "src", "ExamShield.Web", "wwwroot", "templates", "examshield-question-template" + ext);
    }

    private static void CheckTemplate(QuestionImporter.Result r)
    {
        Assert(r.FileErrors.Count == 0, string.Join(" ", r.FileErrors));
        Assert(r.Items.Count == 7 && r.Valid == 7, $"7 valid questions, got {r.Valid} of {r.Items.Count}: " + string.Join(" | ", r.Items.SelectMany(i => i.Errors)));
        var q = r.Items.Select(i => i.Question!).ToList();
        Assert(q[0].Type == QuestionType.SingleChoice && q[0].Options.Single(o => o.IsCorrect).Text == "Queue" && q[0].Explanation!.StartsWith("A queue"), "Q1");
        Assert(q[1].Type == QuestionType.MultipleChoice && q[1].Options.Count(o => o.IsCorrect) == 3, "Q2");
        Assert(q[2].Type == QuestionType.TrueFalse && q[2].Options.Single(o => o.IsCorrect).Text == "False", "Q3");
        Assert(q[3].Type == QuestionType.Numeric && q[3].AcceptedAnswers!.Single() == "15", "Q4");
        Assert(q[4].Type == QuestionType.ShortAnswer && q[4].AcceptedAnswers!.Count == 2, "Q5");
        Assert(q[5].Type == QuestionType.Essay && q[5].Marks == 10, "Q6");
        Assert(q[6].Options.Single(o => o.IsCorrect).Text == "In-order", "Q7 key (bold in Word, star in PDF)");
    }

    private async Task ImportDocx() { await using var f = File.OpenRead(Template(".docx")); CheckTemplate(await QuestionImporter.ReadAsync(f, "t.docx", "CS")); }
    private async Task ImportPdf() { await using var f = File.OpenRead(Template(".pdf")); CheckTemplate(await QuestionImporter.ReadAsync(f, "t.pdf", "CS")); }

    private Task ImportErrors()
    {
        var r = QuestionImporter.Parse(new[] { "Q1 [MCQ] (2 marks) No key here", "A) one", "B) two", "Q2 [ESSAY] Missing marks", "Q3 [WHAT] (1) ?" }.Select(t => new QuestionImporter.Line(t)).ToList(), "CS");
        Assert(r.Valid == 0 && r.Items.Count == 3, "three invalid");
        Assert(r.Items[0].Errors.Any(e => e.Contains("correct option")), "missing key reported");
        Assert(r.Items[1].Errors.Any(e => e.Contains("Marks are missing")), "missing marks reported");
        Assert(r.Items[2].Errors.Any(e => e.Contains("Unknown type")), "unknown type reported");
        return Task.CompletedTask;
    }

    private async Task LogoutLock()
    {
        var (repo, _) = await Fresh();
        var cand = await LoginId(repo, "024");
        var (attempt, _) = await repo.StartAsync(cand, Ds, "DS-MID-26", "session-1");
        Assert(await repo.CheckSessionAsync(cand, attempt!.Value, "session-1") is null, "same session works");
        await repo.LockOnLogoutAsync(cand, "session-1");
        var (again, error) = await repo.StartAsync(cand, Ds, null, "session-2");
        Assert(again is null && error!.StartsWith("LOCKED"), "locked after logout");
        Assert((await repo.GetMonitorAsync(Ds)).Single(r => r.CandidateId == cand).State == "Locked", "monitor shows Locked");
        await repo.ApproveContinueAsync(attempt.Value, "Invigilator");
        var (resumed, _) = await repo.StartAsync(cand, Ds, null, "session-2");
        Assert(resumed == attempt, "approved: the new session continues the same test");
        Assert(await repo.CheckSessionAsync(cand, attempt.Value, "session-2") is null, "new session owns it");
    }

    private async Task SecondSession()
    {
        var (repo, _) = await Fresh();
        var cand = await LoginId(repo, "024");
        var (attempt, _) = await repo.StartAsync(cand, Ds, "DS-MID-26", "laptop");
        Assert(await repo.CheckSessionAsync(cand, attempt!.Value, "phone") is not null, "other session refused");
        Assert(await repo.CheckSessionAsync(cand, attempt.Value, "laptop") is not null, "and the test stays locked until approved");
    }

    private Task Originality()
    {
        var r = ExamRepository.Compare("Adjacency lists store only the edges that exist so they suit sparse graphs well.",
            [("Candidate 025", "In my view adjacency lists store only the edges that exist which is good."), ("Candidate 026", "Matrices are fast.")]);
        Assert(r.Sources.Count == 1 && r.Sources[0].Label == "Candidate 025", "one matching source");
        Assert(r.Percent is > 40 and < 80, $"partial match, got {r.Percent}");
        Assert(r.Text[r.Spans[0].Start..r.Spans[0].End].StartsWith("Adjacency lists store"), "span covers the shared words");
        return Task.CompletedTask;
    }

    private async Task CandidateResult()
    {
        var (repo, _) = await Fresh();
        var (cand, attempt, v) = await Started(repo);
        await repo.SaveResponsesAsync(cand, attempt, AllCorrect(v));
        await repo.SubmitAsync(attempt, false, cand);
        var early = await repo.GetCandidateResultAsync(cand, attempt);
        Assert(early is { Released: false } && early.Items.Any(i => i.Pending) && early.McqTotal > 0, "MCQ result shown straight after submit, written answers pending");
        var earlyJson = System.Text.Json.JsonSerializer.Serialize(early, ExamRepository.Json);
        Assert(!earlyJson.Contains("correctAnswer") && !earlyJson.Contains("explanation"), "no answer key before release");
        await repo.SetMarkAsync(attempt, v.Questions[10].Id, 3, "Good example", [new ExamRepository.Annotation(0, "wrong", "Check this"), new ExamRepository.Annotation(999, "correct", "")]);
        await repo.SetMarkAsync(attempt, v.Questions[11].Id, 7, null);
        await repo.ReleaseResultsAsync(Ds);
        var res = (await repo.GetCandidateResultAsync(cand, attempt))!;
        Assert(res.Score == 31 && res.Items.Count == 12, $"score 31, got {res.Score}");
        Assert(res.Items[0].YourAnswer == "Queue", "the candidate's own answer is shown");
        Assert(res.Items[10].Lines is { Count: > 0 } ls && ls[0].Kind == "wrong" && ls[0].Comment == "Check this", "line comments reach the student, out-of-range lines are dropped");
        var serialized = System.Text.Json.JsonSerializer.Serialize(res, ExamRepository.Json);
        Assert(!serialized.Contains("correctAnswer") && !serialized.Contains("explanation"), "no answer key or model explanation is released");
        Assert(res.Items[10].Comment == "Good example", "marker comment shown");
    }

    private async Task AdjustedResults()
    {
        var (repo, _) = await Fresh();
        var (candidate, attempt, view) = await Started(repo);
        var first = view.Questions[0];
        var foreign = view.Questions.First(q => q.Id != first.Id && q.Options.Count > 0).Options[0].Id;
        Assert(!(await repo.SaveResponsesAsync(candidate, attempt, [new(first.Id, [foreign], null, false, 1)])).Ok, "foreign option is rejected");
        await repo.SaveResponsesAsync(candidate, attempt, [Choose(first, "Queue")]);
        await repo.SubmitAsync(attempt, false, candidate);
        try { await repo.SetMarkAsync(attempt, first.Id, first.Marks + 1, null); throw new InvalidOperationException("out-of-range grade accepted"); }
        catch (ArgumentException) { }
        await repo.SetMarkAsync(attempt, first.Id, 0.75, "Partial credit");
        Assert(await repo.ReleaseResultsAsync(Ds) == 1 && await repo.ReleaseResultsAsync(Ds) == 0, "release is idempotent");
        var result = (await repo.GetCandidateResultAsync(candidate, attempt))!;
        Assert(result.Score == 0.75 && result.Items[0].Awarded == 0.75 && result.Items[0].Comment == "Partial credit", "student sees adjusted mark and comment");
        try { await repo.SetMarkAsync(attempt, first.Id, 1, null); throw new InvalidOperationException("published grade edited"); }
        catch (ArgumentException) { }
        Assert(await repo.GetCandidateResultAsync(await LoginId(repo, "025"), attempt) is null, "another student cannot open this result");
    }

    private async Task ClosedAndRetried()
    {
        var (repo, time) = await Fresh();
        await repo.SendMessageAsync(Ds, null, "Earlier sitting", "Invigilator");
        time.Advance(TimeSpan.FromSeconds(1));
        var (candidate, attempt, view) = await Started(repo);
        Assert((await repo.HeartbeatAsync(candidate, attempt, [], 0))!.Messages.Count == 0, "old message is not delivered to a late starter");
        await repo.SetExtraTimeAsync(Ds, candidate, 20, "Invigilator");
        try { await repo.SetExtraTimeAsync(Ds, candidate, -1, "Invigilator"); throw new InvalidOperationException("negative extra time accepted"); }
        catch (ArgumentException) { }
        await repo.SaveResponsesAsync(candidate, attempt, [Choose(view.Questions[0], "Queue")]);
        await repo.CloseNowAsync(Ds);
        Assert(await repo.AutoSubmitDueAsync() == 1 && (await repo.GetExamRowAsync(Ds))!.Status == (int)ExamStatus.Completed, "close submits the extra-time attempt and ends the exam");
        var retry = await repo.SubmitAsync(attempt, false, candidate);
        Assert(retry.Ok && retry.ReceiptCode is not null && retry.Answered == 1 && retry.Total == view.Questions.Count, "retry returns the original counts and receipt");
    }

    private async Task AccountUpdates()
    {
        var (repo, _) = await Fresh();
        var original = (await repo.LoginAsync("024", Seeder.DemoPin))!;
        await repo.UpdateAccountAsync(original.Id, "Practice Student", "updated@examshield.demo", "QA-24");
        try { await repo.ResetAccountPasswordAsync(original.Id, "temporary-test-password", "incorrect"); throw new InvalidOperationException("old password not checked"); }
        catch (ArgumentException) { }
        await repo.ResetAccountPasswordAsync(original.Id, "temporary-test-password", Seeder.DemoPin);
        Assert(await repo.LoginAsync("QA-24", Seeder.DemoPin) is null, "previous password rejected");
        var after = (await repo.LoginAsync("updated@examshield.demo", "temporary-test-password"))!;
        Assert(after.Id == original.Id && after.Name == "Practice Student" && after.SecurityStamp != original.SecurityStamp, "edited credentials keep the account and revoke prior sessions");
    }

    private async Task BankRevisions()
    {
        var (repo, _) = await Fresh();
        var questionId = (await repo.GetExamQuestionIdsAsync(Ds))[0];
        var original = (await repo.GetBankQuestionAsync(questionId))!;
        var replacement = await repo.SaveAsync(original with { Stem = "Revised question for the next exam." });
        Assert(replacement.Id != original.Id && await repo.GetBankQuestionAsync(original.Id) is null, "published question creates a new library version");
        var (_, _, view) = await Started(repo);
        Assert(view.Questions[0].Stem == original.Stem, "published exam retained the existing prompt");
        await repo.ArchiveBankQuestionAsync(replacement.Id);
        Assert(await repo.GetBankQuestionAsync(replacement.Id) is null, "archived question removed from the library");
    }

    private static async Task DemoShowcase()
    {
        var (repo, time) = await Fresh();
        var factory = new DbFactory(Path.Combine(Path.GetTempPath(), $"examshield-demo-{Guid.NewGuid():N}.db"));
        await Seeder.SeedAsync(factory, time);
        await DemoMode.ApplyAsync(factory, time);
        var demo = new ExamRepository(factory, time);
        var rows = await demo.GetMonitorAsync(Ds);
        string State(string n) => rows.Single(r => r.Number == n).State;
        Assert(State("010") == "Submitted" && State("013") == "Auto-submitted", "submitted states");
        Assert(State("014") == "Working" && State("016") == "Offline", "working and offline");
        Assert(State("020") == "Not started", "untouched candidate is not started");
        Assert((await demo.LoginAsync("admin@examshield.demo", "x")) is null, "candidate login rejects staff email");
        Assert((await demo.LoginStaffAsync("admin@examshield.demo", "demo123")) is not null, "demo admin can sign in");
        Assert((await demo.StartAsync(await LoginId(demo, "001"), Ds, "ds-mid-26")).AttemptId is not null, "exam code starts the open test");
    }

    private async Task SubmissionArchive()
    {
        var (repo, _) = await Fresh();
        var (candidate, attempt, view) = await Started(repo);
        var item = view.Questions.Last();
        await repo.SaveResponsesAsync(candidate, attempt, [Write(item, "<p>A worked explanation of √2.</p>")]);
        var result = await repo.SubmitAsync(attempt, false, candidate);
        var link = (await repo.GetArchiveLinksAsync(Ds)).Single();
        Assert(!link.Ready, "archive snapshot is durable before PDF job completes");
        var pending = (await repo.GetPendingPdfsAsync()).Single();
        var source = System.Text.Json.JsonSerializer.Deserialize<ExamRepository.ArchivedSubmission>(pending.SnapshotJson, ExamRepository.Json)!;
        Assert(source.Receipt == result.ReceiptCode && source.RollNumber == "024", "receipt and leading zero roll number preserved");
        var pdf = new SubmissionPdf(new Microsoft.Extensions.Configuration.ConfigurationBuilder().Build()).Render(source);
        await repo.StorePdfAsync(link.Id, pdf);
        using var document = UglyToad.PdfPig.PdfDocument.Open(pdf);
        Assert(document.NumberOfPages > 0, "valid PDFs open");
        var text = string.Join(" ", document.GetPages().Select(p => p.Text));
        Assert(text.Contains(source.Candidate) && text.Contains("024") && text.Contains("worked explanation"), "identity and answers in PDF");
        Assert((await repo.GetArchiveLinksAsync(Ds)).Single().Ready, "all staff see the finished archive");
        if (Environment.GetEnvironmentVariable("EXAMSHIELD_TEST_PDF") is string output)
            await File.WriteAllBytesAsync(output, pdf);
        Assert(await repo.RequestReopenAsync(candidate, Ds) && await repo.ReopenAsync(attempt, "Staff"), "candidate returns to reopened test");
        await repo.SaveResponsesAsync(candidate, attempt, [Write(item, "Replacement", 99)]);
        await repo.SubmitAsync(attempt, false, candidate);
        Assert((await repo.GetArchiveLinksAsync(Ds)).Count == 2 &&
            (await repo.ReadArchiveAsync(link.Id))!.Pdf!.SequenceEqual(pdf), "earlier submitted revision is immutable");
    }

    private async Task OfflineRecovery()
    {
        var (repo, time) = await Fresh();
        var candidate = await LoginId(repo, "024");
        var original = await repo.GetExamRowAsync(Ds);
        var (attempt, error) = await repo.StartAsync(candidate, Ds, original?.AccessCode, "same-device");
        Assert(attempt.HasValue, error ?? "attempt missing");
        var id = attempt!.Value;
        var view = (await repo.GetAttemptAsync(candidate, id))!;
        var question = view.Questions.Last();
        var response = Write(question, "Saved locally during the outage", 100);
        time.Advance(TimeSpan.FromMinutes(92));
        await repo.AutoSubmitDueAsync();
        Assert(!(await repo.SaveResponsesAsync(candidate, id, [response])).Ok, "a closed official record rejects ordinary writes");
        Assert(!await repo.SaveRecoveryAsync(candidate, id, "other-session", [response]), "another session cannot overwrite recovery");
        Assert(await repo.SaveRecoveryAsync(candidate, id, "same-device", [response]), "offline copy delivered");
        Assert(await repo.SaveRecoveryAsync(candidate, id, "same-device", [response]), "delivery can be retried");
        var links = await repo.GetRecoveryLinksAsync(Ds);
        Assert(links[id].Count == 1, "duplicate delivery stored once");
        Assert((await repo.GetReceiptAsync(candidate, id))!.Questions.All(q => !q.Answered), "original submission unchanged");
    }

    private async Task WorkstationSeating()
    {
        var (repo, time) = await Fresh();
        var hall = await repo.CreateHallAsync("Controlled Lab", "Test Block", 4);
        var seats = await repo.GetSeatPlansAsync(hall, null);
        var tokens = Enumerable.Range(1, 4).Select(i => new string((char)('a' + i), 64)).ToArray();
        for (var i = 0; i < seats.Count; i++)
        {
            Assert(await repo.RegisterWorkstationAsync(tokens[i], $"Station {i + 1}", "macOS", "1.2") is not null, "a new computer registers itself as pending");
            var code = await repo.IssueDeviceEnrollmentAsync("Admin");
            var device = await repo.RegisterWorkstationAsync(tokens[i], $"Station {i + 1}", "macOS", "1.2", code);
            Assert(device.HasValue && await repo.LinkWorkstationAsync(seats[i].Id, device, "Admin"), "registration and approval recorded");
            Assert(await repo.RegisterWorkstationAsync("not-a-token", "Bad", "macOS", "1.2", code) is null, "a malformed device token is rejected");
        }
        await repo.CreateSubjectsAsync(["Testing"], "test");
        await repo.SetSubjectExaminerAsync((await repo.GetSubjectInfosAsync()).First(x => x.Name == "Testing").Id, DemoIds.Examiner, "test");
        var people = (await repo.GetCandidatesAsync()).Take(5).Select(c => c.Id).ToArray();
        var q = (await repo.GetExamQuestionIdsAsync(Ds)).Take(2).ToArray();
        var exam = new Exam(Guid.NewGuid(), "SEAT-CHECK", "Seating check", "Testing", ExamStatus.Scheduled,
            time.Now.AddMinutes(5), TimeSpan.FromMinutes(20), 2, DemoIds.Examiner, hall, "Practice");
        try
        {
            await repo.PublishExamAsync(exam, q, people, true, true, true, true, true, "SEAT-CHECK");
            throw new Exception("overbooking allowed");
        }
        catch (ArgumentException) { }
        await repo.PublishExamAsync(exam, q, people[..4], true, true, true, true, true, "SEAT-CHECK");
        Assert((await repo.GetSeatPlansAsync(hall, exam.Id)).All(s => s.Candidate != null && s.Connection == "Connected"), "all four roll numbers allocated to connected seats");
        time.Advance(TimeSpan.FromMinutes(5));
        Assert((await repo.GetWorkstationsAsync()).All(d => !d.Online), "stale device connections show offline");
        await repo.RegisterWorkstationAsync(tokens[0], "Station 1", "macOS", "1.2");
        Assert((await repo.StartAsync(people[0], exam.Id, "SEAT-CHECK", "session", deviceToken: tokens[1])).AttemptId is null, "candidate cannot start on a different seat");
        Assert((await repo.StartAsync(people[0], exam.Id, "SEAT-CHECK", "session", deviceToken: tokens[0])).AttemptId is not null, "assigned connected device starts");
    }

    private async Task RepeatImport()
    {
        var (repo, _) = await Fresh();
        var question = new Question(Guid.NewGuid(), "What is 5 plus 2?", QuestionType.Numeric, 2, "Practice", "Arithmetic", "Foundation", [], AcceptedAnswers: ["7"]);
        var a = await repo.ImportQuestionSetAsync([question], null);
        var b = await repo.ImportQuestionSetAsync([question with { Id = Guid.NewGuid() }], null);
        Assert(a.Added == 1 && b.Added == 0 && a.QuestionIds.SequenceEqual(b.QuestionIds), "duplicate reused");
    }

    private Task AccountWorkbook()
    {
        var file = CredentialWorkbook.Create(new User(Guid.NewGuid(), "=Demo Name", "demo@example.test", Role.Student, CandidateNumber: "0012"),
            "generated-example", "https://example.test");
        using var archive = new System.IO.Compression.ZipArchive(new MemoryStream(file));
        using var reader = new StreamReader(archive.GetEntry("xl/worksheets/sheet1.xml")!.Open());
        var worksheet = reader.ReadToEnd();
        Assert(worksheet.Contains("0012") && worksheet.Contains("inlineStr") && !worksheet.Contains("<f>"), "numbers and labels are literal text");
        return Task.CompletedTask;
    }

    private const string DeviceToken = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef";

    private static async Task<(ExamRepository Repo, ManualTime Time, string Proof)> SyncReady(bool approve = false)
    {
        var (repo, time) = await Fresh();
        await repo.InitializeSyncAccountAsync();
        var device = await repo.RegisterWorkstationAsync(DeviceToken, "PC-01", "macOS", "1.4");
        if (approve)
        {
            var hall = await repo.CreateHallAsync("Offline Lab", "Block", 1);
            Assert(await repo.LinkWorkstationAsync((await repo.GetSeatPlansAsync(hall, null))[0].Id, device, "Admin"), "computer approved");
        }
        var package = (await repo.GetOfflinePackageAsync(await LoginId(repo, "024"), DeviceToken))!;
        return (repo, time, package.UploadProof);
    }

    private async Task OfflinePackage()
    {
        var (repo, time) = await Fresh();
        await repo.InitializeSyncAccountAsync();
        Assert(await repo.VerifySyncAccountAsync("upload", "upload1234"), "upload account signs in");
        Assert(!await repo.VerifySyncAccountAsync("upload", "wrong"), "wrong upload password refused");
        var cand = await LoginId(repo, "024");
        Assert(await repo.GetOfflinePackageAsync(cand, DeviceToken) is null, "unknown computer gets nothing");
        var device = await repo.RegisterWorkstationAsync(DeviceToken, "PC-01", "macOS", "1.4");
        var package = (await repo.GetOfflinePackageAsync(cand, DeviceToken))!;
        var ds = package.Tests.Single(t => t.ExamId == Ds);
        Assert(ds.Questions is { Count: 12 }, "the open DS test is included");
        Assert(ds.CodeHash == ExamRepository.OfflineCodeHash(package.CodeSalt, "ds-mid-26"), "code hash matches, case-insensitive");
        Assert(package.Tests.Single(t => t.ExamId == Alg).Questions is null && !package.ApprovedComputer, "an unapproved computer gets no upcoming questions");
        var json = System.Text.Json.JsonSerializer.Serialize(package);
        Assert(!json.Contains("IsCorrect", StringComparison.OrdinalIgnoreCase) && !json.Contains("Accepted", StringComparison.OrdinalIgnoreCase), "no answer keys");
        var hall = await repo.CreateHallAsync("Offline Lab", "Block", 1);
        await repo.LinkWorkstationAsync((await repo.GetSeatPlansAsync(hall, null))[0].Id, device, "Admin");
        var approved = (await repo.GetOfflinePackageAsync(cand, DeviceToken))!;
        Assert(approved.ApprovedComputer && approved.Tests.Single(t => t.ExamId == Alg).Questions is { Count: 4 }, "an approved computer gets upcoming tests");
        Assert(approved.UploadProof == package.UploadProof && approved.UploadProof.Length == 64, "stable proof for this student on this computer");
        var other = (await repo.GetOfflinePackageAsync(await LoginId(repo, "025"), DeviceToken))!;
        Assert(other.UploadProof != package.UploadProof, "each student has their own proof");
        time.Advance(TimeSpan.FromDays(30));
        var later = (await repo.GetOfflinePackageAsync(cand, DeviceToken))!;
        Assert(later.Tests.All(t => t.Questions is null && t.CodeHash is null), "closed tests carry no questions");
    }

    private async Task OfflineAttemptUpload()
    {
        var (repo, time, proof) = await SyncReady();
        var cand = await LoginId(repo, "024");
        var questions = (await repo.GetOfflinePackageAsync(cand, DeviceToken))!.Tests.Single(t => t.ExamId == Ds).Questions!;
        var mcq = questions.First(q => q.Options.Count > 0);
        var localId = Guid.NewGuid();
        var started = repo.NowMs;
        time.Advance(TimeSpan.FromMinutes(10));
        var input = new ExamRepository.ResponseInput(mcq.Id, [mcq.Options[0].Id], null, true, repo.NowMs);
        var forged = await repo.UploadOfflineAsync(DeviceToken, new("024", Ds, localId, started, repo.NowMs, true, [input], [], null, new string('0', 64)));
        Assert(!forged.Ok && (await repo.GetMonitorAsync(Ds)).Single(r => r.CandidateId == cand).AttemptId is null, "an upload without the student's proof is refused");
        var stolen = await repo.UploadOfflineAsync(DeviceToken, new("025", Ds, localId, started, repo.NowMs, true, [input], [], null, proof));
        Assert(!stolen.Ok, "one student's proof cannot upload for another student");
        var result = await repo.UploadOfflineAsync(DeviceToken, new("024", Ds, localId, started, repo.NowMs, true, [input],
            [new("focus-lost", "Left the window", repo.NowMs)], new(new string('a', 64), 1000, 0.2, 900, started), proof));
        Assert(result is { Ok: true, Status: "submitted" } && result.AttemptId == localId, result.Message);
        Assert(result.ReceiptCode is { Length: 10 }, "receipt issued");
        var row = (await repo.GetMonitorAsync(Ds)).Single(r => r.CandidateId == cand);
        Assert(row.State == "Submitted" && row.Answered == 1, "attempt submitted with the offline answer");
        var events = await repo.GetEventsAsync(Ds, cand);
        Assert(events.Any(e => e.Type == "Started offline") && events.Any(e => e.Type == "Submitted offline") && events.Any(e => e.Summary.Contains("recorded offline")), "offline events recorded");
        var again = await repo.UploadOfflineAsync(DeviceToken, new("024", Ds, localId, started, repo.NowMs, true, [input], [], null, proof));
        Assert(again is { Ok: true, Status: "current" }, "repeat upload is idempotent: " + again.Status);
        var otherDevice = new string('f', 64);
        await repo.RegisterWorkstationAsync(otherDevice, "PC-02", "macOS", "1.4");
        var moved = await repo.UploadOfflineAsync(otherDevice, new("024", Ds, localId, started, null, true, [input], [], null, proof));
        Assert(!moved.Ok, "a proof only works on the computer it was issued to");
    }

    private async Task OfflineUploadMerges()
    {
        var (repo, _, proof) = await SyncReady();
        var (cand, attempt, view) = await Started(repo);
        var essay = view.Questions.First(q => q.Type == "Essay");
        await repo.SaveResponsesAsync(cand, attempt, [Write(essay, "online", 50)]);
        var older = await repo.UploadOfflineAsync(DeviceToken, new("024", Ds, attempt, 0, null, false, [Write(essay, "stale", 40)], [], null, proof));
        Assert(older is { Ok: true, Status: "saved" }, older.Message);
        Assert((await repo.GetAttemptAsync(cand, attempt))!.Responses.Single(r => r.QuestionId == essay.Id).Text == "online", "older offline edit ignored");
        await repo.UploadOfflineAsync(DeviceToken, new("024", Ds, attempt, 0, null, false, [Write(essay, "offline newer", 60)], [], null, proof));
        Assert((await repo.GetAttemptAsync(cand, attempt))!.Responses.Single(r => r.QuestionId == essay.Id).Text == "offline newer", "newer offline edit applied");
        await repo.SubmitAsync(attempt, automatic: false, candidateId: cand);
        var late = await repo.UploadOfflineAsync(DeviceToken, new("024", Ds, attempt, 0, null, false, [Write(essay, "after submit", 70)], [], null, proof));
        Assert(late is { Ok: true, Status: "recovered" }, late.Status);
        Assert((await repo.GetRecoveryLinksAsync(Ds)).GetValueOrDefault(attempt) is { Count: 1 }, "late copy kept for review");
        Assert((await repo.GetMonitorAsync(Ds)).Single(r => r.CandidateId == cand).State == "Submitted", "official submission untouched");
    }

    private async Task SingleSession()
    {
        var (repo, time) = await Fresh();
        var cand = await LoginId(repo, "024");
        Assert(await repo.ClaimSessionAsync(cand, "s1", null, "browseraaaaaaaaaaaaa", "1.1.1.1") is null, "first computer signs in");
        Assert(await repo.ClaimSessionAsync(cand, "s2", null, "browserbbbbbbbbbbbbb", "2.2.2.2") is not null, "second computer refused while the first is active");
        Assert(await repo.ClaimSessionAsync(cand, "s3", null, "browseraaaaaaaaaaaaa", "1.1.1.1") is null, "the same browser may sign in again");
        time.Advance(TimeSpan.FromMinutes(4));
        Assert(await repo.ClaimSessionAsync(cand, "s4", null, "browserbbbbbbbbbbbbb", "2.2.2.2") is null, "an idle session can be replaced");
        var (attempt, _) = await repo.StartAsync(cand, Ds, "DS-MID-26", "s4");
        Assert(attempt is not null, "test started");
        Assert(await repo.SubmitOnLogoutAsync(cand, "s4") == 1, "logging out submits the open test");
        Assert((await repo.GetMonitorAsync(Ds)).Single(r => r.CandidateId == cand).State.Contains("ubmit"), "monitor shows it submitted");
    }

    private async Task AttendanceGate()
    {
        var (repo, _) = await Fresh();
        await repo.SetAttendanceRequiredAsync(Ds, true);
        var a = await LoginId(repo, "024"); var b = await LoginId(repo, "025");
        Assert((await repo.StartAsync(a, Ds, "WRONG")).Error?.StartsWith(ExamRepository.PendingPrefix) != true, "the code is still checked first");
        Assert((await repo.StartAsync(a, Ds, "DS-MID-26")).Error?.StartsWith(ExamRepository.PendingPrefix) == true, "not present: waits");
        await repo.MarkAttendanceAsync(Ds, [a], ExamRepository.Present, "Inv");
        await repo.MarkAttendanceAsync(Ds, [b], ExamRepository.Absent, "Inv");
        Assert((await repo.StartAsync(a, Ds, "DS-MID-26")).Error?.StartsWith(ExamRepository.PendingPrefix) == true, "present but Start exam not pressed: waits");
        var (given, notPresent) = await repo.StartExamForPresentAsync(Ds, "Inv");
        Assert(given >= 1 && notPresent >= 1, $"start exam gives present students access (given {given}, not present {notPresent})");
        var (attempt, error) = await repo.StartAsync(a, Ds, "DS-MID-26", "s1");
        Assert(attempt is not null, error ?? "present student starts without a per-student approval");
        Assert((await repo.StartAsync(b, Ds, "DS-MID-26")).AttemptId is null, "absent student stays out");
        await repo.SetAccessAsync(Ds, [a], false, "Inv");
        Assert((await repo.CheckSessionAsync(a, attempt!.Value, "s1"))?.StartsWith("BLOCKED") == true, "blocked mid-test");
        await repo.UnblockAccessAsync(Ds, a, "Inv");
        Assert(await repo.CheckSessionAsync(a, attempt.Value, "s1") is null, "unblocked continues");
    }

    private async Task GroupsAndScope()
    {
        var (repo, _) = await Fresh();
        var n = await repo.SplitExamIntoGroupsAsync(Ds, 2, "Admin");
        var groups = (await repo.GetGroupsAsync()).Where(g => g.ExamId == Ds).ToList();
        Assert(n == 2 && groups.Count == 2, "two groups made");
        Assert(groups[0].MemberIds.Intersect(groups[1].MemberIds).Count() == 0, "no student in two groups of one test");
        var staff = (await repo.GetInvigilatorsAsync()).First(x => x.Role == Role.Invigilator).Id;
        await repo.SaveGroupAsync(groups[0].Id, groups[0].Name, groups[0].MemberIds, [staff], "Admin", Ds);
        var (whole, inGroups) = await repo.GetInvigilatorScopeAsync(staff);
        Assert(!whole.Contains(Ds) && inGroups.TryGetValue(Ds, out var set) && set.SetEquals(groups[0].MemberIds), "invigilator sees their group only");
        Assert(await repo.CanSeeStudentAsync(staff, groups[0].MemberIds[0]) && !await repo.CanSeeStudentAsync(staff, groups[1].MemberIds[0]), "student pages follow the group");
    }

    private async Task PerStudentRelease()
    {
        var (repo, _) = await Fresh();
        var (cand, attempt, v) = await Started(repo);
        await repo.SaveResponsesAsync(cand, attempt, AllCorrect(v));
        await repo.SubmitAsync(attempt, false, cand);
        var early = (await repo.GetCandidateResultAsync(cand, attempt))!;
        Assert(!early.Released && early.McqScore > 0, "MCQ score is ready on submit");
        Assert(await repo.ReleaseAttemptAsync(attempt) is not null, "cannot release before written answers are marked");
        await repo.SetMarkAsync(attempt, v.Questions[10].Id, 3, null);
        await repo.SetMarkAsync(attempt, v.Questions[11].Id, 7, null);
        Assert(await repo.ReleaseAttemptAsync(attempt) is null, "released for this student");
        Assert((await repo.GetCandidateResultAsync(cand, attempt))!.Released, "student sees the full result");
    }

    private async Task EndTime()
    {
        var (repo, _) = await Fresh();
        var (cand, _, _) = await Started(repo);
        var exam = (await repo.GetTestsAsync(cand)).Single(t => t.ExamId == Ds);
        var later = await repo.SetEndTimeAsync(Ds, cand, exam.DeadlineMs + 10 * 60_000, "Inv");
        var earlier = await repo.SetEndTimeAsync(Ds, cand, exam.DeadlineMs - 10 * 60_000, "Inv");
        Assert(later > earlier && later - earlier >= 19 * 60_000, "end time moves both ways");
    }

    private async Task FetchLatest()
    {
        var (repo, _, proof) = await SyncReady();
        var (cand, attempt, view) = await Started(repo);
        var none = await repo.RequestFetchAsync(Ds, cand, "Admin");
        Assert(none.StartsWith("There is no", StringComparison.Ordinal), "nothing to fetch without un-uploaded data");
        await repo.ReportManifestAsync(DeviceToken, [new("024", Ds, attempt, 3, repo.NowMs, false, "bad")]);
        Assert(!(await repo.GetSyncStatusAsync(Ds)).ContainsKey(cand), "a report without the student's proof is ignored");
        var fetch = await repo.ReportManifestAsync(DeviceToken, [new("024", Ds, attempt, 3, repo.NowMs, false, proof)]);
        Assert(fetch is { Count: 0 }, "no request yet");
        var status = (await repo.GetSyncStatusAsync(Ds))[cand];
        Assert(status.Pending == 3 && status.Device == "PC-01", "pending answers reported");
        var message = await repo.RequestFetchAsync(Ds, cand, "Admin");
        Assert(message.Contains("PC-01"), message);
        fetch = await repo.ReportManifestAsync(DeviceToken, [new("024", Ds, attempt, 3, repo.NowMs, false, proof)]);
        Assert(fetch is [var asked] && asked == attempt, "computer receives the fetch request");
        var essay = view.Questions.First(q => q.Type == "Essay");
        await repo.UploadOfflineAsync(DeviceToken, new("024", Ds, attempt, 0, null, false, [Write(essay, "from the computer", 90)], [], null, proof));
        status = (await repo.GetSyncStatusAsync(Ds))[cand];
        Assert(status is { Pending: 0, FetchRequestedMs: null, LastUploadMs: not null }, "upload clears the request");
        fetch = await repo.ReportManifestAsync(DeviceToken, []);
        Assert(fetch is { Count: 0 }, "nothing left to fetch");
    }
}
