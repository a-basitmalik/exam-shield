using ExamShield.Contracts;
using ExamShield.DemoData;
using ExamShield.Web.Components;
using ExamShield.WindowsPolicies;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddRazorComponents().AddInteractiveServerComponents();
builder.Services.AddScoped<IClock, DemoClock>();
builder.Services.AddScoped<DemoStore>();
builder.Services.AddScoped<IAuthenticationService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IUserService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IDeviceService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IHallService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IExamService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IQuestionBankService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IAttemptService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IIncidentService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<INotificationService>(provider => provider.GetRequiredService<DemoStore>());
builder.Services.AddScoped<IReportingService>(provider => provider.GetRequiredService<DemoStore>());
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

if (!app.Environment.IsDevelopment())
{
    app.UseExceptionHandler("/error", createScopeForErrors: true);
    app.UseHsts();
}

app.UseStaticFiles();
app.MapStaticAssets();
app.UseAntiforgery();
app.MapRazorComponents<App>().AddInteractiveServerRenderMode();
app.Run();
