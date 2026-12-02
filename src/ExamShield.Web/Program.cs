using Microsoft.AspNetCore.DataProtection;
using ExamShield.Contracts;
using ExamShield.DemoData;
using ExamShield.Web.Backend;
using ExamShield.Web.Components;
using Microsoft.EntityFrameworkCore;
using ExamShield.WindowsPolicies;

var builder = WebApplication.CreateBuilder(args);
builder.Logging.AddFilter("Microsoft.EntityFrameworkCore", LogLevel.Warning);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddScoped<IClock, SystemClock>();   // real time: exams, attempts and the header clock all run on it

// ---- Examination backend: SQLite store, candidate API, auto-submit at the deadline ----
var dataDir = builder.Configuration["ExamShield:DataDir"] ?? Path.Combine(builder.Environment.ContentRootPath, "App_Data");
Directory.CreateDirectory(dataDir);
var dbPath = builder.Configuration["ExamShield:Database"] ?? Path.Combine(dataDir, "examshield.db");
builder.Services.AddDbContextFactory<ExamDbContext>(o => o.UseSqlite($"Data Source={dbPath}"));
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ExamRepository>();
builder.Services.AddHostedService<AutoSubmitService>();
builder.Services.AddCandidateAuth();
// Keep sign-in cookies valid across restarts, and trust the reverse proxy's scheme/IP.
builder.Services.AddDataProtection().PersistKeysToFileSystem(new DirectoryInfo(Path.Combine(dataDir, "keys"))).SetApplicationName("ExamShield");
builder.Services.Configure<Microsoft.AspNetCore.Builder.ForwardedHeadersOptions>(o =>
    o.ForwardedHeaders = Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedFor | Microsoft.AspNetCore.HttpOverrides.ForwardedHeaders.XForwardedProto);
builder.Services.AddScoped<DemoStore>();
builder.Services.AddScoped<IAuthenticationService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IUserService>(provider => provider.GetRequiredService<DemoStore>());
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

await Seeder.SeedAsync(app.Services.GetRequiredService<IDbContextFactory<ExamDbContext>>(), app.Services.GetRequiredService<TimeProvider>());

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStaticFiles();
app.MapStaticAssets();
app.UseAuthentication();
app.UseAuthorization();
app.UseAntiforgery();
app.MapCandidateApi();
app.MapFallbackToFile("/candidate/{*path:nonfile}", "candidate/index.html");
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
