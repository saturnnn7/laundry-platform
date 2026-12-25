using Laundry.BuildingBlocks.Domain;

namespace Laundry.Laundries.Application;

public interface ILaundriesUnitOfWork
{
    // Saves everything in one transaction. When another save changed the same laundry first it
    // fails with the Conflict error concurrent-update and saves nothing.
    Task<Result> CommitAsync(CancellationToken cancellationToken);
}
