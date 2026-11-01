using System.Text.Json;
using ExamShield.Contracts;

namespace ExamShield.DeviceAgent;

public sealed record PersistedAgentState(
    int SchemaVersion,
    SecuritySessionState State,
    IReadOnlyDictionary<Guid, AgentResponseEnvelope> ProcessedCommands,
    DateTimeOffset UpdatedAtUtc);

public interface IAgentStateStore
{
    Task<PersistedAgentState> LoadAsync(CancellationToken cancellationToken = default);
    Task SaveAsync(PersistedAgentState state, CancellationToken cancellationToken = default);
}

public sealed class JsonAgentStateStore(AgentOptions options, IClock clock) : IAgentStateStore
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private string StatePath => Path.Combine(options.DataRoot, "agent", "state-v1.json");

    public async Task<PersistedAgentState> LoadAsync(CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            if (!File.Exists(StatePath))
                return Empty();
            await using var stream = new FileStream(StatePath, FileMode.Open, FileAccess.Read, FileShare.Read, 16 * 1024, FileOptions.Asynchronous);
            var state = await JsonSerializer.DeserializeAsync<PersistedAgentState>(stream, AgentPipeProtocol.JsonOptions, cancellationToken);
            if (state is null || state.SchemaVersion != Phase2Protocol.SchemaVersion)
                throw new InvalidDataException("The persisted agent state has an unsupported schema.");
            return state;
        }
        finally { _gate.Release(); }
    }

    public async Task SaveAsync(PersistedAgentState state, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            var directory = Path.GetDirectoryName(StatePath)!;
            Directory.CreateDirectory(directory);
            var temporary = StatePath + ".new";
            await using (var stream = new FileStream(temporary, FileMode.Create, FileAccess.Write, FileShare.None, 16 * 1024,
                FileOptions.Asynchronous | FileOptions.WriteThrough))
            {
                await JsonSerializer.SerializeAsync(stream, state, AgentPipeProtocol.JsonOptions, cancellationToken);
                await stream.FlushAsync(cancellationToken);
            }
            File.Move(temporary, StatePath, true);
        }
        finally { _gate.Release(); }
    }

    private PersistedAgentState Empty() => new(Phase2Protocol.SchemaVersion, SecuritySessionState.Unenrolled,
        new Dictionary<Guid, AgentResponseEnvelope>(), clock.Now);
}
