using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Contracts;
using Laundry.Telemetry.Application.Storage;

namespace Laundry.Telemetry.Application.Machines;

public sealed record ListLocationMachinesQuery(Guid CallerId, Guid LocationId, string? Cursor, int? Limit);

public sealed class ListLocationMachinesHandler(
    IMachineCatalog catalog,
    LocationAccess access,
    IMachineStateReader states,
    TimeProvider timeProvider)
{
    public const int DefaultLimit = 50;
    public const int MinLimit = 1;
    public const int MaxLimit = 100;

    public async Task<Result<MachinePage>> HandleAsync(ListLocationMachinesQuery query, CancellationToken cancellationToken)
    {
        // Access first: a caller who may not read the laundry learns nothing from the input checks.
        if (!await access.CanReadAsync(query.LocationId, query.CallerId, cancellationToken))
        {
            return MachineErrors.LocationNotFound;
        }

        var limit = query.Limit ?? DefaultLimit;
        if (limit is < MinLimit or > MaxLimit)
        {
            return MachineErrors.InvalidLimit;
        }

        Guid? after = null;
        if (query.Cursor is not null)
        {
            if (!MachineCursor.TryDecode(query.Cursor, out var id))
            {
                return MachineErrors.InvalidCursor;
            }

            after = id;
        }

        // One more than the limit tells whether another page exists.
        var machines = await catalog.ListByLocationAsync(query.LocationId, after, limit + 1, cancellationToken);

        var hasMore = machines.Count > limit;
        var page = machines.Take(limit).ToList();
        if (page.Count == 0)
        {
            return new MachinePage([], null);
        }

        var found = await states.GetByIdsAsync([.. page.Select(m => m.MachineId)], cancellationToken);
        var now = timeProvider.GetUtcNow();
        var items = page
            .Select(m => MachineStatusMapper.ToView(m, found.GetValueOrDefault(m.MachineId), now))
            .ToList();

        return new MachinePage(items, hasMore ? MachineCursor.Encode(page[^1].MachineId) : null);
    }
}
