using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using ExamShield.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

public sealed class AttendanceRow
{
    public Guid ExamId { get; set; }
    public Guid CandidateId { get; set; }
    public string Status { get; set; } = "Present";        // Present | Absent
    public string MarkedBy { get; set; } = "";
    public long MarkedMs { get; set; }
    public string? Access { get; set; }                     // Given | Blocked | null (not given yet)
    public string? AccessBy { get; set; }
    public long? AccessMs { get; set; }
}

public sealed class GroupRow
{
    public Guid Id { get; set; }
    public string Name { get; set; } = "";
    public Guid? ExamId { get; set; }          // a group that splits one subject exam's students; null for a standing class
    public long CreatedMs { get; set; }
}

public sealed class GroupMemberRow
{
    public Guid GroupId { get; set; }
    public Guid CandidateId { get; set; }
}

public sealed class GroupInvigilatorRow
{
    public Guid GroupId { get; set; }
    public Guid StaffId { get; set; }
}

/// One sign-in per student, sign-out before a test, attendance, student groups and the per-student overview.
public sealed partial class ExamRepository
{
    /// A session that has not been seen for this long no longer blocks a sign-in on another computer.
    public const long SessionIdleMs = 3 * 60_000;
    /// Students due to sit a test are signed out of every computer this long before it opens.
    public const long PreExamSignOutMs = 30 * 60_000;
    public const string Present = "Present", Absent = "Absent";
    private readonly ConcurrentDictionary<Guid, long> _touched = new();

    // ================================================================== one computer at a time
    private static string? BrowserDigest(string? id) => id is { Length: >= 16 and <= 64 } && id.All(char.IsAsciiLetterOrDigit)
        ? "b:" + Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(id))) : null;

    /// Records this login as the student's only session. Refused while another computer is still using the account.
    public Task<string?> ClaimSessionAsync(Guid candidateId, string sessionId, string? deviceToken, string? browserId, string? ip) => Write<string?>(async db =>
    {
        var c = await db.Candidates.FindAsync(candidateId);
        if (c is null) return "The account could not be found.";
        var now = NowMs;
        var device = await ResolveWorkstationAsync(db, deviceToken);
        var digest = DeviceDigest(deviceToken) ?? BrowserDigest(browserId);
        if (c.ActiveSessionId is { Length: > 0 } && c.ActiveSessionId != sessionId && now - c.ActiveSeenMs < SessionIdleMs &&
            (digest is null || digest != c.ActiveDevice))
            return $"You are already logged in on {c.ActiveDeviceLabel}. Log out there first, or ask your invigilator to sign you out of all computers.";
        c.ActiveSessionId = sessionId;
        c.ActiveDevice = digest;
        c.ActiveDeviceLabel = device is not null ? $"computer {device.Name}" : $"a web browser ({(ip is { Length: > 0 } ? ip : "unknown address")})";
        c.ActiveSeenMs = now;
        c.LastSeenMs = now;
        _touched[candidateId] = now;
        return null;
    });

    /// Checked on every request: only the student's current session stays signed in.
    public async Task<bool> ValidateCandidateSessionAsync(Guid candidateId, string stamp, string? sessionId)
    {
        var c = await GetCandidateAsync(candidateId);
        if (c is not { Active: true } || c.SecurityStamp != stamp || sessionId is null || c.ActiveSessionId != sessionId) return false;
        var now = NowMs;
        if (now - _touched.GetValueOrDefault(candidateId) > 30_000)
        {
            _touched[candidateId] = now;
            await Write(async db =>
            {
                if (await db.Candidates.FindAsync(candidateId) is { } row && row.ActiveSessionId == sessionId) { row.ActiveSeenMs = now; row.LastSeenMs = now; }
                return 0;
            });
        }
        return true;
    }

    public Task<int> SignOutEverywhereAsync(Guid candidateId, string by) => Write(async db =>
    {
        var c = await db.Candidates.FindAsync(candidateId);
        if (c is null) return 0;
        c.ActiveSessionId = null;
        c.ActiveDevice = null;
        c.SecurityStamp = Guid.NewGuid().ToString("N");
        _touched.TryRemove(candidateId, out _);
        Audit(db, by, "Signed out of all computers", c.Number, "");
        return 1;
    });

    /// The tests a session is sitting, shown in the warning before logging out.
    public Task<List<string>> GetOpenTestsForSessionAsync(Guid candidateId, string sessionId) => Read(async db =>
        await (from a in db.Attempts join e in db.Exams on a.ExamId equals e.Id
               where a.CandidateId == candidateId && a.Status == (int)AttemptStatus.InProgress && (a.SessionId == sessionId || a.SessionId == null)
               select e.Title).ToListAsync());

    /// Logging out before submitting submits the test. The student can ask the invigilator for access again.
    public async Task<int> SubmitOnLogoutAsync(Guid candidateId, string sessionId)
    {
        var open = await Read(db => db.Attempts.Where(a => a.CandidateId == candidateId && a.Status == (int)AttemptStatus.InProgress &&
            (a.SessionId == sessionId || a.SessionId == null)).Select(a => a.Id).ToListAsync());
        var n = 0;
        foreach (var id in open)
        {
            var result = await SubmitAsync(id, automatic: false, by: "the candidate logging out");
            if (!result.Ok) continue;
            n++;
            await Write(async db =>
            {
                var a = await db.Attempts.FirstAsync(x => x.Id == id);
                a.SessionId = "logged-out";
                AddEvent(db, a.ExamId, a.Id, candidateId, IncidentSeverity.Attention, "Logged out during the test",
                    "The candidate logged out before submitting, so the test was submitted. They can request access again.", NowMs, "Open");
                return 0;
            });
        }
        await Write(async db =>
        {
            if (await db.Candidates.FindAsync(candidateId) is { } c && c.ActiveSessionId == sessionId) { c.ActiveSessionId = null; c.ActiveDevice = null; }
            return 0;
        });
        return n;
    }

    /// Students due to sit a test are signed out of every computer 30 minutes before it opens, once per scheduled start.
    public Task<int> PreExamSignOutAsync() => Write(async db =>
    {
        var now = NowMs;
        var soon = (await db.Exams.ToListAsync()).Where(e => Visible(e) && !Closed(e) && now >= e.StartsAtMs - PreExamSignOutMs && now < e.StartsAtMs).ToList();
        var count = 0;
        foreach (var exam in soon)
        {
            var key = $"presignout:{exam.Id:N}:{exam.StartsAtMs}";
            if (await db.Settings.FindAsync(key) is not null) continue;
            db.Settings.Add(new SettingRow { Key = key, Value = now.ToString(System.Globalization.CultureInfo.InvariantCulture) });
            var ids = await db.Assignments.Where(a => a.ExamId == exam.Id).Select(a => a.CandidateId).ToListAsync();
            var busy = (await db.Attempts.Where(a => ids.Contains(a.CandidateId) && a.Status == (int)AttemptStatus.InProgress).Select(a => a.CandidateId).ToListAsync()).ToHashSet();
            var signedOut = 0;
            foreach (var c in await db.Candidates.Where(c => ids.Contains(c.Id)).ToListAsync())
            {
                if (busy.Contains(c.Id) || c.ActiveSessionId is null) continue;
                c.ActiveSessionId = null;
                c.ActiveDevice = null;
                _touched.TryRemove(c.Id, out _);
                signedOut++;
            }
            AddEvent(db, exam.Id, null, null, IncidentSeverity.Information, "Pre-exam sign-out",
                $"{signedOut} student(s) were signed out of every computer 30 minutes before the test. They sign in again on their exam computer.", now, "Resolved");
            count += signedOut;
        }
        return count;
    });

    // ================================================================== attendance
    public Task<Dictionary<Guid, AttendanceRow>> GetAttendanceAsync(Guid examId) => Read(async db =>
        await db.Attendance.Where(a => a.ExamId == examId).ToDictionaryAsync(a => a.CandidateId));

    /// Marks students present or absent (null clears the mark).
    public Task<int> MarkAttendanceAsync(Guid examId, IReadOnlyCollection<Guid> candidateIds, string? status, string by) => Write(async db =>
    {
        if (status is not (null or Present or Absent)) throw new ArgumentException("Choose Present or Absent.");
        var assigned = (await db.Assignments.Where(a => a.ExamId == examId && candidateIds.Contains(a.CandidateId)).Select(a => a.CandidateId).ToListAsync()).ToHashSet();
        var existing = await db.Attendance.Where(a => a.ExamId == examId && assigned.Contains(a.CandidateId)).ToDictionaryAsync(a => a.CandidateId);
        var now = NowMs;
        var startedAll = (await db.Exams.FindAsync(examId))?.AccessOpenedMs is not null;   // after Start exam, marking present lets the student straight in
        foreach (var id in assigned)
        {
            if (status is null) { if (existing.TryGetValue(id, out var gone)) db.Attendance.Remove(gone); continue; }
            if (!existing.TryGetValue(id, out var row)) db.Attendance.Add(row = new AttendanceRow { ExamId = examId, CandidateId = id });
            if (row.Status != status && status == Absent && row.Access == AccessGiven) { row.Access = null; row.AccessBy = by; row.AccessMs = now; }
            if (status == Present && startedAll && row.Access is null) { row.Access = AccessGiven; row.AccessBy = by; row.AccessMs = now; }
            row.Status = status;
            row.MarkedBy = by;
            row.MarkedMs = now;
        }
        if (assigned.Count > 0)
            AddEvent(db, examId, null, assigned.Count == 1 ? assigned.First() : null, IncidentSeverity.Information, "Attendance",
                $"{by} marked {(assigned.Count == 1 ? "the student" : assigned.Count + " students")} {(status ?? "not marked").ToLowerInvariant()}.", now, "Resolved");
        return assigned.Count;
    });

    public const string AccessGiven = "Given", AccessBlocked = "Blocked";

    /// Gives or blocks test access. Access can only be given to students marked present. Returns (changed, not present).
    public Task<(int Changed, int NotPresent)> SetAccessAsync(Guid examId, IReadOnlyCollection<Guid> candidateIds, bool give, string by) => Write(async db =>
    {
        var rows = await db.Attendance.Where(a => a.ExamId == examId && candidateIds.Contains(a.CandidateId)).ToDictionaryAsync(a => a.CandidateId);
        var assigned = await db.Assignments.Where(a => a.ExamId == examId && candidateIds.Contains(a.CandidateId)).Select(a => a.CandidateId).ToListAsync();
        int changed = 0, notPresent = 0;
        var now = NowMs;
        foreach (var id in assigned)
        {
            rows.TryGetValue(id, out var row);
            if (give && row?.Status != Present) { notPresent++; continue; }
            if (row is null) { db.Attendance.Add(row = new AttendanceRow { ExamId = examId, CandidateId = id, Status = "", MarkedBy = by, MarkedMs = now }); }
            var value = give ? AccessGiven : AccessBlocked;
            if (row.Access == value) continue;
            row.Access = value; row.AccessBy = by; row.AccessMs = now;
            changed++;
        }
        if (changed > 0)
            AddEvent(db, examId, null, changed == 1 && assigned.Count == 1 ? assigned[0] : null, IncidentSeverity.Information, give ? "Test access given" : "Test access blocked",
                $"{by} {(give ? "gave" : "blocked")} test access for {(changed == 1 ? "1 student" : changed + " students")}.", now, "Resolved");
        return (changed, notPresent);
    });

    /// "Start test" for a group: every member marked present gets access; the others do not.
    public async Task<(int Given, int NotPresent)> StartTestForGroupAsync(Guid examId, Guid groupId, string by)
    {
        var members = await Read(db => db.GroupMembers.Where(m => m.GroupId == groupId).Select(m => m.CandidateId).ToListAsync());
        var attendance = await GetAttendanceAsync(examId);
        var present = members.Where(m => attendance.GetValueOrDefault(m)?.Status == Present && attendance[m].Access != AccessBlocked).ToList();
        var (given, _) = await SetAccessAsync(examId, present, true, by);
        var sitting = (await GetMonitorAsync(examId)).Select(r => r.CandidateId).ToHashSet();
        return (given, members.Count(m => sitting.Contains(m) && attendance.GetValueOrDefault(m)?.Status != Present));
    }

    /// Lifts a block. The student can start again if the test was already started for them (or for everyone present).
    public Task<bool> UnblockAccessAsync(Guid examId, Guid candidateId, string by) => Write(async db =>
    {
        var row = await db.Attendance.FindAsync(examId, candidateId);
        if (row?.Access != AccessBlocked) return false;
        var started = (await db.Exams.FindAsync(examId))?.AccessOpenedMs is not null || await db.Attempts.AnyAsync(a => a.ExamId == examId && a.CandidateId == candidateId);
        row.Access = started && row.Status == Present ? AccessGiven : null;
        row.AccessBy = by; row.AccessMs = NowMs;
        AddEvent(db, examId, null, candidateId, IncidentSeverity.Information, "Test access unblocked", $"{by} unblocked test access.", NowMs, "Resolved");
        return true;
    });

    /// "Start exam": every student marked present (and not blocked) gets access; students marked present later get it too.
    public async Task<(int Given, int NotPresent)> StartExamForPresentAsync(Guid examId, string by, IReadOnlyCollection<Guid>? only = null)
    {
        if (only is null) await Write(async db => { if (await db.Exams.FindAsync(examId) is { } e) e.AccessOpenedMs = NowMs; return 0; });
        var attendance = await GetAttendanceAsync(examId);
        var roster = (await GetMonitorAsync(examId)).Select(r => r.CandidateId).Where(id => only is null || only.Contains(id)).ToList();
        var present = roster.Where(id => attendance.GetValueOrDefault(id) is { Status: Present } a && a.Access != AccessBlocked).ToList();
        var (given, _) = await SetAccessAsync(examId, present, true, by);
        return (given, roster.Count(id => attendance.GetValueOrDefault(id)?.Status != Present));
    }

    public const string NoAccessMessage = "Your invigilator has not started this test for you yet. Wait for them to give you access, then try again.";
    public const string BlockedMessage = "Your invigilator has blocked your access to this test. Please speak to them.";

    public Task SetAttendanceRequiredAsync(Guid examId, bool required) => Write(async db =>
    {
        if (await db.Exams.FindAsync(examId) is { } e) e.RequireAttendance = required;
        return 0;
    });

    public const string NotPresentMessage = "Your invigilator has not marked you present for this test yet. Ask them to take your attendance, then try again.";

    /// Sets one student's own end time, earlier or later than the test's (an "extra time" that may be negative).
    public Task<long> SetEndTimeAsync(Guid examId, Guid candidateId, long endMs, string by) => Write(async db =>
    {
        var exam = await db.Exams.FirstAsync(e => e.Id == examId);
        var s = await db.Assignments.FirstAsync(x => x.ExamId == examId && x.CandidateId == candidateId);
        var minutes = (int)Math.Ceiling((endMs - (exam.StartsAtMs + exam.DurationMinutes * 60_000L)) / 60_000.0);
        if (minutes < 1 - exam.DurationMinutes || minutes > 600)
            throw new ArgumentException("Choose an end time after the test opens and at most 10 hours after it normally ends.");
        s.ExtraMinutes = minutes;
        var deadline = DeadlineMs(exam, minutes);
        AddEvent(db, examId, null, candidateId, IncidentSeverity.Information, "End time changed", $"{by} set this student's end time to {At(deadline):HH:mm} PKT.", NowMs, "Resolved");
        return deadline;
    });

    // ================================================================== groups
    public sealed record GroupSummary(Guid Id, string Name, int Members, IReadOnlyList<string> Invigilators, IReadOnlyList<Guid> MemberIds, IReadOnlyList<Guid> InvigilatorIds,
        Guid? ExamId = null, string? ExamLabel = null);

    public Task<List<GroupSummary>> GetGroupsAsync(Guid? invigilatorId = null) => Read(async db =>
    {
        var groups = await db.Groups.OrderBy(g => g.Name).ToListAsync();
        var members = await db.GroupMembers.ToListAsync();
        var invs = await db.GroupInvigilators.ToListAsync();
        var staff = await db.Staff.ToDictionaryAsync(s => s.Id, s => s.Name);
        var exams = await db.Exams.ToDictionaryAsync(e => e.Id, e => e.Code + " · " + e.Title);
        return groups.Where(g => invigilatorId is null || invs.Any(i => i.GroupId == g.Id && i.StaffId == invigilatorId))
            .Select(g => new GroupSummary(g.Id, g.Name, members.Count(m => m.GroupId == g.Id),
                invs.Where(i => i.GroupId == g.Id).Select(i => staff.GetValueOrDefault(i.StaffId, "?")).Order().ToList(),
                members.Where(m => m.GroupId == g.Id).Select(m => m.CandidateId).ToList(),
                invs.Where(i => i.GroupId == g.Id).Select(i => i.StaffId).ToList(),
                g.ExamId, g.ExamId is Guid e ? exams.GetValueOrDefault(e) : null)).ToList();
    });

    public Task<Guid> SaveGroupAsync(Guid? id, string name, IReadOnlyCollection<Guid> members, IReadOnlyCollection<Guid> invigilators, string by, Guid? examId = null) => Write(async db =>
    {
        name = name.Trim();
        if (name.Length is 0 or > 80) throw new ArgumentException("Enter a group name of up to 80 characters.");
        if (await db.Groups.AnyAsync(g => g.Id != id && g.Name.ToLower() == name.ToLower())) throw new ArgumentException("A group with that name already exists.");
        var group = id is Guid gid ? await db.Groups.FindAsync(gid) ?? throw new ArgumentException("The group no longer exists.") : null;
        if (group is null) db.Groups.Add(group = new GroupRow { Id = Guid.NewGuid(), CreatedMs = NowMs });
        group.Name = name;
        group.ExamId = examId is Guid ex && await db.Exams.AnyAsync(e => e.Id == ex) ? ex : null;
        var students = (await db.Candidates.Where(c => members.Contains(c.Id)).Select(c => c.Id).ToListAsync()).ToHashSet();
        if (group.ExamId is Guid only)
        {
            var sitting = (await db.Assignments.Where(a => a.ExamId == only).Select(a => a.CandidateId).ToListAsync()).ToHashSet();
            students.IntersectWith(sitting);
            // In one exam a student belongs to a single group.
            var gid2 = group.Id;
            var elsewhere = await (from m in db.GroupMembers join g in db.Groups on m.GroupId equals g.Id
                                   where g.ExamId == only && g.Id != gid2 select m.CandidateId).ToListAsync();
            students.ExceptWith(elsewhere);
        }
        var allowed = (await db.Staff.Where(s => invigilators.Contains(s.Id) && s.Active && (s.Role == (int)Role.Invigilator || (s.Role == (int)Role.Examiner && s.AlsoInvigilator) || s.Role == (int)Role.SuperAdmin))
            .Select(s => s.Id).ToListAsync()).ToHashSet();
        db.GroupMembers.RemoveRange(db.GroupMembers.Where(m => m.GroupId == group.Id));
        db.GroupInvigilators.RemoveRange(db.GroupInvigilators.Where(m => m.GroupId == group.Id));
        foreach (var c in students) db.GroupMembers.Add(new GroupMemberRow { GroupId = group.Id, CandidateId = c });
        foreach (var s in allowed) db.GroupInvigilators.Add(new GroupInvigilatorRow { GroupId = group.Id, StaffId = s });
        Audit(db, by, id is null ? "Created group" : "Updated group", name, $"{students.Count} students, {allowed.Count} invigilators");
        return group.Id;
    });

    public Task DeleteGroupAsync(Guid id, string by) => Write(async db =>
    {
        if (await db.Groups.FindAsync(id) is not { } g) return 0;
        db.GroupMembers.RemoveRange(db.GroupMembers.Where(m => m.GroupId == id));
        db.GroupInvigilators.RemoveRange(db.GroupInvigilators.Where(m => m.GroupId == id));
        db.Groups.Remove(g);
        Audit(db, by, "Deleted group", g.Name, "");
        return 0;
    });

    /// Splits the students sitting one exam into equal groups (by candidate number), named after the exam.
    public Task<int> SplitExamIntoGroupsAsync(Guid examId, int count, string by) => Write(async db =>
    {
        var exam = await db.Exams.FindAsync(examId) ?? throw new ArgumentException("The test no longer exists.");
        if (count is < 1 or > 50) throw new ArgumentException("Choose between 1 and 50 groups.");
        var taken = (await (from m in db.GroupMembers join g in db.Groups on m.GroupId equals g.Id where g.ExamId == examId select m.CandidateId).ToListAsync()).ToHashSet();
        var students = await (from a in db.Assignments join c in db.Candidates on a.CandidateId equals c.Id
                              where a.ExamId == examId && c.Active select c).OrderBy(c => c.Number).ToListAsync();
        students = students.Where(c => !taken.Contains(c.Id)).ToList();
        if (students.Count == 0) throw new ArgumentException("Every student sitting this test is already in a group.");
        count = Math.Min(count, students.Count);
        var existing = await db.Groups.CountAsync(g => g.ExamId == examId);
        var size = (int)Math.Ceiling(students.Count / (double)count);
        for (var i = 0; i < count; i++)
        {
            var name = $"{exam.Code} · Group {existing + i + 1}";
            while (await db.Groups.AnyAsync(g => g.Name == name) || db.Groups.Local.Any(g => g.Name == name)) name += "+";
            var group = new GroupRow { Id = Guid.NewGuid(), Name = name, ExamId = examId, CreatedMs = NowMs };
            db.Groups.Add(group);
            foreach (var c in students.Skip(i * size).Take(size)) db.GroupMembers.Add(new GroupMemberRow { GroupId = group.Id, CandidateId = c.Id });
        }
        Audit(db, by, "Split test into groups", exam.Code, $"{students.Count} students into {count} groups");
        return count;
    });

    /// What an invigilator monitors: whole exams they were assigned to, and the students of their groups in other exams.
    public Task<(HashSet<Guid> WholeExams, Dictionary<Guid, HashSet<Guid>> GroupStudents)> GetInvigilatorScopeAsync(Guid staffId) => Read(async db =>
    {
        var whole = (await db.ExamInvigilators.Where(x => x.StaffId == staffId).Select(x => x.ExamId).ToListAsync()).ToHashSet();
        var rows = await (from i in db.GroupInvigilators join m in db.GroupMembers on i.GroupId equals m.GroupId
                          join g in db.Groups on i.GroupId equals g.Id
                          join a in db.Assignments on m.CandidateId equals a.CandidateId
                          where i.StaffId == staffId && (g.ExamId == null || g.ExamId == a.ExamId)
                          select new { a.ExamId, m.CandidateId }).ToListAsync();
        var groups = rows.GroupBy(r => r.ExamId).ToDictionary(g => g.Key, g => g.Select(x => x.CandidateId).ToHashSet());
        return (whole, groups);
    });

    // ================================================================== critical alerts
    public Task<List<EventRow>> GetCriticalAlertsAsync(IReadOnlyCollection<Guid> candidateIds) => Read(db =>
        db.Events.Where(e => e.CandidateId != null && candidateIds.Contains(e.CandidateId.Value) && e.Severity == (int)IncidentSeverity.Critical && e.Status == "Open")
            .OrderByDescending(e => e.AtMs).Take(300).ToListAsync());

    public Task MarkAlertsReadAsync(IReadOnlyCollection<Guid> eventIds, string by) => Write(async db =>
    {
        foreach (var e in await db.Events.Where(e => eventIds.Contains(e.Id) && e.Status == "Open").ToListAsync()) { e.Status = "Resolved"; e.Note = "Read by " + by; }
        return 0;
    });

    /// Whether this invigilator may see this student (through one of their groups or an exam they invigilate).
    public Task<bool> CanSeeStudentAsync(Guid staffId, Guid candidateId) => Read(async db =>
        await (from m in db.GroupMembers join i in db.GroupInvigilators on m.GroupId equals i.GroupId
               where m.CandidateId == candidateId && i.StaffId == staffId select m).AnyAsync() ||
        await (from a in db.Assignments join i in db.ExamInvigilators on a.ExamId equals i.ExamId
               where a.CandidateId == candidateId && i.StaffId == staffId select a).AnyAsync());

    public Task<bool> IsGroupInvigilatorAsync(Guid staffId, Guid groupId) => Read(db => db.GroupInvigilators.AnyAsync(i => i.GroupId == groupId && i.StaffId == staffId));

    /// Exams the group's students sit that have not closed, soonest first.
    public Task<List<ExamRow>> GetGroupExamsAsync(Guid groupId) => Read(async db =>
    {
        var ids = await db.GroupMembers.Where(m => m.GroupId == groupId).Select(m => m.CandidateId).ToListAsync();
        var only = (await db.Groups.FindAsync(groupId))?.ExamId;
        var exams = await (from a in db.Assignments join e in db.Exams on a.ExamId equals e.Id where ids.Contains(a.CandidateId) && (only == null || e.Id == only) select e).Distinct().ToListAsync();
        var now = NowMs;
        return exams.Where(e => Visible(e))
            .OrderBy(e => Closed(e) || now >= DeadlineMs(e, 0) ? 1 : 0).ThenBy(e => Math.Abs(e.StartsAtMs - now)).ToList();
    });

    public sealed record StudentTile(Guid CandidateId, string Number, string Name, bool Active, bool Online, string? DeviceLabel, long LastSeenMs,
        string? Computer, string? Platform, string? AppVersion, string? Ip, bool Assigned, MonitorRow? Exam, string? Attendance, int Pending, string? Access = null);

    /// The class grid: every student in the group with their computer, sign-in and the chosen exam's state.
    public async Task<List<StudentTile>> GetGroupBoardAsync(Guid groupId, Guid? examId)
    {
        var monitor = examId is Guid ex ? (await GetMonitorAsync(ex)).ToDictionary(r => r.CandidateId) : [];
        var attendance = examId is Guid ex2 ? await GetAttendanceAsync(ex2) : [];
        var sync = examId is Guid ex3 ? await GetSyncStatusAsync(ex3) : [];
        return await Read(async db =>
        {
            var ids = await db.GroupMembers.Where(m => m.GroupId == groupId).Select(m => m.CandidateId).ToListAsync();
            var students = await db.Candidates.Where(c => ids.Contains(c.Id)).OrderBy(c => c.Number).ToListAsync();
            var devices = await db.Devices.Where(d => d.LastCandidateId != null && ids.Contains(d.LastCandidateId.Value)).ToListAsync();
            var now = NowMs;
            return students.Select(c =>
            {
                var online = c.ActiveSessionId is not null && now - c.ActiveSeenMs < SessionIdleMs;
                var device = (c.ActiveDevice is { } key ? devices.FirstOrDefault(d => d.DeviceKey == key) : null)
                    ?? devices.Where(d => d.LastCandidateId == c.Id).OrderByDescending(d => d.LastSeenMs).FirstOrDefault();
                monitor.TryGetValue(c.Id, out var row);
                return new StudentTile(c.Id, c.Number, c.Name, c.Active, online, online ? c.ActiveDeviceLabel : null, Math.Max(c.LastSeenMs, c.ActiveSeenMs),
                    device?.Name, device?.Platform, device?.AppVersion, device?.LastIp, row is not null, row, attendance.GetValueOrDefault(c.Id)?.Status is { Length: > 0 } st ? st : null,
                    sync.GetValueOrDefault(c.Id)?.Pending ?? 0, attendance.GetValueOrDefault(c.Id)?.Access);
            }).ToList();
        });
    }

    // ================================================================== one student, everything about them
    public sealed record StudentExam(ExamRow Exam, MonitorRow? Row, string? Attendance, string? AttendanceBy, SyncStatus? Sync, MarkingSheet? Sheet);
    public sealed record StudentOverview(CandidateRow Student, bool Online, IReadOnlyList<DeviceRow> Computers, IReadOnlyList<string> Groups, IReadOnlyList<StudentExam> Exams);

    public async Task<StudentOverview?> GetStudentOverviewAsync(Guid candidateId)
    {
        var basics = await Read(async db =>
        {
            var c = await db.Candidates.FindAsync(candidateId);
            if (c is null) return default;
            var exams = await (from a in db.Assignments join e in db.Exams on a.ExamId equals e.Id where a.CandidateId == candidateId select e).ToListAsync();
            var computers = await db.Devices.Where(d => d.LastCandidateId == candidateId || (c.ActiveDevice != null && d.DeviceKey == c.ActiveDevice))
                .OrderByDescending(d => d.LastSeenMs).Take(5).ToListAsync();
            var groups = await (from m in db.GroupMembers join g in db.Groups on m.GroupId equals g.Id where m.CandidateId == candidateId select g.Name).ToListAsync();
            return (c, exams, computers, groups);
        });
        if (basics.c is null) return null;
        var list = new List<StudentExam>();
        foreach (var exam in basics.exams.Where(Visible).OrderByDescending(e => e.StartsAtMs))
        {
            var row = (await GetMonitorAsync(exam.Id)).FirstOrDefault(r => r.CandidateId == candidateId);
            var att = (await GetAttendanceAsync(exam.Id)).GetValueOrDefault(candidateId);
            var sync = (await GetSyncStatusAsync(exam.Id)).GetValueOrDefault(candidateId);
            var sheet = row?.AttemptId is Guid id ? await GetMarkingSheetAsync(id) : null;
            list.Add(new StudentExam(exam, row, att?.Status, att is null ? null : $"{att.MarkedBy}, {At(att.MarkedMs):dd MMM HH:mm}", sync, sheet));
        }
        var online = basics.c.ActiveSessionId is not null && NowMs - basics.c.ActiveSeenMs < SessionIdleMs;
        return new StudentOverview(basics.c, online, basics.computers, basics.groups, list);
    }

    public Task<List<EventRow>> GetStudentEventsAsync(Guid candidateId) => Read(db =>
        db.Events.Where(e => e.CandidateId == candidateId && e.Severity > 0).OrderByDescending(e => e.AtMs).Take(200).ToListAsync());

    public Task SetStudentSubjectsAsync(Guid candidateId, IEnumerable<string> subjects) => Write(async db =>
    {
        if (await db.Candidates.FindAsync(candidateId) is { } c) c.Subjects = NormalizeSubjects(string.Join(';', subjects));
        return 0;
    }).ContinueWith(_ => SyncEnrolmentAsync()).Unwrap();

    private void Audit(ExamDbContext db, string actor, string action, string target, string detail) =>
        db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = NowMs, Actor = actor, Action = action, Target = target, Detail = detail });
}
