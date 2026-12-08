using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using ExamShield.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

/// <summary>
/// The examination backend: persistent exams, question bank, candidate roster, attempts,
/// autosaved responses, automatic + manual marking, invigilation events and messages.
/// Implements the staff-facing service contracts so the existing Blazor pages run on real
/// data, and exposes the candidate operations used by <see cref="CandidateApi"/>.
/// </summary>
public sealed partial class ExamRepository(IDbContextFactory<ExamDbContext> factory, TimeProvider time) :
    IExamService, IQuestionBankService, IAttemptService, IIncidentService, IReportingService, IUserService
{
    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);
    private readonly SemaphoreSlim _write = new(1, 1);

    /// <summary>Raised after any change, so live staff pages can refresh.</summary>
    public event Action? Changed;
    private void RaiseChanged() { try { Changed?.Invoke(); } catch { /* a page went away */ } }

    public long NowMs => time.GetUtcNow().ToUnixTimeMilliseconds();
    private static DateTimeOffset At(long ms) => DateTimeOffset.FromUnixTimeMilliseconds(ms).ToOffset(TimeSpan.FromHours(5));
    private static long Ms(DateTimeOffset t) => t.ToUnixTimeMilliseconds();

    private async Task<T> Write<T>(Func<ExamDbContext, Task<T>> work)
    {
        await _write.WaitAsync();
        try
        {
            await using var db = await factory.CreateDbContextAsync();
            var result = await work(db);
            await db.SaveChangesAsync();
            return result;
        }
        finally { _write.Release(); RaiseChanged(); }
    }

    private async Task<T> Read<T>(Func<ExamDbContext, Task<T>> work)
    {
        await using var db = await factory.CreateDbContextAsync();
        return await work(db);
    }

    // ------------------------------------------------------------------ PINs
    public static string HashPin(string pin)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var hash = Rfc2898DeriveBytes.Pbkdf2(pin, salt, 100_000, HashAlgorithmName.SHA256, 32);
        return Convert.ToBase64String(salt) + "." + Convert.ToBase64String(hash);
    }

    internal static bool VerifyPin(string pin, string stored)
    {
        var parts = stored.Split('.');
        if (parts.Length != 2) return false;
        var salt = Convert.FromBase64String(parts[0]);
        var want = Convert.FromBase64String(parts[1]);
        var got = Rfc2898DeriveBytes.Pbkdf2(pin, salt, 100_000, HashAlgorithmName.SHA256, 32);
        return CryptographicOperations.FixedTimeEquals(want, got);
    }

    // ------------------------------------------------------------------ timing rules
    /// The test window opens at StartsAt and closes Duration later; a candidate's own
    /// deadline adds their extra time. "When the test closes, answers are submitted."
    public static long DeadlineMs(ExamRow exam, int extraMinutes) =>
        exam.ClosedAtMs ?? exam.StartsAtMs + (exam.DurationMinutes + extraMinutes) * 60_000L;

    private static bool Visible(ExamRow e) => e.Status is not ((int)ExamStatus.Draft or (int)ExamStatus.Cancelled);
    private static bool Closed(ExamRow e) => e.Status is (int)ExamStatus.Completed or (int)ExamStatus.Released;

    // ================================================================== candidate side
    public Task<CandidateRow?> LoginAsync(string number, string pin) => Read(async db =>
    {
        var identity = number.Trim().ToLowerInvariant();
        var c = await db.Candidates.FirstOrDefaultAsync(x => (x.Number.ToLower() == identity || x.Email.ToLower() == identity) && x.Active);
        return c is not null && VerifyPin(pin, c.PinHash) ? c : null;
    });

    public Task<Guid?> FindCandidateLoginIdAsync(string number) => Read(db =>
        db.Candidates.Where(c => c.Number.ToLower() == number.ToLower() || c.Email.ToLower() == number.ToLower()).Select(c => (Guid?)c.Id).FirstOrDefaultAsync());

    public Task<CandidateRow?> GetCandidateAsync(Guid id) => Read(db => db.Candidates.FirstOrDefaultAsync(x => x.Id == id));

    public Task<bool> IdentityVerifiedAsync(Guid candidateId, string sessionId) => Read(db =>
        db.IdentityChecks.AnyAsync(x => x.CandidateId == candidateId && x.SessionId == sessionId && x.Photo != null));

    public sealed record IdentityCheckResult(bool Ok, string? Error, long VerifiedMs);
    public const double MicrophoneMinRms = 0.0012;
    public const int MicrophoneMinActiveMs = 600;
    public const int MicrophoneWindowMs = 8000;

    /// <summary>
    /// Completes the ID-card + live-voice ceremony for this login session. The
    /// document bytes and audio are never stored. A SHA-256 digest, byte count and
    /// voice signal measurements provide an auditable record without retaining the
    /// student's ID image or voice recording.
    /// </summary>
    public Task<IdentityCheckResult> CompleteIdentityCheckAsync(Guid candidateId, string sessionId, byte[] cardImage, double voicePeak, int voiceDurationMs) => Write(async db =>
    {
        if (cardImage.Length is < 10_000 or > 2_000_000)
            return new IdentityCheckResult(false, "Take a clear photo of your face.", 0);
        if (!TryReadJpeg(cardImage, out var width, out var height) || width < 320 || height < 240)
            return new IdentityCheckResult(false, "Take a live photo with the camera.", 0);
        if (cardImage.Length < width * height * 0.012)      // blank, black or covered frames compress to almost nothing
            return new IdentityCheckResult(false, "The photo looks blank or covered. Show your face clearly in good light.", 0);
        if (!double.IsFinite(voicePeak) || voicePeak is < MicrophoneMinRms or > 1 ||
            voiceDurationMs is < MicrophoneMinActiveMs or > MicrophoneWindowMs)
            return new IdentityCheckResult(false, "The microphone picked up too little sound. Try again and say a short sentence at your usual pace.", 0);

        var now = NowMs;
        var row = await db.IdentityChecks.FirstOrDefaultAsync(x => x.SessionId == sessionId);
        if (row is null)
        {
            row = new IdentityCheckRow { Id = Guid.NewGuid(), CandidateId = candidateId, SessionId = sessionId };
            db.IdentityChecks.Add(row);
        }
        row.CandidateId = candidateId;
        row.CardSha256 = Convert.ToHexString(SHA256.HashData(cardImage));
        row.CardBytes = cardImage.Length;
        row.Photo = cardImage;
        row.VoicePeak = Math.Round(voicePeak, 4);
        row.VoiceDurationMs = voiceDurationMs;
        row.VerifiedMs = now;
        db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = now, Actor = candidateId.ToString(), Action = "Check-in captured", Target = sessionId, Detail = "Photo available for invigilator review. Microphone level checked; no audio retained." });
        return new IdentityCheckResult(true, null, now);
    });

    public Task<StaffRow?> LoginStaffAsync(string email, string password) => Write(async db =>
    {
        var normalized = email.Trim().ToLowerInvariant();
        var staff = await db.Staff.FirstOrDefaultAsync(x => x.Email.ToLower() == normalized && x.Active);
        if (staff is null || !VerifyPin(password, staff.PasswordHash)) return null;
        staff.LastLoginMs = NowMs;
        db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = NowMs, Actor = staff.Name, Action = "Staff signed in", Target = staff.Email, Detail = ((Role)staff.Role).ToString() });
        return staff;
    });

    public Task<StaffRow?> GetStaffAsync(Guid id) => Read(db => db.Staff.FirstOrDefaultAsync(x => x.Id == id && x.Active));

    public async Task<IReadOnlyList<User>> GetUsersAsync(Role? role = null, CancellationToken cancellationToken = default)
    {
        return await Read<IReadOnlyList<User>>(async db =>
        {
            var users = new List<User>();
            if (role is null or Role.Student)
                users.AddRange(await db.Candidates.Select(c => new User(c.Id, c.Name, c.Email, Role.Student, c.Active, c.Number)).ToListAsync(cancellationToken));
            if (role != Role.Student)
                users.AddRange(await db.Staff.Where(s => role == null || s.Role == (int)role)
                    .Select(s => new User(s.Id, s.Name, s.Email, (Role)s.Role, s.Active, null)).ToListAsync(cancellationToken));
            return users.OrderBy(u => u.DisplayName).ToArray();
        });
    }

    public Task<User> SaveAsync(User user, CancellationToken cancellationToken = default) =>
        throw new InvalidOperationException("Use account creation with an initial password.");

    public sealed record BulkStudent(string Number, string Name, string? Email, string Subjects);
    public sealed record BulkResult(string Number, string Name, string Login, string? Password, string Subjects, string? Error);
    private const string PasswordAlphabet = "ABCDEFGHJKLMNPQRSTUVWXYZabcdefghjkmnpqrstuvwxyz23456789";

    /// Creates many student accounts at once, each with its own generated password and subject enrolment.
    public async Task<List<BulkResult>> BulkCreateStudentsAsync(IReadOnlyList<BulkStudent> rows)
    {
        var results = new List<BulkResult>();
        if (rows.Count is 0 or > 2000) throw new ArgumentException("Upload between 1 and 2000 students.");
        foreach (var row in rows)
        {
            var number = (row.Number ?? "").Trim(); var name = (row.Name ?? "").Trim();
            var (subjects, unknown) = await ResolveSubjectsAsync(row.Subjects);
            if (unknown.Count > 0) { results.Add(new BulkResult(number, name, number, null, subjects, "Unknown subject: " + string.Join(", ", unknown) + ". Create it under Subjects first.")); continue; }
            var email = string.IsNullOrWhiteSpace(row.Email) ? $"{new string(number.ToLowerInvariant().Where(char.IsLetterOrDigit).ToArray())}@students.examshield.local" : row.Email.Trim();
            var password = new string(Enumerable.Range(0, 16).Select(_ => PasswordAlphabet[System.Security.Cryptography.RandomNumberGenerator.GetInt32(PasswordAlphabet.Length)]).ToArray());
            try
            {
                await CreateUserAsync(new User(Guid.NewGuid(), name, email, Role.Student, CandidateNumber: number), password);
                if (subjects.Length > 0)
                    await Write(async db => { var c = await db.Candidates.FirstAsync(x => x.Number == number); c.Subjects = subjects; return 0; });
                results.Add(new BulkResult(number, name, number, password, subjects, null));
            }
            catch (ArgumentException ex) { results.Add(new BulkResult(number, name, number, null, subjects, ex.Message)); }
        }
        await SyncEnrolmentAsync();
        return results;
    }

    public Task<List<CandidateRow>> GetEnrolledAsync(string? subject) => Read(async db =>
    {
        var all = await db.Candidates.Where(c => c.Active).OrderBy(c => c.Number).ToListAsync();
        if (string.IsNullOrWhiteSpace(subject)) return all;
        return all.Where(c => c.Subjects.Split(';', StringSplitOptions.RemoveEmptyEntries).Any(s => s.Equals(subject.Trim(), StringComparison.OrdinalIgnoreCase))).ToList();
    });

    public static string NormalizeSubjects(string? raw) =>
        string.Join(';', (raw ?? "").Split([';', ',', '|', '\n'], StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Where(x => x.Length <= 80).Distinct(StringComparer.OrdinalIgnoreCase).Take(30));

    public Task<User> CreateUserAsync(User user, string password) => Write(async db =>
    {
        var email = user.Email.Trim().ToLowerInvariant();
        var name = user.DisplayName.Trim();
        var number = user.CandidateNumber?.Trim();
        if (name.Length is 0 or > 120 || email.Length is 0 or > 254 || !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email))
            throw new ArgumentException("Enter a name and a valid email address.");
        if (password.Length is < 16 or > 256) throw new ArgumentException("Use a password of 16 to 256 characters.");
        if (await db.Staff.AnyAsync(s => s.Email.ToLower() == email) || await db.Candidates.AnyAsync(c => c.Email.ToLower() == email))
            throw new ArgumentException("That email already belongs to an account.");
        if (user.Role == Role.Student)
        {
            if (string.IsNullOrWhiteSpace(number) || number.Length > 40) throw new ArgumentException("Enter a candidate number of up to 40 characters.");
            var normalizedNumber = number.ToLowerInvariant();
            if (await db.Candidates.AnyAsync(c => c.Number.ToLower() == normalizedNumber)) throw new ArgumentException("That candidate number already exists.");
            db.Candidates.Add(new CandidateRow { Id = user.Id, Number = number, Name = name, Email = email, PinHash = HashPin(password) });
        }
        else
        {
            if (user.Role is not (Role.SuperAdmin or Role.Examiner or Role.Invigilator)) throw new ArgumentException("Choose a valid role.");
            db.Staff.Add(new StaffRow { Id = user.Id, Email = email, Name = name, Role = (int)user.Role,
                PasswordHash = HashPin(password), SecurityStamp = Guid.NewGuid().ToString("N"), CreatedMs = NowMs });
        }
        return user with { DisplayName = name, Email = email, CandidateNumber = number };
    });

    public Task UpdateAccountAsync(Guid id, string name, string email, string? roll) => Write(async db =>
    {
        name = name.Trim();
        email = email.Trim().ToLowerInvariant();
        roll = roll?.Trim();
        if (name.Length is 0 or > 120 || email.Length is 0 or > 254 ||
            !new System.ComponentModel.DataAnnotations.EmailAddressAttribute().IsValid(email))
            throw new ArgumentException("Enter a name and a valid email address.");
        if (await db.Staff.AnyAsync(s => s.Id != id && s.Email.ToLower() == email) ||
            await db.Candidates.AnyAsync(c => c.Id != id && c.Email.ToLower() == email))
            throw new ArgumentException("That email already belongs to an account.");
        if (await db.Staff.FindAsync(id) is { } staff)
            (staff.Name, staff.Email) = (name, email);
        else if (await db.Candidates.FindAsync(id) is { } candidate)
        {
            if (roll is not { Length: > 0 and <= 40 }) throw new ArgumentException("Enter a candidate number of up to 40 characters.");
            if (await db.Candidates.AnyAsync(c => c.Id != id && c.Number.ToLower() == roll.ToLower()))
                throw new ArgumentException("That candidate number already exists.");
            (candidate.Name, candidate.Email, candidate.Number) = (name, email, roll);
        }
        else throw new ArgumentException("The account could not be found.");
        return 0;
    });

    public Task ResetAccountPasswordAsync(Guid id, string password, string? currentPassword = null) => Write(async db =>
    {
        if (password.Length is < 16 or > 256) throw new ArgumentException("Use a password of 16 to 256 characters.");
        if (await db.Staff.FindAsync(id) is { } staff)
        {
            if (currentPassword is not null && !VerifyPin(currentPassword, staff.PasswordHash)) throw new ArgumentException("The current password is incorrect.");
            staff.PasswordHash = HashPin(password);
            staff.SecurityStamp = Guid.NewGuid().ToString("N");
        }
        else if (await db.Candidates.FindAsync(id) is { } candidate)
        {
            if (currentPassword is not null && !VerifyPin(currentPassword, candidate.PinHash)) throw new ArgumentException("The current password is incorrect.");
            candidate.PinHash = HashPin(password);
            candidate.SecurityStamp = Guid.NewGuid().ToString("N");
            foreach (var attempt in await db.Attempts.Where(a => a.CandidateId == id && a.Status == (int)AttemptStatus.InProgress).ToListAsync())
                attempt.NeedsApproval = true;
        }
        else throw new ArgumentException("The account could not be found.");
        return 0;
    });

    public Task<bool> SetActiveAsync(Guid userId, bool active, CancellationToken cancellationToken = default) => Write(async db =>
    {
        var staff = await db.Staff.FindAsync(userId);
        if (staff is not null)
        {
            if (!active && staff.Role == (int)Role.SuperAdmin && await db.Staff.CountAsync(s => s.Active && s.Role == (int)Role.SuperAdmin, cancellationToken) <= 1)
                return false;
            staff.Active = active;
            staff.SecurityStamp = Guid.NewGuid().ToString("N");
            return true;
        }
        var candidate = await db.Candidates.FindAsync(userId);
        if (candidate is null) return false;
        candidate.Active = active;
        candidate.SecurityStamp = Guid.NewGuid().ToString("N");
        if (!active)
        {
            var checks = await db.IdentityChecks.Where(check => check.CandidateId == userId).ToListAsync(cancellationToken);
            db.IdentityChecks.RemoveRange(checks);
        }
        return true;
    });

    public sealed record TestCard(Guid ExamId, string Code, string Title, string Subject, long StartsAtMs, long DeadlineMs,
        int DurationMinutes, int ExtraMinutes, string State, Guid? AttemptId, long? SubmittedMs, string? ReceiptCode,
        bool NeedsAccessCode, int QuestionCount, int TotalMarks, double? Score, bool ResultsReleased,
        double? McqScore = null, int McqTotal = 0, int WrittenCount = 0, string? Access = null);

    public Task<List<TestCard>> GetTestsAsync(Guid candidateId) => Read(async db =>
    {
        var now = NowMs;
        var rows = await (from a in db.Assignments
                          join e in db.Exams on a.ExamId equals e.Id
                          where a.CandidateId == candidateId
                          select new { e, a.ExtraMinutes }).ToListAsync();
        var attempts = await db.Attempts.Where(x => x.CandidateId == candidateId).ToListAsync();
        var counts = await db.ExamQuestions.GroupBy(x => x.ExamId).Select(g => new { g.Key, N = g.Count() }).ToDictionaryAsync(x => x.Key, x => x.N);
        var examIds = rows.Select(r => r.e.Id).ToList();
        var kinds = await (from eq in db.ExamQuestions join q in db.Questions on eq.QuestionId equals q.Id
                           where examIds.Contains(eq.ExamId) select new { eq.ExamId, q.Id, q.Type, q.Marks }).ToListAsync();
        var done = attempts.Where(a => a.Status is (int)AttemptStatus.Submitted or (int)AttemptStatus.AutoSubmitted).Select(a => a.Id).ToList();
        var awarded = await db.Responses.Where(r => done.Contains(r.AttemptId)).Select(r => new { r.AttemptId, r.QuestionId, r.Awarded }).ToListAsync();
        var marks = await db.Attendance.Where(x => x.CandidateId == candidateId && examIds.Contains(x.ExamId)).ToDictionaryAsync(x => x.ExamId);
        static bool Choice(int t) => t is (int)QuestionType.SingleChoice or (int)QuestionType.MultipleChoice or (int)QuestionType.TrueFalse;
        return rows.Where(r => Visible(r.e)).Select(r =>
        {
            var attempt = attempts.FirstOrDefault(x => x.ExamId == r.e.Id);
            var deadline = DeadlineMs(r.e, r.ExtraMinutes);
            var state = attempt?.Status switch
            {
                _ when Closed(r.e) || now >= deadline => attempt is null ? "missed" : "closed",
                (int)AttemptStatus.InProgress when attempt!.NeedsApproval => "locked",
                (int)AttemptStatus.InProgress => "inprogress",
                (int)AttemptStatus.Submitted or (int)AttemptStatus.AutoSubmitted => "submitted",
                _ when now < r.e.StartsAtMs => "upcoming",
                _ => "open",
            };
            var reference = string.Equals(r.e.Code, r.e.AccessCode ?? r.e.Code, StringComparison.OrdinalIgnoreCase) ? "" : r.e.Code;
            var mine = kinds.Where(k => k.ExamId == r.e.Id).ToList();
            double? mcq = null;
            if (attempt is not null && done.Contains(attempt.Id))
                mcq = mine.Where(k => Choice(k.Type)).Sum(k => awarded.FirstOrDefault(x => x.AttemptId == attempt.Id && x.QuestionId == k.Id)?.Awarded ?? 0);
            var mark = marks.GetValueOrDefault(r.e.Id);
            var access = !r.e.RequireAttendance ? null : mark?.Access == AccessBlocked ? "blocked" : mark?.Status != Present ? "not-present" : mark.Access == AccessGiven ? "given" : "waiting";
            return new TestCard(r.e.Id, reference, r.e.Title, r.e.Subject, r.e.StartsAtMs, deadline, r.e.DurationMinutes, r.ExtraMinutes,
                state, attempt?.Id, attempt?.SubmittedMs, attempt?.ReceiptCode, true,
                counts.GetValueOrDefault(r.e.Id), r.e.TotalMarks, attempt is { ResultsReleased: true } ? attempt.Score : null, attempt?.ResultsReleased ?? false,
                mcq, mine.Where(k => Choice(k.Type)).Sum(k => k.Marks), mine.Count(k => !Choice(k.Type)), access);
        }).OrderBy(t => t.State is "closed" or "missed").ThenBy(t => t.StartsAtMs).ToList();
    });

    public const string PendingStart = "Waiting for staff approval.";
    public const string PendingPrefix = "PENDING: ";
    public const string RejectedStartPrefix = "START REJECTED: ";
    private const string StartRequest = "Start permission requested";
    private const string ReopenRequest = "Reopen requested";
    private static bool IsActive(ExamRow exam, int extra, long now) =>
        Visible(exam) && !Closed(exam) && now >= exam.StartsAtMs && now < DeadlineMs(exam, extra);
    public static string NewAccessCode() => Convert.ToHexString(RandomNumberGenerator.GetBytes(4));

    public async Task<(Guid? AttemptId, string? Error)> StartAsync(Guid candidateId, Guid examId, string? accessCode, string? sessionId = null,
        bool requirePermission = false, string? deviceToken = null, bool requestAgain = false)
    {
        return await Write<(Guid?, string?)>(async db =>
        {
            var now = NowMs;
            var exam = await db.Exams.FirstOrDefaultAsync(x => x.Id == examId);
            var assignment = await db.Assignments.FirstOrDefaultAsync(x => x.ExamId == examId && x.CandidateId == candidateId);
            if (exam is null || assignment is null || !Visible(exam)) return (null, "You are not registered for this test.");
            if (now < exam.StartsAtMs) return (null, "The test has not opened yet.");
            if (Closed(exam) || now >= DeadlineMs(exam, assignment.ExtraMinutes)) return (null, "This test is closed.");
            var device = await ResolveWorkstationAsync(db, deviceToken);
            if (exam.RequireApp && !await IsAssignedWorkstationAsync(db, assignment, device))
                return (null, "Open ExamShield Student on the approved computer assigned to your seat.");
            var attempt = await db.Attempts.FirstOrDefaultAsync(x => x.ExamId == examId && x.CandidateId == candidateId);
            if (attempt is null)
            {
                if (!string.Equals(exam.AccessCode ?? exam.Code, accessCode?.Trim(), StringComparison.OrdinalIgnoreCase))
                    return (null, "That code is not correct. Ask your invigilator for the test code.");
                var startedByInvigilator = false;
                if (exam.RequireAttendance)
                {
                    var mark = await db.Attendance.FindAsync(examId, candidateId);
                    if (mark?.Access == AccessBlocked) return (null, BlockedMessage);
                    if (mark?.Status != Present) return (null, PendingPrefix + NotPresentMessage);
                    if (mark.Access != AccessGiven) return (null, PendingPrefix + NoAccessMessage);
                    startedByInvigilator = true;      // the invigilator took attendance and started the test: no second approval
                }
                if (requirePermission && !startedByInvigilator)
                {
                    var request = await db.Events.FirstOrDefaultAsync(e => e.ExamId == examId && e.CandidateId == candidateId && e.Type == StartRequest);
                    if (request is null)
                    {
                        request = new EventRow { Id = Guid.NewGuid(), ExamId = examId, CandidateId = candidateId, Type = StartRequest };
                        db.Events.Add(request);
                    }
                    if (request.Status == "Rejected" && !requestAgain)
                        return (null, RejectedStartPrefix + request.Summary);
                    if (request.Note != sessionId || request.Status != "Approved")
                    {
                        if (request.Note != sessionId || request.Status != "Open")
                        {
                            request.Note = sessionId;
                            request.AtMs = now;
                            request.Status = "Open";
                            request.Severity = (int)IncidentSeverity.Attention;
                            request.Summary = "Candidate completed the pre-test checks. Check their identity before approving.";
                        }
                        return (null, PendingStart);
                    }
                    request.Status = "Resolved";
                    request.Note = null;
                }
                attempt = new AttemptRow { Id = Guid.NewGuid(), ExamId = examId, CandidateId = candidateId, Status = (int)AttemptStatus.InProgress, StartedMs = now, LastSeenMs = now, SessionId = sessionId };
                db.Attempts.Add(attempt);
                AddEvent(db, exam.Id, attempt.Id, candidateId, IncidentSeverity.Information, "Started", "Candidate opened the test.", now, "Resolved");
            }
            else if (attempt.Status is (int)AttemptStatus.Submitted or (int)AttemptStatus.AutoSubmitted)
            {
                // Submission is final. Only an invigilator can reopen a test.
                return (null, attempt.Status == (int)AttemptStatus.AutoSubmitted
                    ? "Your answers were submitted automatically when the time ran out."
                    : "You have already submitted this test. It cannot be opened again.");
            }
            else if (exam.RequireAttendance && (await db.Attendance.FindAsync(examId, candidateId))?.Access == AccessBlocked)
                return (null, BlockedMessage);
            else if (sessionId is not null && Gate(db, exam, attempt, sessionId, now) is { } locked)
                return (null, locked);
            if (exam.Status is (int)ExamStatus.Scheduled or (int)ExamStatus.Prepared or (int)ExamStatus.Ready) exam.Status = (int)ExamStatus.Running;
            attempt.LastSeenMs = now;
            if (device is not null)
            {
                attempt.DeviceId = device.Id;
                device.LastCandidateId = candidateId;
                device.LastAttemptId = attempt.Id;
            }
            return (attempt.Id, null);
        });
    }

    private static Task<IdentityCheckRow?> FindPendingCheckInAsync(ExamDbContext db, Guid examId, Guid candidateId) =>
        (from request in db.Events join check in db.IdentityChecks on request.Note equals check.SessionId
         where request.ExamId == examId && request.CandidateId == candidateId && request.Type == StartRequest &&
               request.Status == "Open" && check.CandidateId == candidateId && check.Photo != null
         select check).FirstOrDefaultAsync();

    public Task<int> PurgeExpiredCheckInPhotosAsync() => Write(async db =>
        await db.IdentityChecks.Where(c => c.Photo != null && c.VerifiedMs < NowMs - 86_400_000L &&
                !db.Attempts.Any(a => a.SessionId == c.SessionId && a.Status == (int)AttemptStatus.InProgress))
            .ExecuteUpdateAsync(update => update.SetProperty(c => c.Photo, (byte[]?)null)));

    public Task<byte[]?> GetPendingCheckInPhotoAsync(Guid examId, Guid candidateId) => Read(async db =>
        (await FindPendingCheckInAsync(db, examId, candidateId))?.Photo);

    public Task<bool> ApproveStartAsync(Guid examId, Guid candidateId, string by, bool reviewedPhoto = false) => Write(async db =>
    {
        var request = await db.Events.FirstOrDefaultAsync(e => e.ExamId == examId && e.CandidateId == candidateId && e.Type == StartRequest && e.Status == "Open");
        var exam = await db.Exams.FindAsync(examId);
        var assignment = await db.Assignments.FindAsync(examId, candidateId);
        if (request is null || exam is null || assignment is null || !IsActive(exam, assignment.ExtraMinutes, NowMs)) return false;
        if (reviewedPhoto && await FindPendingCheckInAsync(db, examId, candidateId) is null) return false;
        request.Status = "Approved";
        AddEvent(db, examId, null, candidateId, IncidentSeverity.Information, "Start approved", $"{by} approved the start.", NowMs, "Resolved");
        return true;
    });

    public Task<bool> RejectStartAsync(Guid examId, Guid candidateId, string reason, string by) => Write(async db =>
    {
        reason = reason.Trim();
        if (reason.Length is < 1 or > 240) throw new ArgumentException("Enter a reason of at most 240 characters.");
        var request = await db.Events.FirstOrDefaultAsync(e => e.ExamId == examId && e.CandidateId == candidateId && e.Type == StartRequest && e.Status == "Open");
        if (request is null) return false;
        request.Status = "Rejected";
        request.AtMs = NowMs;
        request.Summary = reason;
        AddEvent(db, examId, null, candidateId, IncidentSeverity.Information, "Start rejected", $"{by}: {reason}", NowMs, "Resolved");
        return true;
    });

    public Task<bool> RequestReopenAsync(Guid candidateId, Guid examId) => Write(async db =>
    {
        var attempt = await db.Attempts.FirstOrDefaultAsync(a => a.ExamId == examId && a.CandidateId == candidateId);
        var exam = await db.Exams.FindAsync(examId);
        var assignment = await db.Assignments.FindAsync(examId, candidateId);
        if (attempt?.Status is not ((int)AttemptStatus.Submitted or (int)AttemptStatus.AutoSubmitted) ||
            exam is null || assignment is null || !IsActive(exam, assignment.ExtraMinutes, NowMs) || attempt.ResultsReleased)
            return false;
        if (!await db.Events.AnyAsync(e => e.AttemptId == attempt.Id && e.Type == ReopenRequest && e.Status == "Open"))
            AddEvent(db, examId, attempt.Id, candidateId, IncidentSeverity.Attention, ReopenRequest, "Candidate requested permission to reopen the submitted test.", NowMs, "Open");
        return true;
    });

    public sealed record OptionView(Guid Id, string Text);
    public sealed record QuestionView(Guid Id, int Number, string Type, string Stem, int Marks, IReadOnlyList<OptionView> Options);
    public sealed record ResponseView(Guid QuestionId, IReadOnlyList<Guid> Selected, string? Text, bool Flagged, long UpdatedMs, long ClientVersion);
    public sealed record AttemptView(Guid AttemptId, Guid ExamId, string Code, string Title, string Instructions, string CandidateNumber, string CandidateName,
        string Status, long StartsAtMs, long DeadlineMs, long ServerNowMs, bool AllowFlagging, bool AllowBackNavigation, bool RequireFullscreen,
        bool BlockClipboard, IReadOnlyList<QuestionView> Questions, IReadOnlyList<ResponseView> Responses, string? ReceiptCode, long? SubmittedMs);

    public Task<AttemptView?> GetAttemptAsync(Guid candidateId, Guid attemptId) => Read(async db =>
    {
        var attempt = await db.Attempts.FirstOrDefaultAsync(x => x.Id == attemptId && x.CandidateId == candidateId);
        if (attempt is null) return null;
        var exam = await db.Exams.FirstAsync(x => x.Id == attempt.ExamId);
        var cand = await db.Candidates.FirstAsync(x => x.Id == candidateId);
        var extra = (await db.Assignments.FirstOrDefaultAsync(x => x.ExamId == exam.Id && x.CandidateId == candidateId))?.ExtraMinutes ?? 0;
        var questions = await (from eq in db.ExamQuestions join q in db.Questions on eq.QuestionId equals q.Id
                               where eq.ExamId == exam.Id orderby eq.Order select q).ToListAsync();
        var responses = await db.Responses.Where(x => x.AttemptId == attemptId).ToListAsync();
        return new AttemptView(attempt.Id, exam.Id, exam.Code, exam.Title, exam.Instructions, cand.Number, cand.Name,
            StatusName(attempt.Status), exam.StartsAtMs, DeadlineMs(exam, extra), NowMs, exam.AllowFlagging, exam.AllowBackNavigation,
            exam.RequireFullscreen, exam.BlockClipboard,
            questions.Select((q, i) => new QuestionView(q.Id, i + 1, ((QuestionType)q.Type).ToString(), q.Stem, q.Marks,
                Options(q).OrderBy(o => o.Order).Select(o => new OptionView(o.Id, o.Text)).ToArray())).ToArray(),
            responses.Select(r => new ResponseView(r.QuestionId, Selected(r), r.Text, r.Flagged, r.UpdatedMs, r.ClientVersion)).ToArray(),
            attempt.ReceiptCode, attempt.SubmittedMs);
    });

    private static string StatusName(int status) => status switch
    {
        (int)AttemptStatus.InProgress => "inprogress",
        (int)AttemptStatus.Submitted => "submitted",
        (int)AttemptStatus.AutoSubmitted => "autosubmitted",
        _ => "notstarted",
    };

    public sealed record ResponseInput(Guid QuestionId, Guid[]? Selected, string? Text, bool Flagged, long ClientVersion);
    public sealed record SaveResult(bool Ok, string? Error, long ServerNowMs, IReadOnlyList<Guid> Saved);

    /// Autosave: one or many responses (a batch is how an offline client catches up).
    public async Task<SaveResult> SaveResponsesAsync(Guid candidateId, Guid attemptId, IReadOnlyList<ResponseInput> inputs)
    {
        return await Write(async db =>
        {
            var now = NowMs;
            var attempt = await db.Attempts.FirstOrDefaultAsync(x => x.Id == attemptId && x.CandidateId == candidateId);
            if (attempt is null) return new SaveResult(false, "Not found", now, []);
            var exam = await db.Exams.FirstAsync(x => x.Id == attempt.ExamId);
            var extra = (await db.Assignments.FirstOrDefaultAsync(x => x.ExamId == exam.Id && x.CandidateId == candidateId))?.ExtraMinutes ?? 0;
            if (attempt.Status != (int)AttemptStatus.InProgress) return new SaveResult(false, "The test has been submitted.", now, []);
            if (now >= DeadlineMs(exam, extra)) return new SaveResult(false, "The test is closed.", now, []);
            var questions = await (from link in db.ExamQuestions join q in db.Questions on link.QuestionId equals q.Id
                                   where link.ExamId == exam.Id select q).ToDictionaryAsync(q => q.Id);
            if (inputs.Select(input => input.QuestionId).Distinct().Count() != inputs.Count || inputs.Any(input =>
                !questions.TryGetValue(input.QuestionId, out var q) ||
                (input.Selected ?? []).Except(OptionIds(q)).Any()))
                return new SaveResult(false, "One or more answers do not belong to this question.", now, []);
            var saved = new List<Guid>();
            foreach (var input in inputs)
            {
                var row = await db.Responses.FirstOrDefaultAsync(x => x.AttemptId == attemptId && x.QuestionId == input.QuestionId);
                if (row is null) { row = new ResponseRow { AttemptId = attemptId, QuestionId = input.QuestionId }; db.Responses.Add(row); }
                else if (input.ClientVersion < row.ClientVersion) { saved.Add(input.QuestionId); continue; }   // an older edit arriving late
                row.SelectedJson = JsonSerializer.Serialize(input.Selected ?? [], Json);
                row.Text = input.Text is { Length: > 200_000 } ? input.Text[..200_000] : input.Text;
                row.Flagged = input.Flagged;
                row.ClientVersion = input.ClientVersion;
                row.UpdatedMs = now;
                saved.Add(input.QuestionId);
            }
            attempt.LastSeenMs = now;
            return new SaveResult(true, null, now, saved);
        });
    }

    public sealed record ClientEvent(string Type, string? Detail, long? AtMs, Guid? EvidenceId = null, string? EvidenceKind = null, int? EvidenceBytes = null, string? EvidenceType = null);
    public sealed record MessageView(Guid Id, string Body, string Author, long AtMs);
    public sealed record HeartbeatResult(long ServerNowMs, long DeadlineMs, string Status, IReadOnlyList<MessageView> Messages, EvidenceRequests? Evidence = null);

    private static readonly Dictionary<string, (IncidentSeverity Severity, string Label)> EventKinds = new()
    {
        ["fullscreen-exit"] = (IncidentSeverity.Attention, "Left full screen"),
        ["focus-lost"] = (IncidentSeverity.Attention, "Left the test window"),
        ["tab-hidden"] = (IncidentSeverity.Attention, "Switched tab or minimised"),
        ["clipboard"] = (IncidentSeverity.Information, "Clipboard blocked"),
        ["context-menu"] = (IncidentSeverity.Information, "Right-click blocked"),
        ["offline"] = (IncidentSeverity.Attention, "Connection lost"),
        ["online"] = (IncidentSeverity.Information, "Connection restored"),
        ["assistance"] = (IncidentSeverity.Attention, "Assistance requested"),
        ["devtools-key"] = (IncidentSeverity.Attention, "Restricted shortcut blocked"),
        ["noise"] = (IncidentSeverity.Attention, "Noise or speech detected"),
        ["mic-unavailable"] = (IncidentSeverity.Attention, "Microphone unavailable"),
        // on-device proctoring (camera and microphone checks run on the student's computer)
        ["proctor-voice"] = (IncidentSeverity.Critical, "Voice heard"),
        ["proctor-person"] = (IncidentSeverity.Critical, "Another person in view"),
        ["proctor-face-changed"] = (IncidentSeverity.Critical, "Different person at the computer"),
        ["proctor-phone"] = (IncidentSeverity.Critical, "Mobile phone seen"),
        ["proctor-gaze"] = (IncidentSeverity.Critical, "Unusual eye movement"),
        ["proctor-noface"] = (IncidentSeverity.Attention, "Face not visible"),
        ["proctor-reference"] = (IncidentSeverity.Information, "Start photo taken"),
        ["camera-unavailable"] = (IncidentSeverity.Attention, "Camera unavailable"),
    };

    public async Task<HeartbeatResult?> HeartbeatAsync(Guid candidateId, Guid attemptId, IReadOnlyList<ClientEvent> events, long sinceMs)
    {
        return await Write<HeartbeatResult?>(async db =>
        {
            var now = NowMs;
            var attempt = await db.Attempts.FirstOrDefaultAsync(x => x.Id == attemptId && x.CandidateId == candidateId);
            if (attempt is null) return null;
            var exam = await db.Exams.FirstAsync(x => x.Id == attempt.ExamId);
            var extra = (await db.Assignments.FirstOrDefaultAsync(x => x.ExamId == exam.Id && x.CandidateId == candidateId))?.ExtraMinutes ?? 0;
            attempt.LastSeenMs = now;
            foreach (var e in events.Take(50))
            {
                if (!EventKinds.TryGetValue(e.Type, out var kind)) continue;
                var at = e.AtMs is { } t && t > now - 3_600_000 && t <= now ? t : now;
                AddEvent(db, exam.Id, attempt.Id, candidateId, kind.Severity, kind.Label,
                    string.IsNullOrWhiteSpace(e.Detail) ? kind.Label + "." : e.Detail![..Math.Min(e.Detail.Length, 300)], at,
                    kind.Severity == IncidentSeverity.Information ? "Resolved" : "Open");
                NoteEvidence(db, e, exam.Id, attempt.Id, candidateId, attempt.DeviceId, at);
            }
            var messages = await db.Messages.Where(m => m.ExamId == exam.Id && m.AtMs > sinceMs &&
                    (m.CandidateId == candidateId || (m.CandidateId == null && m.AtMs >= attempt.StartedMs)))
                .OrderBy(m => m.AtMs).Select(m => new MessageView(m.Id, m.Body, m.Author, m.AtMs)).ToListAsync();
            return new HeartbeatResult(now, DeadlineMs(exam, extra), StatusName(attempt.Status), messages, await EvidenceRequestsAsync(db, candidateId, null));
        });
    }

    public sealed record SubmitResult(bool Ok, string? Error, string? ReceiptCode, long? SubmittedMs, int Answered, int Total);

    public sealed record ReceiptQuestion(int Number, bool Answered, bool Bookmarked);
    public sealed record CandidateReceipt(string Title, string Code, long SubmittedMs, IReadOnlyList<ReceiptQuestion> Questions);

    public Task<CandidateReceipt?> GetReceiptAsync(Guid candidateId, Guid attemptId) => Read<CandidateReceipt?>(async db =>
    {
        var attempt = await db.Attempts.FirstOrDefaultAsync(a => a.Id == attemptId && a.CandidateId == candidateId);
        if (attempt?.Status is not ((int)AttemptStatus.Submitted or (int)AttemptStatus.AutoSubmitted) ||
            attempt.ReceiptCode is null || attempt.SubmittedMs is not long submittedMs) return null;
        var title = await db.Exams.Where(e => e.Id == attempt.ExamId).Select(e => e.Title).SingleAsync();
        var questions = await (from eq in db.ExamQuestions
                               join q in db.Questions on eq.QuestionId equals q.Id
                               where eq.ExamId == attempt.ExamId orderby eq.Order
                               select new { q.Id, q.Type }).ToListAsync();
        var responses = await db.Responses.Where(r => r.AttemptId == attemptId).ToDictionaryAsync(r => r.QuestionId);
        return new CandidateReceipt(title, attempt.ReceiptCode, submittedMs, questions.Select((q, index) =>
        {
            var response = responses.GetValueOrDefault(q.Id);
            return new ReceiptQuestion(index + 1, response is not null && IsAnswered((QuestionType)q.Type, Selected(response), response.Text), response?.Flagged ?? false);
        }).ToArray());
    });

    public async Task<SubmitResult> SubmitAsync(Guid attemptId, bool automatic, Guid? candidateId = null, string? by = null)
    {
        return await Write(async db =>
        {
            var attempt = await db.Attempts.FirstOrDefaultAsync(x => x.Id == attemptId && (candidateId == null || x.CandidateId == candidateId));
            if (attempt is null) return new SubmitResult(false, "Not found", null, null, 0, 0);
            if (attempt.Status is (int)AttemptStatus.Submitted or (int)AttemptStatus.AutoSubmitted)
            {
                var questions = await (from eq in db.ExamQuestions join q in db.Questions on eq.QuestionId equals q.Id
                                       where eq.ExamId == attempt.ExamId select new { q.Id, q.Type }).ToListAsync();
                var responses = await db.Responses.Where(r => r.AttemptId == attemptId).ToDictionaryAsync(r => r.QuestionId);
                var count = questions.Count(q => responses.TryGetValue(q.Id, out var r) && IsAnswered((QuestionType)q.Type, Selected(r), r.Text));
                return new SubmitResult(true, null, attempt.ReceiptCode, attempt.SubmittedMs, count, questions.Count);
            }
            if (attempt.Status != (int)AttemptStatus.InProgress)
                return new SubmitResult(false, "This attempt is not in progress.", null, null, 0, 0);
            var now = NowMs;
            var exam = await db.Exams.FirstAsync(x => x.Id == attempt.ExamId);
            var extra = (await db.Assignments.FindAsync(attempt.ExamId, attempt.CandidateId))?.ExtraMinutes ?? 0;
            if (automatic && now < DeadlineMs(exam, extra))
                return new SubmitResult(false, "The candidate's deadline has not passed.", null, null, 0, 0);
            if (candidateId is not null && attempt.NeedsApproval)
                return new SubmitResult(false, "Ask the invigilator to unlock the test.", null, null, 0, 0);
            var (answered, total) = await MarkAsync(db, attempt);
            attempt.Status = automatic ? (int)AttemptStatus.AutoSubmitted : (int)AttemptStatus.Submitted;
            attempt.SubmittedMs = now;
            attempt.SubmitCount++;
            attempt.ReceiptCode = MakeReceipt(attempt, now);
            await AddArchiveAsync(db, attempt, exam);
            AddEvent(db, exam.Id, attempt.Id, attempt.CandidateId, IncidentSeverity.Information, automatic ? "Auto-submitted" : "Submitted",
                $"{answered} of {total} questions answered{(by is null ? "" : " · by " + by)}. Receipt {attempt.ReceiptCode}.", now, "Resolved");
            return new SubmitResult(true, null, attempt.ReceiptCode, now, answered, total);
        });
    }

    private static string MakeReceipt(AttemptRow a, long now)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"{a.Id}:{now}:{a.SubmitCount}"));
        return Convert.ToHexString(hash)[..10];
    }

    public Task<List<SnapshotRow>> GetSnapshotsAsync(Guid candidateId, Guid attemptId, Guid questionId) => Read(async db =>
        await db.Attempts.AnyAsync(x => x.Id == attemptId && x.CandidateId == candidateId && x.Status == (int)AttemptStatus.InProgress)
            ? await db.Snapshots.Where(x => x.AttemptId == attemptId && x.QuestionId == questionId).OrderByDescending(x => x.AtMs).Take(20).ToListAsync()
            : []);

    public Task<bool> AddSnapshotAsync(Guid candidateId, Guid attemptId, Guid questionId, string text) => Write(async db =>
    {
        if (!await db.Attempts.AnyAsync(x => x.Id == attemptId && x.CandidateId == candidateId && x.Status == (int)AttemptStatus.InProgress)) return false;
        db.Snapshots.Add(new SnapshotRow { Id = Guid.NewGuid(), AttemptId = attemptId, QuestionId = questionId, Text = text.Length > 200_000 ? text[..200_000] : text, AtMs = NowMs });
        return true;
    });

    // ------------------------------------------------------------------ session lock
    public const string LockedMessage = "LOCKED: Your test is locked because you logged out or opened it in another browser. Ask the invigilator to let you continue.";

    /// A test belongs to the login session that started it. Another session (after a
    /// log out, or on another browser or device) locks it until an invigilator approves.
    private static string? Gate(ExamDbContext db, ExamRow exam, AttemptRow a, string sessionId, long now)
    {
        if (a.NeedsApproval) return LockedMessage;
        if (a.SessionId is null) { a.SessionId = sessionId; return null; }
        if (a.SessionId == sessionId) return null;
        a.NeedsApproval = true;
        AddEvent(db, exam.Id, a.Id, a.CandidateId, IncidentSeverity.Attention, "Locked: new session",
            "The candidate signed in again or opened the test in another browser. Waiting for approval to continue.", now, "Open");
        return LockedMessage;
    }

    /// Checked on every candidate request for an attempt. Returns null when allowed.
    public Task<string?> CheckSessionAsync(Guid candidateId, Guid attemptId, string sessionId, string? deviceToken = null) => Write(async db =>
    {
        var a = await db.Attempts.FirstOrDefaultAsync(x => x.Id == attemptId && x.CandidateId == candidateId);
        if (a is null || a.Status != (int)AttemptStatus.InProgress) return null;
        var exam = await db.Exams.FirstAsync(e => e.Id == a.ExamId);
        if (exam.RequireApp)
        {
            var assignment = await db.Assignments.FindAsync(a.ExamId, candidateId);
            var device = await ResolveWorkstationAsync(db, deviceToken);
            if (assignment is null || !await IsAssignedWorkstationAsync(db, assignment, device))
                return "LOCKED: Use the approved computer assigned to your seat.";
        }
        if (exam.RequireAttendance && (await db.Attendance.FindAsync(a.ExamId, candidateId))?.Access == AccessBlocked)
            return "BLOCKED: " + BlockedMessage;
        return Gate(db, exam, a, sessionId, NowMs);
    });

    /// Logging out during a test locks it; a later session needs approval.
    public Task LockOnLogoutAsync(Guid candidateId, string sessionId) => Write(async db =>
    {
        var now = NowMs;
        foreach (var a in await db.Attempts.Where(x => x.CandidateId == candidateId && x.SessionId == sessionId).ToListAsync())
        {
            a.SessionId = "logged-out";
            if (a.Status != (int)AttemptStatus.InProgress) continue;
            a.NeedsApproval = true;
            AddEvent(db, a.ExamId, a.Id, candidateId, IncidentSeverity.Attention, "Logged out during the test",
                "The candidate logged out before submitting. The test is locked until an invigilator allows them to continue.", now, "Open");
        }
        return 0;
    });

    public Task ApproveContinueAsync(Guid attemptId, string by) => Write(async db =>
    {
        var a = await db.Attempts.FirstAsync(x => x.Id == attemptId);
        a.NeedsApproval = false;
        a.SessionId = null;                 // the candidate's next session takes the test over
        AddEvent(db, a.ExamId, a.Id, a.CandidateId, IncidentSeverity.Information, "Allowed to continue", $"{by} allowed the candidate to continue the test.", NowMs, "Resolved");
        foreach (var e in await db.Events.Where(e => e.AttemptId == a.Id && e.Status == "Open" && (e.Type == "Logged out during the test" || e.Type == "Locked: new session")).ToListAsync())
            e.Status = "Resolved";
        return 0;
    });

    // ------------------------------------------------------------------ marking
    private static IReadOnlyList<QuestionOption> Options(QuestionRow q) =>
        JsonSerializer.Deserialize<List<QuestionOption>>(q.OptionsJson, Json) ?? [];
    private static IReadOnlyList<string> Accepted(QuestionRow q) =>
        JsonSerializer.Deserialize<List<string>>(q.AcceptedAnswersJson, Json) ?? [];
    private static IReadOnlyList<Guid> Selected(ResponseRow r) =>
        JsonSerializer.Deserialize<List<Guid>>(r.SelectedJson, Json) ?? [];

    [GeneratedRegex("<[^>]+>")] private static partial Regex Tags();
    public static string PlainText(string? html) =>
        System.Net.WebUtility.HtmlDecode(Tags().Replace((html ?? "").Replace("<br>", " ").Replace("</p>", " "), " ")).Trim();

    /// Splits a written answer into the numbered lines the marker can comment on (paragraphs, then sentences).
    public static IReadOnlyList<string> AnswerLines(string? html)
    {
        var text = System.Net.WebUtility.HtmlDecode(Tags().Replace((html ?? "").Replace("<br>", "\n").Replace("<br/>", "\n").Replace("</p>", "\n").Replace("</div>", "\n").Replace("</li>", "\n"), " "));
        return text.Split('\n').SelectMany(p => System.Text.RegularExpressions.Regex.Split(p.Trim(), @"(?<=[.!?])\s+"))
            .Select(l => l.Trim()).Where(l => l.Length > 0).Take(400).ToList();
    }

    public sealed record Annotation(int Line, string Kind, string Text);
    public sealed record AnnotatedLine(int Index, string Text, string? Kind, string? Comment);
    private static List<Annotation> ReadAnnotations(ResponseRow? r) =>
        string.IsNullOrWhiteSpace(r?.Annotations) ? [] : JsonSerializer.Deserialize<List<Annotation>>(r!.Annotations!, Json) ?? [];
    private static IReadOnlyList<AnnotatedLine> AnnotatedLines(ResponseRow? r)
    {
        var notes = ReadAnnotations(r);
        return AnswerLines(r?.Text).Select((t, i) => { var n = notes.FirstOrDefault(x => x.Line == i); return new AnnotatedLine(i, t, n?.Kind, n?.Text); }).ToList();
    }

    /// Reads the frame size from a baseline/progressive JPEG header; false when the bytes are not a JPEG.
    public static bool TryReadJpeg(byte[] d, out int width, out int height)
    {
        width = height = 0;
        if (d.Length < 4 || d[0] != 0xff || d[1] != 0xd8) return false;
        for (var i = 2; i + 9 < d.Length;)
        {
            if (d[i] != 0xff) { i++; continue; }
            var marker = d[i + 1];
            if (marker is 0xd8 or 0x01 || marker is >= 0xd0 and <= 0xd7 || marker == 0xff) { i += marker == 0xff ? 1 : 2; continue; }
            var len = (d[i + 2] << 8) | d[i + 3];
            if (marker is >= 0xc0 and <= 0xcf and not (0xc4 or 0xc8 or 0xcc))
            { height = (d[i + 5] << 8) | d[i + 6]; width = (d[i + 7] << 8) | d[i + 8]; return width > 0 && height > 0; }
            i += 2 + len;
        }
        return false;
    }

    public static bool IsAnswered(QuestionType type, IReadOnlyList<Guid> selected, string? text) => type switch
    {
        QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse => selected.Count > 0,
        _ => PlainText(text).Length > 0,
    };

    public static bool IsAutoMarked(QuestionType type, IReadOnlyList<string> accepted) => type switch
    {
        QuestionType.Essay => false,
        QuestionType.ShortAnswer => accepted.Count > 0,
        _ => true,
    };

    /// Marks every auto-markable answer; essays (and short answers without a key) wait for an examiner.
    private static double? AutoMark(QuestionRow q, ResponseRow? r)
    {
        var type = (QuestionType)q.Type;
        var accepted = Accepted(q);
        if (!IsAutoMarked(type, accepted)) return null;
        if (r is null) return 0;
        var selected = Selected(r);
        switch (type)
        {
            case QuestionType.SingleChoice or QuestionType.TrueFalse or QuestionType.MultipleChoice:
                var correct = Options(q).Where(o => o.IsCorrect).Select(o => o.Id).ToHashSet();
                return correct.Count > 0 && correct.SetEquals(selected) ? q.Marks : 0;
            case QuestionType.Numeric:
                if (!decimal.TryParse(PlainText(r.Text).Replace(',', '.'), NumberStyles.Float, CultureInfo.InvariantCulture, out var value)) return 0;
                var tol = (decimal)(q.Tolerance ?? 0);
                return accepted.Any(a => decimal.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out var key) && Math.Abs(key - value) <= tol) ? q.Marks : 0;
            case QuestionType.ShortAnswer:
                var given = Normalize(PlainText(r.Text));
                return accepted.Any(a => Normalize(a) == given) ? q.Marks : 0;
        }
        return null;
    }

    private static string Normalize(string s) => string.Join(' ', s.ToLowerInvariant().Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)).Trim('.', ' ');

    private static async Task<(int Answered, int Total)> MarkAsync(ExamDbContext db, AttemptRow attempt)
    {
        var questions = await (from eq in db.ExamQuestions join q in db.Questions on eq.QuestionId equals q.Id
                               where eq.ExamId == attempt.ExamId select q).ToListAsync();
        var responses = await db.Responses.Where(x => x.AttemptId == attempt.Id).ToListAsync();
        double auto = 0; var pendingManual = false; var answered = 0;
        foreach (var q in questions)
        {
            var r = responses.FirstOrDefault(x => x.QuestionId == q.Id);
            if (r is not null && IsAnswered((QuestionType)q.Type, Selected(r), r.Text)) answered++;
            var mark = AutoMark(q, r);
            if (mark is { } m)
            {
                auto += m;
                if (r is not null) r.Awarded = m;
            }
            else if (r is null || !IsAnswered((QuestionType)q.Type, Selected(r), r.Text))
            {
                if (r is null) { r = new ResponseRow { AttemptId = attempt.Id, QuestionId = q.Id, UpdatedMs = 0 }; db.Responses.Add(r); }
                r.Awarded = 0;                                    // a blank essay scores 0 without marking
            }
            else if (r.Awarded is null) pendingManual = true;
        }
        attempt.AutoScore = auto;
        attempt.FullyMarked = !pendingManual;
        attempt.Score = auto + responses.Where(r => questions.Any(q => q.Id == r.QuestionId && AutoMark(q, null) is null)).Sum(r => r.Awarded ?? 0);
        return (answered, questions.Count);
    }

    // ================================================================== background: auto-submit at close
    public async Task<int> AutoSubmitDueAsync()
    {
        var now = NowMs;
        var due = await Read(async db =>
        {
            var open = await (from a in db.Attempts
                              join e in db.Exams on a.ExamId equals e.Id
                              join s in db.Assignments on new { a.ExamId, a.CandidateId } equals new { s.ExamId, s.CandidateId }
                              where a.Status == (int)AttemptStatus.InProgress
                              select new { a.Id, e.StartsAtMs, e.DurationMinutes, e.ClosedAtMs, s.ExtraMinutes }).ToListAsync();
            return open.Where(x => now >= (x.ClosedAtMs ?? x.StartsAtMs + (x.DurationMinutes + x.ExtraMinutes) * 60_000L)).Select(x => x.Id).ToList();
        });
        var submitted = 0;
        foreach (var id in due)
        {
            var result = await SubmitAsync(id, automatic: true, by: "the system when the test closed");
            if (result.Ok) submitted++;
        }
        // close exams whose every window has passed
        var closing = await Read(async db =>
        {
            var running = await db.Exams.Where(e => e.Status == (int)ExamStatus.Running || e.Status == (int)ExamStatus.Ready || e.Status == (int)ExamStatus.Scheduled).ToListAsync();
            var extras = await db.Assignments.GroupBy(a => a.ExamId).Select(g => new { g.Key, Max = g.Max(x => x.ExtraMinutes) }).ToDictionaryAsync(x => x.Key, x => x.Max);
            return running.Where(e => now > e.StartsAtMs + (e.DurationMinutes + extras.GetValueOrDefault(e.Id)) * 60_000L + 5_000).Select(e => e.Id).ToList();
        });
        if (closing.Count > 0)
            await Write(async db => { foreach (var e in await db.Exams.Where(x => closing.Contains(x.Id)).ToListAsync()) e.Status = (int)ExamStatus.Completed; return 0; });
        return submitted;
    }

    // ================================================================== staff: invigilation
    public sealed record MonitorRow(Guid CandidateId, string Number, string Name, Guid? AttemptId, string State, int Answered, int Flagged,
        int Total, long? LastSeenMs, long DeadlineMs, int ExtraMinutes, int OpenIncidents, long? SubmittedMs, double? Score, bool ReopenRequested);

    public Task<List<MonitorRow>> GetMonitorAsync(Guid examId) => Read(async db =>
    {
        var exam = await db.Exams.FirstOrDefaultAsync(x => x.Id == examId);
        if (exam is null) return [];
        var roster = await (from s in db.Assignments join c in db.Candidates on s.CandidateId equals c.Id
                            where s.ExamId == examId select new { c, s.ExtraMinutes }).ToListAsync();
        var attempts = await db.Attempts.Where(x => x.ExamId == examId).ToListAsync();
        var ids = attempts.Select(a => a.Id).ToList();
        var responses = await db.Responses.Where(r => ids.Contains(r.AttemptId)).ToListAsync();
        var qs = await (from eq in db.ExamQuestions join q in db.Questions on eq.QuestionId equals q.Id where eq.ExamId == examId select q).ToListAsync();
        var incidents = await db.Events.Where(e => e.ExamId == examId && e.Status == "Open").GroupBy(e => e.CandidateId).Select(g => new { g.Key, N = g.Count() }).ToListAsync();
        var requests = await db.Events.Where(e => e.ExamId == examId && e.Status == "Open" && (e.Type == StartRequest || e.Type == ReopenRequest)).ToListAsync();
        var now = NowMs;
        return roster.Select(r =>
        {
            var a = attempts.FirstOrDefault(x => x.CandidateId == r.c.Id);
            var mine = a is null ? [] : responses.Where(x => x.AttemptId == a.Id).ToList();
            var answered = mine.Count(x => qs.FirstOrDefault(q => q.Id == x.QuestionId) is { } q && IsAnswered((QuestionType)q.Type, Selected(x), x.Text));
            var deadline = DeadlineMs(exam, r.ExtraMinutes);
            var state = a?.Status switch
            {
                null when IsActive(exam, r.ExtraMinutes, now) && requests.Any(e => e.CandidateId == r.c.Id && e.Type == StartRequest) => "Awaiting start",
                null => now >= deadline ? "Absent" : "Not started",
                (int)AttemptStatus.InProgress when a.NeedsApproval => "Locked",
                (int)AttemptStatus.InProgress => now - a.LastSeenMs > 45_000 ? "Offline" : "Working",
                (int)AttemptStatus.AutoSubmitted => "Auto-submitted",
                _ => "Submitted",
            };
            return new MonitorRow(r.c.Id, r.c.Number, r.c.Name, a?.Id, state, answered, mine.Count(x => x.Flagged), qs.Count, a?.LastSeenMs, deadline,
                r.ExtraMinutes, incidents.FirstOrDefault(i => i.Key == r.c.Id)?.N ?? 0, a?.SubmittedMs, a?.Score,
                a is not null && IsActive(exam, r.ExtraMinutes, now) && requests.Any(e => e.AttemptId == a.Id && e.Type == ReopenRequest));
        }).OrderBy(x => x.Number).ToList();
    });

    public Task<ExamRow?> GetExamRowAsync(Guid examId) => Read(db => db.Exams.FirstOrDefaultAsync(x => x.Id == examId));

    public Task SetExtraTimeAsync(Guid examId, Guid candidateId, int minutes, string by) => Write(async db =>
    {
        var s = await db.Assignments.FirstAsync(x => x.ExamId == examId && x.CandidateId == candidateId);
        if (minutes is < 0 or > 600) throw new ArgumentException("Enter extra time between 0 and 600 minutes.");
        s.ExtraMinutes = minutes;
        AddEvent(db, examId, null, candidateId, IncidentSeverity.Information, "Extra time", $"{by} set extra time to {s.ExtraMinutes} minutes.", NowMs, "Resolved");
        return 0;
    });

    public Task<bool> ReopenAsync(Guid attemptId, string by, bool withoutRequest = false) => Write(async db =>
    {
        var a = await db.Attempts.FindAsync(attemptId);
        if (a?.Status is not ((int)AttemptStatus.Submitted or (int)AttemptStatus.AutoSubmitted) || a.ResultsReleased) return false;
        var request = await db.Events.FirstOrDefaultAsync(e => e.AttemptId == attemptId && e.Type == ReopenRequest && e.Status == "Open");
        var exam = await db.Exams.FindAsync(a.ExamId);
        var assignment = await db.Assignments.FindAsync(a.ExamId, a.CandidateId);
        if ((request is null && !withoutRequest) || exam is null || assignment is null || !IsActive(exam, assignment.ExtraMinutes, NowMs)) return false;
        if (request is not null) request.Status = "Resolved";
        a.Status = (int)AttemptStatus.InProgress;
        a.SubmittedMs = null;
        a.ReceiptCode = null;
        a.FullyMarked = false;
        a.AutoScore = null;
        a.Score = null;
        a.NeedsApproval = false;
        a.SessionId = null;
        foreach (var response in await db.Responses.Where(r => r.AttemptId == attemptId).ToListAsync())
        {
            response.Awarded = null;
            response.MarkerNote = null;
        }
        AddEvent(db, a.ExamId, a.Id, a.CandidateId, IncidentSeverity.Information, "Reopened", $"{by} reopened the test for the candidate.", NowMs, "Resolved");
        return true;
    });

    public Task SendMessageAsync(Guid examId, Guid? candidateId, string body, string author) => Write(async db =>
    {
        if (string.IsNullOrWhiteSpace(body)) throw new ArgumentException("Enter a message.");
        db.Messages.Add(new MessageRow { Id = Guid.NewGuid(), ExamId = examId, CandidateId = candidateId, Body = body.Trim(), Author = author, AtMs = NowMs });
        await Task.CompletedTask;
        return 0;
    });

    public Task<List<MessageRow>> GetMessagesAsync(Guid examId) => Read(db => db.Messages.Where(m => m.ExamId == examId).OrderByDescending(m => m.AtMs).ToListAsync());

    /// Opens the test now for the stated duration (used to run a session on demand).
    public Task OpenNowAsync(Guid examId, int? durationMinutes = null) => Write(async db =>
    {
        var e = await db.Exams.FirstAsync(x => x.Id == examId);
        e.StartsAtMs = NowMs;
        e.ClosedAtMs = null;
        if (durationMinutes is > 0) e.DurationMinutes = durationMinutes.Value;
        e.Status = (int)ExamStatus.Running;
        return 0;
    });

    public Task CloseNowAsync(Guid examId) => Write(async db =>
    {
        var e = await db.Exams.FirstAsync(x => x.Id == examId);
        e.ClosedAtMs ??= NowMs;
        e.Status = (int)ExamStatus.Completed;
        return 0;
    });

    public Task<List<EventRow>> GetEventsAsync(Guid examId, Guid? candidateId = null) => Read(db =>
        db.Events.Where(e => e.ExamId == examId && (candidateId == null || e.CandidateId == candidateId)).OrderByDescending(e => e.AtMs).Take(200).ToListAsync());

    // ================================================================== staff: marking + results
    public sealed record MarkingItem(Guid QuestionId, int Number, string Type, string Stem, int Marks, IReadOnlyList<QuestionOption> Options,
        IReadOnlyList<string> Accepted, IReadOnlyList<Guid> Selected, string? Text, double? Awarded, bool AutoMarked, string? Note, bool Flagged, string? Explanation = null, IReadOnlyList<AnnotatedLine>? Lines = null);
    public sealed record MarkingSheet(Guid AttemptId, string Number, string Name, string Status, long? SubmittedMs, double? Score, int Total, bool FullyMarked, bool Released, IReadOnlyList<MarkingItem> Items);

    public Task<MarkingSheet?> GetMarkingSheetAsync(Guid attemptId) => Read(async db =>
    {
        var a = await db.Attempts.FirstOrDefaultAsync(x => x.Id == attemptId);
        if (a is null) return null;
        var c = await db.Candidates.FirstAsync(x => x.Id == a.CandidateId);
        var qs = await (from eq in db.ExamQuestions join q in db.Questions on eq.QuestionId equals q.Id
                        where eq.ExamId == a.ExamId orderby eq.Order select q).ToListAsync();
        var rs = await db.Responses.Where(r => r.AttemptId == attemptId).ToListAsync();
        var items = qs.Select((q, i) =>
        {
            var r = rs.FirstOrDefault(x => x.QuestionId == q.Id);
            var accepted = Accepted(q);
            return new MarkingItem(q.Id, i + 1, ((QuestionType)q.Type).ToString(), q.Stem, q.Marks, Options(q), accepted,
                r is null ? [] : Selected(r), r?.Text,
                r?.Awarded ?? (IsAutoMarked((QuestionType)q.Type, accepted) && a.Status != (int)AttemptStatus.InProgress ? 0 : null),
                IsAutoMarked((QuestionType)q.Type, accepted), r?.MarkerNote, r?.Flagged ?? false, q.Explanation, AnnotatedLines(r));
        }).ToList();
        return new MarkingSheet(a.Id, c.Number, c.Name, StatusName(a.Status), a.SubmittedMs, a.Score, qs.Sum(q => q.Marks), a.FullyMarked, a.ResultsReleased, items);
    });

    public Task SetMarkAsync(Guid attemptId, Guid questionId, double awarded, string? note, IReadOnlyList<Annotation>? annotations = null) => Write(async db =>
    {
        var a = await db.Attempts.FindAsync(attemptId);
        if (a is null || a.Status is not ((int)AttemptStatus.Submitted or (int)AttemptStatus.AutoSubmitted) || a.ResultsReleased)
            throw new ArgumentException("Only submitted, unreleased attempts can be marked.");
        var questions = await (from eq in db.ExamQuestions join question in db.Questions on eq.QuestionId equals question.Id
                               where eq.ExamId == a.ExamId select question).ToListAsync();
        var q = questions.SingleOrDefault(question => question.Id == questionId)
            ?? throw new ArgumentException("This question is not part of the attempt.");
        if (!double.IsFinite(awarded) || awarded < 0 || awarded > q.Marks)
            throw new ArgumentException($"Enter a mark from 0 to {q.Marks}.");
        var r = await db.Responses.FirstOrDefaultAsync(x => x.AttemptId == attemptId && x.QuestionId == questionId);
        if (r is null) { r = new ResponseRow { AttemptId = attemptId, QuestionId = questionId }; db.Responses.Add(r); }
        r.Awarded = awarded;
        r.MarkerNote = string.IsNullOrWhiteSpace(note) ? null : note.Trim();
        if (annotations is not null)
        {
            var kept = annotations.Where(x => x.Line >= 0 && x.Line < 400 && (x.Kind is "correct" or "wrong" or "note") && (x.Kind != "note" || !string.IsNullOrWhiteSpace(x.Text)))
                .GroupBy(x => x.Line).Select(g => g.Last()).Select(x => new Annotation(x.Line, x.Kind, (x.Text ?? "").Trim()[..Math.Min((x.Text ?? "").Trim().Length, 500)])).OrderBy(x => x.Line).ToList();
            r.Annotations = kept.Count == 0 ? null : JsonSerializer.Serialize(kept, Json);
        }
        var scores = await db.Responses.Where(x => x.AttemptId == attemptId).ToDictionaryAsync(x => x.QuestionId);
        scores[questionId] = r;
        a.Score = questions.Sum(question => scores.GetValueOrDefault(question.Id)?.Awarded ?? 0);
        a.FullyMarked = questions.All(question => IsAutoMarked((QuestionType)question.Type, Accepted(question)) ||
            !scores.TryGetValue(question.Id, out var response) || response.Awarded.HasValue);
        return 0;
    });

    public sealed record ResultRow(Guid AttemptId, string Number, string Name, string Status, long? SubmittedMs, double? Score, int Total, bool FullyMarked, bool Released);

    public Task<List<ResultRow>> GetResultsAsync(Guid examId) => Read(async db =>
    {
        var total = await (from eq in db.ExamQuestions join q in db.Questions on eq.QuestionId equals q.Id where eq.ExamId == examId select q.Marks).SumAsync();
        return (await (from a in db.Attempts join c in db.Candidates on a.CandidateId equals c.Id where a.ExamId == examId select new { a, c }).ToListAsync())
            .Select(x => new ResultRow(x.a.Id, x.c.Number, x.c.Name, StatusName(x.a.Status), x.a.SubmittedMs, x.a.Score, total, x.a.FullyMarked, x.a.ResultsReleased))
            .OrderBy(x => x.Number).ToList();
    });

    /// The examiner finished marking one student and submits the marks: the student sees the result straight away.
    public Task<string?> ReleaseAttemptAsync(Guid attemptId) => Write<string?>(async db =>
    {
        var a = await db.Attempts.FindAsync(attemptId);
        if (a is null || a.Status is not ((int)AttemptStatus.Submitted or (int)AttemptStatus.AutoSubmitted)) return "Only submitted tests can be released.";
        if (!a.FullyMarked) return "Mark every written question first.";
        a.ResultsReleased = true;
        return null;
    });

    public Task<int> ReleaseResultsAsync(Guid examId) => Write(async db =>
    {
        var ready = await db.Attempts.Where(a => a.ExamId == examId && a.FullyMarked && !a.ResultsReleased &&
            (a.Status == (int)AttemptStatus.Submitted || a.Status == (int)AttemptStatus.AutoSubmitted)).ToListAsync();
        ready.ForEach(a => a.ResultsReleased = true);
        return ready.Count;
    });

    // ================================================================== staff: exam content
    public Task<List<Guid>> GetExamQuestionIdsAsync(Guid examId) => Read(db => db.ExamQuestions.Where(x => x.ExamId == examId).OrderBy(x => x.Order).Select(x => x.QuestionId).ToListAsync());

    public Task SetExamQuestionsAsync(Guid examId, IReadOnlyList<Guid> questionIds) => Write(async db =>
    {
        db.ExamQuestions.RemoveRange(db.ExamQuestions.Where(x => x.ExamId == examId));
        for (var i = 0; i < questionIds.Count; i++) db.ExamQuestions.Add(new ExamQuestionRow { ExamId = examId, QuestionId = questionIds[i], Order = i + 1 });
        var marks = await db.Questions.Where(q => questionIds.Contains(q.Id)).SumAsync(q => q.Marks);
        var e = await db.Exams.FirstAsync(x => x.Id == examId);
        e.TotalMarks = marks;
        return 0;
    });

    public Task<int> AssignCandidatesAsync(Guid examId, int count) => Write(async db =>
    {
        var have = await db.Assignments.Where(a => a.ExamId == examId).Select(a => a.CandidateId).ToListAsync();
        var add = await db.Candidates.Where(c => c.Active && !have.Contains(c.Id)).OrderBy(c => c.Number).Take(Math.Max(0, count - have.Count)).ToListAsync();
        foreach (var c in add) db.Assignments.Add(new AssignmentRow { ExamId = examId, CandidateId = c.Id });
        return have.Count + add.Count;
    });

    public Task<int> AssignCandidatesAsync(Guid examId, IReadOnlyCollection<Guid> ids) => Write(async db =>
    {
        var exam = await db.Exams.FindAsync(examId);
        if (exam is null || Closed(exam) || exam.Status == (int)ExamStatus.Cancelled)
            throw new ArgumentException("Choose an exam that still accepts assignments.");
        var existing = await db.Assignments.Where(a => a.ExamId == examId).Select(a => a.CandidateId).ToListAsync();
        var add = await db.Candidates.Where(c => c.Active && ids.Contains(c.Id) && !existing.Contains(c.Id)).Select(c => c.Id).ToListAsync();
        foreach (var id in add) db.Assignments.Add(new AssignmentRow { ExamId = examId, CandidateId = id, Manual = true });
        db.ExamExemptions.RemoveRange(db.ExamExemptions.Where(x => x.ExamId == examId && add.Contains(x.CandidateId)));
        return add.Count;
    });

    public Task SetRulesAsync(Guid examId, bool allowFlagging, bool allowBack, bool fullscreen, bool clipboard, string? accessCode) => Write(async db =>
    {
        var e = await db.Exams.FirstAsync(x => x.Id == examId);
        (e.AllowFlagging, e.AllowBackNavigation, e.RequireFullscreen, e.BlockClipboard) = (allowFlagging, allowBack, fullscreen, clipboard);
        if (!string.IsNullOrWhiteSpace(accessCode)) e.AccessCode = accessCode.Trim();
        e.AccessCode ??= NewAccessCode();
        return 0;
    });

    public Task<List<CandidateRow>> GetCandidatesAsync() => Read(db => db.Candidates.OrderBy(c => c.Number).ToListAsync());

    // ================================================================== IExamService
    private static Exam ToExam(ExamRow e) => new(e.Id, e.Code, e.Title, e.Subject, (ExamStatus)e.Status, At(e.StartsAtMs),
        TimeSpan.FromMinutes(e.DurationMinutes), e.TotalMarks, e.OwnerId, e.HallId, e.Instructions);

    public Task<IReadOnlyList<Exam>> GetExamsAsync(CancellationToken cancellationToken = default) =>
        Read<IReadOnlyList<Exam>>(async db => (await db.Exams.ToListAsync(cancellationToken)).OrderBy(e => e.StartsAtMs).Select(ToExam).ToList());

    public Task<Exam?> GetExamAsync(Guid id, CancellationToken cancellationToken = default) =>
        Read(async db => await db.Exams.FirstOrDefaultAsync(e => e.Id == id, cancellationToken) is { } e ? ToExam(e) : null);

    public Task<Exam> SaveAsync(Exam exam, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(exam.Title)) throw new ArgumentException("Exam title is required.", nameof(exam));
        if (exam.Duration <= TimeSpan.Zero) throw new ArgumentException("Duration must be greater than zero.", nameof(exam));
        return Write(async db =>
        {
            var row = await db.Exams.FirstOrDefaultAsync(e => e.Id == exam.Id, cancellationToken);
            if (row is null) { row = new ExamRow { Id = exam.Id, RequireAttendance = true }; db.Exams.Add(row); }
            row.Code = exam.Code; row.AccessCode ??= NewAccessCode(); row.Title = exam.Title; row.Subject = exam.Subject; row.Status = (int)exam.Status;
            row.StartsAtMs = Ms(exam.StartsAt); row.DurationMinutes = (int)exam.Duration.TotalMinutes; row.TotalMarks = exam.TotalMarks;
            row.OwnerId = exam.OwnerId; row.HallId = exam.HallId; row.Instructions = exam.Instructions;
            return exam;
        });
    }

    public Task<Exam> TransitionAsync(Guid examId, ExamStatus status, CancellationToken cancellationToken = default) => Write(async db =>
    {
        var row = await db.Exams.FirstOrDefaultAsync(e => e.Id == examId, cancellationToken) ?? throw new KeyNotFoundException("Exam was not found.");
        row.Status = (int)status;
        return ToExam(row);
    });

    // ================================================================== IQuestionBankService
    private static Question ToQuestion(QuestionRow q) => new(q.Id, q.Stem, (QuestionType)q.Type, q.Marks, q.Subject, q.Topic, q.Difficulty,
        Options(q), q.Explanation, q.Archived, Accepted(q), q.Tolerance is { } t ? (decimal)t : null);

    public Task<Question?> GetBankQuestionAsync(Guid id) => Read(async db =>
        await db.Questions.FindAsync(id) is { Archived: false } row ? ToQuestion(row) : null);

    public Task ArchiveBankQuestionAsync(Guid id) => Write(async db =>
    {
        if (await db.Questions.FindAsync(id) is { } row) row.Archived = true;
        return 0;
    });

    public Task<IReadOnlyList<Question>> SearchAsync(string? query = null, QuestionType? type = null, CancellationToken cancellationToken = default) =>
        Read<IReadOnlyList<Question>>(async db =>
        {
            var rows = await db.Questions.Where(q => !q.Archived).ToListAsync(cancellationToken);
            var n = query?.Trim();
            return rows.Where(q => (type is null || q.Type == (int)type) &&
                    (string.IsNullOrEmpty(n) || q.Stem.Contains(n, StringComparison.OrdinalIgnoreCase) || q.Topic.Contains(n, StringComparison.OrdinalIgnoreCase)))
                .OrderBy(q => q.Subject).ThenBy(q => q.Topic).ThenBy(q => q.CreatedMs).Select(ToQuestion).ToList();
        });

    public Task<Question> SaveAsync(Question question, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(question.Stem)) throw new ArgumentException("Question text is required.", nameof(question));
        if (question.Marks <= 0) throw new ArgumentException("Marks must be greater than zero.", nameof(question));
        if (question.Type is QuestionType.SingleChoice or QuestionType.MultipleChoice or QuestionType.TrueFalse)
        {
            if (question.Options.Count(o => !string.IsNullOrWhiteSpace(o.Text)) < 2) throw new ArgumentException("Choice questions require at least two options.", nameof(question));
            if (!question.Options.Any(o => o.IsCorrect)) throw new ArgumentException("Mark at least one option as correct.", nameof(question));
        }
        if (question.Type == QuestionType.Numeric && (question.AcceptedAnswers is null || !question.AcceptedAnswers.Any(a => decimal.TryParse(a, NumberStyles.Float, CultureInfo.InvariantCulture, out _))))
            throw new ArgumentException("Numeric questions need a correct value.", nameof(question));
        return Write(async db =>
        {
            var row = await db.Questions.FirstOrDefaultAsync(q => q.Id == question.Id, cancellationToken);
            if (row is not null && await db.ExamQuestions.AnyAsync(link => link.QuestionId == row.Id, cancellationToken))
            {
                row.Archived = true;
                question = question with { Id = Guid.NewGuid() };
                row = null;
            }
            if (row is null) { row = new QuestionRow { Id = question.Id, CreatedMs = NowMs }; db.Questions.Add(row); }
            row.Stem = question.Stem.Trim(); row.Type = (int)question.Type; row.Marks = question.Marks; row.Subject = question.Subject;
            row.Topic = question.Topic; row.Difficulty = question.Difficulty; row.Explanation = question.Explanation; row.Archived = question.IsArchived;
            row.OptionsJson = JsonSerializer.Serialize(question.Options.Where(o => !string.IsNullOrWhiteSpace(o.Text)).ToList(), Json);
            row.AcceptedAnswersJson = JsonSerializer.Serialize(question.AcceptedAnswers ?? [], Json);
            row.Tolerance = question.Tolerance is { } t ? (double)t : null;
            return question;
        });
    }

    public Task<Question> DuplicateAsync(Guid id, CancellationToken cancellationToken = default) => Write(async db =>
    {
        var src = await db.Questions.FirstAsync(q => q.Id == id, cancellationToken);
        var copy = new QuestionRow
        {
            Id = Guid.NewGuid(), Stem = src.Stem + " (Copy)", Type = src.Type, Marks = src.Marks, Subject = src.Subject, Topic = src.Topic,
            Difficulty = src.Difficulty, OptionsJson = src.OptionsJson, Explanation = src.Explanation, AcceptedAnswersJson = src.AcceptedAnswersJson,
            Tolerance = src.Tolerance, CreatedMs = NowMs,
        };
        db.Questions.Add(copy);
        return ToQuestion(copy);
    });

    // ================================================================== IAttemptService (contract kept for other callers)
    public async Task<CandidateAttempt> GetOrCreateAsync(Guid examId, Guid candidateId, CancellationToken cancellationToken = default)
    {
        var (id, error) = await StartAsync(candidateId, examId, (await GetExamRowAsync(examId))?.Code);
        if (id is null) throw new InvalidOperationException(error);
        return await ToAttempt(id.Value);
    }

    public async Task<CandidateAttempt> SaveAnswerAsync(Guid attemptId, Answer answer, CancellationToken cancellationToken = default)
    {
        var a = await Read(db => db.Attempts.FirstAsync(x => x.Id == attemptId));
        await SaveResponsesAsync(a.CandidateId, attemptId, [new ResponseInput(answer.QuestionId, answer.SelectedOptionIds.ToArray(), answer.Text, answer.IsFlagged, NowMs)]);
        return await ToAttempt(attemptId);
    }

    async Task<SubmissionReceipt> IAttemptService.SubmitAsync(Guid attemptId, bool automatic, CancellationToken cancellationToken)
    {
        var r = await SubmitAsync(attemptId, automatic);
        return new SubmissionReceipt(Guid.NewGuid(), attemptId, At(r.SubmittedMs ?? NowMs), r.Answered, automatic ? "Auto-submitted" : "Submitted", false);
    }

    private Task<CandidateAttempt> ToAttempt(Guid attemptId) => Read(async db =>
    {
        var a = await db.Attempts.FirstAsync(x => x.Id == attemptId);
        var rs = await db.Responses.Where(r => r.AttemptId == attemptId).ToListAsync();
        return new CandidateAttempt(a.Id, a.ExamId, a.CandidateId, (AttemptStatus)a.Status, At(a.StartedMs), a.SubmittedMs is { } s ? At(s) : null,
            rs.Select(r => new Answer(r.QuestionId, Selected(r), r.Text, AnswerSaveState.MockServerConfirmed, At(r.UpdatedMs), r.Flagged)).ToList());
    });

    // ================================================================== IIncidentService (real invigilation events)
    private static void AddEvent(ExamDbContext db, Guid examId, Guid? attemptId, Guid? candidateId, IncidentSeverity sev, string type, string summary, long at, string status) =>
        db.Events.Add(new EventRow { Id = Guid.NewGuid(), ExamId = examId, AttemptId = attemptId, CandidateId = candidateId, Severity = (int)sev, Type = type, Summary = summary, AtMs = at, Status = status });

    public Task<IReadOnlyList<Incident>> GetAsync(Guid? sessionId = null, CancellationToken cancellationToken = default) => Read<IReadOnlyList<Incident>>(async db =>
    {
        // Information events (starts, submits) are activity, not incidents.
        var rows = await db.Events.Where(e => e.Severity != (int)IncidentSeverity.Information && e.Type != StartRequest &&
            e.Type != ReopenRequest && (sessionId == null || e.ExamId == sessionId)).OrderByDescending(e => e.AtMs).Take(300).ToListAsync(cancellationToken);
        var names = await db.Candidates.ToDictionaryAsync(c => c.Id, c => $"{c.Number} {c.Name}", cancellationToken);
        return rows.Select(e => new Incident(e.Id, e.ExamId, e.CandidateId, null, (IncidentSeverity)e.Severity, e.Type,
            (e.CandidateId is { } cid && names.TryGetValue(cid, out var n) ? $"Candidate {n}: " : "") + e.Summary, At(e.AtMs), e.Status, e.Note, false)).ToList();
    });

    public Task<Incident> AddNoteAsync(Guid id, string note, CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(note)) throw new ArgumentException("Enter a note before saving.", nameof(note));
        return UpdateEvent(id, e => e.Note = note.Trim());
    }

    public Task<Incident> SetStatusAsync(Guid id, string status, CancellationToken cancellationToken = default) => UpdateEvent(id, e => e.Status = status);

    private async Task<Incident> UpdateEvent(Guid id, Action<EventRow> change)
    {
        await Write(async db => { change(await db.Events.FirstAsync(e => e.Id == id)); return 0; });
        return (await GetAsync()).First(i => i.Id == id);
    }

    // ================================================================== IReportingService
    public Task<IReadOnlyList<ReportPoint>> GetCompletionAsync(Guid? examId = null, CancellationToken cancellationToken = default) => Read<IReadOnlyList<ReportPoint>>(async db =>
    {
        var assigned = await db.Assignments.Where(a => examId == null || a.ExamId == examId).CountAsync(cancellationToken);
        var attempts = await db.Attempts.Where(a => examId == null || a.ExamId == examId).ToListAsync(cancellationToken);
        var submitted = attempts.Count(a => a.Status is (int)AttemptStatus.Submitted or (int)AttemptStatus.AutoSubmitted);
        var working = attempts.Count(a => a.Status == (int)AttemptStatus.InProgress);
        var notStarted = assigned - attempts.Count;
        return [new("Submitted", submitted, $"{submitted} candidates"), new("In progress", working, $"{working} candidates"), new("Not started", notStarted, $"{notStarted} candidates")];
    });

    public async Task<string> ExportCsvAsync(string report, CancellationToken cancellationToken = default)
    {
        var csv = new StringBuilder("exam,candidate,name,status,submitted_at,score,total,fully_marked\n");
        foreach (var exam in await GetExamsAsync(cancellationToken))
            foreach (var r in await GetResultsAsync(exam.Id))
                csv.AppendLine(string.Join(',', exam.Code, r.Number, '"' + r.Name.Replace("\"", "\"\"") + '"', r.Status,
                    r.SubmittedMs is { } s ? At(s).ToString("yyyy-MM-dd HH:mm:ss") : "", r.Score?.ToString(CultureInfo.InvariantCulture) ?? "", r.Total, r.FullyMarked));
        return csv.ToString();
    }
}
