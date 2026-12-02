using Laundry.Resources.Application;
using Laundry.Resources.Contracts;
using Laundry.Resources.Domain;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using DomainKind = Laundry.Resources.Domain.MachineKind;
using ContractsKind = Laundry.Resources.Contracts.MachineKind;

namespace Laundry.Tests.Resources.Infrastructure;

[Collection(PostgresCollection.Name)]
public class MachineLookupTests(PostgresFixture postgres)
{
    private static readonly Guid Location = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");

    private async Task<(ResourcesTestHost Host, Machine Machine)> CreateWithMachineAsync()
    {
        var host = await ResourcesTestHost.CreateAsync(await postgres.CreateDatabaseAsync());
        var machine = Machine.Create(Location, DeviceId.Create("Dryer-07").Value, DomainKind.Dryer, "Dryer 7").Value;
        using var scope = host.CreateScope();
        scope.ServiceProvider.GetRequiredService<IMachineRepository>().Add(machine);
        await scope.ServiceProvider.GetRequiredService<IResourcesUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        return (host, machine);
    }

    private static Task<MachineRef?> FindAsync(ResourcesTestHost host, string deviceId)
    {
        var scope = host.CreateScope();
        return scope.ServiceProvider.GetRequiredService<IMachineLookup>().FindByDeviceIdAsync(deviceId, CancellationToken.None);
    }

    [Fact]
    public async Task Find_KnownDevice_ReturnsTheMachineRef()
    {
        var (host, machine) = await CreateWithMachineAsync();
        await using var _ = host;

        var found = await FindAsync(host, "Dryer-07");

        Assert.Equal(new MachineRef(machine.Id.Value, Location, "Dryer-07", ContractsKind.Dryer), found);
    }

    [Theory]
    [InlineData("washer-01")]
    [InlineData("dryer-07")]
    [InlineData("DRYER-07")]
    public async Task Find_UnknownOrDifferentCase_ReturnsNull(string deviceId)
    {
        var (host, _) = await CreateWithMachineAsync();
        await using var _ = host;

        Assert.Null(await FindAsync(host, deviceId));
    }

    [Theory]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("Dryer 07")]
    [InlineData("Dryer-07\n")]
    [InlineData("'; DROP TABLE machines; --")]
    [InlineData("  ")]
    public async Task Find_BadlyFormedId_ReturnsNull(string deviceId)
    {
        var (host, _) = await CreateWithMachineAsync();
        await using var _ = host;

        Assert.Null(await FindAsync(host, deviceId));
    }
}
