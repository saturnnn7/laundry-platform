using Laundry.Laundries.Domain;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Laundries.Application;

// A laundry as a caller sees it. Role is the role of the caller, or null for a non-member.
public sealed record LaundryView(
    Guid Id,
    string Name,
    string City,
    string TimeZoneId,
    string Currency,
    TimeOnly OpensAt,
    TimeOnly ClosesAt,
    Visibility Visibility,
    DateTimeOffset CreatedAt,
    LaundryRole? Role)
{
    public static LaundryView From(LaundryAggregate laundry, LaundryRole? role) => new(
        laundry.Id.Value,
        laundry.Name,
        laundry.City,
        laundry.TimeZoneId,
        laundry.Currency,
        laundry.OpensAt,
        laundry.ClosesAt,
        laundry.Visibility,
        laundry.CreatedAt,
        role);
}

// One row of the list of the laundries of the caller.
public sealed record MyLaundryView(Guid Id, string Name, string City, Visibility Visibility, LaundryRole Role);

public sealed record MyLaundriesPage(IReadOnlyList<MyLaundryView> Items, string? NextCursor);

// One member of a laundry. Email is null when Identity does not know the account.
public sealed record MemberView(Guid AccountId, string? Email, LaundryRole Role, DateTimeOffset JoinedAt);

public sealed record MembersPage(IReadOnlyList<MemberView> Items, string? NextCursor);

// A member as the database holds it, before the email is added.
public sealed record MemberRow(Guid AccountId, LaundryRole Role, DateTimeOffset JoinedAt);
