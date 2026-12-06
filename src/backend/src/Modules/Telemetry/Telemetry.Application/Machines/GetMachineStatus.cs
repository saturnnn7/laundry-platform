using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Contracts;
using Laundry.Telemetry.Application.Storage;

namespace Laundry.Telemetry.Application.Machines;

public sealed record GetMachineStatusQuery(Guid MachineId);

public sealed class GetMachineStatusHandler(
    IMachineCatalog catalog,
    IMachineStateReader states,
    TimeProvider timeProvider)
{
    public async Task<Result<MachineStatusView>> HandleAsync(GetMachineStatusQuery query, CancellationToken cancellationToken)
    {
        var machine = await catalog.FindByIdAsync(query.MachineId, cancellationToken);
        if (machine is null)
        {
            return MachineErrors.MachineNotFound;
        }

        var found = await states.GetByIdsAsync([machine.MachineId], cancellationToken);
        found.TryGetValue(machine.MachineId, out var state);
        return MachineStatusMapper.ToView(machine, state, timeProvider.GetUtcNow());
    }
}
