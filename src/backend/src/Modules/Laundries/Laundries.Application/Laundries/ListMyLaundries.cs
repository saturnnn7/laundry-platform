using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

public sealed record ListMyLaundriesQuery(AccountId Caller, string? Cursor, int? Limit);

public sealed class ListMyLaundriesHandler(ILaundryQueries queries)
{
    // Ordered by laundry id. The cursor is the id of the last laundry of the previous page.
    public async Task<Result<MyLaundriesPage>> HandleAsync(ListMyLaundriesQuery query, CancellationToken cancellationToken)
    {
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
        var rows = await queries.ListMineAsync(query.Caller, after.Value, limit.Value + 1, cancellationToken);
        var page = rows.Take(limit.Value).ToList();
        var next = rows.Count > limit.Value ? GuidCursor.Encode(page[^1].Id) : null;
        return new MyLaundriesPage(page, next);
    }
}
