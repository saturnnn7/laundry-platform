using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

public sealed record RemoveMemberCommand(AccountId Caller, Guid LaundryId, Guid Target);

public sealed class RemoveMemberHandler(ILaundryRepository laundries, ILaundriesUnitOfWork unitOfWork)
{
    // The order of the checks is fixed: 1 not found (also a Private laundry of someone else),
    // 2 admin required, 3 member not found, 4 last admin, then the save.
    public async Task<Result> HandleAsync(RemoveMemberCommand command, CancellationToken cancellationToken)
    {
        var laundry = await laundries.FindAsync(new LaundryId(command.LaundryId), cancellationToken);
        var callerRole = laundry?.RoleOf(command.Caller);
        if (laundry is null || !LaundryAccess.CanSee(laundry.Visibility, callerRole))
        {
            return Result.Failure(LaundryRequestErrors.NotFound);
        }

        if (!LaundryAccess.CanManage(callerRole))
        {
            return Result.Failure(LaundryRequestErrors.AdminRequired);
        }

        var removed = laundry.RemoveMember(new AccountId(command.Target));
        return removed.IsFailure ? removed : await unitOfWork.CommitAsync(cancellationToken);
    }
}
