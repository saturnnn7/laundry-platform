using System.Net;
using System.Text.Json;
using Laundry.Laundries.Domain;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;

namespace Laundry.Tests.Telemetry.Api;

// Who may read the two machine routes, over HTTP with real accounts and real memberships.
[Collection(PostgresCollection.Name)]
public class MachineAccessApiTests(PostgresFixture postgres)
{
    private static string One(Guid machine) => $"/api/v1/machines/{machine}";

    private static string List(Guid location, string query = "") => $"/api/v1/locations/{location}/machines{query}";

    private static async Task AssertVisibleAsync(Caller caller, Guid machine, Guid location)
    {
        var one = await caller.GetAsync(One(machine));
        var list = await caller.GetAsync(List(location));

        Assert.Equal(HttpStatusCode.OK, one.StatusCode);
        Assert.Equal(machine, (await JsonOf(one)).GetProperty("machineId").GetGuid());
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal([machine], (await JsonOf(list)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("machineId").GetGuid()));
    }

    private static async Task AssertHiddenAsync(Caller caller, Guid machine, Guid location)
    {
        await AssertProblemAsync(await caller.GetAsync(One(machine)), HttpStatusCode.NotFound, "machine-not-found");
        await AssertProblemAsync(await caller.GetAsync(List(location)), HttpStatusCode.NotFound, "location-not-found");
    }

    // ---- no token

    [Fact]
    public async Task WithoutAToken_BothRoutesAnswer401_ForPublicAndPrivateLaundries()
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var secret = await setup.Owner.CreateLaundryAsync("Secret", "private");
        var open = await setup.AddMachineAsync(1);
        var hidden = await setup.AddMachineAsync(2, secret);

        foreach (var path in new[] { One(open.Id.Value), One(hidden.Id.Value), List(setup.Location), List(secret), One(Guid.NewGuid()), List(Guid.NewGuid()) })
        {
            await AssertProblemAsync(await setup.Host.SendAsync(HttpMethod.Get, path, null, null), HttpStatusCode.Unauthorized, "unauthorized");
        }
    }

    // ---- Public laundry

    [Fact]
    public async Task Public_ANonMember_SeesTheMachines()
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var machine = await setup.AddMachineAsync(1);

        await AssertVisibleAsync(setup.Reader, machine.Id.Value, setup.Location);
    }

    [Theory]
    [InlineData(LaundryRole.Resident)]
    [InlineData(LaundryRole.Technician)]
    [InlineData(LaundryRole.Admin)]
    public async Task Public_AMemberOfAnyRole_SeesTheMachines(LaundryRole role)
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var machine = await setup.AddMachineAsync(1);
        var member = await setup.Host.NewCallerAsync("member");
        await setup.Host.AddMemberAsync(setup.Location, member, role);

        await AssertVisibleAsync(member, machine.Id.Value, setup.Location);
    }

    [Fact]
    public async Task Public_AnAccountWithAnUnconfirmedEmail_SeesTheMachines()
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var machine = await setup.AddMachineAsync(1);
        var unconfirmed = await setup.Host.NewCallerAsync("newbie", confirmed: false);

        await AssertVisibleAsync(unconfirmed, machine.Id.Value, setup.Location);
    }

    // ---- Private laundry

    [Theory]
    [InlineData(LaundryRole.Resident)]
    [InlineData(LaundryRole.Technician)]
    [InlineData(LaundryRole.Admin)]
    public async Task Private_AMemberOfAnyRole_SeesTheMachines(LaundryRole role)
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var secret = await setup.Owner.CreateLaundryAsync("Secret", "private");
        var machine = await setup.AddMachineAsync(1, secret);
        var member = await setup.Host.NewCallerAsync("member");
        await setup.Host.AddMemberAsync(secret, member, role);

        await AssertVisibleAsync(member, machine.Id.Value, secret);
    }

    [Fact]
    public async Task Private_TheCreator_SeesTheMachines()
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var secret = await setup.Owner.CreateLaundryAsync("Secret", "private");
        var machine = await setup.AddMachineAsync(1, secret);

        await AssertVisibleAsync(setup.Owner, machine.Id.Value, secret);
    }

    [Fact]
    public async Task Private_ANonMember_GetsNotFoundOnBothRoutes()
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var secret = await setup.Owner.CreateLaundryAsync("Secret", "private");
        var machine = await setup.AddMachineAsync(1, secret);

        await AssertHiddenAsync(setup.Reader, machine.Id.Value, secret);
    }

    [Fact]
    public async Task Private_AnUnconfirmedNonMember_GetsNotFound()
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var secret = await setup.Owner.CreateLaundryAsync("Secret", "private");
        var machine = await setup.AddMachineAsync(1, secret);
        var unconfirmed = await setup.Host.NewCallerAsync("newbie", confirmed: false);

        await AssertHiddenAsync(unconfirmed, machine.Id.Value, secret);
    }

    [Fact]
    public async Task Private_AMemberOfAnotherLaundryOnly_GetsNotFound()
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var secret = await setup.Owner.CreateLaundryAsync("Secret", "private");
        var elsewhere = await setup.Owner.CreateLaundryAsync("Elsewhere", "private");
        var machine = await setup.AddMachineAsync(1, secret);
        var member = await setup.Host.NewCallerAsync("member");
        await setup.Host.AddMemberAsync(elsewhere, member, LaundryRole.Admin);

        await AssertHiddenAsync(member, machine.Id.Value, secret);
    }

    [Fact]
    public async Task Private_ARemovedMember_LosesAccessOnTheNextRequestWithTheSameToken()
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var secret = await setup.Owner.CreateLaundryAsync("Secret", "private");
        var machine = await setup.AddMachineAsync(1, secret);
        var member = await setup.Host.NewCallerAsync("member");
        await setup.Host.AddMemberAsync(secret, member, LaundryRole.Resident);
        await AssertVisibleAsync(member, machine.Id.Value, secret);

        Assert.Equal(HttpStatusCode.NoContent, (await setup.Owner.DeleteAsync($"/api/v1/laundries/{secret}/members/{member.Id}")).StatusCode);

        await AssertHiddenAsync(member, machine.Id.Value, secret);
    }

    // ---- from the catalog to the machines

    [Fact]
    public async Task ANonMember_FindsAPublicLaundryInTheCatalogByCity_AndReadsItsMachines()
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var created = await setup.Owner.PostAsync("/api/v1/laundries", Body(("name", "Harbor Wash"), ("city", "Gdansk"), ("visibility", "public")));
        var harbor = (await JsonOf(created)).GetProperty("id").GetGuid();
        await setup.Owner.CreateLaundryAsync("Secret Wash", "private");
        var machine = await setup.AddMachineAsync(1, harbor);

        var found = await setup.Reader.GetAsync("/api/v1/laundries?city=gdan");

        Assert.Equal(HttpStatusCode.OK, found.StatusCode);
        var item = Assert.Single((await JsonOf(found)).GetProperty("items").EnumerateArray());
        var location = item.GetProperty("id").GetGuid();
        Assert.Equal(harbor, location);
        var list = await setup.Reader.GetAsync($"/api/v1/locations/{location}/machines");
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        Assert.Equal([machine.Id.Value], (await JsonOf(list)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("machineId").GetGuid()));
    }

    // ---- a laundry that does not exist

    [Fact]
    public async Task MachineWhoseLaundryDoesNotExist_IsNotFound_ForAnyAccount()
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var nowhere = Guid.NewGuid();
        var machine = await setup.AddMachineAsync(1, nowhere);

        await AssertHiddenAsync(setup.Reader, machine.Id.Value, nowhere);
        await AssertHiddenAsync(setup.Owner, machine.Id.Value, nowhere);
    }

    [Fact]
    public async Task HiddenAndMissing_AnswerWithTheSameBody_ApartFromTheTraceId()
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var secret = await setup.Owner.CreateLaundryAsync("Secret", "private");
        var hidden = await setup.AddMachineAsync(1, secret);

        var oneHidden = await setup.Reader.GetAsync(One(hidden.Id.Value));
        var oneMissing = await setup.Reader.GetAsync(One(Guid.NewGuid()));
        var listHidden = await setup.Reader.GetAsync(List(secret));
        var listMissing = await setup.Reader.GetAsync(List(Guid.NewGuid()));

        Assert.Equal(await ProblemShapeAsync(oneMissing), await ProblemShapeAsync(oneHidden));
        Assert.Equal(await ProblemShapeAsync(listMissing), await ProblemShapeAsync(listHidden));
    }

    // ---- the list of a laundry that may be read

    [Fact]
    public async Task List_AVisibleLaundryWithNoMachines_Is200_WithAnEmptyList()
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var secret = await setup.Owner.CreateLaundryAsync("Secret", "private");

        foreach (var (caller, laundry) in new[] { (setup.Reader, setup.Location), (setup.Owner, secret) })
        {
            var response = await caller.GetAsync(List(laundry));

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await JsonOf(response);
            Assert.Empty(json.GetProperty("items").EnumerateArray());
            Assert.Equal(JsonValueKind.Null, json.GetProperty("nextCursor").ValueKind);
        }
    }

    // ---- access before input

    [Theory]
    [InlineData("?cursor=garbage")]
    [InlineData("?cursor=")]
    [InlineData("?limit=0")]
    [InlineData("?limit=101")]
    [InlineData("?limit=0&cursor=garbage")]
    public async Task List_BadInputOnAHiddenOrMissingLocation_IsStill404(string query)
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        var secret = await setup.Owner.CreateLaundryAsync("Secret", "private");
        await setup.AddMachineAsync(1, secret);

        await AssertProblemAsync(await setup.Reader.GetAsync(List(secret, query)), HttpStatusCode.NotFound, "location-not-found");
        await AssertProblemAsync(await setup.Reader.GetAsync(List(Guid.NewGuid(), query)), HttpStatusCode.NotFound, "location-not-found");
    }

    [Theory]
    [InlineData("?cursor=garbage", "invalid-cursor")]
    [InlineData("?limit=0", "invalid-limit")]
    public async Task List_BadInputOnAReadableLocation_IsStill400(string query, string type)
    {
        await using var setup = await MachineApiHost.CreateAsync(postgres);
        await setup.AddMachineAsync(1);

        await AssertProblemAsync(await setup.Reader.GetAsync(List(setup.Location, query)), HttpStatusCode.BadRequest, type);
    }
}
