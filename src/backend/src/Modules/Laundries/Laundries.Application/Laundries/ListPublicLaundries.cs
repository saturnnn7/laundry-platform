using Laundry.BuildingBlocks.Domain;

namespace Laundry.Laundries.Application;

// The catalog: Public laundries only, for any signed-in account. Name and City are optional text
// filters: a case-insensitive partial match, both together with AND.
public sealed record ListPublicLaundriesQuery(string? Name, string? City, string? Cursor, int? Limit);

public sealed class ListPublicLaundriesHandler(ILaundryQueries queries)
{
    // Ordered by laundry id. The cursor is the id of the last laundry of the previous page.
    public async Task<Result<PublicLaundriesPage>> HandleAsync(ListPublicLaundriesQuery query, CancellationToken cancellationToken)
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

        var name = CatalogFilter.Normalize(query.Name);
        if (name.IsFailure)
        {
            return name.Error;
        }

        var city = CatalogFilter.Normalize(query.City);
        if (city.IsFailure)
        {
            return city.Error;
        }

        // One more than the limit tells whether another page exists.
        var rows = await queries.ListPublicAsync(name.Value, city.Value, after.Value, limit.Value + 1, cancellationToken);
        var page = rows.Take(limit.Value).ToList();
        var next = rows.Count > limit.Value ? GuidCursor.Encode(page[^1].Id) : null;
        return new PublicLaundriesPage(page, next);
    }
}

// The rules of a catalog filter. The text is trimmed first; a blank filter is no filter.
public static class CatalogFilter
{
    public const int MaxLength = 100;

    public static Result<string?> Normalize(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return (string?)null;
        }

        if (text.Length > MaxLength || text.Any(char.IsControl))
        {
            return LaundryRequestErrors.InvalidFilter;
        }

        return text;
    }
}
