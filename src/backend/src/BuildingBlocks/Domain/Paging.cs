namespace Laundry.BuildingBlocks.Domain;

// The rules of a page request that every cursor list shares: limit 1 to 100 (default 50) and an
// opaque cursor made by GuidCursor.
public static class Paging
{
    public const int DefaultLimit = 50;
    public const int MinLimit = 1;
    public const int MaxLimit = 100;

    public static readonly Error InvalidLimit =
        Error.Validation("invalid-limit", $"The limit must be between {MinLimit} and {MaxLimit}.");

    public static readonly Error InvalidCursor =
        Error.Validation("invalid-cursor", "The cursor is not valid.");

    public static Result<int> ResolveLimit(int? limit)
    {
        var value = limit ?? DefaultLimit;
        if (value is < MinLimit or > MaxLimit)
        {
            return InvalidLimit;
        }

        return value;
    }

    // No cursor means the first page. An empty text is not a cursor.
    public static Result<Guid?> ResolveCursor(string? cursor)
    {
        if (cursor is null)
        {
            return (Guid?)null;
        }

        if (!GuidCursor.TryDecode(cursor, out var id))
        {
            return InvalidCursor;
        }

        return (Guid?)id;
    }
}
