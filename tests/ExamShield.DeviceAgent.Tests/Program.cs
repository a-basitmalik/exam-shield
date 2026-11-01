using System.Buffers.Binary;
using System.Text;
using System.Text.Json;
using ExamShield.Contracts;
using ExamShield.DeviceAgent;
using Microsoft.Extensions.Logging.Abstractions;

var suite = new DeviceAgentTests();
return await suite.RunAsync();

internal sealed class DeviceAgentTests
{
    private readonly FixedClock _clock = new(new DateTimeOffset(2026, 11, 1, 6, 15, 0, TimeSpan.Zero));
    private int _passed;
    private int _failed;

    public async Task<int> RunAsync()
    {
        await RunAsync("command allowlist has no general execution verbs", Allowlist);
        await RunAsync("validator rejects stale and wrong-device commands", Validation);
        await RunAsync("framing rejects oversized messages", OversizedFrame);
        await RunAsync("JSON rejects unknown command verbs and fields", StrictJson);
        await RunAsync("preflight advances only with supported evidence", Preflight);
        await RunAsync("remediable preflight does not misclassify device as unsupported", RemediablePreflight);
        await RunAsync("prepare requires matching verified evidence", PrepareEvidence);
        await RunAsync("duplicate result survives dispatcher recreation", PersistentIdempotency);
        await RunAsync("structured event sink redacts common secrets", EventRedaction);
        await RunAsync("bounded local pipe completes a client-service round trip", PipeRoundTrip);

        Console.WriteLine();
        Console.WriteLine($"Device Agent boundary tests: {_passed} passed, {_failed} failed.");
        return _failed == 0 ? 0 : 1;
    }

    private async Task RunAsync(string name, Func<Task> test)
    {
        try { await test(); _passed++; Console.WriteLine($"PASS  {name}"); }
        catch (Exception error) { _failed++; Console.WriteLine($"FAIL  {name}\n      {error}"); }
    }

    private Task Allowlist()
    {
        var verbs = Enum.GetNames<AgentVerb>();
        Equal(10, verbs.Length, "verb count");
        True(!verbs.Any(name => name.Contains("Shell", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Registry", StringComparison.OrdinalIgnoreCase)
            || name.Contains("Process", StringComparison.OrdinalIgnoreCase)), "dangerous generic verb absent");
        return Task.CompletedTask;
    }

    private Task Validation()
    {
        var options = Options();
        var validator = new AgentCommandValidator(_clock, options);
        var wrong = Command(AgentVerb.GetHealth) with { DeviceId = "another-device" };
        True(validator.Validate(wrong)!.Contains("target", StringComparison.OrdinalIgnoreCase), "wrong target rejected");
        var stale = Command(AgentVerb.GetHealth) with { RequestedAtUtc = _clock.Now.AddMinutes(-6) };
        True(validator.Validate(stale)!.Contains("freshness", StringComparison.OrdinalIgnoreCase), "stale rejected");
        return Task.CompletedTask;
    }

    private async Task OversizedFrame()
    {
        var header = new byte[4];
        BinaryPrimitives.WriteInt32LittleEndian(header, Phase2Protocol.MaximumMessageBytes + 1);
        await using var stream = new MemoryStream(header);
        await ThrowsAsync<InvalidDataException>(() => AgentPipeProtocol.ReadAsync<AgentCommandEnvelope>(stream,
            Phase2Protocol.MaximumMessageBytes, CancellationToken.None));
    }

    private async Task StrictJson()
    {
        var json = JsonSerializer.Serialize(Command(AgentVerb.GetHealth), AgentPipeProtocol.JsonOptions);
        var unknownVerb = json.Replace("GetHealth", "RunPowerShell", StringComparison.Ordinal);
        await using var verbStream = Frame(unknownVerb);
        await ThrowsAsync<JsonException>(() => AgentPipeProtocol.ReadAsync<AgentCommandEnvelope>(verbStream,
            Phase2Protocol.MaximumMessageBytes, CancellationToken.None));

        var unknownField = json[..^1] + ",\"arbitraryRegistryPath\":\"HKLM\\\\Software\"}";
        await using var fieldStream = Frame(unknownField);
        await ThrowsAsync<JsonException>(() => AgentPipeProtocol.ReadAsync<AgentCommandEnvelope>(fieldStream,
            Phase2Protocol.MaximumMessageBytes, CancellationToken.None));
    }

    private async Task Preflight()
    {
        var store = new MemoryStateStore(SecuritySessionState.Unenrolled, _clock.Now);
        var dispatcher = Dispatcher(store, new ReadyProbe(_clock), new VerifiedVerifier(_clock));
        var response = await dispatcher.DispatchAsync(Command(AgentVerb.RunPreflight));
        True(response.Accepted, "preflight accepted");
        Equal(SecuritySessionState.PreflightReady, response.State, "preflight state");
        Equal(SecuritySessionState.PreflightReady, store.State.State, "persisted state");
    }

    private async Task RemediablePreflight()
    {
        var store = new MemoryStateStore(SecuritySessionState.Unenrolled, _clock.Now);
        var dispatcher = Dispatcher(store, new RemediableProbe(_clock), new VerifiedVerifier(_clock));
        var response = await dispatcher.DispatchAsync(Command(AgentVerb.RunPreflight));
        True(!response.Accepted, "remediation required");
        Equal(OperationOutcome.Failed, response.Outcome, "remediable outcome");
        Equal(SecuritySessionState.Inspected, response.State, "remediable state");
    }

    private async Task PrepareEvidence()
    {
        var sessionId = Guid.Parse("20000000-0000-0000-0000-000000000001");
        var store = new MemoryStateStore(SecuritySessionState.PreflightReady, _clock.Now);
        var verified = Dispatcher(store, new ReadyProbe(_clock), new VerifiedVerifier(_clock, sessionId));
        var accepted = await verified.DispatchAsync(Command(AgentVerb.RequestPrepare, SecuritySessionState.PreflightReady, sessionId));
        True(accepted.Accepted, "matching evidence accepted");
        Equal(SecuritySessionState.RestrictedSessionVerified, accepted.State, "verified state");

        store = new MemoryStateStore(SecuritySessionState.PreflightReady, _clock.Now);
        var mismatch = Dispatcher(store, new ReadyProbe(_clock), new VerifiedVerifier(_clock, Guid.NewGuid()));
        var rejected = await mismatch.DispatchAsync(Command(AgentVerb.RequestPrepare, SecuritySessionState.PreflightReady, sessionId));
        True(!rejected.Accepted, "mismatched session rejected");
        Equal(SecuritySessionState.NeedsRemediation, rejected.State, "failed closed state");
    }

    private async Task PersistentIdempotency()
    {
        var store = new MemoryStateStore(SecuritySessionState.Unenrolled, _clock.Now);
        var command = Command(AgentVerb.GetHealth);
        var first = await Dispatcher(store, new ReadyProbe(_clock), new VerifiedVerifier(_clock)).DispatchAsync(command);
        var second = await Dispatcher(store, new ReadyProbe(_clock), new VerifiedVerifier(_clock)).DispatchAsync(command);
        True(first.Accepted, "first accepted");
        Equal(OperationOutcome.Duplicate, second.Outcome, "duplicate outcome");
        Equal(first.RespondedAtUtc, second.RespondedAtUtc, "original response retained");
    }

    private async Task EventRedaction()
    {
        var root = Path.Combine(Path.GetTempPath(), $"examshield-agent-test-{Guid.NewGuid():N}");
        var options = Options(root);
        var sink = new JsonLineSecurityEventSink(options);
        await sink.AppendAsync(new StructuredDeviceEvent(Guid.NewGuid(), options.DeviceId, null, _clock.Now,
            SecurityEventSource.DeviceAgent, "Test", IncidentSeverity.Information, SecuritySessionState.Unenrolled,
            SecuritySessionState.Unenrolled, null, OperationOutcome.Succeeded, null, "password=hunter2 token=abc"));
        var item = (await sink.ReadRecentAsync(1)).Single();
        True(!item.RedactedDetails.Contains("hunter2", StringComparison.Ordinal), "password removed");
        True(!item.RedactedDetails.Contains("abc", StringComparison.Ordinal), "token removed");
        Directory.Delete(root, true);
    }

    private async Task PipeRoundTrip()
    {
        var pipeName = $"ES-{Guid.NewGuid():N}"[..15];
        var options = Options() with { PipeName = pipeName, MaximumConcurrentClients = 1 };
        var dispatcher = new AgentCommandDispatcher(_clock, options, new AgentCommandValidator(_clock, options),
            new MemoryStateStore(SecuritySessionState.Unenrolled, _clock.Now), new MemoryEventSink(),
            new ReadyProbe(_clock), new VerifiedVerifier(_clock));
        var server = new NamedPipeAgentServer(options, dispatcher, _clock, NullLogger<NamedPipeAgentServer>.Instance);
        using var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var serverTask = server.RunAsync(cancellation.Token);

        var command = Command(AgentVerb.GetHealth);
        AgentResponseEnvelope response;
        try
        {
            response = await new NamedPipeLocalAgentClient(pipeName).SendAsync(command, TimeSpan.FromSeconds(2));
        }
        catch (Exception error) when (serverTask.IsFaulted)
        {
            throw new InvalidOperationException("The test pipe server faulted before the client connected.", serverTask.Exception ?? error);
        }
        True(response.Accepted, "pipe response accepted");
        Equal(command.CommandId, response.CommandId, "pipe command correlation");

        cancellation.Cancel();
        try { await serverTask; }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested) { }
    }

    private AgentCommandDispatcher Dispatcher(MemoryStateStore store, IWindowsCapabilityProbe probe, IExamLockdownVerifier verifier)
    {
        var options = Options();
        return new AgentCommandDispatcher(_clock, options, new AgentCommandValidator(_clock, options), store,
            new MemoryEventSink(), probe, verifier);
    }

    private AgentCommandEnvelope Command(AgentVerb verb, SecuritySessionState expected = SecuritySessionState.Unenrolled, Guid? sessionId = null)
    {
        var id = Guid.NewGuid();
        return new AgentCommandEnvelope(Phase2Protocol.SchemaVersion, id, verb, "pilot-01", sessionId, _clock.Now,
            expected, SecurityProfileKind.StrictLabPilot, "boundary test", "test-operator", id.ToString("N"));
    }

    private static AgentOptions Options(string? root = null) => new("ExamShield.Test.Pipe", "pilot-01",
        root ?? Path.Combine(Path.GetTempPath(), "examshield-agent-tests"), new HashSet<string>(), false);

    private static MemoryStream Frame(string json)
    {
        var body = Encoding.UTF8.GetBytes(json);
        var bytes = new byte[4 + body.Length];
        BinaryPrimitives.WriteInt32LittleEndian(bytes, body.Length);
        body.CopyTo(bytes.AsSpan(4));
        return new MemoryStream(bytes);
    }

    private static async Task ThrowsAsync<T>(Func<Task> action) where T : Exception
    {
        try { await action(); }
        catch (T) { return; }
        throw new InvalidOperationException($"Expected {typeof(T).Name}.");
    }

    private static void Equal<T>(T expected, T actual, string label)
    {
        if (!EqualityComparer<T>.Default.Equals(expected, actual))
            throw new InvalidOperationException($"{label}: expected {expected}, received {actual}.");
    }

    private static void True(bool condition, string label)
    {
        if (!condition) throw new InvalidOperationException(label);
    }

    private sealed class FixedClock(DateTimeOffset now) : IClock { public DateTimeOffset Now { get; } = now; }

    private sealed class MemoryStateStore(SecuritySessionState initial, DateTimeOffset now) : IAgentStateStore
    {
        public PersistedAgentState State { get; private set; } = new(Phase2Protocol.SchemaVersion, initial,
            new Dictionary<Guid, AgentResponseEnvelope>(), now);
        public Task<PersistedAgentState> LoadAsync(CancellationToken cancellationToken = default) => Task.FromResult(State);
        public Task SaveAsync(PersistedAgentState state, CancellationToken cancellationToken = default) { State = state; return Task.CompletedTask; }
    }

    private sealed class MemoryEventSink : ISecurityEventSink
    {
        private readonly List<StructuredDeviceEvent> _items = [];
        public Task AppendAsync(StructuredDeviceEvent deviceEvent, CancellationToken cancellationToken = default) { _items.Add(deviceEvent); return Task.CompletedTask; }
        public Task<IReadOnlyList<StructuredDeviceEvent>> ReadRecentAsync(int maximumCount, CancellationToken cancellationToken = default) =>
            Task.FromResult<IReadOnlyList<StructuredDeviceEvent>>(_items.TakeLast(maximumCount).ToArray());
    }

    private sealed class ReadyProbe(IClock clock) : IWindowsCapabilityProbe
    {
        public Task<DeviceCapabilityReport> InspectAsync(CancellationToken cancellationToken = default)
        {
            var checks = SecurityProfiles.StrictLabPilot.RequiredCapabilities.Select(key => new CapabilityCheck(key, key,
                CapabilityDisposition.Supported, PreflightSeverity.Pass, "Verified test fixture.", "None", clock.Now,
                SecurityEventSource.WindowsOs, true)).ToArray();
            return Task.FromResult(new DeviceCapabilityReport("pilot-01", "PC-01", "Windows 11", "Education", "26100", "x64",
                true, true, PilotDeviceSource.PilotDevice, clock.Now, checks, "Ready fixture."));
        }
    }

    private sealed class RemediableProbe(IClock clock) : IWindowsCapabilityProbe
    {
        public Task<DeviceCapabilityReport> InspectAsync(CancellationToken cancellationToken = default)
        {
            CapabilityCheck[] checks =
            [
                new("windows-sku", "Windows SKU", CapabilityDisposition.Supported, PreflightSeverity.Pass,
                    "Windows 11 Education.", "None", clock.Now, SecurityEventSource.WindowsOs, true),
                new("shell-launcher", "Shell Launcher", CapabilityDisposition.NeedsAdminProvisioning,
                    PreflightSeverity.ActionRequired, "Not configured.", "Run the preview-first provisioning tool.",
                    clock.Now, SecurityEventSource.WindowsOs, true)
            ];
            return Task.FromResult(new DeviceCapabilityReport("pilot-01", "PC-01", "Windows 11", "Education", "26100", "x64",
                true, true, PilotDeviceSource.PilotDevice, clock.Now, checks, "Administrator provisioning is required."));
        }
    }

    private sealed class VerifiedVerifier(IClock clock, Guid? sessionId = null) : IExamLockdownVerifier
    {
        public Task<LockdownEvidence> VerifyAsync(SecurityProfileDefinition profile, CancellationToken cancellationToken = default)
        {
            var controls = profile.IntendedControls.Select(key => new PolicyControlEvidence(key, key,
                EvidenceDisposition.Configured, EvidenceDisposition.Active, EvidenceDisposition.Verified,
                "Verified test fixture.", clock.Now, SecurityEventSource.WindowsOs)).ToArray();
            return Task.FromResult(new LockdownEvidence("pilot-01", sessionId, profile.Id, "S-1-5-21-test", true,
                clock.Now, controls, [], "Verified test fixture."));
        }
    }
}
