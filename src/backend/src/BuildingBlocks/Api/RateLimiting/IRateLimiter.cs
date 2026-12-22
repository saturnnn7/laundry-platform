namespace Laundry.BuildingBlocks.Api.RateLimiting;

// RetryAfterSeconds is 0 when the call is allowed, otherwise the whole seconds until the
// window ends (at least 1).
public readonly record struct RateLimitDecision(bool Allowed, int RetryAfterSeconds);

public interface IRateLimiter
{
    // Counts one call for the key under the named policy (see RateLimitRules).
    RateLimitDecision Check(string policy, string key);
}
