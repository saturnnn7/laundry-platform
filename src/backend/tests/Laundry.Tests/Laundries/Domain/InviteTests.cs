using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;
using static Laundry.Tests.Laundries.Domain.LaundryData;

namespace Laundry.Tests.Laundries.Domain;

public class InviteTests
{
    private static void SetUsedCount(Invite invite, int count) =>
        typeof(Invite).GetProperty(nameof(Invite.UsedCount))!.SetValue(invite, count);

    private static void AssertError(Result result, string code) =>
        LaundryData.AssertError(result, code, ErrorType.Validation);

    [Fact]
    public void Create_WithValidInput_SetsEverything()
    {
        var laundryId = LaundryId.New();
        var expires = Now.AddDays(3);

        var result = TryCreateInvite(laundryId, "abc123", LaundryRole.Technician, 10, expires);

        Assert.True(result.IsSuccess);
        var invite = result.Value;
        Assert.NotEqual(Guid.Empty, invite.Id.Value);
        Assert.Equal(laundryId, invite.LaundryId);
        Assert.Equal("abc123", invite.CodeHash);
        Assert.Equal(LaundryRole.Technician, invite.Role);
        Assert.Equal(10, invite.MaxUses);
        Assert.Equal(0, invite.UsedCount);
        Assert.Equal(expires, invite.ExpiresAt);
        Assert.Null(invite.RevokedAt);
        Assert.Equal(Now, invite.CreatedAt);
    }

    [Fact]
    public void Create_StoresTimesAsUtc()
    {
        var offset = TimeSpan.FromHours(2);
        var now = new DateTimeOffset(2027, 1, 10, 14, 0, 0, offset);

        var invite = TryCreateInvite(now: now, expiresAt: now.AddDays(1)).Value;

        Assert.Equal(TimeSpan.Zero, invite.CreatedAt.Offset);
        Assert.Equal(TimeSpan.Zero, invite.ExpiresAt.Offset);
        Assert.Equal(Now, invite.CreatedAt);
    }

    [Fact]
    public void Create_WithAnEmptyLaundryId_IsRejected() =>
        AssertError(TryCreateInvite(new LaundryId(Guid.Empty)), "invite-laundry-invalid");

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("has space")]
    [InlineData("tab\there")]
    public void Create_WithABadCodeHash_IsRejected(string? hash) =>
        AssertError(TryCreateInvite(codeHash: hash), "invite-code-hash-invalid");

    [Fact]
    public void Create_CodeHash_AcceptsExactlyTheLimit()
    {
        Assert.True(TryCreateInvite(codeHash: new string('a', 128)).IsSuccess);
        AssertError(TryCreateInvite(codeHash: new string('a', 129)), "invite-code-hash-invalid");
    }

    [Theory]
    [InlineData(LaundryRole.Resident)]
    [InlineData(LaundryRole.Technician)]
    public void Create_WithResidentOrTechnician_IsAccepted(LaundryRole role) =>
        Assert.Equal(role, TryCreateInvite(role: role).Value.Role);

    [Theory]
    [InlineData(LaundryRole.Admin)]
    [InlineData((LaundryRole)42)]
    [InlineData((LaundryRole)(-1))]
    public void Create_WithAdminOrAnUnknownRole_IsRejected(LaundryRole role) =>
        AssertError(TryCreateInvite(role: role), "invite-role-invalid");

    [Theory]
    [InlineData(1)]
    [InlineData(2)]
    [InlineData(999)]
    [InlineData(1000)]
    public void Create_MaxUsesInsideTheRange_IsAccepted(int maxUses) =>
        Assert.Equal(maxUses, TryCreateInvite(maxUses: maxUses).Value.MaxUses);

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(1001)]
    [InlineData(int.MaxValue)]
    [InlineData(int.MinValue)]
    public void Create_MaxUsesOutsideTheRange_IsRejected(int maxUses) =>
        AssertError(TryCreateInvite(maxUses: maxUses), "invite-max-uses-invalid");

    [Fact]
    public void Create_ExpiringOneTickAfterNow_IsAccepted() =>
        Assert.True(TryCreateInvite(expiresAt: Now.AddTicks(1)).IsSuccess);

    [Fact]
    public void Create_ExpiringExactlyNowOrBefore_IsRejected()
    {
        AssertError(TryCreateInvite(expiresAt: Now), "invite-expiry-invalid");
        AssertError(TryCreateInvite(expiresAt: Now.AddTicks(-1)), "invite-expiry-invalid");
        AssertError(TryCreateInvite(expiresAt: Now.AddDays(-1)), "invite-expiry-invalid");
    }

    [Fact]
    public void Create_ExpiringExactlyThirtyDaysAhead_IsAccepted() =>
        Assert.True(TryCreateInvite(expiresAt: Now.AddDays(30)).IsSuccess);

    [Fact]
    public void Create_ExpiringOneTickPastThirtyDays_IsRejected()
    {
        AssertError(TryCreateInvite(expiresAt: Now.AddDays(30).AddTicks(1)), "invite-expiry-invalid");
        AssertError(TryCreateInvite(expiresAt: Now.AddDays(31)), "invite-expiry-invalid");
    }

    [Fact]
    public void Create_ExpiryIsComparedInUtc()
    {
        var sameInstantInOtherOffset = new DateTimeOffset(Now.AddDays(30).UtcDateTime).ToOffset(TimeSpan.FromHours(-5));

        Assert.True(TryCreateInvite(expiresAt: sameInstantInOtherOffset).IsSuccess);
    }

    [Fact]
    public void GetState_OfAFreshInvite_IsActive() =>
        Assert.Equal(InviteState.Active, NewInvite().GetState(Now));

    [Fact]
    public void GetState_IsActiveUntilTheInstantOfExpiry_AndExpiredFromThenOn()
    {
        var invite = TryCreateInvite(expiresAt: Now.AddDays(1)).Value;

        Assert.Equal(InviteState.Active, invite.GetState(Now.AddDays(1).AddTicks(-1)));
        Assert.Equal(InviteState.Expired, invite.GetState(Now.AddDays(1)));
        Assert.Equal(InviteState.Expired, invite.GetState(Now.AddDays(10)));
    }

    [Fact]
    public void GetState_UsesTheGivenTimeNotTheClock()
    {
        var invite = NewInvite();

        Assert.Equal(InviteState.Active, invite.GetState(Now));
        Assert.Equal(InviteState.Expired, invite.GetState(Now.AddYears(1)));
        Assert.Equal(InviteState.Active, invite.GetState(Now));
    }

    [Fact]
    public void GetState_WithTheLastUseTaken_IsUsedUp()
    {
        var invite = TryCreateInvite(maxUses: 3).Value;

        SetUsedCount(invite, 2);
        Assert.Equal(InviteState.Active, invite.GetState(Now));

        SetUsedCount(invite, 3);
        Assert.Equal(InviteState.UsedUp, invite.GetState(Now));
    }

    [Fact]
    public void GetState_AfterRevoke_IsRevoked()
    {
        var invite = NewInvite();

        Assert.True(invite.Revoke(Now.AddHours(1)).IsSuccess);

        Assert.Equal(InviteState.Revoked, invite.GetState(Now.AddHours(2)));
        Assert.Equal(Now.AddHours(1), invite.RevokedAt);
    }

    [Fact]
    public void Revoke_Twice_KeepsTheFirstTime()
    {
        var invite = NewInvite();
        invite.Revoke(Now.AddHours(1));

        Assert.True(invite.Revoke(Now.AddHours(5)).IsSuccess);

        Assert.Equal(Now.AddHours(1), invite.RevokedAt);
    }

    [Fact]
    public void Revoke_StoresUtc()
    {
        var invite = NewInvite();

        invite.Revoke(new DateTimeOffset(2027, 1, 10, 15, 0, 0, TimeSpan.FromHours(3)));

        Assert.Equal(TimeSpan.Zero, invite.RevokedAt!.Value.Offset);
        Assert.Equal(Now, invite.RevokedAt);
    }

    // Order of the states when several apply: Revoked, UsedUp, Expired, Active.
    [Fact]
    public void GetState_RevokedBeatsUsedUpAndExpired()
    {
        var invite = TryCreateInvite(maxUses: 1, expiresAt: Now.AddDays(1)).Value;
        SetUsedCount(invite, 1);
        invite.Revoke(Now);

        Assert.Equal(InviteState.Revoked, invite.GetState(Now.AddDays(5)));
    }

    [Fact]
    public void GetState_UsedUpBeatsExpired()
    {
        var invite = TryCreateInvite(maxUses: 1, expiresAt: Now.AddDays(1)).Value;
        SetUsedCount(invite, 1);

        Assert.Equal(InviteState.UsedUp, invite.GetState(Now.AddDays(5)));
    }

    [Fact]
    public void GetState_RevokedBeatsExpired()
    {
        var invite = TryCreateInvite(expiresAt: Now.AddDays(1)).Value;
        invite.Revoke(Now);

        Assert.Equal(InviteState.Revoked, invite.GetState(Now.AddDays(5)));
    }

    [Fact]
    public void GetState_RevokedBeatsUsedUp()
    {
        var invite = TryCreateInvite(maxUses: 2).Value;
        SetUsedCount(invite, 2);
        invite.Revoke(Now);

        Assert.Equal(InviteState.Revoked, invite.GetState(Now));
    }
}
