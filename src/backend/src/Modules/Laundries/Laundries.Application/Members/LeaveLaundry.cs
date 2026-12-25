using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

public sealed record LeaveLaundryCommand(AccountId Caller, Guid LaundryId);

public sealed class LeaveLaundryHandler(ILaundryRepository laundries, ILaundriesUnitOfWork unitOfWork)
{
    // Any member may leave. The order of the checks is fixed: 1 not found (also a Private laundry
    // of someone else), 2 member not found (a Public laundry the caller is not in), 3 last admin,
    // then the save.
    public async Task<Result> HandleAsync(LeaveLaundryCommand command, CancellationToken cancellationToken)
    {
        var laundry = await laundries.FindAsync(new LaundryId(command.LaundryId), cancellationToken);
        if (laundry is null || !LaundryAccess.CanSee(laundry.Visibility, laundry.RoleOf(command.Caller)))
        {
            return Result.Failure(LaundryRequestErrors.NotFound);
        }

        var left = laundry.RemoveMember(command.Caller);
        return left.IsFailure ? left : await unitOfWork.CommitAsync(cancellationToken);
    }
}
