using ExamShield.Contracts;
using ExamShield.DeviceAgent;
using ExamShield.WindowsPolicies;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

var builder = Host.CreateApplicationBuilder(args);
var policyOptions = WindowsPolicyOptions.CreateDefault();
var agentOptions = AgentOptions.CreateDefault(policyOptions);

if (OperatingSystem.IsWindows())
    builder.Services.AddWindowsService(configuration => configuration.ServiceName = policyOptions.AgentServiceName);

builder.Services.AddSingleton<IClock, SystemClock>();
builder.Services.AddSingleton(policyOptions);
builder.Services.AddSingleton(agentOptions);
builder.Services.AddSingleton<IWindowsCapabilityProbe, NativeWindowsCapabilityProbe>();
builder.Services.AddSingleton<IExamLockdownVerifier, NativeWindowsLockdownVerifier>();
builder.Services.AddSingleton<AgentCommandValidator>();
builder.Services.AddSingleton<IAgentStateStore, JsonAgentStateStore>();
builder.Services.AddSingleton<ISecurityEventSink, JsonLineSecurityEventSink>();
builder.Services.AddSingleton<AgentCommandDispatcher>();
builder.Services.AddSingleton<NamedPipeAgentServer>();
builder.Services.AddHostedService<AgentWorker>();

await builder.Build().RunAsync();
