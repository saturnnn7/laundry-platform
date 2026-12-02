using Laundry.Resources.Domain;

namespace Laundry.Resources.Application;

// Command side only. Changes are written by IResourcesUnitOfWork.
public interface IMachineRepository
{
    void Add(Machine machine);

    // Returns null when no machine has this device id.
    Task<Machine?> FindByDeviceIdAsync(DeviceId deviceId, CancellationToken cancellationToken);
}
