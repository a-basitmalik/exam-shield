using System.Security.Claims;
using ExamShield.Contracts;
using Microsoft.EntityFrameworkCore;

namespace ExamShield.Web.Backend;

/// A photo or voice clip recorded on the student's computer when the proctoring checks noticed something.
/// It stays encrypted on that computer until a member of staff asks for it.
public sealed class EvidenceRow
{
    public Guid Id { get; set; }
    public Guid CandidateId { get; set; }
    public Guid ExamId { get; set; }
    public Guid? AttemptId { get; set; }
    public Guid? DeviceId { get; set; }
    public string Kind { get; set; } = "photo";            // photo | audio
    public string Reason { get; set; } = "";
    public long AtMs { get; set; }
    public int Bytes { get; set; }
    public string ContentType { get; set; } = "";
    public string Status { get; set; } = "device";         // device | requested | uploaded | delete-requested | deleted
    public string? RequestedBy { get; set; }
    public long? RequestedMs { get; set; }
    public byte[]? Content { get; set; }
    public long? UploadedMs { get; set; }
}

public sealed partial class ExamRepository
{
    public const string EvidenceDevice = "device", EvidenceRequested = "requested", EvidenceUploaded = "uploaded",
        EvidenceDeleteRequested = "delete-requested", EvidenceDeleted = "deleted";
    private static readonly HashSet<string> EvidenceTypes = ["image/jpeg", "audio/webm", "audio/mp4", "audio/ogg", "audio/wav"];

    /// Adds the evidence the computer recorded with an alert (the file itself stays on the computer).
    private static void NoteEvidence(ExamDbContext db, ClientEvent e, Guid examId, Guid attemptId, Guid candidateId, Guid? deviceId, long at)
    {
        if (e.EvidenceId is not Guid id || e.EvidenceKind is not ("photo" or "audio")) return;
        if (db.ChangeTracker.Entries<EvidenceRow>().Any(x => x.Entity.Id == id) || db.Evidence.Any(x => x.Id == id)) return;
        var label = EventKinds.TryGetValue(e.Type, out var kind) ? kind.Label : "Recording";
        db.Evidence.Add(new EvidenceRow
        {
            Id = id, CandidateId = candidateId, ExamId = examId, AttemptId = attemptId, DeviceId = deviceId, Kind = e.EvidenceKind,
            Reason = label, AtMs = at, Bytes = Math.Clamp(e.EvidenceBytes ?? 0, 0, 20_000_000),
            ContentType = e.EvidenceKind == "photo" ? "image/jpeg" : (e.EvidenceType is { } t && EvidenceTypes.Contains(t) ? t : "audio/webm"),
        });
        if (db.Events.Local.LastOrDefault(x => x.AttemptId == attemptId) is { } ev) ev.Note = "evidence:" + id;
    }

    public Task<List<EvidenceRow>> GetEvidenceAsync(Guid candidateId) => Read(db =>
        db.Evidence.Where(x => x.CandidateId == candidateId && x.Status != EvidenceDeleted).OrderByDescending(x => x.AtMs)
            .Select(x => new EvidenceRow { Id = x.Id, CandidateId = x.CandidateId, ExamId = x.ExamId, AttemptId = x.AttemptId, DeviceId = x.DeviceId, Kind = x.Kind,
                Reason = x.Reason, AtMs = x.AtMs, Bytes = x.Bytes, ContentType = x.ContentType, Status = x.Status, RequestedBy = x.RequestedBy, RequestedMs = x.RequestedMs, UploadedMs = x.UploadedMs })
            .ToListAsync());

    public Task<EvidenceRow?> GetEvidenceFileAsync(Guid id) => Read(db => db.Evidence.FirstOrDefaultAsync(x => x.Id == id && x.Status == EvidenceUploaded));

    /// Staff ask the student's computer to upload these recordings.
    public Task<int> RequestEvidenceAsync(IReadOnlyCollection<Guid> ids, string by) => Write(async db =>
    {
        var n = 0;
        foreach (var row in await db.Evidence.Where(x => ids.Contains(x.Id) && x.Status == EvidenceDevice).ToListAsync())
        { row.Status = EvidenceRequested; row.RequestedBy = by; row.RequestedMs = NowMs; n++; }
        return n;
    });

    /// Deletes the server copy and asks the computer to delete its copy.
    public Task<int> DeleteEvidenceAsync(IReadOnlyCollection<Guid> ids, string by) => Write(async db =>
    {
        var n = 0;
        foreach (var row in await db.Evidence.Where(x => ids.Contains(x.Id) && x.Status != EvidenceDeleted).ToListAsync())
        {
            row.Content = null;
            row.Status = EvidenceDeleteRequested;
            row.RequestedBy = by; row.RequestedMs = NowMs;
            n++;
        }
        return n;
    });

    public sealed record EvidenceRequests(IReadOnlyList<Guid> Upload, IReadOnlyList<Guid> Delete);

    private static async Task<EvidenceRequests> EvidenceRequestsAsync(ExamDbContext db, Guid? candidateId, Guid? deviceId)
    {
        var q = db.Evidence.Where(x => (x.Status == EvidenceRequested || x.Status == EvidenceDeleteRequested) &&
            (candidateId == null || x.CandidateId == candidateId) && (deviceId == null || x.DeviceId == deviceId || x.DeviceId == null));
        var rows = await q.Select(x => new { x.Id, x.Status }).Take(50).ToListAsync();
        return new(rows.Where(r => r.Status == EvidenceRequested).Select(r => r.Id).ToList(), rows.Where(r => r.Status == EvidenceDeleteRequested).Select(r => r.Id).ToList());
    }

    public Task<EvidenceRequests> GetEvidenceRequestsForCandidateAsync(Guid candidateId) => Read(db => EvidenceRequestsAsync(db, candidateId, null));

    /// The computer sends a recording staff asked for.
    public Task<string?> StoreEvidenceAsync(Guid candidateId, Guid id, string? contentType, byte[] data, Guid? deviceId = null) => Write<string?>(async db =>
    {
        var row = await db.Evidence.FirstOrDefaultAsync(x => x.Id == id && x.CandidateId == candidateId);
        if (row is null) return "Unknown recording.";
        if (row.Status != EvidenceRequested) return null;          // not asked for (or already deleted): ignore quietly
        if (deviceId is not null && row.DeviceId is not null && row.DeviceId != deviceId) return "This recording belongs to another computer.";
        if (data.Length is 0 or > 15_000_000) return "The recording is empty or too large.";
        var type = row.Kind == "photo" ? "image/jpeg" : contentType is { } t && EvidenceTypes.Contains(t.Split(';')[0]) ? t.Split(';')[0] : row.ContentType;
        row.Content = data; row.ContentType = type; row.Bytes = data.Length;
        row.Status = EvidenceUploaded; row.UploadedMs = NowMs;
        return null;
    });

    /// The computer confirms it deleted its copies.
    public Task ConfirmEvidenceDeletedAsync(Guid candidateId, IReadOnlyCollection<Guid> ids) => Write(async db =>
    {
        foreach (var row in await db.Evidence.Where(x => x.CandidateId == candidateId && ids.Contains(x.Id) && x.Status == EvidenceDeleteRequested).ToListAsync())
        { row.Status = EvidenceDeleted; row.Content = null; }
        return 0;
    });

    /// For the Student app's background upload: what staff asked of this computer, for students it holds proofs for.
    public Task<EvidenceRequests?> GetDeviceEvidenceRequestsAsync(string? deviceToken) => Read<EvidenceRequests?>(async db =>
    {
        var device = await ResolveWorkstationAsync(db, deviceToken);
        return device is null ? null : await EvidenceRequestsAsync(db, null, device.Id);
    });

    public async Task<string?> StoreDeviceEvidenceAsync(string? deviceToken, string? number, string? proof, Guid id, string? contentType, byte[]? data, bool deleted)
    {
        var who = await Read(async db =>
        {
            var device = await ResolveWorkstationAsync(db, deviceToken);
            var n = number?.Trim().ToLowerInvariant() ?? "";
            var c = await db.Candidates.FirstOrDefaultAsync(x => x.Number.ToLower() == n);
            if (device is null || c is null || !await ProofValidAsync(db, c.Id, device.DeviceKey, proof)) return default((Guid, Guid)?);
            return (c.Id, device.Id);
        });
        if (who is not { } w) return "This computer cannot upload for this student.";
        if (deleted) { await ConfirmEvidenceDeletedAsync(w.Item1, [id]); return null; }
        return await StoreEvidenceAsync(w.Item1, id, contentType, data ?? [], w.Item2);
    }
}

public static class ProctoringApi
{
    public sealed record EvidenceBody(Guid Id, string? ContentType, string? Data);
    public sealed record EvidenceDeletedBody(Guid[]? Ids);
    public sealed record DeviceEvidenceBody(string? Number, string? Proof, Guid Id, string? ContentType, string? Data, bool Deleted);

    private static byte[]? Decode(string? data)
    {
        if (string.IsNullOrEmpty(data) || data.Length > 21_000_000) return null;
        var comma = data.IndexOf(',');
        try { return Convert.FromBase64String(comma >= 0 && data.StartsWith("data:", StringComparison.Ordinal) ? data[(comma + 1)..] : data); }
        catch (FormatException) { return null; }
    }

    public static void MapProctoringApi(this WebApplication app)
    {
        // Student (signed in): send a requested recording, confirm deletions.
        var me = app.MapGroup("/api/candidate/evidence").RequireAuthorization(p => p.AddAuthenticationSchemes(CandidateApi.Scheme).RequireAuthenticatedUser());
        me.MapGet("/requests", async (ClaimsPrincipal user, ExamRepository repo) =>
            Results.Ok(await repo.GetEvidenceRequestsForCandidateAsync(Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!))));
        me.MapPost("", async (EvidenceBody body, ClaimsPrincipal user, ExamRepository repo, HttpContext http) =>
        {
            if (http.Request.Headers["X-ExamShield-Client"] != "candidate") return Results.StatusCode(400);
            var bytes = Decode(body.Data);
            if (bytes is null) return Results.BadRequest(new { error = "The recording could not be read." });
            var error = await repo.StoreEvidenceAsync(Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!), body.Id, body.ContentType, bytes);
            return error is null ? Results.Ok() : Results.BadRequest(new { error });
        }).WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(22_000_000));
        me.MapPost("/deleted", async (EvidenceDeletedBody body, ClaimsPrincipal user, ExamRepository repo, HttpContext http) =>
        {
            if (http.Request.Headers["X-ExamShield-Client"] != "candidate") return Results.StatusCode(400);
            await repo.ConfirmEvidenceDeletedAsync(Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!), body.Ids ?? []);
            return Results.Ok();
        });

        // Student app background upload (upload account + per-student proof).
        app.MapPost("/api/sync/evidence", async (DeviceEvidenceBody body, HttpContext http, ExamRepository repo, SyncTokens tokens) =>
        {
            var device = http.Request.Headers["X-ExamShield-Device"].FirstOrDefault();
            var bearer = http.Request.Headers.Authorization.FirstOrDefault() is { } v && v.StartsWith("Bearer ", StringComparison.Ordinal) ? v[7..].Trim() : null;
            if (!tokens.Valid(bearer, ExamRepository.DeviceDigest(device))) return Results.Json(new { error = "Sign in with the upload account again." }, statusCode: 401);
            var bytes = body.Deleted ? [] : Decode(body.Data);
            if (bytes is null) return Results.BadRequest(new { error = "The recording could not be read." });
            var error = await repo.StoreDeviceEvidenceAsync(device, body.Number, body.Proof, body.Id, body.ContentType, bytes, body.Deleted);
            return error is null ? Results.Ok() : Results.BadRequest(new { error });
        }).RequireRateLimiting("workstation").WithMetadata(new Microsoft.AspNetCore.Mvc.RequestSizeLimitAttribute(22_000_000));

        // Staff: view or download an uploaded recording.
        app.MapGet("/api/staff/evidence/{id:guid}", async (Guid id, bool? download, ExamRepository repo, ClaimsPrincipal user, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var row = await repo.GetEvidenceFileAsync(id);
            if (row?.Content is null) return Results.NotFound();
            if (!user.IsInRole(nameof(Role.SuperAdmin)) &&
                !(Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out var staff) && await repo.CanSeeStudentAsync(staff, row.CandidateId)))
                return Results.Forbid();
            var student = await repo.GetCandidateAsync(row.CandidateId);
            var ext = row.Kind == "photo" ? "jpg" : row.ContentType.Contains("mp4") ? "m4a" : row.ContentType.Contains("ogg") ? "ogg" : row.ContentType.Contains("wav") ? "wav" : "webm";
            var name = $"{student?.Number ?? "student"} {row.Reason} {DateTimeOffset.FromUnixTimeMilliseconds(row.AtMs).ToOffset(TimeSpan.FromHours(5)):yyyy-MM-dd HHmmss}.{ext}";
            name = string.Concat(name.Select(c => char.IsLetterOrDigit(c) || c is ' ' or '.' or '-' ? c : '_'));
            return download == true ? Results.File(row.Content, row.ContentType, name) : Results.File(row.Content, row.ContentType, enableRangeProcessing: true);
        }).RequireAuthorization(p => p.AddAuthenticationSchemes(StaffApi.Scheme).RequireRole(nameof(Role.SuperAdmin), nameof(Role.Invigilator), nameof(Role.Examiner)));
    }
}
