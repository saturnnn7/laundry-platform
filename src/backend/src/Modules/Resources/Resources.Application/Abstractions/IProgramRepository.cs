using Laundry.Resources.Domain;

namespace Laundry.Resources.Application;

// Command side only. Changes are written by IResourcesUnitOfWork.
public interface IProgramRepository
{
    void Add(MachineProgram program);

    void Remove(MachineProgram program);

    // Returns null when the laundry has no program with this key.
    Task<MachineProgram?> FindByKeyAsync(Guid laundryId, string key, CancellationToken cancellationToken);
}
