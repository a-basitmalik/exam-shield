using System.IO.Pipes;
using System.Security.AccessControl;
using System.Security.Principal;
using System.Text.Json;
using ExamShield.Contracts;
using Microsoft.Extensions.Logging;

namespace ExamShield.DeviceAgent;

public sealed class NamedPipeAgentServer(
    AgentOptions options,
    AgentCommandDispatcher dispatcher,
    IClock clock,
    ILogger<NamedPipeAgentServer> logger)
{
    public async Task RunAsync(CancellationToken cancellationToken)
    {
        if (options.RequireWindows && !OperatingSystem.IsWindows())
            throw new PlatformNotSupportedException("ExamShield.DeviceAgent service mode is Windows-only.");

        while (!cancellationToken.IsCancellationRequested)
        {
            await using var server = CreateServer();
            await server.WaitForConnectionAsync(cancellationToken);
            try
            {
                await HandleClientAsync(server, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            catch (Exception error)
            {
                logger.LogWarning("A local Device Agent request failed safely: {Message}", Safe(error.Message));
            }
        }
    }

    private NamedPipeServerStream CreateServer()
    {
        if (!OperatingSystem.IsWindows())
            return new NamedPipeServerStream(options.PipeName, PipeDirection.InOut, options.MaximumConcurrentClients,
                PipeTransmissionMode.Byte, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);

        var security = new PipeSecurity();
        security.SetAccessRuleProtection(true, false);
        AddAllow(security, new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null));
        AddAllow(security, new SecurityIdentifier(WellKnownSidType.BuiltinAdministratorsSid, null));
        foreach (var configuredSid in options.AllowedClientSids)
        {
            if (new SecurityIdentifier(configuredSid) is { } sid) AddAllow(security, sid);
        }

        return NamedPipeServerStreamAcl.Create(options.PipeName, PipeDirection.InOut, options.MaximumConcurrentClients,
            PipeTransmissionMode.Byte, PipeOptions.Asynchronous, 16 * 1024, 16 * 1024, security);
    }

    private async Task HandleClientAsync(NamedPipeServerStream server, CancellationToken cancellationToken)
    {
        var caller = GetCaller(server);
        if (!IsAuthorized(caller))
        {
            logger.LogWarning("Rejected a local pipe caller that was not in the configured SID allowlist.");
            await AgentPipeProtocol.WriteAsync(server, ProtocolFailure("Caller authorization failed.", OperationOutcome.Unauthorized),
                Phase2Protocol.MaximumMessageBytes, cancellationToken);
            return;
        }

        AgentCommandEnvelope command;
        try
        {
            command = await AgentPipeProtocol.ReadAsync<AgentCommandEnvelope>(server, Phase2Protocol.MaximumMessageBytes, cancellationToken);
        }
        catch (Exception error) when (error is JsonException or InvalidDataException or EndOfStreamException)
        {
            await AgentPipeProtocol.WriteAsync(server, ProtocolFailure($"Invalid command frame: {Safe(error.Message)}", OperationOutcome.Rejected),
                Phase2Protocol.MaximumMessageBytes, cancellationToken);
            return;
        }

        var response = await dispatcher.DispatchAsync(command, cancellationToken);
        await AgentPipeProtocol.WriteAsync(server, response, Phase2Protocol.MaximumMessageBytes, cancellationToken);
    }

    private bool IsAuthorized(CallerIdentity caller)
    {
        if (!OperatingSystem.IsWindows()) return !options.RequireWindows;
        if (string.IsNullOrWhiteSpace(caller.Sid)) return false;
        var system = new SecurityIdentifier(WellKnownSidType.LocalSystemSid, null).Value;
        return caller.Sid.Equals(system, StringComparison.OrdinalIgnoreCase)
            || caller.IsAdministrator
            || options.AllowedClientSids.Contains(caller.Sid);
    }

    private static CallerIdentity GetCaller(NamedPipeServerStream server)
    {
        if (!OperatingSystem.IsWindows()) return new CallerIdentity("test-current-user", false);
        string? sid = null;
        var administrator = false;
        server.RunAsClient(() =>
        {
            using var identity = WindowsIdentity.GetCurrent(true);
            sid = identity?.User?.Value;
            administrator = identity is not null && new WindowsPrincipal(identity).IsInRole(WindowsBuiltInRole.Administrator);
        });
        return new CallerIdentity(sid, administrator);
    }

    private AgentResponseEnvelope ProtocolFailure(string message, OperationOutcome outcome) =>
        new(Phase2Protocol.SchemaVersion, Guid.Empty, false, outcome, SecuritySessionState.Unenrolled, message, clock.Now);

    private static void AddAllow(PipeSecurity security, SecurityIdentifier sid) =>
        security.AddAccessRule(new PipeAccessRule(sid, PipeAccessRights.ReadWrite, AccessControlType.Allow));

    private static string Safe(string value) => value.Length <= 300 ? value : value[..300];
    private sealed record CallerIdentity(string? Sid, bool IsAdministrator);
}
