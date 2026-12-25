using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Laundry.Laundries.Infrastructure.Laundries;

internal sealed class InviteRepository(LaundriesDbContext context) : IInviteRepository
{
    public void Add(Invite invite) => context.Invites.Add(invite);

    public Task<Invite?> FindAsync(LaundryId laundryId, InviteId id, CancellationToken cancellationToken) =>
        context.Invites.FirstOrDefaultAsync(i => i.Id == id && i.LaundryId == laundryId, cancellationToken);
}
