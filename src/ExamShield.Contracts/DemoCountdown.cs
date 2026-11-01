namespace ExamShield.Contracts;

/// <summary>Deterministic local countdown used only by Phase 1 demonstrations.</summary>
public sealed class DemoCountdown
{
    public DemoCountdown(int totalSeconds) => Reset(totalSeconds);
    public int RemainingSeconds { get; private set; }
    public bool IsExpired => RemainingSeconds == 0;
    public TimeSpan Remaining => TimeSpan.FromSeconds(RemainingSeconds);

    public bool Tick()
    {
        if (RemainingSeconds > 0) RemainingSeconds--;
        return IsExpired;
    }

    public void Reset(int totalSeconds)
    {
        if (totalSeconds <= 0) throw new ArgumentOutOfRangeException(nameof(totalSeconds), "Countdown duration must be greater than zero.");
        RemainingSeconds = totalSeconds;
    }
}
