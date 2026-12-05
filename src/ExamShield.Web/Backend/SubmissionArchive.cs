using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExamShield.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

public sealed partial class ExamRepository
{
    public sealed record ArchivedAnswer(int Number, string Question, string Answer, bool Bookmarked);
    public sealed record ArchivedSubmission(string Candidate, string RollNumber, string Exam, string ExamCode,
        string Receipt, long SubmittedMs, bool Automatic, IReadOnlyList<ArchivedAnswer> Answers);
    public static List<Guid> OptionIds(QuestionRow q) => Options(q).Select(o => o.Id).ToList();
    public sealed record ArchiveLink(Guid Id, Guid AttemptId, int Revision, bool Ready);

    private static async Task AddArchiveAsync(ExamDbContext db, AttemptRow attempt, ExamRow exam)
    {
        var person = await db.Candidates.SingleAsync(c => c.Id == attempt.CandidateId);
        var questions = await (from link in db.ExamQuestions join question in db.Questions on link.QuestionId equals question.Id
                               where link.ExamId == exam.Id orderby link.Order select question).ToListAsync();
        var responses = await db.Responses.Where(r => r.AttemptId == attempt.Id).ToDictionaryAsync(r => r.QuestionId);
        var answers = questions.Select((q, i) =>
        {
            var response = responses.GetValueOrDefault(q.Id);
            var answer = response is null ? "" : PlainText(response.Text);
            if (response is not null && q.Type is (int)QuestionType.SingleChoice or (int)QuestionType.MultipleChoice or (int)QuestionType.TrueFalse)
            {
                var chosen = Selected(response);
                answer = string.Join(", ", Options(q).Where(o => chosen.Contains(o.Id)).Select(o => o.Text));
            }
            return new ArchivedAnswer(i + 1, q.Stem, answer, response?.Flagged == true);
        }).ToArray();
        var snapshot = new ArchivedSubmission(person.Name, person.Number, exam.Title, exam.Code,
            attempt.ReceiptCode!, attempt.SubmittedMs!.Value, attempt.Status == (int)AttemptStatus.AutoSubmitted, answers);
        db.SubmissionArchives.Add(new SubmissionArchiveRow
        {
            Id = Guid.NewGuid(), AttemptId = attempt.Id, Revision = attempt.SubmitCount,
            SnapshotJson = JsonSerializer.Serialize(snapshot, Json)
        });
    }

    public Task<int> BackfillSubmissionArchivesAsync() => Write(async db =>
    {
        var older = await db.Attempts.Where(a => a.ReceiptCode != null && a.SubmittedMs != null &&
                (a.Status == (int)AttemptStatus.Submitted || a.Status == (int)AttemptStatus.AutoSubmitted) &&
                !db.SubmissionArchives.Any(s => s.AttemptId == a.Id && s.Revision == a.SubmitCount))
            .Take(20).ToListAsync();
        foreach (var attempt in older)
        {
            var exam = await db.Exams.SingleAsync(e => e.Id == attempt.ExamId);
            await AddArchiveAsync(db, attempt, exam);
        }
        return older.Count;
    });

    public Task<List<SubmissionArchiveRow>> GetPendingPdfsAsync() => Read(db =>
        db.SubmissionArchives.AsNoTracking().Where(a => a.Pdf == null).Take(12).ToListAsync());

    public Task StorePdfAsync(Guid archiveId, byte[] pdf) => Write(async db =>
    {
        var archive = await db.SubmissionArchives.FindAsync(archiveId);
        if (archive is not null) archive.Pdf ??= pdf;
        return 0;
    });

    public Task<List<ArchiveLink>> GetArchiveLinksAsync(Guid examId) => Read(db =>
        (from a in db.Attempts join s in db.SubmissionArchives on a.Id equals s.AttemptId
         where a.ExamId == examId
         orderby s.Revision descending
         select new ArchiveLink(s.Id, s.AttemptId, s.Revision, s.Pdf != null)).ToListAsync());

    public Task<SubmissionArchiveRow?> ReadArchiveAsync(Guid id) => Read(db =>
        db.SubmissionArchives.AsNoTracking().SingleOrDefaultAsync(s => s.Id == id));

    public Task<bool> SaveRecoveryAsync(Guid candidateId, Guid attemptId, string sessionId, ResponseInput[] responses) => Write(async db =>
    {
        if (responses.Length is < 1 or > 200) return false;
        var attempt = await db.Attempts.FindAsync(attemptId);
        if (attempt is null || attempt.CandidateId != candidateId || attempt.SessionId != sessionId ||
            attempt.Status != (int)AttemptStatus.AutoSubmitted) return false;
        var valid = await db.ExamQuestions.Where(eq => eq.ExamId == attempt.ExamId).Select(eq => eq.QuestionId).ToListAsync();
        if (responses.Select(r => r.QuestionId).Distinct().Count() != responses.Length ||
            responses.Any(r => !valid.Contains(r.QuestionId) || (r.Text?.Length ?? 0) > 200_000 ||
                (r.Selected?.Length ?? 0) > 50)) return false;
        var json = JsonSerializer.Serialize(responses.OrderBy(r => r.QuestionId), Json);
        if (Encoding.UTF8.GetByteCount(json) > 2_000_000) return false;
        var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
        if (await db.DraftRecoveries.AnyAsync(r => r.AttemptId == attemptId && r.Digest == digest)) return true;
        if (await db.DraftRecoveries.CountAsync(r => r.AttemptId == attemptId) >= 5) return false;
        db.DraftRecoveries.Add(new DraftRecoveryRow
        {
            Id = Guid.NewGuid(), AttemptId = attemptId, Digest = digest, ReceivedMs = NowMs, ResponsesJson = json,
        });
        AddEvent(db, attempt.ExamId, attempt.Id, candidateId, IncidentSeverity.Attention, "Offline work recovered",
            "An offline JSON copy arrived after automatic submission and is available for staff review.", NowMs, "Open");
        return true;
    });

    public Task<Dictionary<Guid, List<Guid>>> GetRecoveryLinksAsync(Guid examId) => Read(async db =>
    {
        var rows = await (from r in db.DraftRecoveries join a in db.Attempts on r.AttemptId equals a.Id
                          where a.ExamId == examId orderby r.ReceivedMs descending
                          select new { r.Id, r.AttemptId }).ToListAsync();
        return rows.GroupBy(r => r.AttemptId).ToDictionary(g => g.Key, g => g.Select(r => r.Id).ToList());
    });

    public Task<DraftRecoveryRow?> ReadRecoveryAsync(Guid id) => Read(db => db.DraftRecoveries.AsNoTracking().SingleOrDefaultAsync(r => r.Id == id));
}
