using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Contracts;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

public sealed record ListMembersQuery(AccountId Caller, Guid LaundryId, string? Cursor, int? Limit);

public sealed class ListMembersHandler(ILaundryQueries queries, IAccountEmails accountEmails)
{
    // The order of the checks is fixed: 1 not found (also a Private laundry of someone else),
    // 2 admin required, 3 the limit and the cursor. Ordered by account id; the cursor is the
    // account id of the last member of the previous page.
    public async Task<Result<MembersPage>> HandleAsync(ListMembersQuery query, CancellationToken cancellationToken)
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
        var rows = await queries.ListMembersAsync(laundryId, after.Value, limit.Value + 1, cancellationToken);
        var page = rows.Take(limit.Value).ToList();
        var emails = await accountEmails.GetEmailsAsync([.. page.Select(r => r.AccountId)], cancellationToken);
        var items = page
            .Select(r => new MemberView(r.AccountId, emails.GetValueOrDefault(r.AccountId), r.Role, r.JoinedAt))
            .ToList();
        var next = rows.Count > limit.Value ? GuidCursor.Encode(page[^1].AccountId) : null;
        return new MembersPage(items, next);
    }
}
