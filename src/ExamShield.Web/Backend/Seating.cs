using System.Security.Cryptography;
using System.Text;
using ExamShield.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

public sealed partial class ExamRepository
{
    public sealed record HallPlan(Guid Id, string Name, string Building, int Capacity);
    public sealed record SeatPlan(Guid Id, string Label, Guid? DeviceId, string? Device, string Connection, string? Candidate, string? Roll);
    public sealed record Workstation(Guid Id, string Name, string Platform, string Version, string Status, bool Online, long LastSeenMs);
    public Task<bool> IsExamCodeInUseAsync(string? code, Guid? except = null) => Read(db =>
        db.Exams.AnyAsync(e => e.Id != except && e.Code.ToLower() == (code ?? "").Trim().ToLower()));

    public Task UpdateScheduleAsync(Guid examId, string title, string code, string subject, string instructions,
        DateTimeOffset start, int duration) => Write(async db =>
    {
        var exam = await GetEditableExamAsync(db, examId);
        var starts = start.ToUnixTimeMilliseconds();
        if (string.IsNullOrWhiteSpace(title) || string.IsNullOrWhiteSpace(code) || duration is < 1 or > 720 || starts <= NowMs)
            throw new ArgumentException("Enter a title, test code, future start and duration from 1 to 720 minutes.");
        code = code.Trim();
        if (await db.Exams.AnyAsync(e => e.Id != examId && e.Code.ToLower() == code.ToLower()))
            throw new ArgumentException("An exam already uses this code.");
        if (exam.HallId is Guid hall)
        {
            var extras = await db.Assignments.Where(a => a.ExamId == examId).MaxAsync(a => (int?)a.ExtraMinutes) ?? 0;
            await EnsureHallAvailableAsync(db, hall, starts, starts + (duration + extras) * 60_000L, examId);
        }
        exam.Code = code;
        (exam.Title, exam.Subject, exam.Instructions) = (title.Trim(), subject.Trim(), instructions.Trim());
        (exam.StartsAtMs, exam.DurationMinutes) = (starts, duration);
        return 0;
    });

    public Task CancelScheduledExamAsync(Guid examId) => Write(async db =>
    {
        var exam = await GetEditableExamAsync(db, examId);
        exam.Status = (int)ExamStatus.Cancelled;
        return 0;
    });

    private async Task<ExamRow> GetEditableExamAsync(ExamDbContext db, Guid examId)
    {
        var exam = await db.Exams.FindAsync(examId);
        if (exam is null || exam.Status != (int)ExamStatus.Scheduled || exam.StartsAtMs <= NowMs || await db.Attempts.AnyAsync(a => a.ExamId == examId))
            throw new ArgumentException("Only scheduled exams that have yet to open can be changed.");
        return exam;
    }

    public static string? DeviceDigest(string? token) => token is { Length: 64 } && token.All(Uri.IsHexDigit)
        ? Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token.ToLowerInvariant()))) : null;

    private static Task<DeviceRow?> ResolveWorkstationAsync(ExamDbContext db, string? token)
    {
        var key = DeviceDigest(token);
        return key is null ? Task.FromResult<DeviceRow?>(null) : db.Devices.SingleOrDefaultAsync(d => d.DeviceKey == key);
    }

    private async Task<bool> IsAssignedWorkstationAsync(ExamDbContext db, AssignmentRow assignment, DeviceRow? device)
    {
        if (device is null || device.LastSeenMs < NowMs - 50_000) return false;
        // An exam held in a hall needs the computer linked to the student's seat; an exam with no hall only needs the ExamShield app.
        var hallExam = await db.Exams.AnyAsync(e => e.Id == assignment.ExamId && e.HallId != null);
        if (!hallExam) return true;
        return device.Status == "Approved" && assignment.SeatId is Guid seat && await db.Seats.AnyAsync(s => s.Id == seat && s.DeviceId == device.Id);
    }

    public Task<string> IssueDeviceEnrollmentAsync(string actor) => Write(async db =>
    {
        var now = NowMs;
        db.DeviceEnrollments.RemoveRange(await db.DeviceEnrollments.Where(e => e.ExpiresMs <= now).ToListAsync());
        var code = Convert.ToHexString(RandomNumberGenerator.GetBytes(12));
        db.DeviceEnrollments.Add(new DeviceEnrollmentRow { Digest = EnrollmentDigest(code), ExpiresMs = now + 900_000 });
        db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = now, Actor = actor, Action = "Workstation enrollment issued" });
        return code;
    });

    private static string EnrollmentDigest(string code) => Convert.ToHexString(SHA256.HashData(Encoding.ASCII.GetBytes(code.ToUpperInvariant())));

    public Task<Guid?> RegisterWorkstationAsync(string? token, string? name, string? platform, string? version, string? enrollmentCode = null) =>
        Write<Guid?>(async db =>
        {
            var digest = DeviceDigest(token);
            name = name?.Trim();
            if (digest is null || name is not { Length: > 0 and <= 100 } || platform is not { Length: > 0 and <= 24 } ||
                version is not { Length: > 0 and <= 24 }) return null;
            var workstation = await db.Devices.SingleOrDefaultAsync(d => d.DeviceKey == digest);
            if (workstation is null)
            {
                // Computers register themselves as "Pending" the first time the Student app opens; an administrator links
                // them to a seat (which approves them). An enrollment code is still accepted but no longer needed.
                var stale = NowMs - 14L * 86_400_000L;
                db.Devices.RemoveRange(await db.Devices.Where(d => d.Status == "Pending" && d.LastSeenMs < stale).ToListAsync());
                if (await db.Devices.CountAsync(d => d.Status == "Pending") >= 500) return null;
                var code = enrollmentCode?.Trim();
                if (code is { Length: 24 } && code.All(Uri.IsHexDigit) && await db.DeviceEnrollments.FindAsync(EnrollmentDigest(code)) is { } used)
                    db.DeviceEnrollments.Remove(used);
                workstation = new DeviceRow
                {
                    Id = Guid.NewGuid(), DeviceKey = digest, FirstSeenMs = NowMs, Name = name,
                    Hostname = name, Platform = platform, Status = "Pending"
                };
                db.Devices.Add(workstation);
            }
            workstation.AppVersion = version;
            workstation.LastSeenMs = NowMs;
            return workstation.Id;
        });

    public Task<List<HallPlan>> GetHallPlansAsync() => Read(db =>
        db.Halls.Where(h => !h.Archived).OrderBy(h => h.Name)
            .Select(h => new HallPlan(h.Id, h.Name, h.Building, db.Seats.Count(s => s.HallId == h.Id))).ToListAsync());

    public Task<List<Workstation>> GetWorkstationsAsync() => Read(db =>
        db.Devices.OrderBy(d => d.Name).Select(d => new Workstation(d.Id, d.Name, d.Platform, d.AppVersion, d.Status,
            d.LastSeenMs >= NowMs - 50_000L, d.LastSeenMs)).ToListAsync());

    public Task<Guid> CreateHallAsync(string name, string building, int capacity) => Write(async db =>
    {
        name = name.Trim();
        building = building.Trim();
        if (name.Length is < 1 or > 80 || building.Length > 80 || capacity is < 1 or > 500)
            throw new ArgumentException("Enter a hall name and a capacity from 1 to 500.");
        if (await db.Halls.AnyAsync(h => !h.Archived && h.Name == name)) throw new ArgumentException("A hall with this name already exists.");
        var hall = new HallRow { Id = Guid.NewGuid(), Name = name, Building = building, CreatedMs = NowMs };
        db.Halls.Add(hall);
        for (var number = 1; number <= capacity; number++)
        {
            var row = (number - 1) / 8 + 1;
            db.Seats.Add(new SeatRow { Id = Guid.NewGuid(), HallId = hall.Id, Number = number, Row = row, Label = $"R{row:00}-{(number - 1) % 8 + 1:00}" });
        }
        return hall.Id;
    });

    public Task<List<SeatPlan>> GetSeatPlansAsync(Guid hallId, Guid? examId) => Read(async db =>
    {
        var seats = await db.Seats.Where(s => s.HallId == hallId).OrderBy(s => s.Number).ToListAsync();
        var devices = await db.Devices.ToDictionaryAsync(d => d.Id);
        var assignments = examId is null ? [] : await (from a in db.Assignments join c in db.Candidates on a.CandidateId equals c.Id
                          where a.ExamId == examId && a.SeatId != null select new { a.SeatId, c.Name, c.Number }).ToListAsync();
        var now = NowMs;
        return seats.Select(s =>
        {
            var device = s.DeviceId is Guid id ? devices.GetValueOrDefault(id) : null;
            var candidate = assignments.FirstOrDefault(a => a.SeatId == s.Id);
            var connection = device is null ? "Unassigned" : device.LastSeenMs < now - 50_000 ? "Offline" : "Connected";
            return new SeatPlan(s.Id, s.Label, s.DeviceId, device?.Name, connection, candidate?.Name, candidate?.Number);
        }).ToList();
    });

    public Task<bool> LinkWorkstationAsync(Guid seatId, Guid? deviceId, string actor) => Write(async db =>
    {
        var seat = await db.Seats.FindAsync(seatId);
        if (seat is null) return false;
        if (await db.Attempts.AnyAsync(a => a.Status == (int)AttemptStatus.InProgress && (a.DeviceId == seat.DeviceId && a.DeviceId != null || a.DeviceId == deviceId && deviceId != null)))
            return false;
        if (deviceId is Guid deviceKey)
        {
            var device = await db.Devices.FindAsync(deviceKey);
            if (device is null || await db.Seats.AnyAsync(s => s.Id != seatId && s.DeviceId == deviceId)) return false;
            device.Status = "Approved";
        }
        seat.DeviceId = deviceId;
        db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = NowMs, Actor = actor, Action = "Workstation seat updated", Target = seat.Label, Detail = deviceId?.ToString() ?? "Unlinked" });
        return true;
    });

    /// Links every unlinked computer that has contacted the server recently to the next free seat in the hall.
    public Task<int> AutoLinkWorkstationsAsync(Guid hallId, string actor) => Write(async db =>
    {
        var linked = await db.Seats.Where(s => s.DeviceId != null).Select(s => s.DeviceId!.Value).ToListAsync();
        var free = await db.Devices.Where(d => !linked.Contains(d.Id) && d.LastSeenMs >= NowMs - 50_000L).OrderBy(d => d.Name).ToListAsync();
        var seats = await db.Seats.Where(s => s.HallId == hallId && s.DeviceId == null).OrderBy(s => s.Number).ToListAsync();
        var count = Math.Min(free.Count, seats.Count);
        for (var i = 0; i < count; i++)
        {
            seats[i].DeviceId = free[i].Id; free[i].Status = "Approved";
            db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = NowMs, Actor = actor, Action = "Workstation seat updated", Target = seats[i].Label, Detail = free[i].Id.ToString() });
        }
        return count;
    });

    public Task<Guid> PublishExamAsync(Exam exam, IReadOnlyList<Guid> questionIds, IReadOnlyList<Guid> candidates,
        bool flag, bool back, bool fullscreen, bool clipboard, bool requireApp, string? accessCode) => Write(async db =>
    {
        var subjectName = exam.Subject.Trim();
        if (subjectName.Length == 0) throw new ArgumentException("Choose the subject this exam belongs to.");
        var subjectRow = (await db.Subjects.ToListAsync()).FirstOrDefault(s => s.Name.Equals(subjectName, StringComparison.OrdinalIgnoreCase))
            ?? throw new ArgumentException("That subject does not exist. An administrator creates subjects first.");
        if (await db.Staff.AnyAsync(s => s.Id == exam.OwnerId && s.Role == (int)Role.Examiner) && subjectRow.ExaminerId != exam.OwnerId)
            throw new ArgumentException("You are not the examiner for this subject.");
        subjectName = subjectRow.Name;
        var hallId = exam.HallId;
        var seats = new List<SeatRow>();
        if (hallId is Guid hid)
        {
            if (!await db.Halls.AnyAsync(h => h.Id == hid && !h.Archived)) throw new ArgumentException("Select an available hall.");
            seats = await db.Seats.Where(s => s.HallId == hid).OrderBy(s => s.Number).ToListAsync();
            if (candidates.Distinct().Count() != candidates.Count || candidates.Count > seats.Count)
                throw new ArgumentException($"This hall has {seats.Count} seats but {candidates.Count} students are selected.");
        }
        if (await db.Candidates.CountAsync(c => c.Active && candidates.Contains(c.Id)) != candidates.Count)
            throw new ArgumentException("One or more selected students are inactive.");
        if (string.IsNullOrWhiteSpace(exam.Title) || string.IsNullOrWhiteSpace(exam.Code) || exam.Duration.TotalMinutes is < 1 or > 720 ||
            exam.StartsAt.ToUnixTimeMilliseconds() < NowMs - 60_000)
            throw new ArgumentException("Check the title, code, start time and duration.");
        var code = exam.Code.Trim();
        if (await db.Exams.AnyAsync(e => e.Code.ToLower() == code.ToLower())) throw new ArgumentException("An exam already uses this code.");
        var questions = await db.Questions.Where(q => !q.Archived && questionIds.Contains(q.Id)).ToListAsync();
        if (questionIds.Count == 0 || questions.Count != questionIds.Count) throw new ArgumentException("Select valid questions.");
        var starts = exam.StartsAt.ToUnixTimeMilliseconds();
        var ends = starts + (long)exam.Duration.TotalMilliseconds;
        if (hallId is Guid hallToCheck)
        {
            await EnsureHallAvailableAsync(db, hallToCheck, starts, ends);
            if (requireApp && seats.Count(s => s.DeviceId != null) < candidates.Count)
                throw new ArgumentException("There are not enough linked workstations for the enrolled students.");
            if (requireApp) seats = seats.Where(s => s.DeviceId != null).ToList();
        }
        db.Exams.Add(new ExamRow
        {
            Id = exam.Id, Code = exam.Code.Trim(), Title = exam.Title.Trim(), Subject = subjectName,
            Status = (int)ExamStatus.Scheduled, StartsAtMs = starts, DurationMinutes = (int)exam.Duration.TotalMinutes,
            OwnerId = exam.OwnerId, HallId = hallId, TotalMarks = questions.Sum(q => q.Marks), Instructions = exam.Instructions,
            AllowFlagging = flag, AllowBackNavigation = back, RequireFullscreen = fullscreen, BlockClipboard = clipboard,
            RequireApp = requireApp, AccessCode = string.IsNullOrWhiteSpace(accessCode) ? NewAccessCode() : accessCode.Trim()
        });
        db.ExamQuestions.AddRange(questionIds.Select((id, i) => new ExamQuestionRow { ExamId = exam.Id, QuestionId = id, Order = i + 1 }));
        var enrolledIds = (await db.Candidates.Where(c => c.Active).ToListAsync())
            .Where(c => c.Subjects.Split(';', StringSplitOptions.RemoveEmptyEntries).Any(s => s.Equals(subjectName, StringComparison.OrdinalIgnoreCase))).Select(c => c.Id).ToHashSet();
        db.Assignments.AddRange(candidates.Select((id, i) => new AssignmentRow { ExamId = exam.Id, CandidateId = id, SeatId = hallId is null ? null : seats[i].Id, Manual = !enrolledIds.Contains(id) }));
        // Enrolled students the examiner unticked are exempt: they never get this exam, even after later enrolment syncs.
        foreach (var exempt in enrolledIds.Where(id => !candidates.Contains(id))) db.ExamExemptions.Add(new ExamExemptionRow { ExamId = exam.Id, CandidateId = exempt });
        return exam.Id;
    });

    private static async Task EnsureHallAvailableAsync(ExamDbContext db, Guid hallId, long starts, long ends, Guid? except = null)
    {
        var conflicts = await db.Exams.Where(e => e.Id != except && e.HallId == hallId && e.Status != (int)ExamStatus.Draft &&
            e.Status != (int)ExamStatus.Cancelled && e.Status != (int)ExamStatus.Completed && e.Status != (int)ExamStatus.Released &&
            e.StartsAtMs < ends).ToListAsync();
        foreach (var row in conflicts)
        {
            var extra = await db.Assignments.Where(a => a.ExamId == row.Id).MaxAsync(a => (int?)a.ExtraMinutes) ?? 0;
            if (DeadlineMs(row, extra) > starts) throw new ArgumentException("The selected hall already has an exam during this time.");
        }
    }
}
