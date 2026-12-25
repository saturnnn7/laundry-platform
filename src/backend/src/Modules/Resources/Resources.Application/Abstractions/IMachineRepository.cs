using Laundry.Resources.Domain;

namespace Laundry.Resources.Application;

// Command side only. Changes are written by IResourcesUnitOfWork.
public interface IMachineRepository
{
    void Add(Machine machine);

    void Remove(Machine machine);

    // Returns null when no machine has this id.
    Task<Machine?> FindByIdAsync(MachineId id, CancellationToken cancellationToken);

    // Returns null when no machine has this device id.
    Task<Machine?> FindByDeviceIdAsync(DeviceId deviceId, CancellationToken cancellationToken);
}
