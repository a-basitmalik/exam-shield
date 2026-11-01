using ExamShield.WindowsPolicies;

namespace ExamShield.DeviceAgent;

public sealed record AgentOptions(
    string PipeName,
    string DeviceId,
    string DataRoot,
    IReadOnlySet<string> AllowedClientSids,
    bool RequireWindows,
    int MaximumConcurrentClients = 4)
{
    public static AgentOptions CreateDefault(WindowsPolicyOptions policy)
    {
        var configured = Environment.GetEnvironmentVariable("EXAMSHIELD_AGENT_CLIENT_SIDS") ?? string.Empty;
        var sids = configured.Split(';', StringSplitOptions.TrimEntries | StringSplitOptions.RemoveEmptyEntries)
            .ToHashSet(StringComparer.OrdinalIgnoreCase);
        return new AgentOptions("ExamShield.DeviceAgent.v1", policy.DeviceId, policy.DataRoot, sids, true);
    }
}
