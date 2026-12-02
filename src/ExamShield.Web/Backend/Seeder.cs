using System.Text.Json;
using ExamShield.Contracts;
using ExamShield.DemoData;
using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

/// <summary>First-run data: the demo roster (PIN 1234), a question bank and two tests.
/// The Data Structures midterm opens immediately so a candidate can sit it straight away.</summary>
public static class Seeder
{
    public const string DemoPin = "1234";

    public static async Task SeedAsync(IDbContextFactory<ExamDbContext> factory, TimeProvider time)
    {
        await using var db = await factory.CreateDbContextAsync();
        await db.Database.EnsureCreatedAsync();
        await SchemaUpgrade.RunAsync(db);
        if (await db.Candidates.AnyAsync()) return;
        var now = time.GetUtcNow().ToUnixTimeMilliseconds();
        var pin = ExamRepository.HashPin(DemoPin);

        foreach (var u in DemoSeed.Users().Where(u => u.Role == Role.Student))
            db.Candidates.Add(new CandidateRow { Id = u.Id, Number = u.CandidateNumber!, Name = u.DisplayName, Email = u.Email, PinHash = pin });

        var order = 0L;
        QuestionRow Q(Question q) => new()
        {
            Id = q.Id, Stem = q.Stem, Type = (int)q.Type, Marks = q.Marks, Subject = q.Subject, Topic = q.Topic, Difficulty = q.Difficulty,
            OptionsJson = JsonSerializer.Serialize(q.Options, ExamRepository.Json), Explanation = q.Explanation,
            AcceptedAnswersJson = JsonSerializer.Serialize(q.AcceptedAnswers ?? [], ExamRepository.Json),
            Tolerance = q.Tolerance is { } t ? (double)t : null, CreatedMs = now + order++,
        };
        QuestionOption O(int q, int o, string text, bool correct = false) => new(Guid.Parse($"71000000-0000-0000-{q:0000}-{o:000000000000}"), text, correct, o);
        Guid Id(int n) => Guid.Parse($"61000000-0000-0000-0000-{n:000000000000}");

        var bank = DemoSeed.Questions().ToList();
        bank.AddRange(
        [
            new(Id(1), "What is the worst-case time complexity of searching in a balanced binary search tree with n nodes?", QuestionType.SingleChoice, 2, "Data Structures", "Trees", "Foundation",
                [O(1, 1, "O(1)"), O(1, 2, "O(log n)", true), O(1, 3, "O(n)"), O(1, 4, "O(n log n)")]),
            new(Id(2), "Which of the following are linear data structures? Select all that apply.", QuestionType.MultipleChoice, 3, "Data Structures", "Foundations", "Foundation",
                [O(2, 1, "Array", true), O(2, 2, "Linked list", true), O(2, 3, "Binary tree"), O(2, 4, "Stack", true), O(2, 5, "Graph")]),
            new(Id(3), "A complete binary tree has 4 levels (the root is level 1). What is the maximum number of nodes it can contain?", QuestionType.Numeric, 2, "Data Structures", "Trees", "Foundation",
                [], AcceptedAnswers: ["15"], Tolerance: 0),
            new(Id(4), "Name the data structure that is used to implement recursion by the run-time system.", QuestionType.ShortAnswer, 2, "Data Structures", "Stacks", "Foundation",
                [], AcceptedAnswers: ["stack", "call stack", "the stack", "a stack"]),
            new(Id(5), "In a max-heap stored in an array (0-based), the children of the element at index i are at index 2i + 1 and 2i + 2.", QuestionType.TrueFalse, 1, "Data Structures", "Heaps", "Foundation",
                [O(5, 1, "True", true), O(5, 2, "False")]),
            new(Id(6), "Which traversal of a binary search tree visits the keys in ascending order?", QuestionType.SingleChoice, 2, "Data Structures", "Trees", "Foundation",
                [O(6, 1, "Pre-order"), O(6, 2, "In-order", true), O(6, 3, "Post-order"), O(6, 4, "Level-order")]),
            new(Id(7), "A hash table has 13 buckets and uses h(k) = k mod 13. In which bucket is the key 100 stored?", QuestionType.Numeric, 2, "Data Structures", "Hashing", "Intermediate",
                [], AcceptedAnswers: ["9"], Tolerance: 0),
            // Algorithms quiz
            new(Id(11), "Which sorting algorithm has a worst-case running time of O(n log n)?", QuestionType.SingleChoice, 4, "Algorithms", "Sorting", "Foundation",
                [O(11, 1, "Quicksort"), O(11, 2, "Merge sort", true), O(11, 3, "Insertion sort"), O(11, 4, "Bubble sort")]),
            new(Id(12), "Dijkstra's algorithm works correctly on graphs with negative edge weights.", QuestionType.TrueFalse, 4, "Algorithms", "Graphs", "Intermediate",
                [O(12, 1, "True"), O(12, 2, "False", true)]),
            new(Id(13), "How many comparisons does binary search need, at most, to find an item in a sorted array of 1024 elements?", QuestionType.Numeric, 4, "Algorithms", "Searching", "Intermediate",
                [], AcceptedAnswers: ["11", "10"], Tolerance: 0),
            new(Id(14), "Explain the difference between a greedy algorithm and dynamic programming, with one example of each.", QuestionType.Essay, 8, "Algorithms", "Design", "Advanced", []),
        ]);
        foreach (var q in bank) db.Questions.Add(Q(q));

        var ds = new ExamRow
        {
            Id = DemoIds.DataStructuresExam, Code = "DS-MID-26", Title = "Data Structures — Midterm", Subject = "Computer Science",
            Status = (int)ExamStatus.Running, StartsAtMs = now - 2 * 60_000, DurationMinutes = 90, OwnerId = DemoIds.Examiner, HallId = DemoIds.HallA,
            Instructions = "Answer all questions. You can move freely between questions and flag any you want to come back to. Your answers are saved automatically. When the test closes, your answers are submitted automatically.",
        };
        var alg = new ExamRow
        {
            Id = DemoIds.AlgorithmsExam, Code = "ALG-QZ-04", Title = "Algorithms — Quiz 4", Subject = "Computer Science",
            Status = (int)ExamStatus.Scheduled, StartsAtMs = now + 20 * 60_000, DurationMinutes = 30, OwnerId = DemoIds.Examiner, HallId = DemoIds.HallB,
            Instructions = "Four short questions and one essay. Ask the invigilator for the test code to start.", AccessCode = "ALG4",
        };
        db.Exams.AddRange(ds, alg);
        var dsQs = new[] { bank[0].Id, Id(1), bank[1].Id, Id(2), bank[4].Id, Id(3), Id(4), Id(5), Id(6), Id(7), bank[2].Id, bank[3].Id };
        var algQs = new[] { Id(11), Id(12), Id(13), Id(14) };
        for (var i = 0; i < dsQs.Length; i++) db.ExamQuestions.Add(new ExamQuestionRow { ExamId = ds.Id, QuestionId = dsQs[i], Order = i + 1 });
        for (var i = 0; i < algQs.Length; i++) db.ExamQuestions.Add(new ExamQuestionRow { ExamId = alg.Id, QuestionId = algQs[i], Order = i + 1 });
        ds.TotalMarks = bank.Where(q => dsQs.Contains(q.Id)).Sum(q => q.Marks);
        alg.TotalMarks = bank.Where(q => algQs.Contains(q.Id)).Sum(q => q.Marks);
        foreach (var c in db.Candidates.Local.ToList())
        {
            db.Assignments.Add(new AssignmentRow { ExamId = ds.Id, CandidateId = c.Id });
            db.Assignments.Add(new AssignmentRow { ExamId = alg.Id, CandidateId = c.Id });
        }
        await db.SaveChangesAsync();
    }
}

/// <summary>Submits every attempt whose time is up, even if the candidate's browser is closed.</summary>
public sealed class AutoSubmitService(ExamRepository repository, ILogger<AutoSubmitService> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                var n = await repository.AutoSubmitDueAsync();
                if (n > 0) log.LogInformation("Auto-submitted {Count} attempt(s) at the deadline", n);
            }
            catch (Exception ex) { log.LogError(ex, "Auto-submit pass failed"); }
            await Task.Delay(TimeSpan.FromSeconds(3), stoppingToken).ContinueWith(_ => { });
        }
    }
}
