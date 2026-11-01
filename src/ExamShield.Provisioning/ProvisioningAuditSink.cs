using System.Text.Json;
using System.Text.RegularExpressions;
using ExamShield.Contracts;

namespace ExamShield.Provisioning;

public sealed record ProvisioningAuditEvent(Guid EventId, DateTimeOffset OccurredAtUtc, string Operation,
    string DeviceId, string AccountSid, OperationOutcome Outcome, string RedactedDetail);

public interface IProvisioningAuditSink
{
    Task AppendAsync(ProvisioningAuditEvent item, CancellationToken cancellationToken = default);
    Task<IReadOnlyList<ProvisioningAuditEvent>> ReadAsync(CancellationToken cancellationToken = default);
}

public sealed partial class ProvisioningAuditSink(string dataRoot) : IProvisioningAuditSink
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string PathName => Path.Combine(dataRoot, "provisioning", "audit-v1.jsonl");

    public async Task AppendAsync(ProvisioningAuditEvent item, CancellationToken cancellationToken = default)
    {
        var safe = item with { RedactedDetail = Redact(item.RedactedDetail) };
        var line = JsonSerializer.Serialize(safe, AgentPipeProtocol.JsonOptions) + Environment.NewLine;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(PathName)!);
            await File.AppendAllTextAsync(PathName, line, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<ProvisioningAuditEvent>> ReadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(PathName)) return [];
            return (await File.ReadAllLinesAsync(PathName, cancellationToken))
                .Select(line => JsonSerializer.Deserialize<ProvisioningAuditEvent>(line, AgentPipeProtocol.JsonOptions))
                .Where(item => item is not null).Cast<ProvisioningAuditEvent>().ToArray();
        }
        finally { _gate.Release(); }
    }

    private static string Redact(string value) => SecretPattern().Replace(value.Length > 1200 ? value[..1200] : value, "$1=[REDACTED]");
    [GeneratedRegex("(?i)(password|secret|token|pin)\\s*[=:]\\s*[^;\\s,]+", RegexOptions.CultureInvariant)]
    private static partial Regex SecretPattern();
}
