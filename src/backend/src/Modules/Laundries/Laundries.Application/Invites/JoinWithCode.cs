using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

public sealed record JoinWithCodeCommand(AccountId Caller, string? Code);

public sealed class JoinWithCodeHandler(
    IInviteRepository invites,
    ILaundryQueries queries,
    ILaundryJoins joins,
    TimeProvider timeProvider)
{
    // The order of the checks is fixed: 1 the code is given (400), 2 the code is live (404: unknown,
    // expired, revoked and used up look the same), 3 the caller is not a member yet (409, and no use
    // is spent), 4 join. The code is never kept in a log or an error: only its hash is used.
    public async Task<Result<MyLaundryView>> HandleAsync(JoinWithCodeCommand command, CancellationToken cancellationToken)
    {
        var code = InviteCodes.Normalize(command.Code);
        if (code.Length == 0)
        {
            return LaundryRequestErrors.InviteCodeRequired;
        }

        var now = Instants.WholeMicroseconds(timeProvider.GetUtcNow());
        var invite = await invites.FindByCodeHashAsync(InviteCodes.Hash(code), cancellationToken);
        if (invite is null || invite.GetState(now) != InviteState.Active)
        {
            return LaundryRequestErrors.InviteNotFound;
        }

        var laundry = await queries.FindAsync(invite.LaundryId, command.Caller, cancellationToken);
        if (laundry is null)
        {
            return LaundryRequestErrors.InviteNotFound;
        }

        if (laundry.Role is not null)
        {
            return LaundryErrors.AlreadyMember;
        }

        var joined = await joins.JoinWithInviteAsync(invite.Id, invite.LaundryId, invite.Role, command.Caller, now, cancellationToken);
        if (joined.IsFailure)
        {
            return joined.Error;
        }

        return new MyLaundryView(laundry.Id, laundry.Name, laundry.City, laundry.Visibility, invite.Role);
    }
}
