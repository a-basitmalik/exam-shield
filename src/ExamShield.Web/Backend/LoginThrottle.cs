using System.Collections.Concurrent;

namespace ExamShield.Web.Backend;

/// <summary>
/// Counts wrong passwords per account name so a short PIN cannot be guessed. A whole hall can share
/// one network address, so this (not the address) is what protects each account.
/// </summary>
public sealed class LoginThrottle
{
    private const int MaxFailures = 8;
    private static readonly TimeSpan Window = TimeSpan.FromMinutes(10);
    private static readonly TimeSpan Lockout = TimeSpan.FromMinutes(5);
    private readonly ConcurrentDictionary<string, Entry> _entries = new();
    private readonly TimeProvider _time;

    public LoginThrottle(TimeProvider time) => _time = time;

    private sealed class Entry { public int Failures; public DateTimeOffset First; public DateTimeOffset? LockedUntil; }

    private static string Key(string kind, string name) => kind + ":" + name.Trim().ToLowerInvariant();

    /// <summary>Returns the minutes to wait, or 0 when the account may try now.</summary>
    public int MinutesLocked(string kind, string name)
    {
        if (!_entries.TryGetValue(Key(kind, name), out var e)) return 0;
        lock (e)
        {
            var now = _time.GetUtcNow();
            if (e.LockedUntil is { } until && until > now) return Math.Max(1, (int)Math.Ceiling((until - now).TotalMinutes));
            return 0;
        }
    }

    public void Failed(string kind, string name)
    {
        var e = _entries.GetOrAdd(Key(kind, name), _ => new Entry { First = _time.GetUtcNow() });
        lock (e)
        {
            var now = _time.GetUtcNow();
            if (now - e.First > Window) { e.Failures = 0; e.First = now; e.LockedUntil = null; }
            if (++e.Failures >= MaxFailures) { e.LockedUntil = now + Lockout; e.Failures = 0; e.First = now; }
        }
        if (_entries.Count > 20_000) foreach (var old in _entries.Where(x => _time.GetUtcNow() - x.Value.First > Window).Select(x => x.Key).ToList()) _entries.TryRemove(old, out _);
    }

    public void Succeeded(string kind, string name) => _entries.TryRemove(Key(kind, name), out _);
}
