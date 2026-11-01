using ExamShield.Contracts;

namespace ExamShield.Student.Wpf;

public sealed record StudentReadinessStatus(
    bool Connected,
    bool RestrictedSessionVerified,
    SecuritySessionState State,
    string Source,
    string Headline,
    string Detail,
    string AgentDetail);

/// <summary>Non-privileged WPF bridge to the local Device Agent. It cannot provision or modify Windows policy.</summary>
public sealed class StudentAgentBridge
{
    private readonly ILocalAgentClient _client;
    private readonly string _deviceId;
    private readonly Guid _sessionId = Guid.NewGuid();
    private SecuritySessionState _lastState = SecuritySessionState.Unenrolled;

    public StudentAgentBridge(ILocalAgentClient? client = null)
    {
        _client = client ?? new NamedPipeLocalAgentClient();
        _deviceId = Environment.GetEnvironmentVariable("EXAMSHIELD_DEVICE_ID") ?? "unenrolled-local-device";
    }

    public async Task<StudentReadinessStatus> InspectAsync(CancellationToken cancellationToken = default)
    {
        try
        {
            var health = await _client.SendAsync(Command(AgentVerb.GetHealth, _lastState, "Student readiness health check"),
                TimeSpan.FromSeconds(3), cancellationToken);
            if (!health.Accepted)
                return Unverified(health.State, $"Agent rejected the health request: {health.Message}");

            var status = await _client.SendAsync(Command(AgentVerb.GetStatus, health.State, "Student readiness state check"),
                TimeSpan.FromSeconds(3), cancellationToken);
            _lastState = status.State;
            var verified = status.Accepted && status.State is SecuritySessionState.RestrictedSessionVerified
                or SecuritySessionState.WaitingForStart or SecuritySessionState.Running;
            return verified
                ? new(true, true, status.State, "Native Device Agent", "Restricted Session Verified",
                    "Fresh local agent state permits the verified waiting-room path. OS evidence remains visible to staff.", health.Message)
                : Unverified(status.State, $"Agent connected, but current state is {status.State}. Restricted evidence is not complete.", true);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return Unverified(SecuritySessionState.Degraded, "The local Device Agent did not respond before the bounded timeout.");
        }
        catch (Exception error)
        {
            return Unverified(SecuritySessionState.Degraded, $"Local Device Agent unavailable: {Safe(error.Message)}");
        }
    }

    public Task<AgentResponseEnvelope?> ReportStartedAsync(CancellationToken cancellationToken = default) =>
        SendLifecycleAsync(AgentVerb.ReportExamAppStarted, SecuritySessionState.RestrictedSessionVerified,
            "Verified WPF exam application entered the active attempt.", cancellationToken);

    public Task<AgentResponseEnvelope?> ReportStoppedAsync(CancellationToken cancellationToken = default) =>
        SendLifecycleAsync(AgentVerb.ReportExamAppStopped, SecuritySessionState.Running,
            "WPF exam application ended the active attempt.", cancellationToken);

    private async Task<AgentResponseEnvelope?> SendLifecycleAsync(AgentVerb verb, SecuritySessionState required,
        string reason, CancellationToken cancellationToken)
    {
        if (_lastState != required) return null;
        try
        {
            var response = await _client.SendAsync(Command(verb, required, reason), TimeSpan.FromSeconds(4), cancellationToken);
            _lastState = response.State;
            return response;
        }
        catch { return null; }
    }

    private AgentCommandEnvelope Command(AgentVerb verb, SecuritySessionState expected, string reason)
    {
        var id = Guid.NewGuid();
        return new AgentCommandEnvelope(Phase2Protocol.SchemaVersion, id, verb, _deviceId, _sessionId,
            DateTimeOffset.UtcNow, expected, SecurityProfileKind.StrictLabPilot, reason, "ExamShield.Student.Wpf", id.ToString("N"));
    }

    private static StudentReadinessStatus Unverified(SecuritySessionState state, string detail, bool connected = false) =>
        new(connected, false, state, connected ? "Native Device Agent" : "No native evidence",
            "Not secure yet", detail, connected ? "Connected / evidence incomplete" : "Unknown / disconnected");

    private static string Safe(string value) => value.Length <= 220 ? value : value[..220];
}
