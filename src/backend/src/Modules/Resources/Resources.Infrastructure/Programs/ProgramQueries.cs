using Laundry.Resources.Application;
using Laundry.Resources.Domain;
using Laundry.Resources.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Laundry.Resources.Infrastructure.Programs;

// A query: it reads straight from the database and loads no aggregate.
internal sealed class ProgramQueries(ResourcesDbContext context) : IProgramQueries
{
    public async Task<IReadOnlyList<ProgramRow>> ListAsync(
        Guid laundryId, MachineKind? kind, Guid? afterId, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        // The id is a converted type with no ordering operators, so the cursor test is plain SQL.
        // Both the test and the ORDER BY compare uuid values in the database.
        var programs = afterId is { } after
            ? context.Programs.FromSql($"SELECT * FROM resources.programs WHERE \"Id\" > {after}")
            : context.Programs;

        var query = programs.AsNoTracking().Where(p => p.LocationId == laundryId);
        if (kind is { } wanted)
        {
            query = query.Where(p => p.Kind == wanted);
        }

        var rows = await query
            .OrderBy(p => p.Id)
            .Take(limit)
            .Select(p => new Row(p.Id, p.Key, p.Kind, p.Name, p.Minutes))
            .ToListAsync(cancellationToken);

        return rows.Select(r => new ProgramRow(r.Id.Value, r.Key, r.Kind, r.Name, r.Minutes)).ToList();
    }

    private sealed record Row(ProgramId Id, string Key, MachineKind Kind, string Name, int Minutes);
}
