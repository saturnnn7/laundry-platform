using System.Security.Claims;
using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Api.Http;

// The JSON shapes. Enums are lowercase text, times of day are "HH:mm" and instants are UTC with a Z.
internal sealed record LaundryRequest(
    string? Name,
    string? City,
    string? TimeZone,
    string? Currency,
    string? OpensAt,
    string? ClosesAt,
    string? Visibility);

internal sealed record LaundryResponse(
    Guid Id,
    string Name,
    string City,
    string TimeZone,
    string Currency,
    string OpensAt,
    string ClosesAt,
    string Visibility,
    DateTime CreatedAt,
    string? Role)
{
    public static LaundryResponse From(LaundryView view) => new(
        view.Id,
        view.Name,
        view.City,
        view.TimeZoneId,
        view.Currency,
        LaundryFormats.FormatTime(view.OpensAt),
        LaundryFormats.FormatTime(view.ClosesAt),
        LaundryFormats.Format(view.Visibility),
        view.CreatedAt.UtcDateTime,
        view.Role is { } role ? LaundryFormats.Format(role) : null);
}

internal sealed record MyLaundryResponse(Guid Id, string Name, string City, string Visibility, string Role)
{
    public static MyLaundryResponse From(MyLaundryView view) => new(
        view.Id,
        view.Name,
        view.City,
        LaundryFormats.Format(view.Visibility),
        LaundryFormats.Format(view.Role));
}

internal sealed record PublicLaundryResponse(
    Guid Id, string Name, string City, string TimeZone, string Currency, string OpensAt, string ClosesAt)
{
    public static PublicLaundryResponse From(PublicLaundryView view) => new(
        view.Id,
        view.Name,
        view.City,
        view.TimeZoneId,
        view.Currency,
        LaundryFormats.FormatTime(view.OpensAt),
        LaundryFormats.FormatTime(view.ClosesAt));
}

internal sealed record PublicLaundriesResponse(IReadOnlyList<PublicLaundryResponse> Items, string? NextCursor);

internal sealed record MyLaundriesResponse(IReadOnlyList<MyLaundryResponse> Items, string? NextCursor);

internal sealed record MemberRoleRequest(string? Role);

internal sealed record MemberResponse(Guid AccountId, string? Email, string Role, DateTime JoinedAt)
{
    public static MemberResponse From(MemberView view) => new(
        view.AccountId,
        view.Email,
        LaundryFormats.Format(view.Role),
        view.JoinedAt.UtcDateTime);
}

internal sealed record MembersResponse(IReadOnlyList<MemberResponse> Items, string? NextCursor);

internal sealed record InviteRequest(string? Role, int? MaxUses, string? ExpiresAt);

internal sealed record InviteResponse(
    Guid Id,
    string Role,
    int MaxUses,
    int Uses,
    DateTime ExpiresAt,
    string State,
    DateTime CreatedAt)
{
    public static InviteResponse From(InviteView view) => new(
        view.Id,
        LaundryFormats.Format(view.Role),
        view.MaxUses,
        view.Uses,
        view.ExpiresAt.UtcDateTime,
        LaundryFormats.Format(view.State),
        view.CreatedAt.UtcDateTime);
}

// The answer to the creation: the code is in this answer only. The fields keep the order id, code, ...
internal sealed record CreatedInviteResponse(
    Guid Id,
    string Code,
    string Role,
    int MaxUses,
    int Uses,
    DateTime ExpiresAt,
    string State,
    DateTime CreatedAt)
{
    public static CreatedInviteResponse From(CreatedInviteView view) => new(
        view.Invite.Id,
        view.Code,
        LaundryFormats.Format(view.Invite.Role),
        view.Invite.MaxUses,
        view.Invite.Uses,
        view.Invite.ExpiresAt.UtcDateTime,
        LaundryFormats.Format(view.Invite.State),
        view.Invite.CreatedAt.UtcDateTime);
}

internal sealed record JoinRequest(string? Code);

internal sealed record InvitesResponse(IReadOnlyList<InviteResponse> Items, string? NextCursor);

internal static class CallerExtensions
{
    // The caller is always the account of the token, never a value from the request.
    public static bool TryGetAccountId(this ClaimsPrincipal user, out AccountId accountId)
    {
        accountId = default;
        if (!Guid.TryParse(user.FindFirst("sub")?.Value, out var id) || id == Guid.Empty)
        {
            return false;
        }

        accountId = new AccountId(id);
        return true;
    }
}
