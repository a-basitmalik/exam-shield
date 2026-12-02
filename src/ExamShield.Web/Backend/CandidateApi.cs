using System.Collections.Concurrent;
using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace ExamShield.Web.Backend;

/// <summary>JSON API used by the candidate exam client at /candidate.</summary>
public static class CandidateApi
{
    public const string Scheme = "Candidate";
    private static readonly ConcurrentDictionary<string, (int Fails, DateTimeOffset Until)> Throttle = new();

    public static IServiceCollection AddCandidateAuth(this IServiceCollection services)
    {
        services.AddAuthentication(Scheme).AddCookie(Scheme, o =>
        {
            o.Cookie.Name = "examshield_candidate";
            o.Cookie.HttpOnly = true;
            o.Cookie.SameSite = SameSiteMode.Strict;
            o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
            o.ExpireTimeSpan = TimeSpan.FromHours(10);
            o.SlidingExpiration = true;
            o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
            o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
        });
        services.AddAuthorization();
        return services;
    }

    private static Guid Me(ClaimsPrincipal user) => Guid.Parse(user.FindFirstValue(ClaimTypes.NameIdentifier)!);
    private static string Sid(ClaimsPrincipal user) => user.FindFirstValue("sid") ?? "none";

    /// Every attempt request must come from the login session that owns the test.
    private sealed class SessionFilter : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
        {
            var http = ctx.HttpContext;
            if (http.Request.RouteValues.TryGetValue("id", out var raw) && Guid.TryParse(raw?.ToString(), out var attemptId) && http.User.Identity?.IsAuthenticated == true)
            {
                var repo = http.RequestServices.GetRequiredService<ExamRepository>();
                if (await repo.CheckSessionAsync(Me(http.User), attemptId, Sid(http.User)) is { } locked)
                    return Results.Json(new { error = locked[8..], locked = true }, statusCode: 423);
            }
            return await next(ctx);
        }
    }

    /// Every state-changing call must carry this header. Browsers cannot add a custom
    /// header to a cross-site request without CORS approval, so this blocks CSRF.
    private static readonly IEndpointFilter RequireClientHeader = new HeaderFilter();
    private sealed class HeaderFilter : IEndpointFilter
    {
        public ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next) =>
            ctx.HttpContext.Request.Headers["X-ExamShield-Client"] == "candidate"
                ? next(ctx)
                : ValueTask.FromResult<object?>(Results.StatusCode(400));
    }

    public sealed record LoginBody(string? Number, string? Pin);
    public sealed record StartBody(string? AccessCode);
    public sealed record SaveBody(ExamRepository.ResponseInput[] Responses);
    public sealed record HeartbeatBody(ExamRepository.ClientEvent[]? Events, long SinceMs);
    public sealed record SnapshotBody(Guid QuestionId, string Text);

    public static void MapCandidateApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/candidate");

        api.MapPost("/login", async (LoginBody body, ExamRepository repo, HttpContext http) =>
        {
            var number = (body.Number ?? "").Trim();
            if (number.Length == 0 || string.IsNullOrEmpty(body.Pin)) return Results.BadRequest(new { error = "Enter your candidate number and PIN." });
            if (Throttle.TryGetValue(number, out var t) && t.Until > DateTimeOffset.UtcNow)
                return Results.Json(new { error = "Too many attempts. Wait a minute and try again." }, statusCode: 429);
            var cand = await repo.LoginAsync(number, body.Pin);
            if (cand is null)
            {
                var fails = Throttle.TryGetValue(number, out var f) ? f.Fails + 1 : 1;
                Throttle[number] = (fails, fails >= 5 ? DateTimeOffset.UtcNow.AddMinutes(1) : DateTimeOffset.MinValue);
                return Results.Json(new { error = "The candidate number or PIN is not correct." }, statusCode: 401);
            }
            Throttle.TryRemove(number, out _);
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, cand.Id.ToString()), new Claim(ClaimTypes.Name, cand.Name), new Claim("sid", Guid.NewGuid().ToString("N"))], Scheme);
            await http.SignInAsync(Scheme, new ClaimsPrincipal(identity));
            return Results.Ok(new { cand.Number, cand.Name });
        }).AddEndpointFilter(RequireClientHeader);

        api.MapPost("/logout", async (HttpContext http, ExamRepository repo) =>
        {
            var auth = await http.AuthenticateAsync(Scheme);
            if (auth.Succeeded) await repo.LockOnLogoutAsync(Me(auth.Principal!), Sid(auth.Principal!));
            await http.SignOutAsync(Scheme);
            return Results.Ok();
        }).AddEndpointFilter(RequireClientHeader);

        var me = api.MapGroup("").RequireAuthorization(p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser());
        var attempts = me.MapGroup("/attempts/{id:guid}").AddEndpointFilter(new SessionFilter());

        me.MapGet("/me", async (ClaimsPrincipal user, ExamRepository repo) =>
            await repo.GetCandidateAsync(Me(user)) is { } c ? Results.Ok(new { c.Number, c.Name, serverNowMs = repo.NowMs }) : Results.Unauthorized());

        me.MapGet("/tests", async (ClaimsPrincipal user, ExamRepository repo) =>
            Results.Ok(new { serverNowMs = repo.NowMs, tests = await repo.GetTestsAsync(Me(user)) }));

        me.MapPost("/tests/{examId:guid}/start", async (Guid examId, StartBody body, ClaimsPrincipal user, ExamRepository repo) =>
        {
            var (attemptId, error) = await repo.StartAsync(Me(user), examId, body.AccessCode, Sid(user));
            if (error is not null && error.StartsWith("LOCKED: ")) return Results.Json(new { error = error[8..], locked = true }, statusCode: 423);
            return attemptId is null ? Results.BadRequest(new { error }) : Results.Ok(new { attemptId });
        }).AddEndpointFilter(RequireClientHeader);

        attempts.MapGet("", async (Guid id, ClaimsPrincipal user, ExamRepository repo) =>
            await repo.GetAttemptAsync(Me(user), id) is { } view ? Results.Ok(view) : Results.NotFound());

        attempts.MapPut("/responses", async (Guid id, SaveBody body, ClaimsPrincipal user, ExamRepository repo) =>
        {
            if (body.Responses is null || body.Responses.Length is 0 or > 200) return Results.BadRequest(new { error = "Nothing to save." });
            var result = await repo.SaveResponsesAsync(Me(user), id, body.Responses);
            return result.Ok ? Results.Ok(result) : Results.Json(result, statusCode: 409);
        }).AddEndpointFilter(RequireClientHeader);

        attempts.MapPost("/heartbeat", async (Guid id, HeartbeatBody body, ClaimsPrincipal user, ExamRepository repo) =>
            await repo.HeartbeatAsync(Me(user), id, body.Events ?? [], body.SinceMs) is { } hb ? Results.Ok(hb) : Results.NotFound())
            .AddEndpointFilter(RequireClientHeader);

        attempts.MapPost("/submit", async (Guid id, ClaimsPrincipal user, ExamRepository repo) =>
        {
            var r = await repo.SubmitAsync(id, automatic: false, candidateId: Me(user));
            return r.Ok ? Results.Ok(r) : Results.BadRequest(r);
        }).AddEndpointFilter(RequireClientHeader);

        me.MapGet("/attempts/{id:guid}/result", async (Guid id, ClaimsPrincipal user, ExamRepository repo) =>
            await repo.GetCandidateResultAsync(Me(user), id) is { } r ? Results.Ok(r) : Results.NotFound());

        attempts.MapGet("/snapshots/{questionId:guid}", async (Guid id, Guid questionId, ClaimsPrincipal user, ExamRepository repo) =>
            Results.Ok((await repo.GetSnapshotsAsync(Me(user), id, questionId)).Select(s => new { s.Id, s.AtMs, s.Text })));

        attempts.MapPost("/snapshots", async (Guid id, SnapshotBody body, ClaimsPrincipal user, ExamRepository repo) =>
            await repo.AddSnapshotAsync(Me(user), id, body.QuestionId, body.Text ?? "") ? Results.Ok() : Results.Conflict())
            .AddEndpointFilter(RequireClientHeader);
    }
}
