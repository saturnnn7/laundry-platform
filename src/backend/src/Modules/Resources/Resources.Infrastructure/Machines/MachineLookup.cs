using Laundry.Resources.Contracts;
using Laundry.Resources.Domain;
using Laundry.Resources.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using ContractsKind = Laundry.Resources.Contracts.MachineKind;
using DomainKind = Laundry.Resources.Domain.MachineKind;

namespace Laundry.Resources.Infrastructure.Machines;

internal sealed class MachineLookup(ResourcesDbContext context) : IMachineLookup
{
    public async Task<MachineRef?> FindByDeviceIdAsync(string deviceId, CancellationToken ct)
    {
        var parsed = DeviceId.Create(deviceId);
        if (parsed.IsFailure)
        {
            return null;
        }

        var key = parsed.Value;
        var row = await context.Machines
            .AsNoTracking()
            .Where(m => m.DeviceId == key)
            .Select(m => new { m.Id, m.LocationId, m.Kind })
            .FirstOrDefaultAsync(ct);

        return row is null ? null : new MachineRef(row.Id.Value, row.LocationId, deviceId, ToContracts(row.Kind));
    }

    private static ContractsKind ToContracts(DomainKind kind) => kind switch
    {
        DomainKind.Washer => ContractsKind.Washer,
        DomainKind.Dryer => ContractsKind.Dryer,
        _ => throw new InvalidOperationException($"Unknown machine kind {kind}."),
    };
}
