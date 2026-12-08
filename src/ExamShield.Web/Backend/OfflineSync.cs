using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using ExamShield.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

/// The service account the ExamShield Student app uses to upload work saved on the computer,
/// whether or not a student is signed in (default username "upload").
public sealed class SyncAccountRow
{
    [System.ComponentModel.DataAnnotations.Key]
    public string Username { get; set; } = "";
    public string PasswordHash { get; set; } = "";
    public bool Active { get; set; } = true;
    public long CreatedMs { get; set; }
}

/// Server-side settings that are not shown anywhere (the key that signs upload proofs).
public sealed class SettingRow
{
    [System.ComponentModel.DataAnnotations.Key]
    public string Key { get; set; } = "";
    public string Value { get; set; } = "";
}

/// What one exam computer reported it still holds for a student's test, and the staff "Fetch latest" request.
public sealed class SyncPendingRow
{
    public Guid ExamId { get; set; }
    public Guid CandidateId { get; set; }
    public Guid AttemptId { get; set; }
    public Guid DeviceId { get; set; }
    public int Pending { get; set; }                 // answers saved on the computer but not yet on the server
    public bool Submitted { get; set; }              // the student submitted on the computer
    public long LocalSavedMs { get; set; }
    public long ReportedMs { get; set; }
    public long? FetchRequestedMs { get; set; }
    public string? FetchRequestedBy { get; set; }
    public long? LastUploadMs { get; set; }
    public string? LastUploadNote { get; set; }
}

/// Short-lived upload sessions for the service account, bound to one registered computer.
public sealed class SyncTokens
{
    private readonly ConcurrentDictionary<string, (string Device, DateTimeOffset Expires)> _tokens = new();
    private readonly TimeProvider _time;
    public SyncTokens(TimeProvider time) => _time = time;
    private static string Digest(string token) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(token)));

    public (string Token, long ExpiresMs) Issue(string deviceDigest)
    {
        var now = _time.GetUtcNow();
        foreach (var old in _tokens.Where(t => t.Value.Expires <= now).Select(t => t.Key).ToList()) _tokens.TryRemove(old, out _);
        var token = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)).ToLowerInvariant();
        var expires = now.AddHours(12);
        _tokens[Digest(token)] = (deviceDigest, expires);
        return (token, expires.ToUnixTimeMilliseconds());
    }

    public bool Valid(string? token, string? deviceDigest) =>
        token is { Length: 64 } && deviceDigest is not null && _tokens.TryGetValue(Digest(token), out var entry) &&
        entry.Device == deviceDigest && entry.Expires > _time.GetUtcNow();
}

public sealed partial class ExamRepository
{
    public const string DefaultSyncUser = "upload";
    public const string DefaultSyncPassword = "upload1234";
    private const int PackageHorizonDays = 7;
    private byte[]? _proofKey;

    /// Creates the upload service account and the upload-proof key on first run (EXAMSHIELD_SYNC_PASSWORD overrides the default password).
    public Task InitializeSyncAccountAsync() => Write(async db =>
    {
        if (await db.Settings.FindAsync("sync-proof-key") is null)
            db.Settings.Add(new SettingRow { Key = "sync-proof-key", Value = Convert.ToHexString(RandomNumberGenerator.GetBytes(32)) });
        if (await db.SyncAccounts.AnyAsync()) return 0;
        var password = Environment.GetEnvironmentVariable("EXAMSHIELD_SYNC_PASSWORD") is { Length: >= 8 } configured ? configured : DefaultSyncPassword;
        db.SyncAccounts.Add(new SyncAccountRow { Username = DefaultSyncUser, PasswordHash = HashPin(password), CreatedMs = NowMs });
        return 1;
    });

    /// The upload account is built into the app, so on its own it proves nothing about the student. Each upload also
    /// carries this proof, which the server hands out only to the student, signed in, on that same computer.
    private async Task<string> UploadProofAsync(ExamDbContext db, Guid candidateId, string deviceDigest)
    {
        _proofKey ??= Convert.FromHexString((await db.Settings.FindAsync("sync-proof-key"))?.Value ?? throw new InvalidOperationException("Run InitializeSyncAccountAsync first."));
        return Convert.ToHexString(HMACSHA256.HashData(_proofKey, Encoding.UTF8.GetBytes($"{candidateId:N}|{deviceDigest}"))).ToLowerInvariant();
    }

    private async Task<bool> ProofValidAsync(ExamDbContext db, Guid candidateId, string deviceDigest, string? proof)
    {
        if (proof is not { Length: 64 }) return false;
        var expected = Encoding.ASCII.GetBytes(await UploadProofAsync(db, candidateId, deviceDigest));
        return CryptographicOperations.FixedTimeEquals(Encoding.ASCII.GetBytes(proof.ToLowerInvariant()), expected);
    }

    public Task<bool> VerifySyncAccountAsync(string username, string password) => Read(async db =>
    {
        var name = username.Trim().ToLowerInvariant();
        var account = await db.SyncAccounts.FirstOrDefaultAsync(a => a.Username == name && a.Active);
        return account is not null && VerifyPin(password, account.PasswordHash);
    });

    public Task<bool> IsRegisteredDeviceAsync(string? token) => Read(async db => await ResolveWorkstationAsync(db, token) is not null);

    // ------------------------------------------------------------------ offline package
    public sealed record OfflineTest(Guid ExamId, string Code, string Title, string Subject, long StartsAtMs, long DeadlineMs,
        int DurationMinutes, int ExtraMinutes, string State, Guid? AttemptId, long? SubmittedMs, string? ReceiptCode,
        int QuestionCount, int TotalMarks, bool ResultsReleased, string Instructions, bool AllowFlagging, bool AllowBackNavigation,
        bool RequireFullscreen, bool BlockClipboard, string? CodeHash, IReadOnlyList<QuestionView>? Questions, IReadOnlyList<ResponseView>? Responses);
    public sealed record OfflinePackage(int Version, long GeneratedMs, string Number, string Name, string CodeSalt, string UploadProof,
        bool ApprovedComputer, IReadOnlyList<OfflineTest> Tests);

    public static string OfflineCodeHash(string salt, string code) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(salt + ":" + code.Trim().ToUpperInvariant()))).ToLowerInvariant();

    /// Everything the app needs to run this student's tests without a connection: open and running tests, plus — on
    /// computers an administrator approved — tests opening in the next seven days, with their questions (never answer
    /// keys) and the hashed test code. Other computers only receive a test's questions once it has opened.
    public async Task<OfflinePackage?> GetOfflinePackageAsync(Guid candidateId, string? deviceToken)
    {
        var candidate = await GetCandidateAsync(candidateId);
        var digest = DeviceDigest(deviceToken);
        if (candidate is not { Active: true } || digest is null) return null;
        var cards = await GetTestsAsync(candidateId);
        var now = NowMs;
        var salt = Convert.ToHexString(RandomNumberGenerator.GetBytes(16)).ToLowerInvariant();
        return await Read(async db =>
        {
            var device = await ResolveWorkstationAsync(db, deviceToken);
            if (device is null) return null;
            var approved = device.Status == "Approved";
            var tests = new List<OfflineTest>();
            foreach (var card in cards)
            {
                var exam = await db.Exams.FirstAsync(e => e.Id == card.ExamId);
                var eligible = card.State is "open" or "upcoming" or "inprogress" && card.DeadlineMs > now &&
                               card.StartsAtMs <= now + (approved ? PackageHorizonDays * 86_400_000L : 0);
                IReadOnlyList<QuestionView>? questions = null;
                IReadOnlyList<ResponseView>? responses = null;
                if (eligible)
                {
                    var rows = await (from eq in db.ExamQuestions join q in db.Questions on eq.QuestionId equals q.Id
                                      where eq.ExamId == exam.Id orderby eq.Order select q).ToListAsync();
                    questions = rows.Select((q, i) => new QuestionView(q.Id, i + 1, ((QuestionType)q.Type).ToString(), q.Stem, q.Marks,
                        Options(q).OrderBy(o => o.Order).Select(o => new OptionView(o.Id, o.Text)).ToArray())).ToArray();
                    if (card.AttemptId is Guid attemptId)
                        responses = (await db.Responses.Where(r => r.AttemptId == attemptId).ToListAsync())
                            .Select(r => new ResponseView(r.QuestionId, Selected(r), r.Text, r.Flagged, r.UpdatedMs, r.ClientVersion)).ToArray();
                }
                tests.Add(new OfflineTest(card.ExamId, card.Code, card.Title, card.Subject, card.StartsAtMs, card.DeadlineMs, card.DurationMinutes,
                    card.ExtraMinutes, card.State, card.AttemptId, card.SubmittedMs, card.ReceiptCode, card.QuestionCount, card.TotalMarks,
                    card.ResultsReleased, eligible ? exam.Instructions : "", exam.AllowFlagging, exam.AllowBackNavigation, exam.RequireFullscreen,
                    exam.BlockClipboard, eligible ? OfflineCodeHash(salt, exam.AccessCode ?? exam.Code) : null, questions, responses));
            }
            return new OfflinePackage(1, now, candidate.Number, candidate.Name, salt, await UploadProofAsync(db, candidate.Id, digest), approved, tests);
        });
    }

    // ------------------------------------------------------------------ device manifest + fetch requests
    public sealed record ManifestItem(string? Number, Guid ExamId, Guid AttemptId, int Pending, long SavedAtMs, bool Submitted, string? Proof = null);

    /// A computer reports what it still holds; the reply lists the tests staff asked it to upload now.
    public Task<List<Guid>?> ReportManifestAsync(string? deviceToken, IReadOnlyList<ManifestItem> items) => Write<List<Guid>?>(async db =>
    {
        var device = await ResolveWorkstationAsync(db, deviceToken);
        if (device is null) return null;
        var now = NowMs;
        device.LastSeenMs = now;
        var seen = new HashSet<(Guid, Guid)>();
        foreach (var item in items.Take(200))
        {
            var number = item.Number?.Trim().ToLowerInvariant() ?? "";
            var candidate = await db.Candidates.FirstOrDefaultAsync(c => c.Number.ToLower() == number);
            if (candidate is null || await db.Assignments.FindAsync(item.ExamId, candidate.Id) is null ||
                !await ProofValidAsync(db, candidate.Id, device.DeviceKey, item.Proof)) continue;
            seen.Add((item.ExamId, candidate.Id));
            var row = await db.SyncPending.FindAsync(item.ExamId, candidate.Id);
            if (row is null) { row = new SyncPendingRow { ExamId = item.ExamId, CandidateId = candidate.Id }; db.SyncPending.Add(row); }
            row.AttemptId = item.AttemptId;
            row.DeviceId = device.Id;
            row.Pending = Math.Clamp(item.Pending, 0, 10_000);
            row.Submitted = item.Submitted;
            row.LocalSavedMs = Math.Min(item.SavedAtMs, now);
            row.ReportedMs = now;
        }
        foreach (var stale in await db.SyncPending.Where(r => r.DeviceId == device.Id && r.Pending > 0).ToListAsync())
            if (!seen.Contains((stale.ExamId, stale.CandidateId))) { stale.Pending = 0; stale.ReportedMs = now; }
        return await db.SyncPending.Where(r => r.DeviceId == device.Id && r.FetchRequestedMs != null).Select(r => r.AttemptId).ToListAsync();
    });

    public sealed record SyncStatus(int Pending, bool Submitted, long LocalSavedMs, string Device, long DeviceLastSeenMs,
        long? FetchRequestedMs, string? FetchRequestedBy, long? LastUploadMs, string? LastUploadNote);

    public Task<Dictionary<Guid, SyncStatus>> GetSyncStatusAsync(Guid examId) => Read(async db =>
        (await (from r in db.SyncPending join d in db.Devices on r.DeviceId equals d.Id where r.ExamId == examId
                select new { r, d.Name, d.LastSeenMs }).ToListAsync())
        .ToDictionary(x => x.r.CandidateId, x => new SyncStatus(x.r.Pending, x.r.Submitted, x.r.LocalSavedMs, x.Name, x.LastSeenMs,
            x.r.FetchRequestedMs, x.r.FetchRequestedBy, x.r.LastUploadMs, x.r.LastUploadNote)));

    /// "Fetch latest": asks the student's computer to upload what it holds at its next contact.
    public Task<string> RequestFetchAsync(Guid examId, Guid candidateId, string by) => Write(async db =>
    {
        var row = await db.SyncPending.FindAsync(examId, candidateId);
        if (row is null || row.Pending <= 0) return "There is no un-uploaded data for this student. Everything is already on the server.";
        var device = await db.Devices.FindAsync(row.DeviceId);
        row.FetchRequestedMs = NowMs;
        row.FetchRequestedBy = by;
        db.Audit.Add(new AuditRow { Id = Guid.NewGuid(), AtMs = NowMs, Actor = by, Action = "Fetch latest requested", Target = candidateId.ToString(), Detail = examId.ToString() });
        var name = device?.Name ?? "the student's computer";
        return device is not null && NowMs - device.LastSeenMs < 60_000
            ? $"Fetch request sent to {name}. The data normally arrives within 20 seconds."
            : $"Fetch request queued. {name} is offline, so its data will upload automatically as soon as it reconnects.";
    });

    // ------------------------------------------------------------------ upload
    public sealed record OfflineIdentity(string? Sha256, int Bytes, double VoicePeak, int VoiceDurationMs, long AtMs);
    public sealed record OfflineUpload(string? Number, Guid ExamId, Guid AttemptId, long StartedAtMs, long? SubmittedAtMs, bool Offline,
        ResponseInput[]? Responses, ClientEvent[]? Events, OfflineIdentity? Identity, string? Proof = null);
    public sealed record OfflineUploadResult(bool Ok, string Status, string Message, Guid? AttemptId, IReadOnlyList<Guid> Saved,
        string? ReceiptCode = null, long? SubmittedMs = null);

    private static OfflineUploadResult Reject(string message) => new(false, "rejected", message, null, []);

    /// Applies work saved on an exam computer. Newer answers win; a test the student submitted on the
    /// computer is submitted; work arriving after the official submission is kept separately for staff review.
    public async Task<OfflineUploadResult> UploadOfflineAsync(string? deviceToken, OfflineUpload upload)
    {
        var responses = upload.Responses ?? [];
        if (responses.Length > 500) return Reject("Too many answers in one upload.");
        return await Write(async db =>
        {
            var now = NowMs;
            var device = await ResolveWorkstationAsync(db, deviceToken);
            if (device is null) return Reject("This computer is not registered with the server.");
            var number = upload.Number?.Trim().ToLowerInvariant() ?? "";
            var candidate = await db.Candidates.FirstOrDefaultAsync(c => c.Number.ToLower() == number);
            var exam = await db.Exams.FindAsync(upload.ExamId);
            if (candidate is null || exam is null || !Visible(exam)) return Reject("The student or test no longer exists on the server.");
            if (!await ProofValidAsync(db, candidate.Id, device.DeviceKey, upload.Proof))
                return Reject("This computer cannot upload for this student. The student must sign in on it online once.");
            var assignment = await db.Assignments.FindAsync(exam.Id, candidate.Id);
            if (assignment is null) return Reject("The student is not registered for this test.");
            var questions = await (from link in db.ExamQuestions join q in db.Questions on link.QuestionId equals q.Id
                                   where link.ExamId == exam.Id select q).ToDictionaryAsync(q => q.Id);
            if (responses.Select(r => r.QuestionId).Distinct().Count() != responses.Length || responses.Any(r =>
                    !questions.TryGetValue(r.QuestionId, out var q) || (r.Selected ?? []).Except(OptionIds(q)).Any() || (r.Text?.Length ?? 0) > 200_000))
                return Reject("The saved answers do not match this test.");

            var deadline = DeadlineMs(exam, assignment.ExtraMinutes);
            var attempt = await db.Attempts.FirstOrDefaultAsync(a => a.ExamId == exam.Id && a.CandidateId == candidate.Id);
            var where = $"on {device.Name}";
            OfflineUploadResult result;
            if (attempt is null)
            {
                // The student started this test with no connection: create the attempt the computer recorded.
                var id = await db.Attempts.AnyAsync(a => a.Id == upload.AttemptId) || upload.AttemptId == Guid.Empty ? Guid.NewGuid() : upload.AttemptId;
                var started = Math.Clamp(upload.StartedAtMs, exam.StartsAtMs, Math.Max(exam.StartsAtMs, Math.Min(now, deadline)));
                attempt = new AttemptRow { Id = id, ExamId = exam.Id, CandidateId = candidate.Id, Status = (int)AttemptStatus.InProgress, StartedMs = started, LastSeenMs = now, DeviceId = device.Id };
                db.Attempts.Add(attempt);
                AddEvent(db, exam.Id, id, candidate.Id, IncidentSeverity.Attention, "Started offline",
                    $"Started {where} without a server connection, so no invigilator approval was recorded. Received {At(now):HH:mm:ss}.", started, "Open");
                var saved = ApplyResponses(db, attempt, responses, null, now);
                await db.SaveChangesAsync();
                if (upload.SubmittedAtMs is not null || now >= deadline) result = await FinishOfflineAsync(db, attempt, exam, upload.SubmittedAtMs, deadline, now, where, saved);
                else result = new OfflineUploadResult(true, "saved", $"{saved.Count} answer(s) saved. The test is still in progress.", attempt.Id, saved);
            }
            else if (attempt.Status == (int)AttemptStatus.InProgress)
            {
                // Before the deadline every newer answer counts; after it, only answers made before the deadline (plus a minute's grace).
                var cutoff = now >= deadline ? deadline + 60_000 : (long?)null;
                var saved = ApplyResponses(db, attempt, responses, cutoff, now);
                attempt.LastSeenMs = now;
                attempt.DeviceId = device.Id;
                await db.SaveChangesAsync();
                if (upload.SubmittedAtMs is not null || now >= deadline) result = await FinishOfflineAsync(db, attempt, exam, upload.SubmittedAtMs, deadline, now, where, saved);
                else result = new OfflineUploadResult(true, "saved", $"{saved.Count} answer(s) saved to the server.", attempt.Id, saved);
            }
            else
            {
                // Already submitted: keep any different work for staff review without touching the official submission.
                var current = await db.Responses.Where(r => r.AttemptId == attempt.Id).ToDictionaryAsync(r => r.QuestionId);
                var differs = responses.Where(r => !current.TryGetValue(r.QuestionId, out var row) || r.ClientVersion > row.ClientVersion &&
                    (row.Text != r.Text || !Selected(row).OrderBy(x => x).SequenceEqual((r.Selected ?? []).OrderBy(x => x)) || row.Flagged != r.Flagged)).ToArray();
                if (differs.Length == 0)
                    result = new OfflineUploadResult(true, "current", "The server already has this work.", attempt.Id, responses.Select(r => r.QuestionId).ToList(), attempt.ReceiptCode, attempt.SubmittedMs);
                else
                {
                    var json = JsonSerializer.Serialize(responses.OrderBy(r => r.QuestionId), Json);
                    var digest = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(json)));
                    if (!await db.DraftRecoveries.AnyAsync(r => r.AttemptId == attempt.Id && r.Digest == digest))
                    {
                        if (await db.DraftRecoveries.CountAsync(r => r.AttemptId == attempt.Id) >= 20) return Reject("Too many late copies for this test. Ask staff to review it.");
                        db.DraftRecoveries.Add(new DraftRecoveryRow { Id = Guid.NewGuid(), AttemptId = attempt.Id, Digest = digest, ReceivedMs = now, ResponsesJson = json });
                        AddEvent(db, exam.Id, attempt.Id, candidate.Id, IncidentSeverity.Attention, "Offline work recovered",
                            $"Work saved {where} arrived after the test was submitted. It is kept separately for staff review.", now, "Open");
                    }
                    result = new OfflineUploadResult(true, "recovered", "The test was already submitted, so this copy is kept separately for staff review.",
                        attempt.Id, responses.Select(r => r.QuestionId).ToList(), attempt.ReceiptCode, attempt.SubmittedMs);
                }
            }

            AddClientEvents(db, exam.Id, attempt.Id, candidate.Id, upload.Events ?? [], attempt.StartedMs - 3_600_000, now, device.Id);
            if (upload.Identity is { Sha256: { Length: 64 } sha } identity && sha.All(Uri.IsHexDigit))
            {
                var session = "offline-" + attempt.Id.ToString("N");
                if (!await db.IdentityChecks.AnyAsync(c => c.SessionId == session))
                {
                    db.IdentityChecks.Add(new IdentityCheckRow { Id = Guid.NewGuid(), CandidateId = candidate.Id, SessionId = session, CardSha256 = sha.ToLowerInvariant(),
                        CardBytes = Math.Clamp(identity.Bytes, 0, 3_000_000), VoicePeak = identity.VoicePeak, VoiceDurationMs = Math.Clamp(identity.VoiceDurationMs, 0, 60_000),
                        VerifiedMs = Math.Min(identity.AtMs, now) });
                    AddEvent(db, exam.Id, attempt.Id, candidate.Id, IncidentSeverity.Information, "Identity checked offline",
                        $"Face photo and microphone check completed {where} without a connection.", Math.Min(identity.AtMs, now), "Resolved");
                }
            }
            device.LastSeenMs = now;
            device.LastCandidateId = candidate.Id;
            device.LastAttemptId = attempt.Id;
            var pending = await db.SyncPending.FindAsync(exam.Id, candidate.Id);
            if (pending is null) { pending = new SyncPendingRow { ExamId = exam.Id, CandidateId = candidate.Id }; db.SyncPending.Add(pending); }
            pending.AttemptId = attempt.Id;
            pending.DeviceId = device.Id;
            pending.Pending = 0;
            pending.Submitted = upload.SubmittedAtMs is not null;
            pending.ReportedMs = now;
            pending.LastUploadMs = now;
            pending.LastUploadNote = result.Message;
            pending.FetchRequestedMs = null;
            pending.FetchRequestedBy = null;
            return result;
        });
    }

    private async Task<OfflineUploadResult> FinishOfflineAsync(ExamDbContext db, AttemptRow attempt, ExamRow exam, long? submittedAtMs,
        long deadline, long now, string where, List<Guid> saved)
    {
        var automatic = submittedAtMs is null;
        var (answered, total) = await MarkAsync(db, attempt);
        var submitted = Math.Clamp(submittedAtMs ?? deadline, attempt.StartedMs, Math.Min(now, deadline));
        attempt.Status = automatic ? (int)AttemptStatus.AutoSubmitted : (int)AttemptStatus.Submitted;
        attempt.SubmittedMs = submitted;
        attempt.SubmitCount++;
        attempt.ReceiptCode = MakeReceipt(attempt, now);
        await AddArchiveAsync(db, attempt, exam);
        AddEvent(db, exam.Id, attempt.Id, attempt.CandidateId, IncidentSeverity.Attention, automatic ? "Auto-submitted offline" : "Submitted offline",
            $"{answered} of {total} questions answered {where}. " + (automatic ? "The time ran out on the computer. " : $"Submitted on the computer at {At(submitted):HH:mm:ss} (computer clock). ") +
            $"Received {At(now):HH:mm:ss}. Receipt {attempt.ReceiptCode}.", now, "Open");
        return new OfflineUploadResult(true, "submitted", $"Submitted from the computer: {answered} of {total} questions answered. Receipt {attempt.ReceiptCode}.",
            attempt.Id, saved, attempt.ReceiptCode, submitted);
    }

    private static List<Guid> ApplyResponses(ExamDbContext db, AttemptRow attempt, IEnumerable<ResponseInput> inputs, long? cutoff, long now)
    {
        var saved = new List<Guid>();
        var existing = db.Responses.Where(r => r.AttemptId == attempt.Id).ToDictionary(r => r.QuestionId);
        foreach (var input in inputs)
        {
            if (cutoff is long limit && input.ClientVersion > limit) continue;           // made after the deadline
            if (!existing.TryGetValue(input.QuestionId, out var row))
            {
                row = new ResponseRow { AttemptId = attempt.Id, QuestionId = input.QuestionId };
                db.Responses.Add(row);
                existing[input.QuestionId] = row;
            }
            else if (input.ClientVersion < row.ClientVersion) { saved.Add(input.QuestionId); continue; }
            row.SelectedJson = JsonSerializer.Serialize(input.Selected ?? [], Json);
            row.Text = input.Text;
            row.Flagged = input.Flagged;
            row.ClientVersion = input.ClientVersion;
            row.UpdatedMs = now;
            saved.Add(input.QuestionId);
        }
        return saved;
    }

    private static void AddClientEvents(ExamDbContext db, Guid examId, Guid attemptId, Guid candidateId, IEnumerable<ClientEvent> events, long earliest, long now, Guid? deviceId = null)
    {
        foreach (var e in events.Take(200))
        {
            if (!EventKinds.TryGetValue(e.Type, out var kind)) continue;
            var at = e.AtMs is { } t && t >= earliest && t <= now ? t : now;
            var detail = string.IsNullOrWhiteSpace(e.Detail) ? kind.Label + "." : e.Detail![..Math.Min(e.Detail.Length, 300)];
            AddEvent(db, examId, attemptId, candidateId, kind.Severity, kind.Label, detail + " (recorded offline)", at,
                kind.Severity == IncidentSeverity.Information ? "Resolved" : "Open");
            NoteEvidence(db, e, examId, attemptId, candidateId, deviceId, at);
        }
    }
}

/// Endpoints the Student app uses to download a student's tests for offline use and to upload work saved on the computer.
public static class SyncApi
{
    public sealed record SyncLoginBody(string? Username, string? Password);
    public sealed record ManifestBody(ExamRepository.ManifestItem[]? Items);

    private static string? Device(HttpContext http) => ExamRepository.DeviceDigest(http.Request.Headers["X-ExamShield-Device"].FirstOrDefault());
    private static string? Bearer(HttpContext http) =>
        http.Request.Headers.Authorization.FirstOrDefault() is { } value && value.StartsWith("Bearer ", StringComparison.Ordinal) ? value[7..].Trim() : null;

    private sealed class TokenFilter : IEndpointFilter
    {
        public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
        {
            var http = ctx.HttpContext;
            return http.RequestServices.GetRequiredService<SyncTokens>().Valid(Bearer(http), Device(http))
                ? next(ctx)
                : ValueTask.FromResult<object?>(Results.Json(new { error = "Sign in with the upload account again." }, statusCode: 401));
        }
    }

    public static void MapSyncApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/sync");
        api.MapPost("/login", async (SyncLoginBody body, HttpContext http, ExamRepository repo, SyncTokens tokens, LoginThrottle throttle) =>
        {
            var device = Device(http);
            var user = body.Username?.Trim() ?? "";
            if (device is null) return Results.BadRequest(new { error = "Open the ExamShield Student app to upload saved work." });
            if (user.Length is 0 or > 64 || body.Password is not { Length: > 0 and <= 256 }) return Results.BadRequest(new { error = "Enter the upload username and password." });
            if (throttle.MinutesLocked("sync", user) is > 0 and var wait)
                return Results.Json(new { error = $"Too many wrong passwords. Try again in {wait} minute(s)." }, statusCode: 429);
            if (!await repo.VerifySyncAccountAsync(user, body.Password))
            {
                throttle.Failed("sync", user);
                return Results.Json(new { error = "The upload username or password is incorrect." }, statusCode: 401);
            }
            throttle.Succeeded("sync", user);
            if (!await repo.IsRegisteredDeviceAsync(http.Request.Headers["X-ExamShield-Device"].FirstOrDefault()))
                return Results.Json(new { error = "This computer has not connected to the server yet. Try again in a few seconds." }, statusCode: 409);
            var (token, expires) = tokens.Issue(device);
            return Results.Ok(new { token, expiresMs = expires, serverNowMs = repo.NowMs });
        }).RequireRateLimiting("staff-sign-in");

        api.MapPost("/manifest", async (ManifestBody body, HttpContext http, ExamRepository repo) =>
            await repo.ReportManifestAsync(http.Request.Headers["X-ExamShield-Device"].FirstOrDefault(), body.Items ?? []) is { } fetch
                ? Results.Ok(new { serverNowMs = repo.NowMs, fetch, evidence = await repo.GetDeviceEvidenceRequestsAsync(http.Request.Headers["X-ExamShield-Device"].FirstOrDefault()) })
                : Results.Json(new { error = "This computer is not registered with the server." }, statusCode: 409))
            .AddEndpointFilter(new TokenFilter()).RequireRateLimiting("workstation");

        api.MapPost("/upload", async (ExamRepository.OfflineUpload body, HttpContext http, ExamRepository repo) =>
        {
            var result = await repo.UploadOfflineAsync(http.Request.Headers["X-ExamShield-Device"].FirstOrDefault(), body);
            return result.Ok ? Results.Ok(result) : Results.Json(result, statusCode: 422);
        }).AddEndpointFilter(new TokenFilter()).RequireRateLimiting("workstation");
    }
}
