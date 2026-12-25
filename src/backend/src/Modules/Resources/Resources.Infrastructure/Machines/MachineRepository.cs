using Laundry.Resources.Application;
using Laundry.Resources.Domain;
using Laundry.Resources.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Laundry.Resources.Infrastructure.Machines;

internal sealed class MachineRepository(ResourcesDbContext context) : IMachineRepository
{
    public void Add(Machine machine) => context.Machines.Add(machine);

    public void Remove(Machine machine) => context.Machines.Remove(machine);

    public Task<Machine?> FindByIdAsync(MachineId id, CancellationToken cancellationToken) =>
        context.Machines.FirstOrDefaultAsync(m => m.Id == id, cancellationToken);

    public Task<Machine?> FindByDeviceIdAsync(DeviceId deviceId, CancellationToken cancellationToken) =>
        context.Machines.FirstOrDefaultAsync(m => m.DeviceId == deviceId, cancellationToken);
}
