using ExamShield.Contracts;
using ExamShield.LocalPilot;

var clock = new FixedClock(new DateTimeOffset(2026, 11, 1, 6, 45, 0, TimeSpan.Zero));
var coordinator = new LocalPilotCoordinator(clock);
var failed = 0;

async Task Test(string name, Func<Task> action)
{
    try { await action(); Console.WriteLine($"PASS  {name}"); }
    catch (Exception error) { failed++; Console.WriteLine($"FAIL  {name}\n      {error.Message}"); }
}

await Test("all required deterministic failure scenarios exist", async () =>
{
    var results = await coordinator.RunAllAsync();
    Equal(Enum.GetValues<LocalPilotScenario>().Length, results.Count, "scenario count");
    True(results.All(item => !item.CandidateAdmissionAllowed), "failure scenarios never admit candidates");
});
await Test("dropped agent clears trusted status", async () =>
{
    var result = await coordinator.RunAsync(LocalPilotScenario.DroppedAgentConnection);
    Equal(SecuritySessionState.Degraded, result.State, "state");
    True(result.UserFacingStatus.Contains("Unknown / Disconnected", StringComparison.Ordinal), "honest status");
});
await Test("duplicate request creates only one transition event", async () =>
{
    var result = await coordinator.RunAsync(LocalPilotScenario.DuplicateRequest);
    Equal(OperationOutcome.Duplicate, result.Outcome, "outcome");
    Equal(1, result.Events.Count, "event count");
});
await Test("delayed acknowledgement times out without sleeping", async () =>
{
    var result = await coordinator.RunAsync(LocalPilotScenario.DelayedAcknowledgement);
    Equal(TimeSpan.FromSeconds(6), result.SimulatedAcknowledgementDelay, "delay");
    Equal(OperationOutcome.TimedOut, result.Outcome, "outcome");
});
await Test("unsupported OS cannot become ready", async () =>
{
    var result = await coordinator.RunAsync(LocalPilotScenario.UnsupportedOs);
    Equal(SecuritySessionState.Unsupported, result.State, "state");
});
await Test("policy mismatch fails closed", async () =>
{
    var result = await coordinator.RunAsync(LocalPilotScenario.PolicyMismatch);
    Equal(SecuritySessionState.NeedsRemediation, result.State, "state");
});
await Test("crash requires recovery and makes no native restart claim", async () =>
{
    var result = await coordinator.RunAsync(LocalPilotScenario.AppCrashRestart);
    Equal(SecuritySessionState.RecoveryRequired, result.State, "state");
    True(result.UserFacingStatus.Contains("require native Windows evidence", StringComparison.Ordinal), "limitation visible");
});
await Test("unauthorized release is rejected", async () =>
{
    var result = await coordinator.RunAsync(LocalPilotScenario.RejectedRelease);
    Equal(OperationOutcome.Rejected, result.Outcome, "outcome");
    Equal(SecuritySessionState.Running, result.State, "unchanged state");
});
await Test("rollback failure remains recovery required", async () =>
{
    var result = await coordinator.RunAsync(LocalPilotScenario.RollbackFailure);
    Equal(SecuritySessionState.RecoveryRequired, result.State, "state");
});
await Test("all evidence is simulation-sourced and contains no answers", async () =>
{
    var results = await coordinator.RunAllAsync();
    True(results.SelectMany(item => item.Events).All(item => item.Source is SecurityEventSource.LocalPilot or SecurityEventSource.Simulated), "source labels");
    True(results.SelectMany(item => item.Events).All(item => !item.RedactedDetails.Contains("answer", StringComparison.OrdinalIgnoreCase)), "no answer content");
});

Console.WriteLine();
Console.WriteLine($"Local pilot tests: {10 - failed} passed, {failed} failed.");
return failed == 0 ? 0 : 1;

static void Equal<T>(T expected, T actual, string label)
{
    if (!EqualityComparer<T>.Default.Equals(expected, actual)) throw new InvalidOperationException($"{label}: expected {expected}, received {actual}.");
}
static void True(bool value, string label) { if (!value) throw new InvalidOperationException(label); }
internal sealed class FixedClock(DateTimeOffset now) : IClock { public DateTimeOffset Now { get; } = now; }
