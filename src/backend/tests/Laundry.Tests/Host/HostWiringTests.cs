using Laundry.Identity.Infrastructure.Persistence;
using Laundry.Identity.Infrastructure.Tokens;
using Laundry.Laundries.Infrastructure.Persistence;
using Laundry.Resources.Infrastructure.Persistence;
using Laundry.Telemetry.Application.Ingestion;
using Laundry.Telemetry.Infrastructure.Ingestion;
using Laundry.Telemetry.Infrastructure.Persistence;
using Laundry.Telemetry.Infrastructure.Retention;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;

namespace Laundry.Tests.Host;

public class HostWiringTests
{
    [Fact]
    public void RealHost_BuildsWithFullProviderValidation()
    {
        using var factory = new WiringFactory();

        Assert.NotNull(factory.Services);
    }

    [Fact]
    public void MessageQueue_IsOneSingletonSharedWithTheIngestion()
    {
        using var factory = new WiringFactory();

        var first = factory.Services.GetRequiredService<IMessageSink>();
        var second = factory.Services.GetRequiredService<IMessageSink>();

        Assert.Same(first, second);
        Assert.Same(first, factory.Services.GetRequiredService<IngestionQueue>());
    }

    [Fact]
    public void MessageHandler_IsScoped()
    {
        using var factory = new WiringFactory();

        using var scope1 = factory.Services.CreateScope();
        using var scope2 = factory.Services.CreateScope();
        var a = scope1.ServiceProvider.GetRequiredService<ITelemetryMessageHandler>();
        var b = scope1.ServiceProvider.GetRequiredService<ITelemetryMessageHandler>();
        var c = scope2.ServiceProvider.GetRequiredService<ITelemetryMessageHandler>();

        Assert.Same(a, b);
        Assert.NotSame(a, c);
    }

    // The Testing environment: the Development seed is not registered. Hosted services added by
    // the framework itself are left out.
    [Fact]
    public void HostedServices_AreTheExpectedSetInOrder()
    {
        using var factory = new WiringFactory();

        var types = factory.Services.GetServices<IHostedService>().Select(s => s.GetType())
            .Where(t => t.Namespace!.StartsWith("Laundry.", StringComparison.Ordinal))
            .ToArray();

        Assert.Equal(
            [
                typeof(IdentityMigrationService),
                typeof(RefreshTokenCleanupService),
                typeof(ResourcesMigrationService),
                typeof(TelemetryMigrationService),
                typeof(ReadingCleanupService),
                typeof(IngestionService),
                typeof(LaundriesMigrationService),
            ],
            types);
    }

    [Fact]
    public void BrokenRegistration_FailsTheBuildAndNamesTheService()
    {
        using var factory = new WiringFactory(services =>
        {
            services.AddScoped<ScopedDependency>();
            services.AddSingleton<BrokenSingleton>();
        });

        var exception = Assert.ThrowsAny<Exception>(() => factory.Services);

        Assert.Contains(nameof(BrokenSingleton), exception.ToString());
    }

    // Test-only: a singleton that depends on a scoped service.
    private sealed class ScopedDependency;

    private sealed class BrokenSingleton(ScopedDependency dependency)
    {
        public ScopedDependency Dependency { get; } = dependency;
    }
}
