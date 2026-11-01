using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;

namespace ExamShield.DeviceAgent;

public sealed class AgentWorker(NamedPipeAgentServer server, ILogger<AgentWorker> logger) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        logger.LogInformation("ExamShield Device Agent is starting its local-only command endpoint.");
        await server.RunAsync(stoppingToken);
    }
}
