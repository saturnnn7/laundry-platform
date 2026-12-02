using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Domain;
using Laundry.Telemetry.Infrastructure.Persistence;

namespace Laundry.Telemetry.Infrastructure.Storage;

internal sealed class MachineStateRepository(TelemetryDbContext context) : IMachineStateRepository
{
    // FindAsync looks at the tracked entities first, then at the database.
    public async Task<MachineState?> FindAsync(Guid machineId, CancellationToken cancellationToken) =>
        await context.MachineStates.FindAsync([machineId], cancellationToken);

    public void Add(MachineState state) => context.MachineStates.Add(state);
}
