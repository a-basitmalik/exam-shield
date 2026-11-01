namespace ExamShield.Contracts;

/// <summary>Production wall clock. Tests and simulations use deterministic IClock implementations.</summary>
public sealed class SystemClock : IClock
{
    public DateTimeOffset Now => DateTimeOffset.UtcNow;
}
