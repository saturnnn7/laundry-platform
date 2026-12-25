using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Application;
using Laundry.Laundries.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Laundry.Laundries.Infrastructure.Laundries;

// Turns the concurrency exception of EF Core into a Result, so the Application project does not
// need to know EF Core.
internal sealed class LaundriesUnitOfWork(LaundriesDbContext context) : ILaundriesUnitOfWork
{
    public async Task<Result> CommitAsync(CancellationToken cancellationToken)
    {
        try
        {
            await context.SaveChangesAsync(cancellationToken);
            return Result.Success();
        }
        catch (DbUpdateConcurrencyException)
        {
            return Result.Failure(LaundryRequestErrors.ConcurrentUpdate);
        }
    }
}
