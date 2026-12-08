using System.Security.Claims;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.Cookies;

namespace ExamShield.Web.Backend;

/// <summary>JSON API used by the candidate exam client at /candidate.</summary>
public static class CandidateApi
{
    public const string Scheme = "Candidate";

    public static IServiceCollection AddExamShieldAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication(o =>
            {
                o.DefaultAuthenticateScheme = StaffApi.Scheme;
                o.DefaultChallengeScheme = StaffApi.Scheme;
                o.DefaultSignInScheme = StaffApi.Scheme;
            })
            .AddCookie(Scheme, o =>
            {
                o.Cookie.Name = "examshield_candidate";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Strict;
                o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                o.ExpireTimeSpan = TimeSpan.FromHours(10);
                o.SlidingExpiration = true;
                o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
                o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
                o.Events.OnValidatePrincipal = async context =>
                {
                    var repo = context.HttpContext.RequestServices.GetRequiredService<ExamRepository>();
                    if (!Guid.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ||
                        !await repo.ValidateCandidateSessionAsync(id, context.Principal?.FindFirstValue("examshield_candidate_stamp") ?? "", context.Principal?.FindFirstValue("sid")))
                    {
                        context.RejectPrincipal();
                        await context.HttpContext.SignOutAsync(Scheme);
                    }
                };
            })
            .AddCookie(StaffApi.Scheme, o =>
            {
                o.Cookie.Name = "examshield_staff";
                o.Cookie.HttpOnly = true;
                o.Cookie.SameSite = SameSiteMode.Strict;
                o.Cookie.SecurePolicy = CookieSecurePolicy.SameAsRequest;
                o.ExpireTimeSpan = TimeSpan.FromHours(12);
                o.SlidingExpiration = true;
                o.Events.OnRedirectToLogin = ctx => { ctx.Response.StatusCode = 401; return Task.CompletedTask; };
                o.Events.OnRedirectToAccessDenied = ctx => { ctx.Response.StatusCode = 403; return Task.CompletedTask; };
                o.Events.OnValidatePrincipal = async context =>
                {
                    var repo = context.HttpContext.RequestServices.GetRequiredService<ExamRepository>();
                    if (!Guid.TryParse(context.Principal?.FindFirstValue(ClaimTypes.NameIdentifier), out var id) ||
                        await repo.GetStaffAsync(id) is not { } staff ||
                        staff.SecurityStamp != context.Principal?.FindFirstValue("examshield_staff_stamp"))
                        context.RejectPrincipal();
                };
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
                if (await repo.CheckSessionAsync(Me(http.User), attemptId, Sid(http.User), http.Request.Headers["X-ExamShield-Device"].FirstOrDefault()) is { } locked)
                    return locked.StartsWith("BLOCKED: ", StringComparison.Ordinal)
                        ? Results.Json(new { error = locked[9..], blocked = true }, statusCode: 423)
                        : Results.Json(new { error = locked[8..], locked = true }, statusCode: 423);
            }
            return await next(ctx);
        }
    }

    private sealed class IdentityFilter : IEndpointFilter
    {
        public async ValueTask<object?> InvokeAsync(EndpointFilterInvocationContext ctx, EndpointFilterDelegate next)
        {
            var http = ctx.HttpContext;
            var repo = http.RequestServices.GetRequiredService<ExamRepository>();
            if (!await repo.IdentityVerifiedAsync(Me(http.User), Sid(http.User)))
                return Results.Json(new { error = "Complete the face photo and voice check before opening your tests.", identityRequired = true }, statusCode: 428);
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
    public sealed record StartBody(string? AccessCode, bool RequestAgain);
    public sealed record SaveBody(ExamRepository.ResponseInput[] Responses);
    public sealed record HeartbeatBody(ExamRepository.ClientEvent[]? Events, long SinceMs);
    public sealed record SnapshotBody(Guid QuestionId, string Text);
    public sealed record IdentityBody(string? CardImage, double VoicePeak, int VoiceDurationMs);
    public sealed record PasswordBody(string? Current, string? NewPassword);
    public sealed record WorkstationHeartbeat(string? Name, string? Platform, string? Version, string? EnrollmentCode);

    public static void MapCandidateApi(this WebApplication app)
    {
        var api = app.MapGroup("/api/candidate");
        api.MapPost("/workstation", async (WorkstationHeartbeat body, HttpContext http, ExamRepository repo) =>
        {
            var id = await repo.RegisterWorkstationAsync(http.Request.Headers["X-ExamShield-Device"].FirstOrDefault(), body.Name, body.Platform, body.Version, body.EnrollmentCode);
            return id is Guid value ? Results.Ok(new { id = value }) : Results.Json(new { error = "An administrator must provide a valid, unused enrollment code." }, statusCode: 403);
        }).RequireRateLimiting("workstation");

        api.MapPost("/login", async (LoginBody body, ExamRepository repo, HttpContext http, LoginThrottle throttle) =>
        {
            var number = (body.Number ?? "").Trim();
            if (number.Length is 0 or > 254 || body.Pin is not { Length: > 0 and <= 256 }) return Results.BadRequest(new { error = "Enter your username and password." });
            var accountKey = (await repo.FindCandidateLoginIdAsync(number))?.ToString() ?? number;
            if (throttle.MinutesLocked("student", accountKey) is > 0 and var wait)
                return Results.Json(new { error = $"Too many wrong passwords. Try again in {wait} minute(s) or ask your invigilator." }, statusCode: 429);
            var cand = await repo.LoginAsync(number, body.Pin);
            if (cand is null)
            {
                throttle.Failed("student", accountKey);
                return Results.Json(new { error = "The username or password is incorrect." }, statusCode: 401);
            }
            throttle.Succeeded("student", accountKey);
            var sid = Guid.NewGuid().ToString("N");
            if (await repo.ClaimSessionAsync(cand.Id, sid, http.Request.Headers["X-ExamShield-Device"].FirstOrDefault(),
                    http.Request.Headers["X-ExamShield-Browser"].FirstOrDefault(), http.Connection.RemoteIpAddress?.ToString()) is { } busy)
                return Results.Json(new { error = busy, signedInElsewhere = true }, statusCode: 409);
            var identity = new ClaimsIdentity([new Claim(ClaimTypes.NameIdentifier, cand.Id.ToString()), new Claim(ClaimTypes.Name, cand.Name), new Claim("sid", sid), new Claim("examshield_candidate_stamp", cand.SecurityStamp)], Scheme);
            await http.SignInAsync(Scheme, new ClaimsPrincipal(identity));
            return Results.Ok(new { cand.Number, cand.Name });
        }).AddEndpointFilter(RequireClientHeader).RequireRateLimiting("sign-in");

        api.MapPost("/logout", async (HttpContext http, ExamRepository repo) =>
        {
            var auth = await http.AuthenticateAsync(Scheme);
            var submitted = auth.Succeeded ? await repo.SubmitOnLogoutAsync(Me(auth.Principal!), Sid(auth.Principal!)) : 0;
            await http.SignOutAsync(Scheme);
            return Results.Ok(new { submitted });
        }).AddEndpointFilter(RequireClientHeader);

        var me = api.MapGroup("").RequireAuthorization(p => p.AddAuthenticationSchemes(Scheme).RequireAuthenticatedUser());
        me.MapPost("/password", async (PasswordBody body, ClaimsPrincipal user, ExamRepository repo, HttpContext http) =>
        {
            if (body.Current is not { Length: > 0 and <= 256 } || body.NewPassword is not { Length: >= 16 and <= 256 })
                return Results.BadRequest(new { error = "Enter your current password and a new password of 16 to 256 characters." });
            try { await repo.ResetAccountPasswordAsync(Me(user), body.NewPassword, body.Current); }
            catch (ArgumentException ex) { return Results.BadRequest(new { error = ex.Message }); }
            await http.SignOutAsync(Scheme);
            return Results.Ok();
        }).AddEndpointFilter(RequireClientHeader).RequireRateLimiting("staff-sign-in");
        me.MapGet("/me", async (ClaimsPrincipal user, ExamRepository repo) =>
            await repo.GetCandidateAsync(Me(user)) is { Active: true } c
                ? Results.Ok(new
                {
                    c.Number, c.Name, identityVerified = await repo.IdentityVerifiedAsync(c.Id, Sid(user)), serverNowMs = repo.NowMs,
                    microphoneCheck = new { minRms = ExamRepository.MicrophoneMinRms, minActiveMs = ExamRepository.MicrophoneMinActiveMs, windowMs = ExamRepository.MicrophoneWindowMs }
                })
                : Results.Unauthorized());

        // Shown before logging out: these tests are submitted if the student logs out now.
        me.MapGet("/open-tests", async (ClaimsPrincipal user, ExamRepository repo) =>
            Results.Ok(new { tests = await repo.GetOpenTestsForSessionAsync(Me(user), Sid(user)) }));

        me.MapPost("/identity", async (IdentityBody body, ClaimsPrincipal user, ExamRepository repo) =>
        {
            var value = body.CardImage ?? "";
            if (!value.StartsWith("data:image/jpeg;base64,", StringComparison.Ordinal) || value.Length > 2_700_000)
                return Results.BadRequest(new { error = "Take a live photo of your face before continuing." });
            byte[] image;
            try { image = Convert.FromBase64String(value[23..]); }
            catch (FormatException) { return Results.BadRequest(new { error = "The captured photo is not valid." }); }
            var result = await repo.CompleteIdentityCheckAsync(Me(user), Sid(user), image, body.VoicePeak, body.VoiceDurationMs);
            return result.Ok ? Results.Ok(result) : Results.BadRequest(result);
        }).AddEndpointFilter(RequireClientHeader);

        var verified = me.MapGroup("").AddEndpointFilter(new IdentityFilter());
        var attempts = verified.MapGroup("/attempts/{id:guid}").AddEndpointFilter(new SessionFilter());

        verified.MapGet("/tests", async (ClaimsPrincipal user, ExamRepository repo) =>
            Results.Ok(new { serverNowMs = repo.NowMs, tests = await repo.GetTestsAsync(Me(user)) }));

        verified.MapPost("/tests/{examId:guid}/start", async (Guid examId, StartBody body, ClaimsPrincipal user, ExamRepository repo, HttpContext http) =>
        {
            var (attemptId, error) = await repo.StartAsync(Me(user), examId, body.AccessCode, Sid(user), requirePermission: true,
                deviceToken: http.Request.Headers["X-ExamShield-Device"].FirstOrDefault(), requestAgain: body.RequestAgain);
            if (error == ExamRepository.PendingStart) return Results.Accepted(value: new { pending = true, message = "Waiting for the invigilator to approve your start." });
            if (error?.StartsWith(ExamRepository.PendingPrefix, StringComparison.Ordinal) == true)
                return Results.Accepted(value: new { pending = true, message = error[ExamRepository.PendingPrefix.Length..] });
            if (error?.StartsWith(ExamRepository.RejectedStartPrefix, StringComparison.Ordinal) == true)
                return Results.Conflict(new { error = error[ExamRepository.RejectedStartPrefix.Length..], rejected = true });
            if (error is not null && error.StartsWith("LOCKED: ")) return Results.Json(new { error = error[8..], locked = true }, statusCode: 423);
            return attemptId is null ? Results.BadRequest(new { error }) : Results.Ok(new { attemptId });
        }).AddEndpointFilter(RequireClientHeader);

        // The Student app keeps an encrypted copy of the student's tests so they can be taken without a connection.
        verified.MapGet("/offline-package", async (ClaimsPrincipal user, ExamRepository repo, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            var device = http.Request.Headers["X-ExamShield-Device"].FirstOrDefault();
            return await repo.GetOfflinePackageAsync(Me(user), device) is { } package ? Results.Ok(package)
                : Results.Json(new { error = "Offline tests are only available in the ExamShield Student app." }, statusCode: 403);
        });

        verified.MapPost("/tests/{examId:guid}/reopen", async (Guid examId, ClaimsPrincipal user, ExamRepository repo) =>
            await repo.RequestReopenAsync(Me(user), examId) ? Results.Ok() : Results.Conflict(new { error = "This test is no longer eligible to reopen." }))
            .AddEndpointFilter(RequireClientHeader);

        attempts.MapGet("", async (Guid id, ClaimsPrincipal user, ExamRepository repo) =>
            await repo.GetAttemptAsync(Me(user), id) is { Status: "inprogress" } view && view.ServerNowMs < view.DeadlineMs
                ? Results.Ok(view) : Results.NotFound());

        verified.MapGet("/attempts/{id:guid}/receipt", async (Guid id, ClaimsPrincipal user, ExamRepository repo) =>
            await repo.GetReceiptAsync(Me(user), id) is { } receipt ? Results.Ok(receipt) : Results.NotFound());

        verified.MapPost("/attempts/{id:guid}/recovery", async (Guid id, SaveBody body, ClaimsPrincipal user, ExamRepository repo) =>
            body.Responses is not null && await repo.SaveRecoveryAsync(Me(user), id, Sid(user), body.Responses)
                ? Results.Ok() : Results.Conflict()).AddEndpointFilter(RequireClientHeader);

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

        verified.MapGet("/attempts/{id:guid}/result", async (Guid id, ClaimsPrincipal user, ExamRepository repo, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            return await repo.GetCandidateResultAsync(Me(user), id) is { } r ? Results.Ok(r) : Results.NotFound();
        });

        attempts.MapGet("/snapshots/{questionId:guid}", async (Guid id, Guid questionId, ClaimsPrincipal user, ExamRepository repo) =>
            Results.Ok((await repo.GetSnapshotsAsync(Me(user), id, questionId)).Select(s => new { s.Id, s.AtMs, s.Text })));

        attempts.MapPost("/snapshots", async (Guid id, SnapshotBody body, ClaimsPrincipal user, ExamRepository repo) =>
            await repo.AddSnapshotAsync(Me(user), id, body.QuestionId, body.Text ?? "") ? Results.Ok() : Results.Conflict())
            .AddEndpointFilter(RequireClientHeader);
    }
}
