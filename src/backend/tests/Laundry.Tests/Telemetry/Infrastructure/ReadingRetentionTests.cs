using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Domain;
using Laundry.Telemetry.Infrastructure.Persistence;
using Laundry.Telemetry.Infrastructure.Retention;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Extensions.Options;
using static Laundry.Tests.Telemetry.Infrastructure.TelemetryTestHost;

namespace Laundry.Tests.Telemetry.Infrastructure;

[Collection(PostgresCollection.Name)]
public class ReadingRetentionTests(PostgresFixture postgres)
{
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly TimeSpan Age = TimeSpan.FromDays(3);

    private async Task<TelemetryTestHost> CreateHostAsync(params (string Key, string Value)[] settings) =>
        await CreateAsync(await postgres.CreateDatabaseAsync(), new FakeTimeProvider(Now), settings);

    private static async Task SeedAsync(TelemetryTestHost host, params DateTimeOffset[] receivedAt)
    {
        using var scope = host.CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<TelemetryDbContext>();
        for (var i = 0; i < receivedAt.Length; i++)
        {
            context.Readings.Add(Reading("sim-0001", Boot1, i, receivedAt[i]));
        }

        await context.SaveChangesAsync();
    }

    private static async Task<int> RunAsync(TelemetryTestHost host)
    {
        using var scope = host.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IReadingCleaner>().RunOnceAsync(CancellationToken.None);
    }

    [Fact]
    public async Task Cleaner_DeletesOnlyTheOldReadings()
    {
        await using var host = await CreateHostAsync();
        await SeedAsync(
            host,
            Now - Age - TimeSpan.FromHours(1), Now - Age - TimeSpan.FromDays(2), Now - Age - TimeSpan.FromMinutes(1),
            Now - Age - TimeSpan.FromSeconds(1), Now - TimeSpan.FromDays(30),
            Now - TimeSpan.FromDays(2), Now - TimeSpan.FromHours(1), Now);

        Assert.Equal(5, await RunAsync(host));

        Assert.Equal(3, await host.CountAsync("readings"));
        using var scope = host.CreateScope();
        var left = await scope.ServiceProvider.GetRequiredService<TelemetryDbContext>().Readings.Select(r => r.Seq).OrderBy(s => s).ToListAsync();
        Assert.Equal([5L, 6L, 7L], left);
    }

    [Fact]
    public async Task Cleaner_WithSmallBatches_StillDeletesEverythingOld()
    {
        await using var host = await CreateHostAsync(("Telemetry:Retention:BatchSize", "2"));
        await SeedAsync(host, [.. Enumerable.Range(1, 5).Select(i => Now - Age - TimeSpan.FromHours(i)), Now, Now, Now]);

        Assert.Equal(5, await RunAsync(host));
        Assert.Equal(3, await host.CountAsync("readings"));
    }

    [Fact]
    public async Task Cleaner_WhenTheCountIsAMultipleOfTheBatch_StopsAndCountsCorrectly()
    {
        await using var host = await CreateHostAsync(("Telemetry:Retention:BatchSize", "2"));
        await SeedAsync(host, [.. Enumerable.Range(1, 4).Select(i => Now - Age - TimeSpan.FromHours(i)), Now]);

        Assert.Equal(4, await RunAsync(host));
        Assert.Equal(1, await host.CountAsync("readings"));
    }

    [Fact]
    public async Task Cleaner_OnAnEmptyTable_ReturnsZero()
    {
        await using var host = await CreateHostAsync();

        Assert.Equal(0, await RunAsync(host));
    }

    [Fact]
    public async Task Cleaner_KeepsAReadingExactlyAsOldAsTheAge()
    {
        await using var host = await CreateHostAsync();
        await SeedAsync(host, Now - Age, Now - Age - TimeSpan.FromMilliseconds(1));

        Assert.Equal(1, await RunAsync(host));
        Assert.Equal(1, await host.CountAsync("readings"));
    }

    [Fact]
    public async Task Cleaner_UsesTheConfiguredAge()
    {
        await using var host = await CreateHostAsync(("Telemetry:Retention:ReadingsAge", "01:00:00"));
        await SeedAsync(host, Now - TimeSpan.FromHours(2), Now - TimeSpan.FromMinutes(30));

        Assert.Equal(1, await RunAsync(host));
    }

    [Fact]
    public async Task Cleaner_LeavesStatesAndEventsAlone()
    {
        await using var host = await CreateHostAsync();
        var old = Now - TimeSpan.FromDays(30);
        using (var scope = host.CreateScope())
        {
            var context = scope.ServiceProvider.GetRequiredService<TelemetryDbContext>();
            context.MachineStates.Add(MachineState.Start(MachineId, Sample(0), old));
            context.DeviceEvents.Add(new StoredDeviceEvent(Guid.NewGuid(), "sim-0001", MachineId, Boot1, DeviceEventType.ButtonPressed, old, old));
            context.Readings.Add(Reading("sim-0001", Boot1, 0, old));
            await context.SaveChangesAsync();
        }

        Assert.Equal(1, await RunAsync(host));

        Assert.Equal(0, await host.CountAsync("readings"));
        Assert.Equal(1, await host.CountAsync("states"));
        Assert.Equal(1, await host.CountAsync("events"));
    }

    // ---- options

    [Theory]
    [InlineData("ReadingsAge", "00:00:00")]
    [InlineData("ReadingsAge", "-1.00:00:00")]
    [InlineData("Interval", "00:00:00")]
    [InlineData("Interval", "-00:10:00")]
    [InlineData("BatchSize", "0")]
    [InlineData("BatchSize", "-5")]
    public void Options_ZeroOrNegative_Fail(string key, string value)
    {
        var options = new ReadingRetentionOptions();
        switch (key)
        {
            case "ReadingsAge": options.ReadingsAge = TimeSpan.Parse(value); break;
            case "Interval": options.Interval = TimeSpan.Parse(value); break;
            default: options.BatchSize = int.Parse(value); break;
        }

        var result = new ReadingRetentionOptionsValidator().Validate(null, options);

        Assert.True(result.Failed);
        Assert.Contains("Telemetry:Retention:" + key, result.FailureMessage);
    }

    [Fact]
    public void Options_Defaults_AreValid()
    {
        var options = new ReadingRetentionOptions();

        Assert.True(new ReadingRetentionOptionsValidator().Validate(null, options).Succeeded);
        Assert.Equal(TimeSpan.FromDays(3), options.ReadingsAge);
        Assert.Equal(TimeSpan.FromHours(1), options.Interval);
        Assert.Equal(10000, options.BatchSize);
    }

    [Fact]
    public async Task Options_ConfiguredZero_FailsWhenRead()
    {
        await using var host = await CreateHostAsync(("Telemetry:Retention:BatchSize", "0"));

        using var scope = host.CreateScope();

        Assert.Throws<OptionsValidationException>(() => scope.ServiceProvider.GetRequiredService<IOptions<ReadingRetentionOptions>>().Value);
    }

    // ---- service

    private sealed class FailingCleaner : IReadingCleaner
    {
        public int Calls { get; private set; }

        public Task<int> RunOnceAsync(CancellationToken cancellationToken)
        {
            Calls++;
            throw new InvalidOperationException("The database is not reachable.");
        }
    }

    private sealed class CountingCleaner(int deleted) : IReadingCleaner
    {
        public int Calls { get; private set; }

        public Task<int> RunOnceAsync(CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(deleted);
        }
    }

    private static ReadingCleanupService CreateService(IReadingCleaner cleaner)
    {
        var services = new ServiceCollection();
        services.AddScoped(_ => cleaner);
        var provider = services.BuildServiceProvider();
        return new ReadingCleanupService(
            provider.GetRequiredService<IServiceScopeFactory>(),
            Options.Create(new ReadingRetentionOptions()),
            NullLogger<ReadingCleanupService>.Instance);
    }

    [Fact]
    public async Task Service_OneCycleWithAFailingCleaner_DoesNotThrow()
    {
        var cleaner = new FailingCleaner();
        var service = CreateService(cleaner);

        await service.RunCycleAsync(CancellationToken.None);
        await service.RunCycleAsync(CancellationToken.None);

        Assert.Equal(2, cleaner.Calls);
    }

    [Fact]
    public async Task Service_OneCycle_RunsTheCleaner()
    {
        var cleaner = new CountingCleaner(7);
        var service = CreateService(cleaner);

        await service.RunCycleAsync(CancellationToken.None);

        Assert.Equal(1, cleaner.Calls);
    }

    [Fact]
    public async Task Service_StopsQuietlyWhenTheHostStops()
    {
        var service = CreateService(new CountingCleaner(0));
        using var cts = new CancellationTokenSource();

        await service.StartAsync(cts.Token);
        await service.StopAsync(CancellationToken.None);
    }
}
