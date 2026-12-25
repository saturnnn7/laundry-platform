using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Domain;

namespace Laundry.Resources.Application;

public sealed record RegisterMachineCommand(Guid CallerId, Guid LaundryId, string? DeviceId, string? Kind, string? Name);

public sealed class RegisterMachineHandler(
    LaundryAdminAccess access,
    IMachineRepository machines,
    IResourcesUnitOfWork unitOfWork)
{
    // The order of the checks is fixed: 1 laundry not found (also a Private laundry of someone
    // else), 2 admin required, 3 the input: device id, kind, name, 4 the device id is taken. The
    // database decides the last one, so two requests at the same time cannot both succeed.
    public async Task<Result<MachineView>> HandleAsync(RegisterMachineCommand command, CancellationToken cancellationToken)
    {
        var allowed = await access.RequireAdminAsync(command.LaundryId, command.CallerId, MachineErrors.LaundryNotFound, cancellationToken);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var deviceId = DeviceId.Create(command.DeviceId);
        if (deviceId.IsFailure)
        {
            return deviceId.Error;
        }

        var kind = MachineFormats.ParseKind(command.Kind);
        if (kind.IsFailure)
        {
            return kind.Error;
        }

        var machine = Machine.Create(command.LaundryId, deviceId.Value, kind.Value, command.Name);
        if (machine.IsFailure)
        {
            return machine.Error;
        }

        machines.Add(machine.Value);
        var saved = await unitOfWork.CommitAsync(cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        return MachineView.From(machine.Value);
    }
}
