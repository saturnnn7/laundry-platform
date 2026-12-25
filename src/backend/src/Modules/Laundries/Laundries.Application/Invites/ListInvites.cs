using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

public sealed record ListInvitesQuery(AccountId Caller, Guid LaundryId, string? Cursor, int? Limit);

public sealed class ListInvitesHandler(ILaundryQueries queries, TimeProvider timeProvider)
{
    // The order of the checks is fixed: 1 not found (also a Private laundry of someone else),
    // 2 admin required, 3 the limit and the cursor. Oldest first. The cursor is the id of the last
    // invite of the previous page. Revoked and expired invites stay in the list.
    public async Task<Result<InvitesPage>> HandleAsync(ListInvitesQuery query, CancellationToken cancellationToken)
    {
        var laundryId = new LaundryId(query.LaundryId);
        var view = await queries.FindAsync(laundryId, query.Caller, cancellationToken);
        if (view is null || !LaundryAccess.CanSee(view.Visibility, view.Role))
        {
            return LaundryRequestErrors.NotFound;
        }

        if (!LaundryAccess.CanManage(view.Role))
        {
            return LaundryRequestErrors.AdminRequired;
        }

        var limit = Paging.ResolveLimit(query.Limit);
        if (limit.IsFailure)
        {
            return limit.Error;
        }

        var after = Paging.ResolveCursor(query.Cursor);
        if (after.IsFailure)
        {
            return after.Error;
        }

        // One more than the limit tells whether another page exists.
        var rows = await queries.ListInvitesAsync(laundryId, after.Value, limit.Value + 1, cancellationToken);
        var now = timeProvider.GetUtcNow();
        var page = rows.Take(limit.Value).ToList();
        var items = page
            .Select(r => new InviteView(
                r.Id,
                r.Role,
                r.MaxUses,
                r.UsedCount,
                r.ExpiresAt,
                Invite.StateOf(r.RevokedAt, r.UsedCount, r.MaxUses, r.ExpiresAt, now),
                r.CreatedAt))
            .ToList();
        var next = rows.Count > limit.Value ? GuidCursor.Encode(page[^1].Id) : null;
        return new InvitesPage(items, next);
    }
}
