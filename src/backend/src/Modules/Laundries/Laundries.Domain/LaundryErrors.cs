using Laundry.BuildingBlocks.Domain;

namespace Laundry.Laundries.Domain;

public static class LaundryErrors
{
    public static readonly Error NameInvalid =
        Error.Validation("laundry-name-invalid", $"The laundry name must have 1 to {Laundry.NameMaxLength} characters.");

    public static readonly Error CityInvalid =
        Error.Validation("laundry-city-invalid", $"The city must have 1 to {Laundry.CityMaxLength} characters.");

    public static readonly Error TimeZoneInvalid =
        Error.Validation("laundry-time-zone-invalid", "The time zone must be an IANA id such as Europe/Warsaw, spelled exactly.");

    public static readonly Error CurrencyInvalid =
        Error.Validation("laundry-currency-invalid", "The currency must be three letters A to Z.");

    public static readonly Error HoursInvalid =
        Error.Validation("laundry-hours-invalid", "The laundry must open before it closes on the same day.");

    public static readonly Error HoursNotWholeMinutes =
        Error.Validation("laundry-hours-not-whole-minutes", "The opening and closing times must be whole minutes.");

    public static readonly Error VisibilityInvalid =
        Error.Validation("laundry-visibility-invalid", "The visibility is not known.");

    public static readonly Error AccountInvalid =
        Error.Validation("account-invalid", "The account id must not be empty.");

    public static readonly Error LaundryIdInvalid =
        Error.Validation("laundry-id-invalid", "The laundry id must not be empty.");

    public static readonly Error RoleInvalid =
        Error.Validation("role-invalid", "The role is not known.");

    public static readonly Error MemberNotFound =
        Error.NotFound("member-not-found", "The account is not a member of this laundry.");

    public static readonly Error AlreadyMember =
        Error.Conflict("already-member", "The account is already a member of this laundry.");

    public static readonly Error LastAdmin =
        Error.Conflict("last-admin", "A laundry must keep at least one admin.");

    public static readonly Error InviteLaundryInvalid =
        Error.Validation("invite-laundry-invalid", "The laundry id must not be empty.");

    public static readonly Error InviteCodeHashInvalid =
        Error.Validation("invite-code-hash-invalid", $"The code hash must have 1 to {Invite.CodeHashMaxLength} characters and no spaces.");

    public static readonly Error InviteRoleInvalid =
        Error.Validation("invite-role-invalid", "An invite can give the role Resident or Technician only.");

    public static readonly Error InviteMaxUsesInvalid =
        Error.Validation("invite-max-uses-invalid", $"The number of uses must be from {Invite.MaxUsesMin} to {Invite.MaxUsesMax}.");

    public static readonly Error InviteExpiryInvalid =
        Error.Validation("invite-expiry-invalid", $"The invite must expire after now and at most {Invite.MaxLifetimeDays} days from now.");
}
