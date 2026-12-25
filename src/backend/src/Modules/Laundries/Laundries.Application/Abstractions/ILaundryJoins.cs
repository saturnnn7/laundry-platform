using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

// Adds an account to a laundry. Both ways end in one new membership, and neither changes the
// Version of the laundry. The handlers check the rules first for a clear answer; this is the part
// that must also hold when two requests run at once.
public interface ILaundryJoins
{
    // In one transaction: adds 1 to the use counter of the invite with one conditional statement
    // (only while uses are left, the invite is not revoked and not expired at now), and adds the
    // member. Fails with invite-not-found when the statement changed no row, and with
    // already-member when the account is a member already (the use is then rolled back).
    Task<Result> JoinWithInviteAsync(
        InviteId inviteId,
        LaundryId laundryId,
        LaundryRole role,
        AccountId account,
        DateTimeOffset now,
        CancellationToken cancellationToken);

    // Adds the account as a Resident, for a Public laundry. Fails with already-member when the
    // account is a member already, and with laundry-not-found when the laundry is gone.
    Task<Result> JoinPublicAsync(LaundryId laundryId, AccountId account, DateTimeOffset now, CancellationToken cancellationToken);
}
