using Laundry.BuildingBlocks.Domain;

namespace Laundry.Laundries.Application;

public static class LaundryRequestErrors
{
    // Also the answer for a Private laundry the caller is not a member of. It must look the same.
    public static readonly Error NotFound =
        Error.NotFound("laundry-not-found", "The laundry was not found.");

    public static readonly Error AdminRequired =
        Error.Forbidden("laundry-admin-required", "Only an admin of the laundry can do this.");

    public static readonly Error ConcurrentUpdate =
        Error.Conflict("concurrent-update", "The laundry was changed by someone else. Read it again and retry.");

    public static readonly Error InviteNotFound =
        Error.NotFound("invite-not-found", "The invite was not found in this laundry.");

    public static readonly Error ExpiresAtFormatInvalid =
        Error.Validation("invite-expires-at-format-invalid", "The expiry must be an ISO-8601 time with Z or an offset, for example 2027-01-20T12:00:00Z.");

    public static readonly Error InviteCodeRequired =
        Error.Validation("invite-code-required", "The invite code is required.");

    public static readonly Error InvalidFilter =
        Error.Validation("invalid-filter", "A filter must be at most 100 characters and must not contain control characters.");

    public static readonly Error TimeFormatInvalid =
        Error.Validation("laundry-time-format-invalid", "A time must be written as HH:mm, for example 08:30.");
}
