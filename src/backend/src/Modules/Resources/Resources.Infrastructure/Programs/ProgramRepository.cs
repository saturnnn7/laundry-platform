using Laundry.Resources.Application;
using Laundry.Resources.Domain;
using Laundry.Resources.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Laundry.Resources.Infrastructure.Programs;

internal sealed class ProgramRepository(ResourcesDbContext context) : IProgramRepository
{
    public void Add(MachineProgram program) => context.Programs.Add(program);

    public void Remove(MachineProgram program) => context.Programs.Remove(program);

    public Task<MachineProgram?> FindByKeyAsync(Guid laundryId, string key, CancellationToken cancellationToken) =>
        context.Programs.FirstOrDefaultAsync(p => p.LocationId == laundryId && p.Key == key, cancellationToken);
}
