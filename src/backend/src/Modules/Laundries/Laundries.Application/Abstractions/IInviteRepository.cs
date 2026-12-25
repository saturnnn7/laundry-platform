using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

// The command side for invites. An invite is its own root: it is found by its laundry and its own id.
public interface IInviteRepository
{
    void Add(Invite invite);

    // The invite of this laundry, or null. An invite of another laundry is null too.
    Task<Invite?> FindAsync(LaundryId laundryId, InviteId id, CancellationToken cancellationToken);

    // The invite with this hash of the code, or null. Read only: the use counter is changed by
    // ILaundryJoins, never through this entity.
    Task<Invite?> FindByCodeHashAsync(string codeHash, CancellationToken cancellationToken);
}
