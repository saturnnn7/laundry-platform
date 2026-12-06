using Laundry.Resources.Application;
using Laundry.Resources.Contracts;
using Laundry.Resources.Domain;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.Extensions.DependencyInjection;
using ContractsKind = Laundry.Resources.Contracts.MachineKind;
using DomainKind = Laundry.Resources.Domain.MachineKind;

namespace Laundry.Tests.Resources.Infrastructure;

[Collection(PostgresCollection.Name)]
public class MachineCatalogTests(PostgresFixture postgres)
{
    private static readonly Guid Location = Guid.Parse("0f8fad5b-d9cb-469f-a165-70867728950e");
    private static readonly Guid OtherLocation = Guid.Parse("11111111-1111-4111-8111-111111111111");

    // The order of the uuid column in PostgreSQL: byte by byte, from the first byte.
    private static readonly Comparer<Guid> DatabaseOrder = Comparer<Guid>.Create((a, b) =>
        a.ToByteArray(bigEndian: true).AsSpan().SequenceCompareTo(b.ToByteArray(bigEndian: true)));

    private async Task<(ResourcesTestHost Host, List<Machine> Machines)> CreateAsync(int inLocation, int inOther = 0)
    {
        var host = await ResourcesTestHost.CreateAsync(await postgres.CreateDatabaseAsync());
        var machines = new List<Machine>();
        using var scope = host.CreateScope();
        var repository = scope.ServiceProvider.GetRequiredService<IMachineRepository>();
        for (var i = 1; i <= inLocation + inOther; i++)
        {
            var location = i <= inLocation ? Location : OtherLocation;
            var kind = i % 2 == 0 ? DomainKind.Dryer : DomainKind.Washer;
            var machine = Machine.Create(location, DeviceId.Create($"dev-{i:D3}").Value, kind, $"Machine {i}").Value;
            repository.Add(machine);
            machines.Add(machine);
        }

        await scope.ServiceProvider.GetRequiredService<IResourcesUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        return (host, machines);
    }

    private static IMachineCatalog Catalog(IServiceScope scope) => scope.ServiceProvider.GetRequiredService<IMachineCatalog>();

    [Fact]
    public async Task FindById_KnownMachine_ReturnsTheDetails()
    {
        var (host, machines) = await CreateAsync(2);
        await using var _ = host;
        var dryer = machines[1];
        using var scope = host.CreateScope();

        var found = await Catalog(scope).FindByIdAsync(dryer.Id.Value, CancellationToken.None);

        Assert.Equal(new MachineDetails(dryer.Id.Value, Location, "dev-002", "Machine 2", ContractsKind.Dryer), found);
    }

    [Fact]
    public async Task FindById_UnknownMachine_ReturnsNull()
    {
        var (host, _) = await CreateAsync(1);
        await using var _ = host;
        using var scope = host.CreateScope();

        Assert.Null(await Catalog(scope).FindByIdAsync(Guid.NewGuid(), CancellationToken.None));
    }

    [Fact]
    public async Task List_ReturnsTheMachinesOfTheLocationInIdOrder_WithoutTheOthers()
    {
        var (host, machines) = await CreateAsync(inLocation: 5, inOther: 2);
        await using var _ = host;
        using var scope = host.CreateScope();

        var list = await Catalog(scope).ListByLocationAsync(Location, null, 100, CancellationToken.None);

        var expected = machines.Where(m => m.LocationId == Location).Select(m => m.Id.Value).Order(DatabaseOrder).ToList();
        Assert.Equal(expected, list.Select(m => m.MachineId));
        Assert.All(list, m => Assert.Equal(Location, m.LocationId));
    }

    [Fact]
    public async Task List_WithALimit_ReturnsThatManyFromTheStart()
    {
        var (host, machines) = await CreateAsync(5);
        await using var _ = host;
        using var scope = host.CreateScope();

        var list = await Catalog(scope).ListByLocationAsync(Location, null, 3, CancellationToken.None);

        var expected = machines.Select(m => m.Id.Value).Order(DatabaseOrder).Take(3);
        Assert.Equal(expected, list.Select(m => m.MachineId));
    }

    [Fact]
    public async Task List_After_ReturnsOnlyGreaterIds_AndPagesCoverEverythingOnce()
    {
        var (host, machines) = await CreateAsync(7, inOther: 3);
        await using var _ = host;
        var expected = machines.Where(m => m.LocationId == Location).Select(m => m.Id.Value).Order(DatabaseOrder).ToList();
        var seen = new List<Guid>();
        Guid? after = null;

        while (true)
        {
            using var scope = host.CreateScope();
            var page = await Catalog(scope).ListByLocationAsync(Location, after, 3, CancellationToken.None);
            if (page.Count == 0)
            {
                break;
            }

            Assert.All(page, m => Assert.True(after is null || DatabaseOrder.Compare(m.MachineId, after.Value) > 0));
            seen.AddRange(page.Select(m => m.MachineId));
            after = page[^1].MachineId;
        }

        Assert.Equal(expected, seen);
    }

    [Fact]
    public async Task List_AfterTheLastId_IsEmpty()
    {
        var (host, machines) = await CreateAsync(3);
        await using var _ = host;
        var last = machines.Select(m => m.Id.Value).Order(DatabaseOrder).Last();
        using var scope = host.CreateScope();

        Assert.Empty(await Catalog(scope).ListByLocationAsync(Location, last, 10, CancellationToken.None));
    }

    [Fact]
    public async Task List_UnknownLocation_IsEmpty()
    {
        var (host, _) = await CreateAsync(2);
        await using var _ = host;
        using var scope = host.CreateScope();

        Assert.Empty(await Catalog(scope).ListByLocationAsync(Guid.NewGuid(), null, 10, CancellationToken.None));
    }

    [Fact]
    public async Task List_LimitBelowOne_Throws()
    {
        var (host, _) = await CreateAsync(1);
        await using var _ = host;
        using var scope = host.CreateScope();

        await Assert.ThrowsAnyAsync<ArgumentException>(() => Catalog(scope).ListByLocationAsync(Location, null, 0, CancellationToken.None));
    }
}
