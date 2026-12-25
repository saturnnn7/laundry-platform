using Laundry.BuildingBlocks.Domain;
using Laundry.Resources.Domain;

namespace Laundry.Resources.Application;

public sealed record CreateProgramCommand(Guid CallerId, Guid LaundryId, string? Key, string? Kind, string? Name, int? Minutes);

public sealed class CreateProgramHandler(
    LaundryAdminAccess access,
    IProgramRepository programs,
    IResourcesUnitOfWork unitOfWork)
{
    // The order of the checks is fixed: 1 laundry not found (also a Private laundry of someone
    // else), 2 admin required, 3 the input: key, kind, name, minutes, 4 the key is taken. The
    // database decides the last one, so two requests at the same time cannot both succeed.
    public async Task<Result<ProgramView>> HandleAsync(CreateProgramCommand command, CancellationToken cancellationToken)
    {
        var allowed = await access.RequireAdminAsync(command.LaundryId, command.CallerId, MachineErrors.LaundryNotFound, cancellationToken);
        if (allowed.IsFailure)
        {
            return allowed.Error;
        }

        var key = MachineProgram.CheckKey(command.Key);
        if (key.IsFailure)
        {
            return key.Error;
        }

        var kind = ProgramFormats.ParseKind(command.Kind);
        if (kind.IsFailure)
        {
            return kind.Error;
        }

        var program = MachineProgram.Create(command.LaundryId, key.Value, kind.Value, command.Name, command.Minutes);
        if (program.IsFailure)
        {
            return program.Error;
        }

        programs.Add(program.Value);
        var saved = await unitOfWork.CommitAsync(cancellationToken);
        if (saved.IsFailure)
        {
            return saved.Error;
        }

        return ProgramView.From(program.Value);
    }
}
