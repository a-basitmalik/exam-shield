using Microsoft.AspNetCore.DataProtection;
using ExamShield.Contracts;
using ExamShield.DemoData;
using ExamShield.Web.Backend;
using ExamShield.Web.Components;
using Microsoft.EntityFrameworkCore;
using ExamShield.WindowsPolicies;
using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.RateLimiting;
using System.Threading.RateLimiting;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddCascadingAuthenticationState();
builder.Services.AddRateLimiter(o =>
{
    o.RejectionStatusCode = 429;
    // A whole exam hall can share one network address, so students get a generous allowance.
    // Guessing is stopped per account by LoginThrottle, not by this address-wide limit.
    o.AddPolicy("sign-in", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 1_200, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("staff-sign-in", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 60, Window = TimeSpan.FromMinutes(1) }));
    o.AddPolicy("workstation", context => RateLimitPartition.GetFixedWindowLimiter(
        context.Connection.RemoteIpAddress?.ToString() ?? "local",
        _ => new FixedWindowRateLimiterOptions { PermitLimit = 1_600, Window = TimeSpan.FromMinutes(1) }));
});
builder.Services.AddScoped<IClock, SystemClock>();   // real time: exams, attempts and the header clock all run on it

// ---- Examination backend: SQLite store, candidate API, auto-submit at the deadline ----
var dataDir = builder.Configuration["ExamShield:DataDir"] ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data");
Directory.CreateDirectory(dataDir);
var dbPath = builder.Configuration["ExamShield:Database"] ?? Path.Combine(dataDir, "examshield.db");
builder.Services.AddDbContextFactory<ExamDbContext>(o => o.UseSqlite($"Data Source={dbPath}"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ExamRepository>();
builder.Services.AddSingleton<LoginThrottle>();
builder.Services.AddSingleton<SyncTokens>();
builder.Services.AddSingleton<LiveBroker>();
builder.Services.AddSingleton<SubmissionPdf>();
builder.Services.AddHostedService<SubmissionPdfWorker>();
builder.Services.AddHostedService<AutoSubmitService>();
builder.Services.AddExamShieldAuthentication();
// Keep sign-in cookies valid across restarts, and trust the reverse proxy's scheme/IP.
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys"))).SetApplicationName("ExamShield");
builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o =>
    o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto);
builder.Services.AddScoped<DemoStore>();
builder.Services.AddScoped<SubjectScope>();
builder.Services.AddScoped<IAuthenticationService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IUserService>(provider => provider.GetRequiredService<ExamRepository>());
builder.Services.AddScoped<IDeviceService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IHallService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IExamService>(provider => provider.GetRequiredService<ExamRepository>());
builder.Services.AddScoped<IQuestionBankService>(provider => provider.GetRequiredService<ExamRepository>());
builder.Services.AddScoped<IAttemptService>(provider => provider.GetRequiredService<ExamRepository>());
builder.Services.AddScoped<IIncidentService>(provider => provider.GetRequiredService<ExamRepository>());
builder.Services.AddScoped<INotificationService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IReportingService>(provider => provider.GetRequiredService<ExamRepository>());
builder.Services.AddScoped<IDemoScenarioService>(provider => provider.GetRequiredService<DemoStore>());
if (string.Equals(Environment.GetEnvironmentVariable("EXAMSHIELD_PILOT_PROVIDER"), "native", StringComparison.OrdinalIgnoreCase))
{
    builder.Services.AddSingleton(WindowsPolicyOptions.CreateDefault());
    builder.Services.AddSingleton<ILocalAgentClient, NamedPipeLocalAgentClient>();
    builder.Services.AddScoped<IPhase2PilotProvider>(provider =>
    {
        IClock nativeClock = new SystemClock();
        var policy = provider.GetRequiredService<WindowsPolicyOptions>();
        IWindowsCapabilityProbe probe = new NativeWindowsCapabilityProbe(nativeClock, policy);
        IExamLockdownVerifier verifier = new NativeWindowsLockdownVerifier(nativeClock, policy, probe);
        return new LocalAgentPilotProvider(nativeClock, policy, provider.GetRequiredService<ILocalAgentClient>(), probe, verifier);
    });
}
else builder.Services.AddScoped<IPhase2PilotProvider, MockPhase2PilotProvider>();

var app = builder.Build();
app.UseForwardedHeaders();

var demoMode = app.Environment.IsDevelopment();
await Seeder.SeedAsync(app.Services.GetRequiredService<IDbContextFactory<ExamDbContext>>(), app.Services.GetRequiredService<TimeProvider>(), demoMode);
if (demoMode && DemoMode.Enabled) await DemoMode.ApplyAsync(app.Services.GetRequiredService<IDbContextFactory<ExamDbContext>>(), app.Services.GetRequiredService<TimeProvider>());
await Seeder.SeedPilotAsync(app.Services.GetRequiredService<IDbContextFactory<ExamDbContext>>(), app.Services.GetRequiredService<TimeProvider>(),
    builder.Configuration["EXAMSHIELD_PILOT_CANDIDATE_PASSWORD"]);
await app.Services.GetRequiredService<ExamRepository>().InitializeSubjectsAsync();
await app.Services.GetRequiredService<ExamRepository>().SyncEnrolmentAsync();
await app.Services.GetRequiredService<ExamRepository>().InitializeSyncAccountAsync();
if (args.Contains("--initialize-only", StringComparer.Ordinal)) return;

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}

// Students sit tests only in the ExamShield Student app: the browser version of the candidate client is closed.
// Both apps add "ExamShieldStudent/<version>" to their user agent; the app's own computer check-in carries its device token.
if (!app.Environment.IsDevelopment())
{
    app.Use(async (http, next) =>
    {
        var path = http.Request.Path;
        var candidate = path.StartsWithSegments("/candidate") || path.StartsWithSegments("/api/candidate") || path.StartsWithSegments("/api/sync");
        var fromApp = (http.Request.Headers.UserAgent.ToString()).Contains("ExamShieldStudent/", StringComparison.Ordinal) ||
                      (path.StartsWithSegments("/api/candidate/workstation") && http.Request.Headers.ContainsKey("X-ExamShield-Device"));
        if (!candidate || fromApp) { await next(); return; }
        if (path.StartsWithSegments("/api")) { http.Response.StatusCode = 403; await http.Response.WriteAsJsonAsync(new { error = "Use the ExamShield Student app to sit your tests." }); return; }
        http.Response.Redirect("/download/?app-only=1");
    });
}

var contentTypes = new Microsoft.AspNetCore.StaticFiles.FileExtensionContentTypeProvider();
contentTypes.Mappings[".bin"] = "application/octet-stream";      // on-device proctoring model weights
app.UseStaticFiles(new StaticFileOptions { ContentTypeProvider = contentTypes });
app.MapStaticAssets();
app.UseAuthentication();
app.UseAuthorization();
app.UseRateLimiter();
app.UseAntiforgery();
app.MapGet("/downloads/{name}", (string name) =>
{
    if (!System.Text.RegularExpressions.Regex.IsMatch(name, @"^ExamShield-Student-[0-9A-Za-z.\-]+\.(zip|exe)$")) return Results.NotFound();
    var path = Path.Combine(dataDir, "downloads", name);
    return File.Exists(path) ? Results.File(path, name.EndsWith(".exe") ? "application/vnd.microsoft.portable-executable" : "application/zip", name, enableRangeProcessing: true) : Results.NotFound();
});
app.MapCandidateApi();
app.MapStaffApi();
app.MapSyncApi();
app.MapProctoringApi();
app.MapLiveViewApi();
app.MapFallbackToFile("/candidate/{*path:nonfile}", "candidate/index.html");
app.MapFallbackToFile("/download/{*path:nonfile}", "download/index.html");
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
