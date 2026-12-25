using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Application;
using Laundry.Laundries.Infrastructure.Laundries;
using Laundry.Laundries.Infrastructure.Persistence;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Npgsql;

namespace Laundry.Tests.Laundries.Api;

// Makes a real concurrency conflict: just before the real save it raises the Version of every
// laundry row in the database, as another request that changed the members would have. The real
// save then finds a different Version and fails the way a lost race does.
internal sealed class ConflictingUnitOfWork(ILaundriesUnitOfWork inner, string connectionString) : ILaundriesUnitOfWork
{
    public async Task<Result> CommitAsync(CancellationToken cancellationToken)
    {
        await using var connection = new NpgsqlConnection(connectionString);
        await connection.OpenAsync(cancellationToken);
        await using var command = new NpgsqlCommand("UPDATE laundries.laundries SET \"Version\" = \"Version\" + 1", connection);
        await command.ExecuteNonQueryAsync(cancellationToken);

        return await inner.CommitAsync(cancellationToken);
    }

    public static void Install(IServiceCollection services, string connectionString)
    {
        services.RemoveAll<ILaundriesUnitOfWork>();
        services.AddScoped<ILaundriesUnitOfWork>(provider => new ConflictingUnitOfWork(
            new LaundriesUnitOfWork(provider.GetRequiredService<LaundriesDbContext>()),
            connectionString));
    }
}
