using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Identity.Application;
using Laundry.Identity.Domain;

namespace Laundry.Identity.Api.Auth;

// One confirmation email per account per minute, counted by the shared limiter. The key starts
// with "account:", and the policy is its own, so it never meets an address key.
internal sealed class RateLimiterConfirmationCooldown(IRateLimiter limiter) : IConfirmationCooldown
{
    public bool TryStart(AccountId account) =>
        limiter.Check(RateLimitRules.ResendConfirmationAccount, "account:" + account.Value).Allowed;
}
