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
        await Run("tests list shows open and upcoming states", TestList);
        await Run("an upcoming test cannot be started; the code is checked", StartRules);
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
        await Run("released results show marks, answers and keys to the candidate", CandidateResult);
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
        var (attempt, error) = await repo.StartAsync(cand, Ds, null);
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
        Assert((await repo.StartAsync(cand, Alg, "ALG4")).AttemptId is null, "not open yet");
        time.Advance(TimeSpan.FromMinutes(21));
        Assert((await repo.StartAsync(cand, Alg, "WRONG")).AttemptId is null, "wrong code refused");
        Assert((await repo.StartAsync(cand, Alg, "alg4")).AttemptId is not null, "code is case-insensitive");
    }

    private async Task NoKeys()
    {
        var (repo, _) = await Fresh();
        var (_, _, view) = await Started(repo);
        var json = System.Text.Json.JsonSerializer.Serialize(view, ExamRepository.Json);
        Assert(!json.Contains("isCorrect", StringComparison.OrdinalIgnoreCase) && !json.Contains("accepted", StringComparison.OrdinalIgnoreCase), "no keys in the payload");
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
        await repo.ReopenAsync(attempt, "Invigilator");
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
        var (attempt, _) = await repo.StartAsync(cand, Ds, null, "session-1");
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
        var (attempt, _) = await repo.StartAsync(cand, Ds, null, "laptop");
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
        Assert(await repo.GetCandidateResultAsync(cand, attempt) is null, "hidden before release");
        await repo.SetMarkAsync(attempt, v.Questions[10].Id, 3, "Good example");
        await repo.SetMarkAsync(attempt, v.Questions[11].Id, 7, null);
        await repo.ReleaseResultsAsync(Ds);
        var res = (await repo.GetCandidateResultAsync(cand, attempt))!;
        Assert(res.Score == 31 && res.Items.Count == 12, $"score 31, got {res.Score}");
        Assert(res.Items[0].YourAnswer == "Queue" && res.Items[0].CorrectAnswer == "Queue", "answer and key shown");
        Assert(res.Items[10].Comment == "Good example", "marker comment shown");
    }
}
