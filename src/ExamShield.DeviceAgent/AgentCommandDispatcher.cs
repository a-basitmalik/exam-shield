using ExamShield.Contracts;

namespace ExamShield.DeviceAgent;

public sealed class AgentCommandDispatcher(
    IClock clock,
    AgentOptions options,
    AgentCommandValidator validator,
    IAgentStateStore stateStore,
    ISecurityEventSink eventSink,
    IWindowsCapabilityProbe capabilityProbe,
    IExamLockdownVerifier lockdownVerifier)
{
    private readonly SemaphoreSlim _gate = new(1, 1);
    private PersistedAgentState? _persisted;
    private ExamSecurityStateMachine? _machine;
    private readonly DateTimeOffset _startedAtUtc = clock.Now;

    public async Task<AgentResponseEnvelope> DispatchAsync(AgentCommandEnvelope command, CancellationToken cancellationToken = default)
    {
        await _gate.WaitAsync(cancellationToken);
        try
        {
            await EnsureLoadedAsync(cancellationToken);
            if (_persisted!.ProcessedCommands.TryGetValue(command.CommandId, out var processed))
                return processed with { Outcome = OperationOutcome.Duplicate, Message = "Duplicate command returned the persisted original response." };

            var validation = validator.Validate(command);
            if (validation is not null)
                return await RememberAsync(command, Reject(command, validation, validation.Contains("freshness", StringComparison.OrdinalIgnoreCase)
                    ? OperationOutcome.Stale : OperationOutcome.Rejected), cancellationToken);

            AgentResponseEnvelope response;
            try
            {
                response = command.Action switch
                {
                    AgentVerb.GetCapabilities => await CapabilitiesAsync(command, cancellationToken),
                    AgentVerb.GetHealth => Success(command, "Device Agent is running.", new AgentHealth(options.DeviceId,
                        typeof(AgentCommandDispatcher).Assembly.GetName().Version?.ToString() ?? "unknown", true, true,
                        _startedAtUtc, clock.Now, _machine!.State, "Local authenticated named-pipe endpoint is available.")),
                    AgentVerb.RunPreflight => await RunPreflightAsync(command, cancellationToken),
                    AgentVerb.GetStatus => Success(command, $"Current security state is {_machine!.State}.", new { State = _machine.State }),
                    AgentVerb.RequestPrepare => await PrepareAsync(command, cancellationToken),
                    AgentVerb.GetPolicyEvidence => await EvidenceAsync(command, cancellationToken),
                    AgentVerb.ReportExamAppStarted => await StartAsync(command, cancellationToken),
                    AgentVerb.ReportExamAppStopped => await StopAsync(command, cancellationToken),
                    AgentVerb.RequestAuthorizedRelease => await ReleaseAsync(command, cancellationToken),
                    AgentVerb.GetRecentEvents => Success(command, "Recent structured security events returned.",
                        await eventSink.ReadRecentAsync(100, cancellationToken)),
                    _ => Reject(command, "This command is not in the Device Agent allowlist.", OperationOutcome.Rejected)
                };
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
            catch (Exception error)
            {
                response = Reject(command, $"The operation failed safely: {Safe(error.Message)}", OperationOutcome.Failed);
            }

            return await RememberAsync(command, response, cancellationToken);
        }
        finally { _gate.Release(); }
    }

    private async Task<AgentResponseEnvelope> CapabilitiesAsync(AgentCommandEnvelope command, CancellationToken cancellationToken)
    {
        var report = await capabilityProbe.InspectAsync(cancellationToken);
        return Success(command, report.Summary, report);
    }

    private async Task<AgentResponseEnvelope> RunPreflightAsync(AgentCommandEnvelope command, CancellationToken cancellationToken)
    {
        var report = await capabilityProbe.InspectAsync(cancellationToken);
        if (_machine!.State is SecuritySessionState.Unenrolled or SecuritySessionState.Unsupported or SecuritySessionState.Released or SecuritySessionState.Degraded)
            await ApplyAsync(command, SecuritySessionState.Inspected, null, cancellationToken);

        var incompatiblePlatform = !report.IsWindows || report.Checks.Any(check =>
            check.Key.Equals("windows-sku", StringComparison.OrdinalIgnoreCase)
            && check.Status == CapabilityDisposition.Unsupported);

        if (incompatiblePlatform)
        {
            if (_machine.State == SecuritySessionState.Inspected)
                await ApplyInternalAsync(command, SecuritySessionState.Unsupported, null, "Preflight found a blocking incompatibility.", cancellationToken);
            return Reject(command, report.Summary, OperationOutcome.Unsupported, report);
        }

        if (!report.IsEnrolled || report.HasBlockingFailure)
            return Reject(command, report.Summary, OperationOutcome.Failed, report);

        if (report.IsPreflightReady && _machine.State == SecuritySessionState.Inspected)
        {
            await ApplyInternalAsync(command, SecuritySessionState.ProvisioningPreviewed, null, "Provisioning evidence was discovered.", cancellationToken);
            await ApplyInternalAsync(command, SecuritySessionState.Provisioned, null, "Required controls are provisioned.", cancellationToken);
            await ApplyInternalAsync(command, SecuritySessionState.PreflightReady, null, "Preflight evidence is ready.", cancellationToken);
        }

        return Success(command, report.IsPreflightReady ? "Preflight passed." : "Preflight inspected the device; remediation remains.", report);
    }

    private async Task<AgentResponseEnvelope> PrepareAsync(AgentCommandEnvelope command, CancellationToken cancellationToken)
    {
        var prepared = await ApplyAsync(command, SecuritySessionState.Prepared, null, cancellationToken);
        if (!prepared.Accepted) return FromTransition(command, prepared);

        var evidence = await lockdownVerifier.VerifyAsync(SecurityProfiles.Get(command.SecurityProfile), cancellationToken);
        var verified = await ApplyInternalAsync(command, SecuritySessionState.RestrictedSessionVerified, evidence,
            "Verify the restricted account and OS controls before waiting for the exam.", cancellationToken);
        if (!verified.Accepted)
        {
            var remediation = await ApplyInternalAsync(command, SecuritySessionState.NeedsRemediation, null,
                "Lockdown evidence was incomplete; preparation failed closed.", cancellationToken);
            return new AgentResponseEnvelope(Phase2Protocol.SchemaVersion, command.CommandId, false, OperationOutcome.Failed,
                remediation.State, "Preparation failed closed because fresh matching lockdown evidence was incomplete.", clock.Now,
                evidence, remediation.Event.EventId.ToString("N"));
        }
        return FromTransition(command, verified, evidence);
    }

    private async Task<AgentResponseEnvelope> EvidenceAsync(AgentCommandEnvelope command, CancellationToken cancellationToken)
    {
        var evidence = await lockdownVerifier.VerifyAsync(SecurityProfiles.Get(command.SecurityProfile), cancellationToken);
        return evidence.IsVerified ? Success(command, evidence.Summary, evidence) : Reject(command, evidence.Summary, OperationOutcome.Failed, evidence);
    }

    private async Task<AgentResponseEnvelope> StartAsync(AgentCommandEnvelope command, CancellationToken cancellationToken)
    {
        var waiting = await ApplyAsync(command, SecuritySessionState.WaitingForStart, null, cancellationToken);
        if (!waiting.Accepted) return FromTransition(command, waiting);
        return FromTransition(command, await ApplyInternalAsync(command, SecuritySessionState.Running, null,
            "The verified exam application reported start.", cancellationToken));
    }

    private async Task<AgentResponseEnvelope> StopAsync(AgentCommandEnvelope command, CancellationToken cancellationToken) =>
        FromTransition(command, await ApplyAsync(command, SecuritySessionState.Ending, null, cancellationToken));

    private async Task<AgentResponseEnvelope> ReleaseAsync(AgentCommandEnvelope command, CancellationToken cancellationToken)
    {
        if (_machine!.State is SecuritySessionState.Degraded or SecuritySessionState.RecoveryRequired)
        {
            var recovery = await ApplyAsync(command, SecuritySessionState.AuthorizedRecovery, null, cancellationToken);
            if (!recovery.Accepted) return FromTransition(command, recovery);
            return FromTransition(command, await ApplyInternalAsync(command, SecuritySessionState.Released, null,
                "Authorized recovery released the restricted session.", cancellationToken));
        }
        return FromTransition(command, await ApplyAsync(command, SecuritySessionState.Released, null, cancellationToken));
    }

    private Task<SecurityTransitionResult> ApplyAsync(AgentCommandEnvelope command, SecuritySessionState requested,
        LockdownEvidence? evidence, CancellationToken cancellationToken) =>
        ApplyTransitionAsync(new SecurityTransitionRequest(command.CommandId, command.ExpectedState, requested, command.Actor,
            command.DeviceId, command.SessionId, command.RequestedAtUtc, command.Reason, command.IdempotencyKey), evidence, cancellationToken);

    private Task<SecurityTransitionResult> ApplyInternalAsync(AgentCommandEnvelope command, SecuritySessionState requested,
        LockdownEvidence? evidence, string reason, CancellationToken cancellationToken) =>
        ApplyTransitionAsync(new SecurityTransitionRequest(Guid.NewGuid(), _machine!.State, requested, "ExamShield.DeviceAgent",
            command.DeviceId, command.SessionId, clock.Now, reason, $"{command.IdempotencyKey}:{requested}"), evidence, cancellationToken);

    private async Task<SecurityTransitionResult> ApplyTransitionAsync(SecurityTransitionRequest request, LockdownEvidence? evidence,
        CancellationToken cancellationToken)
    {
        var result = _machine!.Apply(request, evidence);
        await eventSink.AppendAsync(result.Event, cancellationToken);
        return result;
    }

    private async Task EnsureLoadedAsync(CancellationToken cancellationToken)
    {
        if (_persisted is not null) return;
        _persisted = await stateStore.LoadAsync(cancellationToken);
        _machine = new ExamSecurityStateMachine(clock, _persisted.State);
    }

    private async Task<AgentResponseEnvelope> RememberAsync(AgentCommandEnvelope command, AgentResponseEnvelope response,
        CancellationToken cancellationToken)
    {
        var commands = _persisted!.ProcessedCommands.ToDictionary(pair => pair.Key, pair => pair.Value);
        commands[command.CommandId] = response;
        if (commands.Count > 2000)
            commands.Remove(commands.Keys.First());
        _persisted = new PersistedAgentState(Phase2Protocol.SchemaVersion, _machine!.State, commands, clock.Now);
        await stateStore.SaveAsync(_persisted, cancellationToken);
        return response;
    }

    private AgentResponseEnvelope Success(AgentCommandEnvelope command, string message, object? payload = null) =>
        new(Phase2Protocol.SchemaVersion, command.CommandId, true, OperationOutcome.Succeeded, _machine!.State,
            message, clock.Now, payload);

    private AgentResponseEnvelope Reject(AgentCommandEnvelope command, string message, OperationOutcome outcome, object? payload = null) =>
        new(Phase2Protocol.SchemaVersion, command.CommandId, false, outcome, _machine?.State ?? SecuritySessionState.Unenrolled,
            message, clock.Now, payload);

    private AgentResponseEnvelope FromTransition(AgentCommandEnvelope command, SecurityTransitionResult transition, object? payload = null) =>
        new(Phase2Protocol.SchemaVersion, command.CommandId, transition.Accepted, transition.Outcome, transition.State,
            transition.Message, clock.Now, payload, transition.Event.EventId.ToString("N"));

    private static string Safe(string value) => value.Length <= 300 ? value : value[..300];
}
