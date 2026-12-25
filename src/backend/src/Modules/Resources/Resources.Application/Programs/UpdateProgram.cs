using Laundry.BuildingBlocks.Domain;

namespace Laundry.Resources.Application;

// Name and Minutes null leave the field as it is. KeySent and KindSent tell whether the body had
// those fields: they cannot be changed, so sending either is refused.
public sealed record UpdateProgramCommand(Guid CallerId, Guid LaundryId, string Key, string? Name, int? Minutes, bool KeySent, bool KindSent);

public sealed class UpdateProgramHandler(
    LaundryAdminAccess access,
    IProgramRepository programs,
    IResourcesUnitOfWork unitOfWork)
{
    // The order of the checks is fixed: 1 laundry not found (also a Private laundry of someone
    // else), 2 admin required, 3 program not found, 4 the input: key and kind, name, minutes.
    public async Task<Result<ProgramView>> HandleAsync(UpdateProgramCommand command, CancellationToken cancellationToken)
    {
        var allowed = await access.RequireAdminAsync(command.LaundryId, command.CallerId, MachineErrors.LaundryNotFound, cancellationToken);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var program = await programs.FindByKeyAsync(command.LaundryId, command.Key, cancellationToken);
        if (program is null)
        {
            return ProgramErrors.NotFound;
        }

        if (command.KeySent || command.KindSent)
        {
            return ProgramErrors.FieldImmutable;
        }

        var changed = program.Change(command.Name, command.Minutes);
        if (changed.IsFailure)
        {
            return changed.Error;
        }

        if (command.Name is not null || command.Minutes is not null)
        {
            var saved = await unitOfWork.CommitAsync(cancellationToken);
            if (saved.IsFailure)
            {
                return saved.Error;
            }
        }

        return ProgramView.From(program);
    }
}
