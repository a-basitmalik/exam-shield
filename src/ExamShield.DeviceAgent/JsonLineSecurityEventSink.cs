using System.Text.Json;
using System.Text.RegularExpressions;
using ExamShield.Contracts;

namespace ExamShield.DeviceAgent;

public sealed partial class JsonLineSecurityEventSink(AgentOptions options) : ISecurityEventSink
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string EventPath => Path.Combine(options.DataRoot, "agent", "events-v1.jsonl");

    public async Task AppendAsync(StructuredDeviceEvent deviceEvent, CancellationToken cancellationToken = default)
    {
        var redacted = deviceEvent with { RedactedDetails = Redact(deviceEvent.RedactedDetails) };
        var line = JsonSerializer.Serialize(redacted, AgentPipeProtocol.JsonOptions) + Environment.NewLine;
        await _gate.WaitAsync(cancellationToken);
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(EventPath)!);
            await File.AppendAllTextAsync(EventPath, line, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    public async Task<IReadOnlyList<StructuredDeviceEvent>> ReadRecentAsync(int maximumCount, CancellationToken cancellationToken = default)
    {
        maximumCount = Math.Clamp(maximumCount, 1, 500);
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(EventPath)) return [];
            var lines = await File.ReadAllLinesAsync(EventPath, cancellationToken);
            return lines.TakeLast(maximumCount)
                .Select(line => JsonSerializer.Deserialize<StructuredDeviceEvent>(line, AgentPipeProtocol.JsonOptions))
                .Where(item => item is not null)
                .Cast<StructuredDeviceEvent>()
                .ToArray();
        }
        finally { _gate.Release(); }
    }

    private static string Redact(string value)
    {
        var bounded = value.Length > 1000 ? value[..1000] : value;
        return SecretPattern().Replace(bounded, "$1=[REDACTED]");
    }

    [GeneratedRegex("(?i)(password|secret|token|authorization)\\s*[=:]\\s*[^;\\s,]+", RegexOptions.CultureInvariant)]
    private static partial Regex SecretPattern();
}
