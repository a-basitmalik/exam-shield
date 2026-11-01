using ExamShield.Contracts;

namespace ExamShield.DemoData;

public sealed class DemoClock : IClock
{
    private DateTimeOffset _now = new(2026, 11, 1, 9, 15, 0, TimeSpan.FromHours(5));
    public DateTimeOffset Now => _now;
    public void Advance(TimeSpan amount) => _now = _now.Add(amount);
    public void Reset() => _now = new(2026, 11, 1, 9, 15, 0, TimeSpan.FromHours(5));
}
