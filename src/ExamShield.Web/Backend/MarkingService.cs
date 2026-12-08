using System.Text.RegularExpressions;
using ExamShield.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

/// Marking workspace data, the originality index and the candidate's released result.
public sealed partial class ExamRepository
{
    // ================================================================== marking grid
    public sealed record GridQuestion(Guid Id, int Number, string Type, int Marks, string Stem, bool AutoMarked);
    public sealed record GridCell(double? Awarded, bool Answered);
    public sealed record GridRow(Guid AttemptId, string Number, string Name, string Status, IReadOnlyDictionary<Guid, GridCell> Cells);
    public sealed record MarkingGrid(Guid ExamId, string Code, string Title, IReadOnlyList<GridQuestion> Questions, IReadOnlyList<GridRow> Rows)
    {
        public int ToMark => Rows.Sum(r => Questions.Count(q => !q.AutoMarked && r.Cells.TryGetValue(q.Id, out var c) && c.Awarded is null));
        public int ManualTotal => Rows.Count * Questions.Count(q => !q.AutoMarked);
    }

    public Task<MarkingGrid?> GetMarkingGridAsync(Guid examId) => Read(async db =>
    {
        var exam = await db.Exams.FirstOrDefaultAsync(e => e.Id == examId);
        if (exam is null) return null;
        var qs = await (from eq in db.ExamQuestions join q in db.Questions on eq.QuestionId equals q.Id
                        where eq.ExamId == examId orderby eq.Order select q).ToListAsync();
        var attempts = await (from a in db.Attempts join c in db.Candidates on a.CandidateId equals c.Id
                              where a.ExamId == examId && a.Status != (int)AttemptStatus.InProgress
                              orderby c.Number select new { a, c }).ToListAsync();
        var ids = attempts.Select(x => x.a.Id).ToList();
        var rs = await db.Responses.Where(r => ids.Contains(r.AttemptId)).ToListAsync();
        var gq = qs.Select((q, i) => new GridQuestion(q.Id, i + 1, ((QuestionType)q.Type).ToString(), q.Marks, q.Stem, IsAutoMarked((QuestionType)q.Type, Accepted(q)))).ToList();
        var rows = attempts.Select(x => new GridRow(x.a.Id, x.c.Number, x.c.Name, StatusName(x.a.Status), qs.ToDictionary(q => q.Id, q =>
        {
            var r = rs.FirstOrDefault(r => r.AttemptId == x.a.Id && r.QuestionId == q.Id);
            var answered = r is not null && IsAnswered((QuestionType)q.Type, Selected(r), r.Text);
            var auto = IsAutoMarked((QuestionType)q.Type, Accepted(q));
            return new GridCell(r?.Awarded ?? (auto || !answered ? 0 : null), answered);
        }))).ToList();
        return new MarkingGrid(exam.Id, exam.Code, exam.Title, gq, rows);
    });

    // ================================================================== originality index
    public sealed record OriginalitySource(int Index, string Label, double Percent);
    public sealed record OriginalitySpan(int Start, int End, int Source);
    public sealed record OriginalityReport(string Text, double Percent, int Words, int Compared, IReadOnlyList<OriginalitySource> Sources, IReadOnlyList<OriginalitySpan> Spans);

    public const int ShingleWords = 5;
    [GeneratedRegex(@"[\p{L}\p{N}]+")] private static partial Regex WordRx();

    /// Compares one written answer with every other candidate's answer to the same
    /// question in this test, five words at a time, and marks the passages they share.
    public Task<OriginalityReport?> GetOriginalityAsync(Guid attemptId, Guid questionId) => Read(async db =>
    {
        var a = await db.Attempts.FirstOrDefaultAsync(x => x.Id == attemptId);
        if (a is null) return null;
        var mine = await db.Responses.FirstOrDefaultAsync(r => r.AttemptId == attemptId && r.QuestionId == questionId);
        var text = PlainText(mine?.Text);
        var others = await (from r in db.Responses join at in db.Attempts on r.AttemptId equals at.Id join c in db.Candidates on at.CandidateId equals c.Id
                            where at.ExamId == a.ExamId && r.QuestionId == questionId && r.AttemptId != attemptId && r.Text != null
                            select new { c.Number, c.Name, r.Text }).ToListAsync();
        return Compare(text, others.Select(o => ($"Candidate {o.Number}", PlainText(o.Text))).ToList());
    });

    public static OriginalityReport Compare(string text, IReadOnlyList<(string Label, string Text)> others)
    {
        var words = WordRx().Matches(text).Select(m => (m.Index, End: m.Index + m.Length, W: m.Value.ToLowerInvariant())).ToList();
        if (words.Count < ShingleWords) return new OriginalityReport(text, 0, words.Count, others.Count, [], []);
        string Key(IReadOnlyList<string> w, int i) => string.Join(' ', w.Skip(i).Take(ShingleWords));
        var sets = others.Select(o =>
        {
            var w = WordRx().Matches(o.Text).Select(m => m.Value.ToLowerInvariant()).ToList();
            var set = new HashSet<string>();
            for (var i = 0; i + ShingleWords <= w.Count; i++) set.Add(Key(w, i));
            return set;
        }).ToList();
        var owner = new int[words.Count];
        Array.Fill(owner, -1);
        var mineW = words.Select(w => w.W).ToList();
        for (var i = 0; i + ShingleWords <= words.Count; i++)
        {
            var key = Key(mineW, i);
            var src = sets.FindIndex(s => s.Contains(key));
            if (src < 0) continue;
            for (var k = i; k < i + ShingleWords; k++) if (owner[k] < 0) owner[k] = src;
        }
        var matched = owner.Count(o => o >= 0);
        var sources = owner.Where(o => o >= 0).GroupBy(o => o)
            .Select(g => new OriginalitySource(g.Key, others[g.Key].Label, Math.Round(100.0 * g.Count() / words.Count, 1)))
            .OrderByDescending(s => s.Percent).ToList();
        var spans = new List<OriginalitySpan>();
        for (var i = 0; i < words.Count; i++)
        {
            if (owner[i] < 0) continue;
            var j = i;
            while (j + 1 < words.Count && owner[j + 1] == owner[i]) j++;
            spans.Add(new OriginalitySpan(words[i].Index, words[j].End, owner[i]));
            i = j;
        }
        return new OriginalityReport(text, Math.Round(100.0 * matched / words.Count, 1), words.Count, others.Count, sources, spans);
    }

    // ================================================================== candidate result
    public sealed record ResultItem(int Number, string Type, string Stem, int Marks, double Awarded, string YourAnswer, string? Comment, IReadOnlyList<AnnotatedLine>? Lines = null, bool Pending = false);
    public sealed record CandidateResult(string Code, string Title, double Score, int Total, long? SubmittedMs, string? ReceiptCode, IReadOnlyList<ResultItem> Items,
        bool Released = true, double McqScore = 0, int McqTotal = 0);

    public Task<CandidateResult?> GetCandidateResultAsync(Guid candidateId, Guid attemptId) => Read(async db =>
    {
        // Multiple-choice marks are shown as soon as the test is submitted; written answers once the examiner submits the marks.
        var a = await db.Attempts.FirstOrDefaultAsync(x => x.Id == attemptId && x.CandidateId == candidateId &&
            (x.ResultsReleased || x.Status == (int)AttemptStatus.Submitted || x.Status == (int)AttemptStatus.AutoSubmitted));
        if (a is null) return null;
        var exam = await db.Exams.FirstAsync(e => e.Id == a.ExamId);
        var qs = await (from eq in db.ExamQuestions join q in db.Questions on eq.QuestionId equals q.Id
                        where eq.ExamId == a.ExamId orderby eq.Order select q).ToListAsync();
        var rs = await db.Responses.Where(r => r.AttemptId == attemptId).ToListAsync();
        var items = qs.Select((q, i) =>
        {
            var r = rs.FirstOrDefault(x => x.QuestionId == q.Id);
            var type = (QuestionType)q.Type;
            var opts = Options(q);
            var sel = r is null ? [] : Selected(r);
            string yours = type is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse
                ? string.Join(", ", opts.Where(o => sel.Contains(o.Id)).Select(o => o.Text))
                : PlainText(r?.Text);
            var isChoice = type is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse;
            var pending = !a.ResultsReleased && !isChoice;
            return new ResultItem(i + 1, type.ToString(), q.Stem, q.Marks, pending ? 0 : r?.Awarded ?? 0, yours, pending ? null : r?.MarkerNote,
                isChoice || pending ? null : AnnotatedLines(r), pending);
        }).ToList();
        var mcq = items.Where(x => x.Type is "SingleChoice" or "MultipleChoice" or "TrueFalse").ToList();
        return new CandidateResult(exam.Code, exam.Title, a.ResultsReleased ? a.Score ?? 0 : mcq.Sum(x => x.Awarded), qs.Sum(q => q.Marks), a.SubmittedMs, a.ReceiptCode, items,
            a.ResultsReleased, mcq.Sum(x => x.Awarded), mcq.Sum(x => x.Marks));
    });

    /// Adds imported questions to the bank and, optionally, to the end of a test.
    public async Task<int> ImportQuestionsAsync(IReadOnlyList<Question> questions, Guid? examId) =>
        (await ImportQuestionSetAsync(questions, examId)).Added;

    public sealed record ImportedQuestions(int Added, IReadOnlyList<Guid> QuestionIds);

    public Task<ImportedQuestions> ImportQuestionSetAsync(IReadOnlyList<Question> questions, Guid? examId) => Write(async db =>
    {
        if (examId is { } target && await db.Attempts.AnyAsync(x => x.ExamId == target))
            throw new InvalidOperationException("This test has already been started by candidates, so its questions can no longer change. Import into the bank only.");
        static string NormalizeText(string value) => string.Join(' ', value.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).ToUpperInvariant();
        static string Signature(Question q) => System.Text.Json.JsonSerializer.Serialize(new
        {
            Stem = NormalizeText(q.Stem), Subject = NormalizeText(q.Subject), q.Type, q.Marks, q.Tolerance,
            Options = q.Options.Select(o => new { Text = NormalizeText(o.Text), o.IsCorrect }).OrderBy(o => o.Text).ToArray(),
            Accepted = (q.AcceptedAnswers ?? []).Select(NormalizeText).OrderBy(x => x).ToArray()
        });
        var rows = await db.Questions.Where(q => !q.Archived).ToListAsync();
        var bank = rows.GroupBy(q => Signature(ToQuestion(q))).ToDictionary(g => g.Key, g => g.First());
        var selected = new List<QuestionRow>();
        var added = 0;
        foreach (var question in questions)
        {
            var signature = Signature(question);
            if (!bank.TryGetValue(signature, out var row))
            {
                row = new QuestionRow
                {
                    Id = question.Id, Stem = question.Stem, Type = (int)question.Type, Marks = question.Marks,
                    Subject = question.Subject, Topic = question.Topic, Difficulty = question.Difficulty,
                    OptionsJson = System.Text.Json.JsonSerializer.Serialize(question.Options, Json), Explanation = question.Explanation,
                    AcceptedAnswersJson = System.Text.Json.JsonSerializer.Serialize(question.AcceptedAnswers ?? [], Json),
                    Tolerance = (double?)question.Tolerance, CreatedMs = NowMs
                };
                db.Questions.Add(row);
                bank[signature] = row;
                added++;
            }
            if (!selected.Any(q => q.Id == row.Id)) selected.Add(row);
        }
        if (examId is { } id)
        {
            var exam = await db.Exams.FindAsync(id) ?? throw new InvalidOperationException("The selected exam is missing.");
            var current = await db.ExamQuestions.Where(q => q.ExamId == id).ToListAsync();
            var order = current.Select(q => q.Order).DefaultIfEmpty().Max();
            foreach (var row in selected.Where(r => current.All(q => q.QuestionId != r.Id)))
            {
                db.ExamQuestions.Add(new ExamQuestionRow { ExamId = id, QuestionId = row.Id, Order = ++order });
                exam.TotalMarks += row.Marks;
            }
        }
        return new ImportedQuestions(added, selected.Select(q => q.Id).ToArray());
    });
}
