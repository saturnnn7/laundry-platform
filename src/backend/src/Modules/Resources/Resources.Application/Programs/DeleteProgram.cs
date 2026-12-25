using Laundry.BuildingBlocks.Domain;

namespace Laundry.Resources.Application;

public sealed record DeleteProgramCommand(Guid CallerId, Guid LaundryId, string Key);

public sealed class DeleteProgramHandler(
    LaundryAdminAccess access,
    IProgramRepository programs,
    IResourcesUnitOfWork unitOfWork)
{
    // The order of the checks is fixed: 1 laundry not found (also a Private laundry of someone
    // else), 2 admin required, 3 program not found. A second delete of the same program is a 404.
    public async Task<Result> HandleAsync(DeleteProgramCommand command, CancellationToken cancellationToken)
    {
        var allowed = await access.RequireAdminAsync(command.LaundryId, command.CallerId, MachineErrors.LaundryNotFound, cancellationToken);
        if (allowed.IsFailure)
        {
            return allowed;
        }

        var program = await programs.FindByKeyAsync(command.LaundryId, command.Key, cancellationToken);
        if (program is null)
        {
            return Result.Failure(ProgramErrors.NotFound);
        }

        programs.Remove(program);
        return await unitOfWork.CommitAsync(cancellationToken);
    }
}
