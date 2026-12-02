using Laundry.Resources.Contracts;
using Laundry.Telemetry.Application.Messages;
using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Domain;
using Laundry.Telemetry.Infrastructure;
using Laundry.Telemetry.Infrastructure.Ingestion;
using Laundry.Telemetry.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace Laundry.Tests.Telemetry.Infrastructure;

// A clock the test moves by hand.
internal sealed class FakeTimeProvider(DateTimeOffset now) : TimeProvider
{
    public DateTimeOffset Now { get; set; } = now;

    public override DateTimeOffset GetUtcNow() => Now;
}

// A service provider with the telemetry infrastructure on a fresh, migrated database.
internal sealed class TelemetryTestHost : IAsyncDisposable
{
    public static readonly Guid MachineId = Guid.Parse("5a0f7c1e-3b2d-4c6a-9e84-1f2a3b4c5d6e");
    public static readonly Guid Boot1 = Guid.Parse("11111111-1111-4111-8111-111111111111");
    public static readonly DateTimeOffset T0 = new(2026, 12, 2, 12, 0, 0, TimeSpan.Zero);

    private readonly ServiceProvider _provider;

    private TelemetryTestHost(ServiceProvider provider)
    {
        _provider = provider;
    }

    public static async Task<TelemetryTestHost> CreateAsync(
        string connectionString,
        TimeProvider? time = null,
        params (string Key, string Value)[] settings)
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddSingleton(_ => NpgsqlDataSource.Create(connectionString));
        if (time is not null)
        {
            services.AddSingleton(time);
        }

        var configuration = new ConfigurationBuilder()
            .AddInMemoryCollection(settings.Prepend((Key: "Telemetry:Mqtt:Enabled", Value: "false")).Select(s => new KeyValuePair<string, string?>(s.Key, s.Value)))
            .Build();
        services.AddSingleton<IConfiguration>(configuration);
        services.AddSingleton<IMachineLookup>(new FakeMachineLookup());
        services.AddTelemetryInfrastructure(configuration);
        var host = new TelemetryTestHost(services.BuildServiceProvider(new ServiceProviderOptions { ValidateScopes = true }));

        await using var scope = host._provider.CreateAsyncScope();
        await scope.ServiceProvider.GetRequiredService<TelemetryDbContext>().Database.MigrateAsync();
        return host;
    }

    public IngestionQueue Queue => _provider.GetRequiredService<IngestionQueue>();

    public IServiceScope CreateScope() => _provider.CreateScope();

    public IServiceScopeFactory ScopeFactory => _provider.GetRequiredService<IServiceScopeFactory>();

    public static DeviceSample Sample(
        long seq,
        MachinePhase phase = MachinePhase.Idle,
        Guid? boot = null,
        MachineStep? step = null,
        string? programId = null,
        int? remainingSec = null,
        string? faultCode = null,
        bool full = false) =>
        new(
            boot ?? Boot1,
            seq,
            T0.AddSeconds(seq),
            phase,
            step,
            programId,
            remainingSec,
            doorClosed: true,
            locked: false,
            vibration: full ? 0.75 : null,
            currentA: full ? 3.5 : null,
            temperatureC: full ? 41.25 : null,
            faultCode);

    public static StoredReading Reading(
        string deviceId,
        Guid boot,
        long seq,
        DateTimeOffset receivedAt,
        bool full = false) =>
        new(
            deviceId,
            MachineId,
            receivedAt,
            boot,
            seq,
            T0.AddSeconds(seq),
            full ? MachinePhase.Running : MachinePhase.Idle,
            full ? MachineStep.Spin : null,
            full ? "eco" : null,
            full ? 600 : null,
            DoorClosed: true,
            Locked: full,
            Vibration: full ? 0.75 : null,
            CurrentA: full ? 3.5 : null,
            TemperatureC: full ? 41.25 : null,
            FaultCode: null);

    public async Task<int> CountAsync(string table)
    {
        using var scope = CreateScope();
        var context = scope.ServiceProvider.GetRequiredService<TelemetryDbContext>();
        return table switch
        {
            "readings" => await context.Readings.CountAsync(),
            "events" => await context.DeviceEvents.CountAsync(),
            _ => await context.MachineStates.CountAsync(),
        };
    }

    public ValueTask DisposeAsync() => _provider.DisposeAsync();
}
