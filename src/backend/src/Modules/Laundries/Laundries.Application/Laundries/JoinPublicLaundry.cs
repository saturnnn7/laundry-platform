using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

public sealed record JoinPublicLaundryCommand(AccountId Caller, Guid LaundryId);

public sealed class JoinPublicLaundryHandler(ILaundryQueries queries, ILaundryJoins joins, TimeProvider timeProvider)
{
    // The order of the checks is fixed: 1 not found (also a Private laundry the caller is not a
    // member of: only an invite opens it), 2 already a member (409), 3 join as a Resident.
    public async Task<Result<MyLaundryView>> HandleAsync(JoinPublicLaundryCommand command, CancellationToken cancellationToken)
    {
        var laundryId = new LaundryId(command.LaundryId);
        var laundry = await queries.FindAsync(laundryId, command.Caller, cancellationToken);
        if (laundry is null || !LaundryAccess.CanSee(laundry.Visibility, laundry.Role))
        {
            return LaundryRequestErrors.NotFound;
        }

        if (laundry.Role is not null)
        {
            return LaundryErrors.AlreadyMember;
        }

        var joined = await joins.JoinPublicAsync(laundryId, command.Caller, Instants.WholeMicroseconds(timeProvider.GetUtcNow()), cancellationToken);
        if (joined.IsFailure)
        {
            return joined.Error;
        }

        return new MyLaundryView(laundry.Id, laundry.Name, laundry.City, laundry.Visibility, LaundryRole.Resident);
    }
}
