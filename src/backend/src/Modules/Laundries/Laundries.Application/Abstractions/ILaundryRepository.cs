using Laundry.Laundries.Domain;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Laundries.Application;

// The command side. One repository for the aggregate root.
public interface ILaundryRepository
{
    void Add(LaundryAggregate laundry);

    // The laundry with all its members, or null.
    Task<LaundryAggregate?> FindAsync(LaundryId id, CancellationToken cancellationToken);
}
