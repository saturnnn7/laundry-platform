using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Domain;

namespace Laundry.Resources.Application;

public sealed record ListProgramsQuery(Guid CallerId, Guid LaundryId, string? Kind, string? Cursor, int? Limit);

public sealed class ListProgramsHandler(LaundryReadAccess access, IProgramQueries queries)
{
    // Access first: a caller who may not read the laundry learns nothing from the input checks.
    // Then the input in a fixed order: kind, limit, cursor.
    public async Task<Result<ProgramPage>> HandleAsync(ListProgramsQuery query, CancellationToken cancellationToken)
    {
        if (!await access.CanReadAsync(query.LaundryId, query.CallerId, cancellationToken))
        {
            return MachineErrors.LaundryNotFound;
        }

        MachineKind? kind = null;
        if (query.Kind is not null)
        {
            var parsed = ProgramFormats.ParseKind(query.Kind);
            if (parsed.IsFailure)
            {
                return parsed.Error;
            }

            kind = parsed.Value;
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
        var rows = await queries.ListAsync(query.LaundryId, kind, after.Value, limit.Value + 1, cancellationToken);
        var page = rows.Take(limit.Value).ToList();
        var next = rows.Count > limit.Value ? GuidCursor.Encode(page[^1].Id) : null;
        return new ProgramPage([.. page.Select(r => new ProgramView(r.Key, r.Kind, r.Name, r.Minutes))], next);
    }
}
