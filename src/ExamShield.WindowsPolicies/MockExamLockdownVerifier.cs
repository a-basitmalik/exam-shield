using ExamShield.Contracts;

namespace ExamShield.WindowsPolicies;

public sealed class MockExamLockdownVerifier(IClock clock) : IExamLockdownVerifier
{
    public Task<LockdownEvidence> VerifyAsync(SecurityProfileDefinition profile, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var controls = profile.IntendedControls.Select(control => new PolicyControlEvidence(
            control,
            Humanize(control),
            EvidenceDisposition.NotTested,
            EvidenceDisposition.NotTested,
            EvidenceDisposition.NotTested,
            "Simulation provider: this is not Windows enforcement evidence.",
            clock.Now,
            SecurityEventSource.Simulated)).ToArray();
        return Task.FromResult(new LockdownEvidence(
            "mock-pilot-01", null, profile.Id, "SIMULATED-SID", false, clock.Now, controls,
            ["Mock evidence cannot produce Restricted Session Verified."],
            "Not secure yet — native controls were not inspected."));
    }

    private static string Humanize(string value) => string.Join(' ', value.Split('-').Select(part => char.ToUpperInvariant(part[0]) + part[1..]));
}
