using System.Collections.Concurrent;
using System.Security.Claims;
using System.Text.Json;
using ExamShield.Contracts;

namespace ExamShield.Web.Backend;

/// Relays WebRTC signalling (offer, answer, network candidates) between a viewer and the person being viewed.
/// Nothing about the video or audio passes through the server; it only carries the handshake.
public sealed class LiveBroker
{
    public sealed class Session
    {
        public Guid Id { get; init; } = Guid.NewGuid();
        public Guid ViewerId { get; init; }
        public string ViewerName { get; init; } = "";
        public string TargetKind { get; init; } = "";      // candidate | staff
        public Guid TargetId { get; init; }
        public DateTime Created { get; init; } = DateTime.UtcNow;
        public string? Offer, Answer;
        public bool Ended, Declined;
        public readonly List<string> ViewerIce = [], TargetIce = [];
        public readonly object Gate = new();
    }

    private readonly ConcurrentDictionary<Guid, Session> sessions = new();

    public Session Request(Guid viewerId, string viewerName, string targetKind, Guid targetId)
    {
        Sweep();
        foreach (var old in sessions.Values.Where(s => s.ViewerId == viewerId && s.TargetId == targetId && !s.Ended)) End(old);
        var session = new Session { ViewerId = viewerId, ViewerName = viewerName, TargetKind = targetKind, TargetId = targetId };
        sessions[session.Id] = session;
        return session;
    }

    public IReadOnlyList<Session> Pending(string targetKind, Guid targetId) =>
        sessions.Values.Where(s => s.TargetKind == targetKind && s.TargetId == targetId && !s.Ended && s.Offer is null && s.Created > DateTime.UtcNow.AddSeconds(-90)).ToList();

    public Session? Get(Guid id) => sessions.TryGetValue(id, out var s) ? s : null;
    public static void End(Session s) { lock (s.Gate) s.Ended = true; }

    private void Sweep()
    {
        foreach (var (id, s) in sessions) if (s.Created < DateTime.UtcNow.AddHours(-3) || (s.Ended && s.Created < DateTime.UtcNow.AddMinutes(-5))) sessions.TryRemove(id, out _);
    }
}

public static class LiveViewApi
{
    public sealed record RequestBody(string? Kind, Guid TargetId);
    public sealed record SignalBody(string? Type, string? Data, string? As);

    private static object State(LiveBroker.Session s, bool asViewer, int since)
    {
        lock (s.Gate)
        {
            var ice = asViewer ? s.TargetIce : s.ViewerIce;
            return new { ended = s.Ended, declined = s.Declined, offer = asViewer ? s.Offer : s.Offer, answer = s.Answer, viewer = s.ViewerName,
                ice = ice.Skip(since).ToArray(), next = ice.Count };
        }
    }

    private static IResult Signal(LiveBroker.Session s, SignalBody body, bool asViewer)
    {
        if (body.Data is { Length: > 20_000 }) return Results.BadRequest();
        lock (s.Gate)
        {
            if (s.Ended) return Results.Ok();
            switch (body.Type)
            {
                case "offer" when !asViewer: s.Offer = body.Data; break;
                case "answer" when asViewer: s.Answer = body.Data; break;
                case "ice": (asViewer ? s.ViewerIce : s.TargetIce).Add(body.Data ?? ""); break;
                case "decline" when !asViewer: s.Declined = true; s.Ended = true; break;
                case "end": s.Ended = true; break;
                default: return Results.BadRequest();
            }
        }
        return Results.Ok();
    }

    public static void MapLiveViewApi(this WebApplication app)
    {
        // ---- staff: viewers and (for admin → invigilator views) targets ----
        var staff = app.MapGroup("/api/staff/live").RequireAuthorization(p =>
            p.AddAuthenticationSchemes(StaffApi.Scheme).RequireRole(nameof(Role.SuperAdmin), nameof(Role.Examiner), nameof(Role.Invigilator)));

        static Guid Self(ClaimsPrincipal u) => Guid.TryParse(u.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

        staff.MapPost("/request", async (RequestBody body, ClaimsPrincipal user, ExamRepository repo, LiveBroker broker) =>
        {
            var me = Self(user);
            var admin = user.IsInRole(nameof(Role.SuperAdmin));
            var invigilator = user.IsInRole(nameof(Role.Invigilator));
            if (body.Kind is not ("candidate" or "staff")) return Results.BadRequest();
            if (!(admin || (invigilator && body.Kind == "candidate"))) return Results.Forbid();
            if (body.Kind == "staff" && body.TargetId == me) return Results.BadRequest();
            var name = await repo.GetPersonNameAsync(body.Kind, body.TargetId);
            if (name is null) return Results.NotFound();
            var viewer = user.Identity?.Name ?? "Staff";
            var session = broker.Request(me, viewer, body.Kind, body.TargetId);
            await repo.AuditAsync(viewer, "Live camera view requested", name, body.Kind);
            return Results.Ok(new { sessionId = session.Id, name });
        });

        // pending requests for this staff member as the person being viewed
        staff.MapGet("/inbox", async (ClaimsPrincipal user, ExamRepository repo, LiveBroker broker) =>
        {
            var me = Self(user);
            await repo.TouchStaffAsync(me);
            return Results.Ok(broker.Pending("staff", me).Select(s => new { sessionId = s.Id, viewer = s.ViewerName }));
        });

        staff.MapGet("/{id:guid}", (Guid id, string role, int since, ClaimsPrincipal user, LiveBroker broker) =>
        {
            var s = broker.Get(id); var me = Self(user);
            if (s is null) return Results.NotFound();
            var asViewer = role == "viewer";
            if (asViewer ? s.ViewerId != me : !(s.TargetKind == "staff" && s.TargetId == me)) return Results.Forbid();
            return Results.Ok(State(s, asViewer, since));
        });

        staff.MapPost("/{id:guid}/signal", (Guid id, SignalBody body, ClaimsPrincipal user, LiveBroker broker) =>
        {
            var s = broker.Get(id); var me = Self(user);
            if (s is null) return Results.NotFound();
            var asViewer = body.As == "viewer";
            if (asViewer ? s.ViewerId != me : !(s.TargetKind == "staff" && s.TargetId == me)) return Results.Forbid();
            return Signal(s, body, asViewer);
        });

        // ---- candidates: always the person being viewed ----
        var cand = app.MapGroup("/api/candidate/live").RequireAuthorization(p => p.AddAuthenticationSchemes(CandidateApi.Scheme).RequireAuthenticatedUser());
        static Guid Cid(ClaimsPrincipal u) => Guid.TryParse(u.FindFirst(ClaimTypes.NameIdentifier)?.Value, out var id) ? id : Guid.Empty;

        cand.MapGet("/inbox", async (ClaimsPrincipal user, ExamRepository repo, LiveBroker broker) =>
        {
            var me = Cid(user);
            await repo.TouchCandidateAsync(me);
            return Results.Ok(broker.Pending("candidate", me).Select(s => new { sessionId = s.Id, viewer = s.ViewerName }));
        });
        cand.MapGet("/{id:guid}", (Guid id, int since, ClaimsPrincipal user, LiveBroker broker) =>
        {
            var s = broker.Get(id);
            if (s is null || s.TargetKind != "candidate" || s.TargetId != Cid(user)) return Results.NotFound();
            return Results.Ok(State(s, false, since));
        });
        cand.MapPost("/{id:guid}/signal", (Guid id, SignalBody body, ClaimsPrincipal user, LiveBroker broker) =>
        {
            var s = broker.Get(id);
            if (s is null || s.TargetKind != "candidate" || s.TargetId != Cid(user)) return Results.NotFound();
            return Signal(s, body, asViewer: false);
        });
    }
}
