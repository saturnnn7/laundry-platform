namespace Laundry.Resources.Application;

public interface IResourcesUnitOfWork
{
    Task<int> SaveChangesAsync(CancellationToken cancellationToken);
}
