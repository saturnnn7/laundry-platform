using Laundry.BuildingBlocks.Domain;

namespace Laundry.Resources.Application;

public interface IResourcesUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);

    // Saves in one transaction and turns the failures a request can cause into errors: a device id
    // or a program key that is already taken (409), and a machine or program that was deleted
    // meanwhile (404).
    Task<Result> CommitAsync(CancellationToken cancellationToken);
}
