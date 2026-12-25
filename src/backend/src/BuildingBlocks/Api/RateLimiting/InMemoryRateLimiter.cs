namespace Laundry.BuildingBlocks.Api.RateLimiting;

// Fixed window counter per (policy, key), kept in memory. One lock guards everything: the
// load is a few requests per second, so a lock is simpler than lock-free counters.
//
// Memory is bounded. Entries whose window has ended are removed by a sweep at most once per
// SweepInterval, and the table never holds more than maxKeys entries. At the cap a new key
// is refused (fail closed) after one more sweep; keys already tracked keep working.
public sealed class InMemoryRateLimiter(TimeProvider time, int maxKeys = InMemoryRateLimiter.DefaultMaxKeys) : IRateLimiter
{
    public const int DefaultMaxKeys = 100_000;

    private static readonly TimeSpan SweepInterval = TimeSpan.FromSeconds(30);

    private readonly Lock gate = new();
    private readonly Dictionary<(string Policy, string Key), Entry> entries = [];
    private DateTimeOffset nextSweep = DateTimeOffset.MinValue;

    public int TrackedKeys
    {
        get
        {
            lock (gate)
            {
                return entries.Count;
            }
        }
    }

    public RateLimitDecision Check(string policy, string key)
    {
        var (permits, window) = Find(policy);
        var now = time.GetUtcNow();

        lock (gate)
        {
            if (now >= nextSweep)
            {
                Sweep(now);
            }

            var id = (policy, key);
            if (!entries.TryGetValue(id, out var entry) || now >= entry.WindowEnd)
            {
                if (entry is null && entries.Count >= maxKeys)
                {
                    Sweep(now);
                    if (entries.Count >= maxKeys)
                    {
                        return new RateLimitDecision(false, (int)window.TotalSeconds);
                    }
                }

                entries[id] = new Entry(now + window, 1);
                return new RateLimitDecision(true, 0);
            }

            if (entry.Count < permits)
            {
                entries[id] = entry with { Count = entry.Count + 1 };
                return new RateLimitDecision(true, 0);
            }

            var seconds = (int)Math.Ceiling((entry.WindowEnd - now).TotalSeconds);
            return new RateLimitDecision(false, Math.Max(1, seconds));
        }
    }

    private void Sweep(DateTimeOffset now)
    {
        foreach (var id in entries.Where(e => now >= e.Value.WindowEnd).Select(e => e.Key).ToList())
        {
            entries.Remove(id);
        }

        nextSweep = now + SweepInterval;
    }

    private static (int Permits, TimeSpan Window) Find(string policy) => policy switch
    {
        RateLimitRules.Register => (RateLimitRules.RegisterPermits, TimeSpan.FromSeconds(RateLimitRules.RegisterWindowSeconds)),
        RateLimitRules.Login => (RateLimitRules.LoginPermits, TimeSpan.FromSeconds(RateLimitRules.LoginWindowSeconds)),
        RateLimitRules.ConfirmEmail => (RateLimitRules.ConfirmEmailPermits, TimeSpan.FromSeconds(RateLimitRules.ConfirmEmailWindowSeconds)),
        RateLimitRules.ResendConfirmation => (RateLimitRules.ResendConfirmationPermits, TimeSpan.FromSeconds(RateLimitRules.ResendConfirmationWindowSeconds)),
        RateLimitRules.ResendConfirmationAccount => (RateLimitRules.ResendConfirmationAccountPermits, TimeSpan.FromSeconds(RateLimitRules.ResendConfirmationAccountWindowSeconds)),
        RateLimitRules.Refresh => (RateLimitRules.RefreshPermits, TimeSpan.FromSeconds(RateLimitRules.RefreshWindowSeconds)),
        RateLimitRules.Join => (RateLimitRules.JoinPermits, TimeSpan.FromSeconds(RateLimitRules.JoinWindowSeconds)),
        RateLimitRules.JoinAccount => (RateLimitRules.JoinAccountPermits, TimeSpan.FromSeconds(RateLimitRules.JoinAccountWindowSeconds)),
        _ => throw new ArgumentException($"Unknown rate limit policy '{policy}'.", nameof(policy)),
    };

    private sealed record Entry(DateTimeOffset WindowEnd, int Count);
}
