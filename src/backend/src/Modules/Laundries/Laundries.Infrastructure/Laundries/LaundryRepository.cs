using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Laundries.Infrastructure.Laundries;

internal sealed class LaundryRepository(LaundriesDbContext context) : ILaundryRepository
{
    public void Add(LaundryAggregate laundry) => context.Laundries.Add(laundry);

    public Task<LaundryAggregate?> FindAsync(LaundryId id, CancellationToken cancellationToken) =>
        context.Laundries
            .Include(l => l.Memberships)
            .FirstOrDefaultAsync(l => l.Id == id, cancellationToken);
}
