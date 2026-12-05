using ExamShield.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

public sealed class SubjectRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public Guid? ExaminerId { get; set; }          // at most one examiner owns a subject
    public long CreatedMs { get; set; }
}

public sealed partial class ExamRepository
{
    public sealed record SubjectInfo(Guid Id, string Name, Guid? ExaminerId, string? ExaminerName, int Students, int Exams);

    private static string CleanSubject(string? raw)
    {
        var name = string.Join(' ', (raw ?? "").Split([';', ',', '|', '\n', '\r', '\t', ' '], StringSplitOptions.RemoveEmptyEntries));
        return name.Length > 80 ? name[..80] : name;
    }

    public Task<List<SubjectInfo>> GetSubjectInfosAsync() => Read(async db =>
    {
        var subjects = await db.Subjects.OrderBy(s => s.Name).ToListAsync();
        var examiners = await db.Staff.Where(s => s.Role == (int)Role.Examiner).ToDictionaryAsync(s => s.Id, s => s.Name);
        var students = (await db.Candidates.Select(c => c.Subjects).ToListAsync()).SelectMany(v => v.Split(';', StringSplitOptions.RemoveEmptyEntries)).GroupBy(x => x.ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Count());
        var exams = (await db.Exams.Select(e => e.Subject).ToListAsync()).GroupBy(x => x.Trim().ToLowerInvariant()).ToDictionary(g => g.Key, g => g.Count());
        return subjects.Select(s => new SubjectInfo(s.Id, s.Name, s.ExaminerId, s.ExaminerId is Guid e && examiners.TryGetValue(e, out var n) ? n : null,
            students.GetValueOrDefault(s.Name.ToLowerInvariant()), exams.GetValueOrDefault(s.Name.ToLowerInvariant()))).ToList();
    });

    public Task<IReadOnlyList<string>> GetAllSubjectsAsync() => Read<IReadOnlyList<string>>(async db => await db.Subjects.OrderBy(s => s.Name).Select(s => s.Name).ToListAsync());

    /// Creates subjects that do not exist yet. Returns how many were new.
    public Task<int> CreateSubjectsAsync(IEnumerable<string> names, string actor) => Write(async db =>
    {
        var existing = (await db.Subjects.Select(s => s.Name).ToListAsync()).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var created = 0;
        foreach (var raw in names)
        {
            var name = CleanSubject(raw);
            if (name.Length == 0 || !existing.Add(name)) continue;
            db.Subjects.Add(new SubjectRow { Id = Guid.NewGuid(), Name = name, CreatedMs = NowMs });
            created++;
        }
        if (created > 0) db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = NowMs, Actor = actor, Action = "Subjects created", Target = "", Detail = created + " subject(s)" });
        return created;
    });

    /// Gives a subject to one examiner. A subject that already has an examiner cannot be handed to another until it is unassigned.
    public Task SetSubjectExaminerAsync(Guid subjectId, Guid? examinerId, string actor) => Write(async db =>
    {
        var subject = await db.Subjects.FindAsync(subjectId) ?? throw new ArgumentException("That subject no longer exists.");
        if (examinerId is Guid id)
        {
            var examiner = await db.Staff.FirstOrDefaultAsync(s => s.Id == id && s.Active && s.Role == (int)Role.Examiner) ?? throw new ArgumentException("Choose an active examiner.");
            if (subject.ExaminerId is Guid current && current != id)
            {
                var owner = (await db.Staff.FindAsync(current))?.Name ?? "another examiner";
                throw new ArgumentException($"{subject.Name} already belongs to {owner}. Unassign it first.");
            }
            subject.ExaminerId = id;
            db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = NowMs, Actor = actor, Action = "Subject assigned to examiner", Target = subject.Name, Detail = examiner.Name });
        }
        else
        {
            subject.ExaminerId = null;
            db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = NowMs, Actor = actor, Action = "Subject unassigned", Target = subject.Name, Detail = "" });
        }
        return 0;
    });

    /// Replaces an examiner's subjects. Every subject must exist and be free (or already theirs).
    public Task SetExaminerSubjectsAsync(Guid examinerId, IEnumerable<string> names) => Write(async db =>
    {
        var wanted = names.Select(CleanSubject).Where(n => n.Length > 0).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var all = await db.Subjects.ToListAsync();
        foreach (var name in wanted)
        {
            var subject = all.FirstOrDefault(s => s.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) ?? throw new ArgumentException($"Unknown subject: {name}. Create it under Subjects first.");
            if (subject.ExaminerId is Guid owner && owner != examinerId)
                throw new ArgumentException($"{subject.Name} already belongs to {(await db.Staff.FindAsync(owner))?.Name ?? "another examiner"}.");
        }
        foreach (var subject in all)
        {
            if (wanted.Contains(subject.Name)) subject.ExaminerId = examinerId;
            else if (subject.ExaminerId == examinerId) subject.ExaminerId = null;
        }
        return 0;
    });

    public Task DeleteSubjectAsync(Guid id, string actor) => Write(async db =>
    {
        var subject = await db.Subjects.FindAsync(id) ?? throw new ArgumentException("That subject no longer exists.");
        if ((await db.Exams.Select(e => e.Subject).ToListAsync()).Any(x => x.Trim().Equals(subject.Name, StringComparison.OrdinalIgnoreCase)))
            throw new ArgumentException($"{subject.Name} has exams and cannot be deleted.");
        foreach (var c in await db.Candidates.ToListAsync())
            c.Subjects = string.Join(';', c.Subjects.Split(';', StringSplitOptions.RemoveEmptyEntries).Where(x => !x.Equals(subject.Name, StringComparison.OrdinalIgnoreCase)));
        db.Subjects.Remove(subject);
        db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = NowMs, Actor = actor, Action = "Subject deleted", Target = subject.Name, Detail = "" });
        return 0;
    });

    /// Matches names against the subject list (any capitalisation) and returns the canonical names plus any that do not exist.
    public Task<(string Resolved, List<string> Unknown)> ResolveSubjectsAsync(string? raw) => Read(async db =>
    {
        var known = await db.Subjects.Select(s => s.Name).ToListAsync();
        var resolved = new List<string>(); var unknown = new List<string>();
        foreach (var part in (raw ?? "").Split([';', ',', '|', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
        {
            var clean = CleanSubject(part);
            if (clean.Length == 0) continue;
            var match = known.FirstOrDefault(k => k.Equals(clean, StringComparison.OrdinalIgnoreCase));
            if (match is null) unknown.Add(clean); else if (!resolved.Contains(match)) resolved.Add(match);
        }
        return (string.Join(';', resolved), unknown);
    });

    /// Subjects per account: a student's enrolments, an examiner's own subjects. Invigilators work by exam, not subject.
    public Task<Dictionary<Guid, string>> GetSubjectsMapAsync() => Read(async db =>
    {
        var map = new Dictionary<Guid, string>();
        foreach (var c in await db.Candidates.Select(c => new { c.Id, c.Subjects }).ToListAsync()) map[c.Id] = c.Subjects;
        foreach (var g in (await db.Subjects.Where(s => s.ExaminerId != null).ToListAsync()).GroupBy(s => s.ExaminerId!.Value)) map[g.Key] = string.Join(';', g.Select(s => s.Name).OrderBy(x => x));
        return map;
    });

    public Task<IReadOnlyList<string>> GetStaffSubjectsAsync(Guid id) => Read<IReadOnlyList<string>>(async db =>
        await db.Subjects.Where(s => s.ExaminerId == id).OrderBy(s => s.Name).Select(s => s.Name).ToListAsync());

    /// Sets a student's subjects (all must exist) and puts them on every open exam of those subjects.
    public async Task SetSubjectsAsync(Guid id, string? subjects)
    {
        var (resolved, unknown) = await ResolveSubjectsAsync(subjects);
        if (unknown.Count > 0) throw new ArgumentException("Unknown subject: " + string.Join(", ", unknown) + ". Create it under Subjects first.");
        await Write(async db =>
        {
            if (await db.Candidates.FindAsync(id) is not { } candidate) throw new ArgumentException("The account could not be found.");
            candidate.Subjects = resolved; return 0;
        });
        await SyncEnrolmentAsync();
    }

    /// Makes every open exam visible to the students enrolled in its subject, and withdraws it from students who left the subject before starting.
    public Task SyncEnrolmentAsync() => Write(async db =>
    {
        var exams = (await db.Exams.ToListAsync()).Where(e => e.Status != (int)ExamStatus.Draft && e.Status != (int)ExamStatus.Cancelled && !Closed(e)).ToList();
        if (exams.Count == 0) return 0;
        var students = await db.Candidates.Where(c => c.Active).ToListAsync();
        var assignments = await db.Assignments.ToListAsync();
        var exempt = (await db.ExamExemptions.ToListAsync()).Select(x => (x.ExamId, x.CandidateId)).ToHashSet();
        var attempts = (await db.Attempts.Select(a => new { a.ExamId, a.CandidateId }).ToListAsync()).Select(a => (a.ExamId, a.CandidateId)).ToHashSet();
        foreach (var exam in exams)
        {
            var subject = exam.Subject.Trim();
            if (subject.Length == 0) continue;
            var enrolled = students.Where(c => c.Subjects.Split(';', StringSplitOptions.RemoveEmptyEntries).Any(s => s.Equals(subject, StringComparison.OrdinalIgnoreCase))).Select(c => c.Id).ToHashSet();
            var have = assignments.Where(a => a.ExamId == exam.Id).ToList();
            foreach (var id in enrolled.Where(id => have.All(a => a.CandidateId != id) && !exempt.Contains((exam.Id, id))))
                db.Assignments.Add(new AssignmentRow { ExamId = exam.Id, CandidateId = id });
            foreach (var gone in have.Where(a => !enrolled.Contains(a.CandidateId) && !attempts.Contains((a.ExamId, a.CandidateId)) && a.SeatId == null && !a.Manual))
                db.Assignments.Remove(gone);
        }
        return 0;
    });

    /// First start-up after this feature: builds the subject list from what already exists.
    public Task InitializeSubjectsAsync() => Write(async db =>
    {
        if (await db.Subjects.AnyAsync()) return 0;
        var names = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        void Add(string? n) { var c = CleanSubject(n); if (c.Length > 0) names.TryAdd(c, c); }
        foreach (var v in await db.Candidates.Select(c => c.Subjects).ToListAsync()) foreach (var x in v.Split(';', StringSplitOptions.RemoveEmptyEntries)) Add(x);
        var staff = await db.Staff.Where(s => s.Role == (int)Role.Examiner).ToListAsync();
        foreach (var s in staff) foreach (var x in s.Subjects.Split(';', StringSplitOptions.RemoveEmptyEntries)) Add(x);
        var exams = await db.Exams.ToListAsync();
        foreach (var e in exams) Add(e.Subject);
        // Students already assigned to an exam are enrolled in that exam's subject, so nothing disappears from their portal.
        var examSubject = exams.ToDictionary(e => e.Id, e => CleanSubject(e.Subject));
        var candidates = await db.Candidates.ToDictionaryAsync(c => c.Id);
        foreach (var a in await db.Assignments.ToListAsync())
            if (examSubject.TryGetValue(a.ExamId, out var sn) && sn.Length > 0 && candidates.TryGetValue(a.CandidateId, out var cand)
                && !cand.Subjects.Split(';', StringSplitOptions.RemoveEmptyEntries).Any(x => x.Equals(sn, StringComparison.OrdinalIgnoreCase)))
                cand.Subjects = cand.Subjects.Length == 0 ? sn : cand.Subjects + ";" + sn;
        foreach (var n in names.Values)
        {
            var owner = staff.FirstOrDefault(s => s.Subjects.Split(';', StringSplitOptions.RemoveEmptyEntries).Any(x => x.Equals(n, StringComparison.OrdinalIgnoreCase)))?.Id
                ?? exams.Where(e => e.Subject.Trim().Equals(n, StringComparison.OrdinalIgnoreCase) && staff.Any(s => s.Id == e.OwnerId)).Select(e => (Guid?)e.OwnerId).FirstOrDefault();
            db.Subjects.Add(new SubjectRow { Id = Guid.NewGuid(), Name = n, ExaminerId = owner, CreatedMs = NowMs });
        }
        return 0;
    });
}
