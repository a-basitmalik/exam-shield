using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace ExamShield.Contracts;

/// <summary>Shared, bounded serialization for the local-only Device Agent pipe.</summary>
public static class AgentPipeProtocol
{
    public static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web)
    {
        PropertyNameCaseInsensitive = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        NumberHandling = JsonNumberHandling.Strict,
        Converters = { new JsonStringEnumConverter(allowIntegerValues: false) }
    };

    public static async Task<T> ReadAsync<T>(Stream stream, int maximumBytes, CancellationToken cancellationToken)
    {
        var header = new byte[sizeof(int)];
        await ReadExactlyAsync(stream, header, cancellationToken);
        var length = BinaryPrimitives.ReadInt32LittleEndian(header);
        if (length <= 0 || length > maximumBytes)
            throw new InvalidDataException($"Message length {length} is outside the permitted range.");
        var body = new byte[length];
        await ReadExactlyAsync(stream, body, cancellationToken);
        return JsonSerializer.Deserialize<T>(body, JsonOptions) ?? throw new InvalidDataException("The message body was empty.");
    }

    public static async Task WriteAsync<T>(Stream stream, T value, int maximumBytes, CancellationToken cancellationToken)
    {
        var body = JsonSerializer.SerializeToUtf8Bytes(value, JsonOptions);
        if (body.Length <= 0 || body.Length > maximumBytes)
            throw new InvalidDataException($"Serialized message length {body.Length} is outside the permitted range.");
        var header = new byte[sizeof(int)];
        BinaryPrimitives.WriteInt32LittleEndian(header, body.Length);
        await stream.WriteAsync(header, cancellationToken);
        await stream.WriteAsync(body, cancellationToken);
        await stream.FlushAsync(cancellationToken);
    }

    private static async Task ReadExactlyAsync(Stream stream, Memory<byte> buffer, CancellationToken cancellationToken)
    {
        var read = 0;
        while (read < buffer.Length)
        {
            var count = await stream.ReadAsync(buffer[read..], cancellationToken);
            if (count == 0) throw new EndOfStreamException("The pipe closed before the frame was complete.");
            read += count;
        }
    }
}

/// <summary>Non-privileged client used by the WPF application and local pilot coordinator.</summary>
public sealed class NamedPipeLocalAgentClient(string pipeName = "ExamShield.DeviceAgent.v1") : ILocalAgentClient
{
    public async Task<AgentResponseEnvelope> SendAsync(AgentCommandEnvelope command, TimeSpan timeout,
        CancellationToken cancellationToken = default)
    {
        if (timeout <= TimeSpan.Zero || timeout > TimeSpan.FromMinutes(2))
            throw new ArgumentOutOfRangeException(nameof(timeout), "Timeout must be between zero and two minutes.");
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        linked.CancelAfter(timeout);
        await using var client = new NamedPipeClientStream(".", pipeName, PipeDirection.InOut, PipeOptions.Asynchronous,
            TokenImpersonationLevel.Identification);
        await client.ConnectAsync(linked.Token);
        await AgentPipeProtocol.WriteAsync(client, command, Phase2Protocol.MaximumMessageBytes, linked.Token);
        var response = await AgentPipeProtocol.ReadAsync<AgentResponseEnvelope>(client, Phase2Protocol.MaximumMessageBytes, linked.Token);
        if (response.SchemaVersion != Phase2Protocol.SchemaVersion)
            throw new InvalidDataException("Device Agent returned an unsupported schema version.");
        if (response.CommandId != Guid.Empty && response.CommandId != command.CommandId)
            throw new InvalidDataException("Device Agent response did not match the command ID.");
        return response;
    }
}
