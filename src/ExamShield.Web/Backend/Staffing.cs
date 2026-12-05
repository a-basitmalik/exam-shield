using ExamShield.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

public sealed partial class ExamRepository
{
    private const long OnlineWindowMs = 25_000;

    private static async Task<Dictionary<Guid, string>> OwnedSubjectsAsync(ExamDbContext db) =>
        (await db.Subjects.Where(s => s.ExaminerId != null).ToListAsync()).GroupBy(s => s.ExaminerId!.Value).ToDictionary(g => g.Key, g => string.Join(';', g.Select(s => s.Name).OrderBy(x => x)));

    public sealed record StaffMember(Guid Id, string Name, string Email, Role Role, bool AlsoInvigilator, string Subjects, bool Online, long LastSeenMs, long LastLoginMs = 0, bool Active = true);

    /// Records that a staff member's browser is open right now.
    public Task TouchStaffAsync(Guid id) => Write(async db =>
    {
        if (await db.Staff.FindAsync(id) is { } s) s.LastSeenMs = NowMs;
        return 0;
    });

    public Task TouchCandidateAsync(Guid id) => Write(async db =>
    {
        if (await db.Candidates.FindAsync(id) is { } c) c.LastSeenMs = NowMs;
        return 0;
    });

    /// Everyone who can invigilate: invigilators, plus examiners marked "also invigilates".
    public Task<List<StaffMember>> GetInvigilatorsAsync() => Read(async db =>
    {
        var now = NowMs;
        var owned = await OwnedSubjectsAsync(db);
        var rows = await db.Staff.Where(s => s.Active && (s.Role == (int)Role.Invigilator || (s.Role == (int)Role.Examiner && s.AlsoInvigilator)))
            .OrderBy(s => s.Name).ToListAsync();
        return rows.Select(s => new StaffMember(s.Id, s.Name, s.Email, (Role)s.Role, s.AlsoInvigilator, owned.GetValueOrDefault(s.Id, ""), s.LastSeenMs >= now - OnlineWindowMs, s.LastSeenMs, s.LastLoginMs ?? 0)).ToList();
    });

    public Task<List<StaffMember>> GetAllStaffAsync() => Read(async db =>
    {
        var now = NowMs;
        var owned = await OwnedSubjectsAsync(db);
        var rows = await db.Staff.Where(s => s.Active).OrderBy(s => s.Name).ToListAsync();
        return rows.Select(s => new StaffMember(s.Id, s.Name, s.Email, (Role)s.Role, s.AlsoInvigilator, owned.GetValueOrDefault(s.Id, ""), s.LastSeenMs >= now - OnlineWindowMs, s.LastSeenMs, s.LastLoginMs ?? 0)).ToList();
    });

    /// Every active examiner and invigilator, with online state, for the administrator's staff page.
    public Task<List<StaffMember>> GetStaffDirectoryAsync() => Read(async db =>
    {
        var now = NowMs;
        var owned = await OwnedSubjectsAsync(db);
        var rows = await db.Staff.Where(s => s.Role == (int)Role.Examiner || s.Role == (int)Role.Invigilator).OrderBy(s => s.Name).ToListAsync();
        return rows.Select(s => new StaffMember(s.Id, s.Name, s.Email, (Role)s.Role, s.AlsoInvigilator, owned.GetValueOrDefault(s.Id, ""), s.LastSeenMs >= now - OnlineWindowMs, s.LastSeenMs, s.LastLoginMs ?? 0, s.Active)).ToList();
    });

    public Task SetAlsoInvigilatorAsync(Guid id, bool value) => Write(async db =>
    {
        if (await db.Staff.FindAsync(id) is { } s && s.Role == (int)Role.Examiner) s.AlsoInvigilator = value;
        return 0;
    });

    public Task<HashSet<Guid>> GetExamsWithInvigilatorsAsync() => Read(async db =>
        (await db.ExamInvigilators.Select(x => x.ExamId).Distinct().ToListAsync()).ToHashSet());

    public Task<bool> IsInvigilatorAsync(Guid id) => Read(async db =>
        await db.Staff.AnyAsync(s => s.Id == id && s.Active && (s.Role == (int)Role.Invigilator || (s.Role == (int)Role.Examiner && s.AlsoInvigilator))));

    public Task<List<Guid>> GetExamInvigilatorIdsAsync(Guid examId) => Read(db =>
        db.ExamInvigilators.Where(x => x.ExamId == examId).Select(x => x.StaffId).ToListAsync());

    /// Exams a given invigilator has been assigned to.
    public Task<HashSet<Guid>> GetInvigilatorExamIdsAsync(Guid staffId) => Read(async db =>
        (await db.ExamInvigilators.Where(x => x.StaffId == staffId).Select(x => x.ExamId).ToListAsync()).ToHashSet());

    public Task SetExamInvigilatorsAsync(Guid examId, IEnumerable<Guid> staffIds, string actor) => Write(async db =>
    {
        var wanted = staffIds.Distinct().ToHashSet();
        var valid = await db.Staff.Where(s => wanted.Contains(s.Id) && s.Active && (s.Role == (int)Role.Invigilator || (s.Role == (int)Role.Examiner && s.AlsoInvigilator)))
            .Select(s => s.Id).ToListAsync();
        db.ExamInvigilators.RemoveRange(db.ExamInvigilators.Where(x => x.ExamId == examId));
        foreach (var id in valid) db.ExamInvigilators.Add(new ExamInvigilatorRow { ExamId = examId, StaffId = id });
        db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = NowMs, Actor = actor, Action = "Invigilators assigned", Target = examId.ToString(), Detail = $"{valid.Count} invigilator(s)" });
        return 0;
    });

    public sealed record SubjectStudent(Guid Id, string Number, string Name, string Subjects, bool Online, long LastSeenMs, string State);

    /// Every active student enrolled in the exam's subject (or assigned to the exam), with who is online and how far they are.
    public Task<List<SubjectStudent>> GetSubjectStudentsAsync(Guid examId) => Read(async db =>
    {
        var now = NowMs;
        var exam = await db.Exams.FirstOrDefaultAsync(e => e.Id == examId);
        if (exam is null) return [];
        var assigned = (await db.Assignments.Where(a => a.ExamId == examId).Select(a => a.CandidateId).ToListAsync()).ToHashSet();
        var subject = exam.Subject.Trim();
        var candidates = (await db.Candidates.Where(c => c.Active).OrderBy(c => c.Number).ToListAsync())
            .Where(c => assigned.Contains(c.Id) || (subject.Length > 0 && c.Subjects.Split(';', StringSplitOptions.RemoveEmptyEntries).Any(s => s.Equals(subject, StringComparison.OrdinalIgnoreCase)))).ToList();
        var attempts = await db.Attempts.Where(a => a.ExamId == examId).ToListAsync();
        return candidates.Select(c =>
        {
            var attempt = attempts.FirstOrDefault(a => a.CandidateId == c.Id);
            var online = c.LastSeenMs >= now - OnlineWindowMs || (attempt is { Status: (int)AttemptStatus.InProgress } && attempt.LastSeenMs >= now - 30_000);
            var state = attempt is null ? "Not started" : attempt.Status == (int)AttemptStatus.InProgress ? "Working" : "Submitted";
            return new SubjectStudent(c.Id, c.Number, c.Name, c.Subjects, online, Math.Max(c.LastSeenMs, attempt?.LastSeenMs ?? 0), state);
        }).ToList();
    });

    public Task<string?> GetPersonNameAsync(string kind, Guid id) => Read(async db => kind == "candidate"
        ? (await db.Candidates.FindAsync(id))?.Name
        : (await db.Staff.FindAsync(id))?.Name);

    public Task AuditAsync(string actor, string action, string target, string detail) => Write(db =>
    {
        db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = NowMs, Actor = actor, Action = action, Target = target, Detail = detail });
        return Task.FromResult(0);
    });

    // ---- bulk staff ----
    public sealed record BulkStaff(string Name, string Email, string Subjects, bool AlsoInvigilator);

    public async Task<List<BulkResult>> BulkCreateStaffAsync(IReadOnlyList<BulkStaff> rows, Role role)
    {
        if (role is not (Role.Examiner or Role.Invigilator)) throw new ArgumentException("Choose examiners or invigilators.");
        if (rows.Count is 0 or > 500) throw new ArgumentException("Upload between 1 and 500 people.");
        var results = new List<BulkResult>();
        foreach (var row in rows)
        {
            var name = (row.Name ?? "").Trim(); var email = (row.Email ?? "").Trim().ToLowerInvariant();
            var subjects = NormalizeSubjects(row.Subjects);
            try
            {
                var password = new string(Enumerable.Range(0, 16).Select(_ => PasswordAlphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(PasswordAlphabet.Length)]).ToArray());
                if (role == Role.Examiner)
                {
                    var (resolved, unknown) = await ResolveSubjectsAsync(subjects);
                    if (unknown.Count > 0) throw new ArgumentException("Unknown subject: " + string.Join(", ", unknown) + ". Create it under Subjects first.");
                    var taken = (await GetSubjectInfosAsync()).FirstOrDefault(s => s.ExaminerId != null && resolved.Split(';', StringSplitOptions.RemoveEmptyEntries).Contains(s.Name, StringComparer.OrdinalIgnoreCase));
                    if (taken is not null) throw new ArgumentException($"{taken.Name} already belongs to {taken.ExaminerName}.");
                    subjects = resolved;
                }
                var user = await CreateUserAsync(new User(Guid.NewGuid(), name, email, role), password);
                await Write(async db =>
                {
                    var s = await db.Staff.FirstAsync(x => x.Id == user.Id);
                    s.AlsoInvigilator = role == Role.Examiner && row.AlsoInvigilator; return 0;
                });
                if (role == Role.Examiner && subjects.Length > 0) await SetExaminerSubjectsAsync(user.Id, subjects.Split(';'));
                results.Add(new BulkResult(email, name, email, password, subjects, null));
            }
            catch (ArgumentException ex) { results.Add(new BulkResult(email, name, email, null, subjects, ex.Message)); }
        }
        return results;
    }
}
