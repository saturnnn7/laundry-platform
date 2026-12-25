using Laundry.Laundries.Domain;
using static Laundry.Tests.Laundries.Domain.LaundryData;

namespace Laundry.Tests.Laundries.Domain;

public class LaundryAccessTests
{
    [Theory]
    [InlineData(Visibility.Public, null, true)]
    [InlineData(Visibility.Public, LaundryRole.Resident, true)]
    [InlineData(Visibility.Public, LaundryRole.Technician, true)]
    [InlineData(Visibility.Public, LaundryRole.Admin, true)]
    [InlineData(Visibility.Private, null, false)]
    [InlineData(Visibility.Private, LaundryRole.Resident, true)]
    [InlineData(Visibility.Private, LaundryRole.Technician, true)]
    [InlineData(Visibility.Private, LaundryRole.Admin, true)]
    public void CanSee_PublicToEveryone_PrivateOnlyToMembers(Visibility visibility, LaundryRole? role, bool expected) =>
        Assert.Equal(expected, LaundryAccess.CanSee(visibility, role));

    [Theory]
    [InlineData(null, false)]
    [InlineData(LaundryRole.Resident, false)]
    [InlineData(LaundryRole.Technician, false)]
    [InlineData(LaundryRole.Admin, true)]
    public void CanManage_OnlyAnAdmin(LaundryRole? role, bool expected) =>
        Assert.Equal(expected, LaundryAccess.CanManage(role));

    [Fact]
    public void RoleOf_GivesTheRoleOfAMemberAndNullForAnyoneElse()
    {
        var laundry = NewLaundryWithMembers();

        Assert.Equal(LaundryRole.Admin, laundry.RoleOf(Account(1)));
        Assert.Equal(LaundryRole.Resident, laundry.RoleOf(Account(3)));
        Assert.Equal(LaundryRole.Technician, laundry.RoleOf(Account(4)));
        Assert.Null(laundry.RoleOf(Account(99)));
    }

    [Fact]
    public void RoleOf_FollowsRoleChangesAndRemovals()
    {
        var laundry = NewLaundryWithMembers();

        laundry.ChangeRole(Account(3), LaundryRole.Admin);
        laundry.RemoveMember(Account(4));

        Assert.Equal(LaundryRole.Admin, laundry.RoleOf(Account(3)));
        Assert.Null(laundry.RoleOf(Account(4)));
    }
}
