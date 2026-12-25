using Laundry.Resources.Application;
using Laundry.Resources.Domain;
using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Domain;
using Laundry.Tests.Identity.Infrastructure;
using Laundry.Tests.Laundries.Api;
using Laundry.Tests.Telemetry.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;

namespace Laundry.Tests.Telemetry.Api;

// The real Host on a real PostgreSQL database with a clock the test moves. Accounts are real:
// Owner has created the Public laundry Location, Reader is an account that is not a member of it.
internal sealed class MachineApiHost : IAsyncDisposable
{
    private MachineApiHost(LaundriesApiHost host, FakeTimeProvider clock, Caller owner, Caller reader, Guid location)
    {
        Host = host;
        Clock = clock;
        Owner = owner;
        Reader = reader;
        Location = location;
    }

    public LaundriesApiHost Host { get; }

    public FakeTimeProvider Clock { get; }

    public Caller Owner { get; }

    public Caller Reader { get; }

    public Guid Location { get; }

    public static async Task<MachineApiHost> CreateAsync(PostgresFixture postgres)
    {
        // Whole milliseconds: PostgreSQL keeps microseconds, so the threshold test is exact.
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        var host = await LaundriesApiHost.CreateAsync(postgres, (services, _) => services.AddSingleton<TimeProvider>(clock));
        var owner = await host.NewCallerAsync("owner");
        var reader = await host.NewCallerAsync("reader");
        var location = await owner.CreateLaundryAsync("Campus Laundry", "public");
        return new MachineApiHost(host, clock, owner, reader, location);
    }

    public async Task<Machine> AddMachineAsync(int number, Guid? location = null, MachineKind kind = MachineKind.Washer)
    {
        var machine = Machine.Create(location ?? Location, DeviceId.Create($"dev-{number:D3}").Value, kind, $"Machine {number}").Value;
        using var scope = Host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IMachineRepository>().Add(machine);
        await scope.ServiceProvider.GetRequiredService<IResourcesUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        return machine;
    }

    public async Task SaveStateAsync(Guid machineId, DeviceSample sample)
    {
        using var scope = Host.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IMachineStateRepository>().Add(MachineState.Start(machineId, sample, Clock.Now));
        await scope.ServiceProvider.GetRequiredService<ITelemetryUnitOfWork>().SaveChangesAsync(CancellationToken.None);
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
