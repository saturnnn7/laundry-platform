using Laundry.Resources.Contracts;
using Laundry.Resources.Domain;
using Laundry.Resources.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using ContractsKind = Laundry.Resources.Contracts.MachineKind;
using DomainKind = Laundry.Resources.Domain.MachineKind;

namespace Laundry.Resources.Infrastructure.Machines;

// A query: it reads straight from the database and loads no aggregate.
internal sealed class MachineCatalog(ResourcesDbContext context) : IMachineCatalog
{
    public async Task<MachineDetails?> FindByIdAsync(Guid machineId, CancellationToken cancellationToken)
    {
        var id = new MachineId(machineId);
        var row = await context.Machines
            .AsNoTracking()
            .Where(m => m.Id == id)
            .Select(m => new Row(m.Id, m.LocationId, m.DeviceId, m.Name, m.Kind))
            .FirstOrDefaultAsync(cancellationToken);

        return row is null ? null : ToDetails(row);
    }

    public async Task<IReadOnlyList<MachineDetails>> ListByLocationAsync(
        Guid locationId, Guid? afterMachineId, int limit, CancellationToken cancellationToken)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(limit, 1);

        // The id is a converted type with no ordering operators, so the cursor test is plain SQL.
        // Both the test and the ORDER BY compare uuid values in the database.
        var machines = afterMachineId is { } after
            ? context.Machines.FromSql($"SELECT * FROM resources.machines WHERE \"Id\" > {after}")
            : context.Machines;

        var rows = await machines
            .AsNoTracking()
            .Where(m => m.LocationId == locationId)
            .OrderBy(m => m.Id)
            .Take(limit)
            .Select(m => new Row(m.Id, m.LocationId, m.DeviceId, m.Name, m.Kind))
            .ToListAsync(cancellationToken);

        return rows.Select(ToDetails).ToList();
    }

    private static MachineDetails ToDetails(Row row) => new(
        row.Id.Value,
        row.LocationId,
        row.DeviceId.Value,
        row.Name,
        row.Kind switch
        {
            DomainKind.Washer => ContractsKind.Washer,
            DomainKind.Dryer => ContractsKind.Dryer,
            _ => throw new InvalidOperationException($"Unknown machine kind {row.Kind}."),
        });

    private sealed record Row(MachineId Id, Guid LocationId, DeviceId DeviceId, string? Name, DomainKind Kind);
}
