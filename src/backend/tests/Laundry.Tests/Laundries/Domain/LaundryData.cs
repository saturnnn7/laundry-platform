using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Tests.Laundries.Domain;

// Shared values and builders for the Laundries tests.
internal static class LaundryData
{
    public static readonly DateTimeOffset Now = new(2027, 1, 10, 12, 0, 0, TimeSpan.Zero);

    public static readonly TimeOnly Opens = new(8, 0);

    public static readonly TimeOnly Closes = new(22, 0);

    public static AccountId Account(int number) => new(Guid.Parse($"00000000-0000-0000-0000-{number:D12}"));

    public static Result<LaundryAggregate> TryCreate(
        AccountId? creator = null,
        string? name = "Campus Laundry",
        string? city = "Warsaw",
        string? timeZoneId = "Europe/Warsaw",
        string? currency = "PLN",
        TimeOnly? opensAt = null,
        TimeOnly? closesAt = null,
        Visibility visibility = Visibility.Public,
        DateTimeOffset? now = null,
        LaundryId? id = null) =>
        LaundryAggregate.Create(
            creator ?? Account(1),
            name,
            city,
            timeZoneId,
            currency,
            opensAt ?? Opens,
            closesAt ?? Closes,
            visibility,
            now ?? Now,
            id);

    // A laundry with the default values. Account 1 is its Admin.
    public static LaundryAggregate NewLaundry() => TryCreate().Value;

    // Account 1 and account 2 are Admins, account 3 is a Resident, account 4 a Technician.
    public static LaundryAggregate NewLaundryWithMembers()
    {
        var laundry = NewLaundry();
        Assert.True(laundry.AddMember(Account(2), LaundryRole.Admin, Now).IsSuccess);
        Assert.True(laundry.AddMember(Account(3), LaundryRole.Resident, Now).IsSuccess);
        Assert.True(laundry.AddMember(Account(4), LaundryRole.Technician, Now).IsSuccess);
        return laundry;
    }

    public static Result<Invite> TryCreateInvite(
        LaundryId? laundryId = null,
        string? codeHash = "hash-1",
        LaundryRole role = LaundryRole.Resident,
        int maxUses = 5,
        DateTimeOffset? expiresAt = null,
        DateTimeOffset? now = null)
    {
        var at = now ?? Now;
        return Invite.Create(
            laundryId ?? new LaundryId(Guid.Parse("11111111-1111-1111-1111-111111111111")),
            codeHash,
            role,
            maxUses,
            expiresAt ?? at.AddDays(7),
            at);
    }

    public static Invite NewInvite() => TryCreateInvite().Value;

    public static void AssertError(Result result, string code, ErrorType type)
    {
        Assert.True(result.IsFailure);
        Assert.Equal(code, result.Error.Code);
        Assert.Equal(type, result.Error.Type);
    }
}
