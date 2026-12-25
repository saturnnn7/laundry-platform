using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Domain;

namespace Laundry.Resources.Application;

public sealed record DeleteMachineCommand(Guid CallerId, Guid MachineId);

// A hard delete. Only the machine row goes: the data of the Telemetry module is not touched.
public sealed class DeleteMachineHandler(
    LaundryAdminAccess access,
    IMachineRepository machines,
    IResourcesUnitOfWork unitOfWork)
{
    // The order of the checks is fixed: 1 machine not found (also a machine of a laundry that is
    // missing or hidden from the caller), 2 admin required. A second delete of the same machine
    // is a 404.
    public async Task<Result> HandleAsync(DeleteMachineCommand command, CancellationToken cancellationToken)
    {
        var machine = await machines.FindByIdAsync(new MachineId(command.MachineId), cancellationToken);
        if (machine is null)
        {
            return Result.Failure(MachineErrors.MachineNotFound);
        }

        var allowed = await access.RequireAdminAsync(machine.LocationId, command.CallerId, MachineErrors.MachineNotFound, cancellationToken);
        if (allowed.IsFailure)
        {
            return allowed;
        }

        machines.Remove(machine);
        return await unitOfWork.CommitAsync(cancellationToken);
    }
}
