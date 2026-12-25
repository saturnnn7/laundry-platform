using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Domain;

namespace Laundry.Resources.Application;

// Name null leaves the name as it is; an empty or blank text removes it. DeviceIdSent and KindSent
// tell whether the body had those fields: they cannot be changed, so sending either is refused.
public sealed record UpdateMachineCommand(Guid CallerId, Guid MachineId, string? Name, bool DeviceIdSent, bool KindSent);

public sealed class UpdateMachineHandler(
    LaundryAdminAccess access,
    IMachineRepository machines,
    IResourcesUnitOfWork unitOfWork)
{
    // The order of the checks is fixed: 1 machine not found (also a machine of a laundry that is
    // missing or hidden from the caller), 2 admin required, 3 the input.
    public async Task<Result<MachineView>> HandleAsync(UpdateMachineCommand command, CancellationToken cancellationToken)
    {
        var machine = await machines.FindByIdAsync(new MachineId(command.MachineId), cancellationToken);
        if (machine is null)
        {
            return MachineErrors.MachineNotFound;
        }

        var allowed = await access.RequireAdminAsync(machine.LocationId, command.CallerId, MachineErrors.MachineNotFound, cancellationToken);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        if (command.DeviceIdSent || command.KindSent)
        {
            return MachineErrors.FieldImmutable;
        }

        if (command.Name is not null)
        {
            var renamed = machine.Rename(command.Name);
            if (renamed.IsFailure)
            {
                return renamed.Error;
            }

            var saved = await unitOfWork.CommitAsync(cancellationToken);
            if (saved.IsFailure)
            {
                return saved.Error;
            }
        }

        return MachineView.From(machine);
    }
}
