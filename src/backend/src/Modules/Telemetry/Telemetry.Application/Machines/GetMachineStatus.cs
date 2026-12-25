using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Contracts;
using Laundry.Telemetry.Application.Storage;

namespace Laundry.Telemetry.Application.Machines;

public sealed record GetMachineStatusQuery(Guid CallerId, Guid MachineId);

public sealed class GetMachineStatusHandler(
    IMachineCatalog catalog,
    LocationAccess access,
    IMachineStateReader states,
    TimeProvider timeProvider)
{
    public async Task<Result<MachineStatusView>> HandleAsync(GetMachineStatusQuery query, CancellationToken cancellationToken)
    {
        var machine = await catalog.FindByIdAsync(query.MachineId, cancellationToken);

        // A machine of a laundry the caller may not read answers like a machine that is not there.
        if (machine is null || !await access.CanReadAsync(machine.LocationId, query.CallerId, cancellationToken))
        {
            return MachineErrors.MachineNotFound;
        }

        var found = await states.GetByIdsAsync([machine.MachineId], cancellationToken);
        found.TryGetValue(machine.MachineId, out var state);
        return MachineStatusMapper.ToView(machine, state, timeProvider.GetUtcNow());
    }
}
