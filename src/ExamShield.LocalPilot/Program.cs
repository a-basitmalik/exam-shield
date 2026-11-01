using System.Text.Json;
using ExamShield.Contracts;
using ExamShield.LocalPilot;

var coordinator = new LocalPilotCoordinator(new SystemClock());
if (args.Length == 0 || string.Equals(args[0], "all", StringComparison.OrdinalIgnoreCase))
{
    Console.WriteLine(JsonSerializer.Serialize(await coordinator.RunAllAsync(), AgentPipeProtocol.JsonOptions));
    return 0;
}
if (!Enum.TryParse<LocalPilotScenario>(args[0], true, out var scenario))
{
    Console.Error.WriteLine($"Unknown scenario. Use one of: {string.Join(", ", Enum.GetNames<LocalPilotScenario>())}");
    return 1;
}
Console.WriteLine(JsonSerializer.Serialize(await coordinator.RunAsync(scenario), AgentPipeProtocol.JsonOptions));
return 0;
