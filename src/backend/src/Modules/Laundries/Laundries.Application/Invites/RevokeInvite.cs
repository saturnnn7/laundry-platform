using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

public sealed record RevokeInviteCommand(AccountId Caller, Guid LaundryId, Guid InviteId);

public sealed class RevokeInviteHandler(
    ILaundryQueries queries,
    IInviteRepository invites,
    ILaundriesUnitOfWork unitOfWork,
    TimeProvider timeProvider)
{
    // The order of the checks is fixed: 1 laundry not found (also a Private laundry of someone
    // else), 2 admin required, 3 invite not found (also an invite of another laundry). Revoking an
    // invite that is already revoked succeeds and keeps the first time.
    public async Task<Result> HandleAsync(RevokeInviteCommand command, CancellationToken cancellationToken)
    {
        var laundryId = new LaundryId(command.LaundryId);
        var view = await queries.FindAsync(laundryId, command.Caller, cancellationToken);
        if (view is null || !LaundryAccess.CanSee(view.Visibility, view.Role))
        {
            return Result.Failure(LaundryRequestErrors.NotFound);
        }

        if (!LaundryAccess.CanManage(view.Role))
        {
            return Result.Failure(LaundryRequestErrors.AdminRequired);
        }

        var invite = await invites.FindAsync(laundryId, new InviteId(command.InviteId), cancellationToken);
        if (invite is null)
        {
            return Result.Failure(LaundryRequestErrors.InviteNotFound);
        }

        var revoked = invite.Revoke(Instants.WholeMicroseconds(timeProvider.GetUtcNow()));
        return revoked.IsFailure ? revoked : await unitOfWork.CommitAsync(cancellationToken);
    }
}
