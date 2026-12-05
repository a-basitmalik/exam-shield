using System.Security.Claims;
using ExamShield.Contracts;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.RateLimiting;

namespace ExamShield.Web.Backend;

public static class StaffApi
{
    public const string Scheme = "Staff";
    public sealed record LoginBody(string? Email, string? Password);
    public sealed record ImpersonateBody(Guid Id);

    private static async Task SignInStaffAsync(HttpContext http, StaffRow staff, string? impersonator)
    {
        var role = (Role)staff.Role;
        var claims = new List<Claim> { new(ClaimTypes.NameIdentifier, staff.Id.ToString()), new(ClaimTypes.Name, staff.Name),
            new(ClaimTypes.Role, role.ToString()), new("examshield_staff_stamp", staff.SecurityStamp) };
        if (role == Role.Examiner && staff.AlsoInvigilator) claims.Add(new Claim(ClaimTypes.Role, nameof(Role.Invigilator)));
        if (impersonator is not null) claims.Add(new Claim("examshield_impersonator", impersonator));
        await http.SignInAsync(Scheme, new ClaimsPrincipal(new ClaimsIdentity(claims, Scheme)));
    }

    public static void MapStaffApi(this WebApplication app)
    {
        app.MapPost("/api/staff/login", async (LoginBody body, ExamRepository repo, HttpContext http, LoginThrottle throttle) =>
        {
            if (http.Request.Headers["X-ExamShield-Client"] != "staff") return Results.BadRequest();
            if (body.Email is not { Length: > 0 and <= 254 } || body.Password is not { Length: > 0 and <= 256 })
                return Results.BadRequest(new { error = "Enter your email and password." });
            if (throttle.MinutesLocked("staff", body.Email) is > 0 and var wait)
                return Results.Json(new { error = $"Too many wrong passwords. Try again in {wait} minute(s)." }, statusCode: 429);
            var staff = await repo.LoginStaffAsync(body.Email, body.Password);
            if (staff is null)
            {
                throttle.Failed("staff", body.Email);
                return Results.Json(new { error = "The email or password is incorrect." }, statusCode: 401);
            }
            throttle.Succeeded("staff", body.Email);
            var role = (Role)staff.Role;
            var home = role switch { Role.SuperAdmin => "/admin", Role.Examiner => "/examiner/subjects", Role.Invigilator => "/invigilator", _ => null };
            if (home is null) return Results.Unauthorized();
            var claims = new[] { new Claim(ClaimTypes.NameIdentifier, staff.Id.ToString()), new Claim(ClaimTypes.Name, staff.Name),
                new Claim(ClaimTypes.Role, role.ToString()), new Claim("examshield_staff_stamp", staff.SecurityStamp) };
            var identity = new ClaimsIdentity(claims, Scheme);
            if (role == Role.Examiner && staff.AlsoInvigilator) identity.AddClaim(new Claim(ClaimTypes.Role, nameof(Role.Invigilator)));
            await http.SignInAsync(Scheme, new ClaimsPrincipal(identity));
            return Results.Ok(new { home });
        }).RequireRateLimiting("staff-sign-in");

        // An administrator can open an examiner's or invigilator's account, and return afterwards.
        app.MapPost("/api/staff/impersonate", async (ImpersonateBody body, ExamRepository repo, HttpContext http, ClaimsPrincipal user) =>
        {
            if (http.Request.Headers["X-ExamShield-Client"] != "staff") return Results.BadRequest();
            if (user.FindFirst("examshield_impersonator") is not null) return Results.Forbid();
            var target = await repo.GetStaffAsync(body.Id);
            if (target is null || (Role)target.Role is not (Role.Examiner or Role.Invigilator)) return Results.NotFound();
            var adminId = user.FindFirst(ClaimTypes.NameIdentifier)!.Value;
            await repo.AuditAsync(user.Identity?.Name ?? "Administrator", "Opened a staff account", target.Email, ((Role)target.Role).ToString());
            await SignInStaffAsync(http, target, adminId);
            return Results.Ok(new { home = (Role)target.Role == Role.Examiner ? "/examiner/subjects" : "/invigilator" });
        }).RequireAuthorization(p => p.AddAuthenticationSchemes(Scheme).RequireRole(nameof(Role.SuperAdmin)));

        app.MapPost("/api/staff/impersonate/stop", async (ExamRepository repo, HttpContext http, ClaimsPrincipal user) =>
        {
            if (http.Request.Headers["X-ExamShield-Client"] != "staff") return Results.BadRequest();
            if (!Guid.TryParse(user.FindFirst("examshield_impersonator")?.Value, out var adminId)) return Results.BadRequest();
            var admin = await repo.GetStaffAsync(adminId);
            if (admin is null || (Role)admin.Role != Role.SuperAdmin) { await http.SignOutAsync(Scheme); return Results.Unauthorized(); }
            await repo.AuditAsync(admin.Name, "Returned to administrator account", user.Identity?.Name ?? "", "");
            await SignInStaffAsync(http, admin, null);
            return Results.Ok(new { home = "/admin/staff" });
        }).RequireAuthorization(p => p.AddAuthenticationSchemes(Scheme).RequireRole(nameof(Role.Examiner), nameof(Role.Invigilator)));

        app.MapPost("/api/staff/logout", async (HttpContext http) =>
        {
            if (http.Request.Headers["X-ExamShield-Client"] != "staff") return Results.BadRequest();
            await http.SignOutAsync(Scheme);
            return Results.Ok();
        }).RequireAuthorization();

        app.MapGet("/api/staff/check-in/{exam:guid}/{candidate:guid}/photo", async (Guid exam, Guid candidate, ExamRepository repo, HttpContext http) =>
        {
            http.Response.Headers.CacheControl = "private, no-store";
            http.Response.Headers.XContentTypeOptions = "nosniff";
            var photo = await repo.GetPendingCheckInPhotoAsync(exam, candidate);
            return photo is null ? Results.NotFound() : Results.File(photo, "image/jpeg");
        }).RequireAuthorization(p => p.AddAuthenticationSchemes(Scheme).RequireRole(nameof(Role.SuperAdmin), nameof(Role.Invigilator)));

        var archives = app.MapGroup("/api/staff/submissions").RequireAuthorization(p =>
            p.AddAuthenticationSchemes(Scheme).RequireRole(nameof(Role.SuperAdmin), nameof(Role.Examiner), nameof(Role.Invigilator)));
        archives.MapGet("/{id:guid}/pdf", async (Guid id, ExamRepository repo, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            var archive = await repo.ReadArchiveAsync(id);
            if (archive is null) return Results.NotFound();
            if (archive.Pdf is null) return Results.StatusCode(409);
            var record = System.Text.Json.JsonSerializer.Deserialize<ExamRepository.ArchivedSubmission>(archive.SnapshotJson, ExamRepository.Json)!;
            var file = string.Concat(record.Candidate.Select(c => char.IsLetterOrDigit(c) || c == ' ' ? c : '_'));
            var roll = string.Concat(record.RollNumber.Where(char.IsLetterOrDigit));
            return Results.File(archive.Pdf, "application/pdf", $"{file} - {roll} - {record.Receipt}.pdf");
        });
        archives.MapGet("/recoveries/{id:guid}", async (Guid id, ExamRepository repo, HttpContext context) =>
        {
            context.Response.Headers.CacheControl = "private, no-store";
            var recovery = await repo.ReadRecoveryAsync(id);
            return recovery is null ? Results.NotFound() :
                Results.File(System.Text.Encoding.UTF8.GetBytes(recovery.ResponsesJson), "application/json", $"recovered-{recovery.AttemptId:N}-{id:N}.json");
        });
    }
}
