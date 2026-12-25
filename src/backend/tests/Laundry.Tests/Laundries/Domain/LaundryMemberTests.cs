using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;
using static Laundry.Tests.Laundries.Domain.LaundryData;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Tests.Laundries.Domain;

public class LaundryMemberTests
{
    private static LaundryRole RoleOf(LaundryAggregate laundry, int account) =>
        laundry.Memberships.Single(m => m.AccountId == Account(account)).Role;

    [Fact]
    public void Memberships_CannotBeChangedFromOutside()
    {
        var laundry = NewLaundry();

        Assert.IsNotType<List<Membership>>(laundry.Memberships);
        Assert.Throws<NotSupportedException>(() => ((ICollection<Membership>)laundry.Memberships).Clear());
    }

    [Fact]
    public void AddMember_AddsTheMemberWithoutChangingTheVersion()
    {
        var laundry = NewLaundry();
        var later = Now.AddDays(2);

        var result = laundry.AddMember(Account(2), LaundryRole.Technician, later);

        Assert.True(result.IsSuccess);
        Assert.Equal(laundry.Id, result.Value.LaundryId);
        Assert.Equal(Account(2), result.Value.AccountId);
        Assert.Equal(LaundryRole.Technician, result.Value.Role);
        Assert.Equal(later, result.Value.JoinedAt);
        Assert.Equal(2, laundry.Memberships.Count);
        Assert.Equal(1, laundry.Version);
    }

    [Fact]
    public void AddMember_StoresTheJoinTimeAsUtc()
    {
        var laundry = NewLaundry();

        var member = laundry.AddMember(Account(2), LaundryRole.Resident, new DateTimeOffset(2027, 1, 12, 15, 0, 0, TimeSpan.FromHours(3))).Value;

        Assert.Equal(TimeSpan.Zero, member.JoinedAt.Offset);
        Assert.Equal(new DateTimeOffset(2027, 1, 12, 12, 0, 0, TimeSpan.Zero), member.JoinedAt);
    }

    [Theory]
    [InlineData(LaundryRole.Resident)]
    [InlineData(LaundryRole.Technician)]
    [InlineData(LaundryRole.Admin)]
    public void AddMember_AcceptsEveryRole(LaundryRole role) =>
        Assert.Equal(role, NewLaundry().AddMember(Account(2), role, Now).Value.Role);

    [Fact]
    public void AddMember_ASecondTimeForTheSameAccount_IsAConflict()
    {
        var laundry = NewLaundry();
        laundry.AddMember(Account(2), LaundryRole.Resident, Now);

        AssertError(laundry.AddMember(Account(2), LaundryRole.Technician, Now), "already-member", ErrorType.Conflict);
        AssertError(laundry.AddMember(Account(1), LaundryRole.Resident, Now), "already-member", ErrorType.Conflict);

        Assert.Equal(2, laundry.Memberships.Count);
        Assert.Equal(LaundryRole.Resident, RoleOf(laundry, 2));
    }

    [Fact]
    public void AddMember_WithAnEmptyAccountOrAnUnknownRole_IsRejected()
    {
        var laundry = NewLaundry();

        AssertError(laundry.AddMember(new AccountId(Guid.Empty), LaundryRole.Resident, Now), "account-invalid", ErrorType.Validation);
        AssertError(laundry.AddMember(Account(2), (LaundryRole)42, Now), "role-invalid", ErrorType.Validation);

        Assert.Single(laundry.Memberships);
    }

    [Fact]
    public void ChangeRole_ToTheSameRole_SucceedsAndChangesNothing()
    {
        var laundry = NewLaundryWithMembers();

        Assert.True(laundry.ChangeRole(Account(3), LaundryRole.Resident).IsSuccess);
        Assert.True(laundry.ChangeRole(Account(1), LaundryRole.Admin).IsSuccess);

        Assert.Equal(1, laundry.Version);
        Assert.Equal(LaundryRole.Resident, RoleOf(laundry, 3));
    }

    [Fact]
    public void ChangeRole_OfTheLastAdminToTheSameRole_Succeeds()
    {
        var laundry = NewLaundry();

        Assert.True(laundry.ChangeRole(Account(1), LaundryRole.Admin).IsSuccess);
        Assert.Equal(1, laundry.Version);
    }

    [Theory]
    [InlineData(LaundryRole.Technician)]
    [InlineData(LaundryRole.Admin)]
    public void ChangeRole_OfAResident_ChangesItAndRaisesTheVersion(LaundryRole role)
    {
        var laundry = NewLaundryWithMembers();

        Assert.True(laundry.ChangeRole(Account(3), role).IsSuccess);

        Assert.Equal(role, RoleOf(laundry, 3));
        Assert.Equal(2, laundry.Version);
    }

    [Fact]
    public void ChangeRole_OfOneOfTwoAdmins_IsAllowed()
    {
        var laundry = NewLaundryWithMembers();

        Assert.True(laundry.ChangeRole(Account(2), LaundryRole.Resident).IsSuccess);

        Assert.Equal(LaundryRole.Resident, RoleOf(laundry, 2));
        Assert.Equal(2, laundry.Version);
    }

    [Theory]
    [InlineData(LaundryRole.Resident)]
    [InlineData(LaundryRole.Technician)]
    public void ChangeRole_OfTheLastAdmin_IsAConflict(LaundryRole role)
    {
        var laundry = NewLaundry();

        AssertError(laundry.ChangeRole(Account(1), role), "last-admin", ErrorType.Conflict);

        Assert.Equal(LaundryRole.Admin, RoleOf(laundry, 1));
        Assert.Equal(1, laundry.Version);
    }

    [Fact]
    public void ChangeRole_TheSecondAdminCannotBeDemotedAfterTheFirstWas()
    {
        var laundry = NewLaundryWithMembers();
        Assert.True(laundry.ChangeRole(Account(1), LaundryRole.Technician).IsSuccess);

        AssertError(laundry.ChangeRole(Account(2), LaundryRole.Resident), "last-admin", ErrorType.Conflict);

        Assert.Equal(LaundryRole.Admin, RoleOf(laundry, 2));
        Assert.Equal(2, laundry.Version);
    }

    [Fact]
    public void ChangeRole_OfAnUnknownAccount_IsNotFound()
    {
        var laundry = NewLaundryWithMembers();

        AssertError(laundry.ChangeRole(Account(99), LaundryRole.Admin), "member-not-found", ErrorType.NotFound);

        Assert.Equal(1, laundry.Version);
    }

    [Fact]
    public void ChangeRole_ToAnUnknownRole_IsRejected()
    {
        var laundry = NewLaundryWithMembers();

        AssertError(laundry.ChangeRole(Account(3), (LaundryRole)42), "role-invalid", ErrorType.Validation);

        Assert.Equal(LaundryRole.Resident, RoleOf(laundry, 3));
        Assert.Equal(1, laundry.Version);
    }

    [Fact]
    public void RemoveMember_RemovesItAndRaisesTheVersion()
    {
        var laundry = NewLaundryWithMembers();

        Assert.True(laundry.RemoveMember(Account(3)).IsSuccess);

        Assert.DoesNotContain(laundry.Memberships, m => m.AccountId == Account(3));
        Assert.Equal(3, laundry.Memberships.Count);
        Assert.Equal(2, laundry.Version);
    }

    [Fact]
    public void RemoveMember_OneOfTwoAdmins_IsAllowedAndTheOtherThenStays()
    {
        var laundry = NewLaundryWithMembers();
        Assert.True(laundry.RemoveMember(Account(2)).IsSuccess);

        AssertError(laundry.RemoveMember(Account(1)), "last-admin", ErrorType.Conflict);

        Assert.Equal(LaundryRole.Admin, RoleOf(laundry, 1));
        Assert.Equal(2, laundry.Version);
    }

    [Fact]
    public void RemoveMember_TheOnlyAdminLeaving_IsAConflictEvenWithOtherMembers()
    {
        var laundry = NewLaundry();
        laundry.AddMember(Account(3), LaundryRole.Resident, Now);

        AssertError(laundry.RemoveMember(Account(1)), "last-admin", ErrorType.Conflict);

        Assert.Equal(2, laundry.Memberships.Count);
        Assert.Equal(1, laundry.Version);
    }

    [Fact]
    public void RemoveMember_AnAdminLeavingWhileAnotherAdminStays_IsAllowed()
    {
        var laundry = NewLaundryWithMembers();

        Assert.True(laundry.RemoveMember(Account(1)).IsSuccess);

        Assert.DoesNotContain(laundry.Memberships, m => m.AccountId == Account(1));
    }

    [Fact]
    public void RemoveMember_OfAnUnknownAccountOrTwice_IsNotFound()
    {
        var laundry = NewLaundryWithMembers();

        AssertError(laundry.RemoveMember(Account(99)), "member-not-found", ErrorType.NotFound);
        Assert.True(laundry.RemoveMember(Account(3)).IsSuccess);
        AssertError(laundry.RemoveMember(Account(3)), "member-not-found", ErrorType.NotFound);

        Assert.Equal(2, laundry.Version);
    }

    [Fact]
    public void AMemberCanBeAddedAgainAfterItWasRemoved()
    {
        var laundry = NewLaundryWithMembers();
        laundry.RemoveMember(Account(3));

        Assert.True(laundry.AddMember(Account(3), LaundryRole.Technician, Now.AddDays(1)).IsSuccess);

        Assert.Equal(LaundryRole.Technician, RoleOf(laundry, 3));
        Assert.Equal(2, laundry.Version);
    }

    [Fact]
    public void EveryRealChange_RaisesTheVersionByOne()
    {
        var laundry = NewLaundryWithMembers();

        laundry.ChangeRole(Account(3), LaundryRole.Technician);
        laundry.ChangeRole(Account(3), LaundryRole.Technician);
        laundry.RemoveMember(Account(4));
        laundry.RemoveMember(Account(4));
        laundry.ChangeRole(Account(2), LaundryRole.Resident);

        Assert.Equal(4, laundry.Version);
    }
}
