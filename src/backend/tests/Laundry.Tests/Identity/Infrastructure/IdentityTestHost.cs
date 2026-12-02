using Laundry.Identity.Application;
using Laundry.Identity.Infrastructure;
using Laundry.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Laundry.Tests.Identity.Infrastructure;

// A service provider with the identity infrastructure on a fresh, migrated database.
internal sealed class IdentityTestHost : IAsyncDisposable
{
    private readonly ServiceProvider _provider;

    private IdentityTestHost(ServiceProvider provider)
    {
        _provider = provider;
    }

    public static async Task<IdentityTestHost> CreateAsync(PostgresFixture postgres)
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        var configuration = new ConfigurationBuilder().Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddIdentityInfrastructure(configuration);
        var host = new IdentityTestHost(
            services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true, ValidateOnBuild = true }));

        await using var scope = host._provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<IdentityDbContext>().Database.MigrateAsync();
        return host;
    }

    public IServiceScope CreateScope() => _provider.CreateScope();

    public async Task<T> InScopeAsync<T>(Func<IAccountService, IdentityDbContext, Task<T>> action)
    {
        using var scope = CreateScope();
        return await action(
            scope.ServiceProvider.GetRequiredService<IAccountService>(),
            scope.ServiceProvider.GetRequiredService<IdentityDbContext>());
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}
