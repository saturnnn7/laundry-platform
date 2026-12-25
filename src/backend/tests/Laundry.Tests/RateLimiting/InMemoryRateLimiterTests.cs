using System.Net;
using Laundry.BuildingBlocks.Api.RateLimiting;

namespace Laundry.Tests.RateLimiting;

public class InMemoryRateLimiterTests
{
    private readonly FakeClock clock = new();

    [Fact]
    public void AllowsPermitsThenBlocks()
    {
        var limiter = new InMemoryRateLimiter(clock);

        for (var i = 0; i < RateLimitRules.LoginPermits; i++)
        {
            Assert.True(limiter.Check(RateLimitRules.Login, "1.1.1.1").Allowed);
        }

        var blocked = limiter.Check(RateLimitRules.Login, "1.1.1.1");
        Assert.False(blocked.Allowed);
        Assert.Equal(RateLimitRules.LoginWindowSeconds, blocked.RetryAfterSeconds);
    }

    [Fact]
    public void TheJoinRulesAre20PerMinutePerAddressAnd5PerMinutePerAccount()
    {
        var limiter = new InMemoryRateLimiter(clock);

        for (var i = 0; i < 20; i++)
        {
            Assert.True(limiter.Check(RateLimitRules.Join, "1.1.1.1").Allowed);
        }

        var blocked = limiter.Check(RateLimitRules.Join, "1.1.1.1");
        Assert.False(blocked.Allowed);
        Assert.Equal(60, blocked.RetryAfterSeconds);
        Assert.True(limiter.Check(RateLimitRules.Join, "2.2.2.2").Allowed);

        for (var i = 0; i < 5; i++)
        {
            Assert.True(limiter.Check(RateLimitRules.JoinAccount, "account:a").Allowed);
        }

        Assert.False(limiter.Check(RateLimitRules.JoinAccount, "account:a").Allowed);
        Assert.True(limiter.Check(RateLimitRules.JoinAccount, "account:b").Allowed);
        clock.Advance(TimeSpan.FromSeconds(60));
        Assert.True(limiter.Check(RateLimitRules.Join, "1.1.1.1").Allowed);
        Assert.True(limiter.Check(RateLimitRules.JoinAccount, "account:a").Allowed);
    }

    [Fact]
    public void RetryAfterShrinksAndRoundsUpToAtLeastOne()
    {
        var limiter = new InMemoryRateLimiter(clock);
        for (var i = 0; i < RateLimitRules.LoginPermits; i++)
        {
            limiter.Check(RateLimitRules.Login, "k");
        }

        clock.Advance(TimeSpan.FromSeconds(20.5));
        Assert.Equal(40, limiter.Check(RateLimitRules.Login, "k").RetryAfterSeconds);

        clock.Advance(TimeSpan.FromSeconds(39.0));
        Assert.Equal(1, limiter.Check(RateLimitRules.Login, "k").RetryAfterSeconds);
    }

    [Fact]
    public void NewWindowStartsWhenTheTimeHasPassed()
    {
        var limiter = new InMemoryRateLimiter(clock);
        for (var i = 0; i < RateLimitRules.LoginPermits; i++)
        {
            limiter.Check(RateLimitRules.Login, "k");
        }

        Assert.False(limiter.Check(RateLimitRules.Login, "k").Allowed);

        clock.Advance(TimeSpan.FromSeconds(RateLimitRules.LoginWindowSeconds));

        Assert.True(limiter.Check(RateLimitRules.Login, "k").Allowed);
    }

    [Fact]
    public void BlockedCallsDoNotExtendTheWindow()
    {
        var limiter = new InMemoryRateLimiter(clock);
        for (var i = 0; i < RateLimitRules.LoginPermits; i++)
        {
            limiter.Check(RateLimitRules.Login, "k");
        }

        clock.Advance(TimeSpan.FromSeconds(59));
        Assert.False(limiter.Check(RateLimitRules.Login, "k").Allowed);
        clock.Advance(TimeSpan.FromSeconds(1));

        Assert.True(limiter.Check(RateLimitRules.Login, "k").Allowed);
    }

    [Fact]
    public void PoliciesAndKeysDoNotShareCounters()
    {
        var limiter = new InMemoryRateLimiter(clock);
        for (var i = 0; i < RateLimitRules.LoginPermits; i++)
        {
            limiter.Check(RateLimitRules.Login, "a");
        }

        Assert.False(limiter.Check(RateLimitRules.Login, "a").Allowed);
        Assert.True(limiter.Check(RateLimitRules.Login, "b").Allowed);
        Assert.True(limiter.Check(RateLimitRules.Register, "a").Allowed);
    }

    [Fact]
    public void EveryPolicyUsesItsOwnNumbers()
    {
        var cases = new (string Policy, int Permits, int Seconds)[]
        {
            (RateLimitRules.Register, RateLimitRules.RegisterPermits, RateLimitRules.RegisterWindowSeconds),
            (RateLimitRules.Login, RateLimitRules.LoginPermits, RateLimitRules.LoginWindowSeconds),
            (RateLimitRules.ConfirmEmail, RateLimitRules.ConfirmEmailPermits, RateLimitRules.ConfirmEmailWindowSeconds),
            (RateLimitRules.ResendConfirmation, RateLimitRules.ResendConfirmationPermits, RateLimitRules.ResendConfirmationWindowSeconds),
            (RateLimitRules.Refresh, RateLimitRules.RefreshPermits, RateLimitRules.RefreshWindowSeconds),
        };

        foreach (var (policy, permits, seconds) in cases)
        {
            var limiter = new InMemoryRateLimiter(clock);
            for (var i = 0; i < permits; i++)
            {
                Assert.True(limiter.Check(policy, "k").Allowed, policy);
            }

            var blocked = limiter.Check(policy, "k");
            Assert.False(blocked.Allowed);
            Assert.Equal(seconds, blocked.RetryAfterSeconds);
        }
    }

    [Fact]
    public void UnknownPolicyIsABug()
    {
        Assert.Throws<ArgumentException>(() => new InMemoryRateLimiter(clock).Check("nope", "k"));
    }

    [Fact]
    public void SweepRemovesExpiredKeys()
    {
        var limiter = new InMemoryRateLimiter(clock);
        for (var i = 0; i < 50; i++)
        {
            limiter.Check(RateLimitRules.Login, "old" + i);
        }

        Assert.Equal(50, limiter.TrackedKeys);

        clock.Advance(TimeSpan.FromSeconds(RateLimitRules.LoginWindowSeconds));
        limiter.Check(RateLimitRules.Login, "fresh");

        Assert.Equal(1, limiter.TrackedKeys);
    }

    [Fact]
    public void AtTheCapNewKeysAreRefusedAndKnownKeysKeepWorking()
    {
        var limiter = new InMemoryRateLimiter(clock, maxKeys: 3);
        Assert.True(limiter.Check(RateLimitRules.Login, "a").Allowed);
        Assert.True(limiter.Check(RateLimitRules.Login, "b").Allowed);
        Assert.True(limiter.Check(RateLimitRules.Login, "c").Allowed);

        var refused = limiter.Check(RateLimitRules.Login, "d");
        Assert.False(refused.Allowed);
        Assert.True(refused.RetryAfterSeconds >= 1);
        Assert.Equal(3, limiter.TrackedKeys);

        Assert.True(limiter.Check(RateLimitRules.Login, "a").Allowed);
    }

    [Fact]
    public void AtTheCapExpiredKeysMakeRoomFirst()
    {
        var limiter = new InMemoryRateLimiter(clock, maxKeys: 2);
        limiter.Check(RateLimitRules.Login, "a");
        limiter.Check(RateLimitRules.Login, "b");

        clock.Advance(TimeSpan.FromSeconds(RateLimitRules.LoginWindowSeconds));

        Assert.True(limiter.Check(RateLimitRules.Login, "c").Allowed);
    }

    [Fact]
    public void ParallelCallsGiveExactlyThePermits()
    {
        var limiter = new InMemoryRateLimiter(clock);
        var allowed = 0;

        Parallel.For(0, 500, new ParallelOptions { MaxDegreeOfParallelism = 32 }, _ =>
        {
            if (limiter.Check(RateLimitRules.Login, "shared").Allowed)
            {
                Interlocked.Increment(ref allowed);
            }
        });

        Assert.Equal(RateLimitRules.LoginPermits, allowed);
    }

    [Theory]
    [InlineData("203.0.113.9", "203.0.113.9")]
    [InlineData("::ffff:203.0.113.9", "203.0.113.9")]
    [InlineData("2001:db8:1:2:aaaa:bbbb:cccc:dddd", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:2:1111:2222:3333:4444", "2001:db8:1:2::/64")]
    [InlineData("2001:db8:1:3::1", "2001:db8:1:3::/64")]
    public void KeyUsesTheWholeIpv4AndThe64PrefixOfIpv6(string address, string expected)
    {
        Assert.Equal(expected, RateLimitKey.For(IPAddress.Parse(address)));
    }

    [Fact]
    public void NullAddressBecomesUnknown()
    {
        Assert.Equal("unknown", RateLimitKey.For(null));
    }

    [Fact]
    public void AddressesInOneIpv6PrefixShareACounter()
    {
        var limiter = new InMemoryRateLimiter(clock);
        for (var i = 0; i < RateLimitRules.LoginPermits; i++)
        {
            limiter.Check(RateLimitRules.Login, RateLimitKey.For(IPAddress.Parse("2001:db8:1:2::" + (i + 1))));
        }

        Assert.False(limiter.Check(RateLimitRules.Login, RateLimitKey.For(IPAddress.Parse("2001:db8:1:2:ffff::9"))).Allowed);
    }
}
