using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Domain;
using Laundry.Telemetry.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Laundry.Telemetry.Infrastructure.Storage;

internal sealed class MachineStateReader(TelemetryDbContext context) : IMachineStateReader
{
    public async Task<IReadOnlyDictionary<Guid, MachineState>> GetByIdsAsync(
        IReadOnlyCollection<Guid> machineIds, CancellationToken cancellationToken)
    {
        if (machineIds.Count == 0)
        {
            return new Dictionary<Guid, MachineState>();
        }

        var ids = machineIds.ToArray();
        var states = await context.MachineStates
            .AsNoTracking()
            .Where(s => ids.Contains(s.MachineId))
            .ToListAsync(cancellationToken);

        return states.ToDictionary(s => s.MachineId);
    }
}
