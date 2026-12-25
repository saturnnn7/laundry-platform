using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

// The read side. It reads straight from the database and loads no aggregate.
public interface ILaundryQueries
{
    // The laundry with the role of the caller in it, or null when there is no such laundry.
    // It does not check visibility: that is the job of the handler.
    Task<LaundryView?> FindAsync(LaundryId id, AccountId caller, CancellationToken cancellationToken);

    // The laundries the caller is a member of, ordered by laundry id, the ones after afterLaundryId.
    Task<IReadOnlyList<MyLaundryView>> ListMineAsync(
        AccountId caller, Guid? afterLaundryId, int limit, CancellationToken cancellationToken);

    // The Public laundries, ordered by laundry id, the ones after afterLaundryId. A null filter means
    // no filter. A filter is plain text: it matches a part of the value, ignoring case, and the
    // characters %, _ and backslash match only themselves. Both filters together mean AND.
    Task<IReadOnlyList<PublicLaundryView>> ListPublicAsync(
        string? name, string? city, Guid? afterLaundryId, int limit, CancellationToken cancellationToken);

    // The members of one laundry, ordered by account id, the ones after afterAccountId.
    Task<IReadOnlyList<MemberRow>> ListMembersAsync(
        LaundryId laundryId, Guid? afterAccountId, int limit, CancellationToken cancellationToken);

    // The invites of one laundry, oldest first (ordered by invite id, which starts with the creation
    // time), the ones after afterInviteId. The hash of the code is not read.
    Task<IReadOnlyList<InviteRow>> ListInvitesAsync(
        LaundryId laundryId, Guid? afterInviteId, int limit, CancellationToken cancellationToken);
}
