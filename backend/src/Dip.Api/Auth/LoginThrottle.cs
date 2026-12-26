using System.Collections.Concurrent;

namespace Dip.Api.Auth;

/// <summary>
/// Brute-force protection that does not let an attacker lock other people out and does not reveal which accounts exist:
/// failures are counted per (e-mail, client IP) for any e-mail, existing or not. A small global budget per e-mail stops
/// distributed guessing. Blocked attempts get the same generic answer as a wrong password.
/// </summary>
public sealed class LoginThrottle
{
    public const int MaxFailuresPerClient = 5;
    public const int MaxFailuresPerAccount = 30;
    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private readonly ConcurrentDictionary<string, Bucket> _buckets = new();
    private readonly Func<DateTime> _now;

    public LoginThrottle() : this(() => DateTime.UtcNow) { }
    public LoginThrottle(Func<DateTime> now) => _now = now;

    private sealed class Bucket
    {
        public int Failures;
        public DateTime WindowStart;
    }

    public bool IsBlocked(string email, string ip) =>
        Count($"c|{email}|{ip}") >= MaxFailuresPerClient || Count($"a|{email}") >= MaxFailuresPerAccount;

    public void RecordFailure(string email, string ip)
    {
        Add($"c|{email}|{ip}");
        Add($"a|{email}");
        if (_buckets.Count > 50_000) Cleanup();
    }

    public void RecordSuccess(string email, string ip) => _buckets.TryRemove($"c|{email}|{ip}", out _);

    private int Count(string key)
    {
        if (!_buckets.TryGetValue(key, out var b)) return 0;
        lock (b) return _now() - b.WindowStart > Window ? 0 : b.Failures;
    }

    private void Add(string key)
    {
        var b = _buckets.GetOrAdd(key, _ => new Bucket { WindowStart = _now() });
        lock (b)
        {
            if (_now() - b.WindowStart > Window)
            {
                b.WindowStart = _now();
                b.Failures = 0;
            }
            b.Failures++;
        }
    }

    private void Cleanup()
    {
        var now = _now();
        foreach (var kv in _buckets)
            if (now - kv.Value.WindowStart > Window) _buckets.TryRemove(kv.Key, out _);
    }
}
