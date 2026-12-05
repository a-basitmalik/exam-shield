using ExamShield.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

/// Opt-in (EXAMSHIELD_DEMO_MODE=1) test environment: known demo logins, fresh test windows
/// and a showcase of submitted / auto-submitted / working / offline candidates.
/// Runs at every start, so the two demo tests are always open or opening soon.
public static class DemoMode
{
    public static bool Enabled => Environment.GetEnvironmentVariable("EXAMSHIELD_DEMO_MODE") == "1";

    public static async Task ApplyAsync(IDbContextFactory<ExamDbContext> factory, TimeProvider time)
    {
        await using var db = await factory.CreateDbContextAsync();
        var now = time.GetUtcNow().ToUnixTimeMilliseconds();

        var staffHash = ExamRepository.HashPin(Seeder.DemoStaffPassword);
        foreach (var s in await db.Staff.Where(s => s.Email.EndsWith("@examshield.demo")).ToListAsync()) { s.PasswordHash = staffHash; s.Active = true; }
        var pinHash = ExamRepository.HashPin(Seeder.DemoPin);
        foreach (var c in await db.Candidates.Where(c => c.Email.EndsWith("@examshield.demo") && c.Number != "ES-PILOT").ToListAsync()) { c.PinHash = pinHash; c.Active = true; }

        var ds = await db.Exams.SingleOrDefaultAsync(e => e.Code == "DS-MID-26");
        var alg = await db.Exams.SingleOrDefaultAsync(e => e.Code == "ALG-QZ-04");
        if (ds is null || alg is null) { await db.SaveChangesAsync(); return; }

        var ids = new[] { ds.Id, alg.Id };
        var attemptIds = await db.Attempts.Where(a => ids.Contains(a.ExamId)).Select(a => a.Id).ToListAsync();
        db.Responses.RemoveRange(db.Responses.Where(r => attemptIds.Contains(r.AttemptId)));
        db.SubmissionArchives.RemoveRange(db.SubmissionArchives.Where(a => attemptIds.Contains(a.AttemptId)));
        db.DraftRecoveries.RemoveRange(db.DraftRecoveries.Where(a => attemptIds.Contains(a.AttemptId)));
        db.Events.RemoveRange(db.Events.Where(e => ids.Contains(e.ExamId)));
        db.Attempts.RemoveRange(db.Attempts.Where(a => ids.Contains(a.ExamId)));

        (ds.Status, ds.StartsAtMs, ds.DurationMinutes, ds.AccessCode) = ((int)ExamStatus.Running, now - 2 * 60_000, 240, ds.Code);
        (alg.Status, alg.StartsAtMs, alg.DurationMinutes, alg.AccessCode) = ((int)ExamStatus.Scheduled, now + 20 * 60_000, 60, alg.Code);
        await db.SaveChangesAsync();

        // Showcase candidates on the midterm: 010-012 submitted, 013 auto-submitted, 014-015 working, 016 offline.
        var questions = await db.ExamQuestions.Where(q => q.ExamId == ds.Id).OrderBy(q => q.Order).Select(q => q.QuestionId).ToListAsync();
        var bank = await db.Questions.Where(q => questions.Contains(q.Id)).ToDictionaryAsync(q => q.Id);
        var people = await db.Candidates.Where(c => new[] { "010", "011", "012", "013", "014", "015", "016" }.Contains(c.Number)).ToListAsync();
        foreach (var p in people)
        {
            var n = int.Parse(p.Number);
            var done = n <= 13;
            var attempt = new AttemptRow
            {
                Id = Guid.NewGuid(), ExamId = ds.Id, CandidateId = p.Id, SessionId = "demo-" + p.Number,
                Status = n <= 12 ? (int)AttemptStatus.Submitted : n == 13 ? (int)AttemptStatus.AutoSubmitted : (int)AttemptStatus.InProgress,
                StartedMs = now - (done ? 40 : 12) * 60_000, LastSeenMs = n == 16 ? now - 5 * 60_000 : now - 10_000,
            };
            if (done)
            {
                attempt.SubmittedMs = now - (n * 60_000 % 600_000) - 60_000; attempt.SubmitCount = 1;
                attempt.ReceiptCode = Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(attempt.Id.ToString())))[..10];
            }
            db.Attempts.Add(attempt);
            var take = done ? questions.Count - (n == 13 ? 4 : 0) : (n == 14 ? 5 : 3);
            for (var i = 0; i < take && i < questions.Count; i++)
            {
                var q = bank[questions[i]];
                var options = ExamRepository.OptionIds(q);
                var isChoice = options.Count > 0;
                db.Responses.Add(new ResponseRow
                {
                    AttemptId = attempt.Id, QuestionId = q.Id, UpdatedMs = now - 60_000, ClientVersion = 1, Flagged = i == 2 && n % 2 == 0,
                    SelectedJson = options.Count > 0 ? System.Text.Json.JsonSerializer.Serialize(new[] { options[(i + n) % options.Count] }) : "[]",
                    Text = options.Count == 0 ? "A stack is last-in first-out; a queue is first-in first-out." : null,
                });
            }
        }
        db.Events.Add(new EventRow { Id = Guid.NewGuid(), ExamId = ds.Id, AttemptId = null, Severity = (int)IncidentSeverity.Attention, Type = "Demo", Summary = "Demo: candidate 016 lost connection for 5 minutes.", AtMs = now - 4 * 60_000 });
        await db.SaveChangesAsync();
    }
}
