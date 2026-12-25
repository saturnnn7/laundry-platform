using System.Net;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;
using static Laundry.Tests.Resources.Api.MachineWorld;

namespace Laundry.Tests.Resources.Api;

// Who may read and who may change the programs of a laundry, over HTTP with real accounts.
// Reading: Public for any signed-in account, Private for a member. Writing: only an Admin; a
// laundry that is hidden from the caller answers 404 first. Access is checked before the input.
[Collection(PostgresCollection.Name)]
public class ProgramAccessTests(PostgresFixture postgres)
{
    private const string AdminRequired = "laundry-admin-required";

    // ---- create

    [Fact]
    public async Task Create_WithoutAToken_Answers401_ForPublicPrivateAndMissingLaundries()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        foreach (var laundry in new[] { world.PublicLaundry, world.PrivateLaundry, Guid.NewGuid() })
        {
            await AssertProblemAsync(
                await world.SendAsync(HttpMethod.Post, Programs(laundry), null, NewProgram("eco")), HttpStatusCode.Unauthorized, "unauthorized");
        }
    }

    [Fact]
    public async Task Create_InAPublicLaundry_OnlyAnAdminMay()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        foreach (var caller in new[] { world.Stranger, world.Resident, world.Technician, world.OtherAdmin })
        {
            await AssertProblemAsync(await caller.PostAsync(Programs(world.PublicLaundry), NewProgram("eco")), HttpStatusCode.Forbidden, AdminRequired);
        }

        Assert.Empty(await KeysAsync(world, world.PublicLaundry));
        Assert.Equal(HttpStatusCode.Created, (await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("eco"))).StatusCode);
    }

    [Fact]
    public async Task Create_InAPrivateLaundry_ANonMemberSeesNotFound_AMemberWhoIsNotAnAdminIsRefused()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        foreach (var caller in new[] { world.Stranger, world.OtherAdmin })
        {
            await AssertProblemAsync(await caller.PostAsync(Programs(world.PrivateLaundry), NewProgram("eco")), HttpStatusCode.NotFound, "laundry-not-found");
        }

        foreach (var caller in new[] { world.Resident, world.Technician })
        {
            await AssertProblemAsync(await caller.PostAsync(Programs(world.PrivateLaundry), NewProgram("eco")), HttpStatusCode.Forbidden, AdminRequired);
        }

        Assert.Empty(await KeysAsync(world, world.PrivateLaundry));
        Assert.Equal(HttpStatusCode.Created, (await world.Owner.PostAsync(Programs(world.PrivateLaundry), NewProgram("eco"))).StatusCode);
    }

    [Fact]
    public async Task Create_InAMissingLaundry_Answers404()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        await AssertProblemAsync(
            await world.Owner.PostAsync(Programs(Guid.NewGuid()), NewProgram("eco")), HttpStatusCode.NotFound, "laundry-not-found");
    }

    [Fact]
    public async Task Create_AccessIsCheckedBeforeInputAndBeforeTheDuplicate()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "taken");
        var bad = NewProgram("BAD KEY", "oven", "", 1);

        await AssertProblemAsync(await world.Stranger.PostAsync(Programs(world.PrivateLaundry), bad), HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(await world.Resident.PostAsync(Programs(world.PublicLaundry), bad), HttpStatusCode.Forbidden, AdminRequired);
        await AssertProblemAsync(
            await world.Resident.PostAsync(Programs(world.PublicLaundry), NewProgram("taken")), HttpStatusCode.Forbidden, AdminRequired);
        await AssertProblemAsync(
            await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("taken", "oven")), HttpStatusCode.BadRequest, "program-kind-invalid");
    }

    // ---- update

    [Fact]
    public async Task Update_WithoutAToken_Answers401()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", name: "Before");

        foreach (var key in new[] { "eco", "nothing" })
        {
            await AssertProblemAsync(
                await world.SendAsync(HttpMethod.Patch, ProgramOf(world.PublicLaundry, key), null, Patch(("name", "After"))),
                HttpStatusCode.Unauthorized,
                "unauthorized");
        }

        Assert.Equal("Before", await NameOfAsync(world, world.PublicLaundry, "eco"));
    }

    [Fact]
    public async Task Update_InAPublicLaundry_OnlyAnAdminMay_AndTheRoleIsCheckedBeforeTheProgram()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", name: "Before");

        foreach (var caller in new[] { world.Stranger, world.Resident, world.Technician, world.OtherAdmin })
        {
            await AssertProblemAsync(await caller.PatchAsync(ProgramOf(world.PublicLaundry, "eco"), Patch(("name", "After"))), HttpStatusCode.Forbidden, AdminRequired);
            await AssertProblemAsync(await caller.PatchAsync(ProgramOf(world.PublicLaundry, "nothing"), Patch(("name", "After"))), HttpStatusCode.Forbidden, AdminRequired);
        }

        Assert.Equal("Before", await NameOfAsync(world, world.PublicLaundry, "eco"));
        Assert.Equal(HttpStatusCode.OK, (await world.Owner.PatchAsync(ProgramOf(world.PublicLaundry, "eco"), Patch(("name", "After")))).StatusCode);
        Assert.Equal("After", await NameOfAsync(world, world.PublicLaundry, "eco"));
    }

    [Fact]
    public async Task Update_InAPrivateLaundry_ANonMemberSeesLaundryNotFound_AMemberWhoIsNotAnAdminIsRefused()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PrivateLaundry, "eco", name: "Before");

        foreach (var caller in new[] { world.Stranger, world.OtherAdmin })
        {
            foreach (var key in new[] { "eco", "nothing" })
            {
                await AssertProblemAsync(await caller.PatchAsync(ProgramOf(world.PrivateLaundry, key), Patch(("name", "After"))), HttpStatusCode.NotFound, "laundry-not-found");
            }
        }

        foreach (var caller in new[] { world.Resident, world.Technician })
        {
            await AssertProblemAsync(await caller.PatchAsync(ProgramOf(world.PrivateLaundry, "eco"), Patch(("name", "After"))), HttpStatusCode.Forbidden, AdminRequired);
        }

        Assert.Equal("Before", await NameOfAsync(world, world.PrivateLaundry, "eco"));
    }

    [Fact]
    public async Task Update_AnAdminGetsProgramNotFound_ForAnUnknownKey_AndAccessComesBeforeInput()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var bad = Patch(("name", ""), ("key", "other"), ("minutes", 1));

        await AssertProblemAsync(
            await world.Owner.PatchAsync(ProgramOf(world.PublicLaundry, "nothing"), bad), HttpStatusCode.NotFound, "program-not-found");
        await AssertProblemAsync(
            await world.Owner.PatchAsync(ProgramOf(Guid.NewGuid(), "nothing"), bad), HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(
            await world.Resident.PatchAsync(ProgramOf(world.PublicLaundry, "nothing"), bad), HttpStatusCode.Forbidden, AdminRequired);
    }

    [Fact]
    public async Task Update_AnAdminOfAnotherLaundry_CannotChangeAProgramOfTheFirstOne()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", name: "Before");
        await world.OtherAdmin.PostAsync(Programs(world.OtherLaundry), NewProgram("eco"));

        // The key exists in both laundries: each Admin reaches only its own.
        await AssertProblemAsync(
            await world.OtherAdmin.PatchAsync(ProgramOf(world.PublicLaundry, "eco"), Patch(("name", "Stolen"))), HttpStatusCode.Forbidden, AdminRequired);
        Assert.Equal("Before", await NameOfAsync(world, world.PublicLaundry, "eco"));
    }

    // ---- delete

    [Fact]
    public async Task Delete_WithoutAToken_Answers401()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco");

        foreach (var key in new[] { "eco", "nothing" })
        {
            await AssertProblemAsync(
                await world.SendAsync(HttpMethod.Delete, ProgramOf(world.PublicLaundry, key), null), HttpStatusCode.Unauthorized, "unauthorized");
        }

        Assert.Equal(["eco"], await KeysAsync(world, world.PublicLaundry));
    }

    [Fact]
    public async Task Delete_InAPublicLaundry_OnlyAnAdminMay()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco");

        foreach (var caller in new[] { world.Stranger, world.Resident, world.Technician, world.OtherAdmin })
        {
            await AssertProblemAsync(await caller.DeleteAsync(ProgramOf(world.PublicLaundry, "eco")), HttpStatusCode.Forbidden, AdminRequired);
            await AssertProblemAsync(await caller.DeleteAsync(ProgramOf(world.PublicLaundry, "nothing")), HttpStatusCode.Forbidden, AdminRequired);
        }

        Assert.Equal(["eco"], await KeysAsync(world, world.PublicLaundry));
        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.DeleteAsync(ProgramOf(world.PublicLaundry, "eco"))).StatusCode);
    }

    [Fact]
    public async Task Delete_InAPrivateLaundry_ANonMemberSeesLaundryNotFound_AMemberWhoIsNotAnAdminIsRefused()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PrivateLaundry, "eco");

        foreach (var caller in new[] { world.Stranger, world.OtherAdmin })
        {
            await AssertProblemAsync(await caller.DeleteAsync(ProgramOf(world.PrivateLaundry, "eco")), HttpStatusCode.NotFound, "laundry-not-found");
        }

        foreach (var caller in new[] { world.Resident, world.Technician })
        {
            await AssertProblemAsync(await caller.DeleteAsync(ProgramOf(world.PrivateLaundry, "eco")), HttpStatusCode.Forbidden, AdminRequired);
        }

        Assert.Equal(["eco"], await KeysAsync(world, world.PrivateLaundry));
        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.DeleteAsync(ProgramOf(world.PrivateLaundry, "eco"))).StatusCode);
    }

    [Fact]
    public async Task Delete_AnAdminGetsProgramNotFound_ForAnUnknownKey()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        await AssertProblemAsync(await world.Owner.DeleteAsync(ProgramOf(world.PublicLaundry, "nothing")), HttpStatusCode.NotFound, "program-not-found");
        await AssertProblemAsync(await world.Owner.DeleteAsync(ProgramOf(Guid.NewGuid(), "nothing")), HttpStatusCode.NotFound, "laundry-not-found");
    }

    // ---- list

    [Fact]
    public async Task List_WithoutAToken_Answers401()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        foreach (var laundry in new[] { world.PublicLaundry, world.PrivateLaundry, Guid.NewGuid() })
        {
            await AssertProblemAsync(await world.SendAsync(HttpMethod.Get, Programs(laundry), null), HttpStatusCode.Unauthorized, "unauthorized");
        }
    }

    [Fact]
    public async Task List_InAPublicLaundry_AnySignedInAccountMayRead_EvenWithAnUnconfirmedEmail()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco");
        var unconfirmed = await world.Host.NewCallerAsync("newbie", confirmed: false);

        foreach (var caller in new[] { world.Stranger, world.Resident, world.Technician, world.OtherAdmin, world.Owner, unconfirmed })
        {
            var response = await caller.GetAsync(Programs(world.PublicLaundry));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(["eco"], (await JsonOf(response)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()));
        }
    }

    [Fact]
    public async Task List_InAPrivateLaundry_OnlyMembersMayRead_OthersSeeLaundryNotFound()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PrivateLaundry, "eco");
        var unconfirmed = await world.Host.NewCallerAsync("newbie", confirmed: false);

        foreach (var caller in new[] { world.Owner, world.Resident, world.Technician })
        {
            Assert.Equal(HttpStatusCode.OK, (await caller.GetAsync(Programs(world.PrivateLaundry))).StatusCode);
        }

        foreach (var caller in new[] { world.Stranger, world.OtherAdmin, unconfirmed })
        {
            await AssertProblemAsync(await caller.GetAsync(Programs(world.PrivateLaundry)), HttpStatusCode.NotFound, "laundry-not-found");
        }
    }

    [Fact]
    public async Task List_AMissingLaundry_Answers404_AndAccessComesBeforeTheFilters()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        const string badQuery = "?kind=oven&limit=0&cursor=nope";

        await AssertProblemAsync(await world.Owner.GetAsync(Programs(Guid.NewGuid())), HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(await world.Stranger.GetAsync(Programs(world.PrivateLaundry) + badQuery), HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(await world.Owner.GetAsync(Programs(world.PrivateLaundry) + badQuery), HttpStatusCode.BadRequest, "program-kind-invalid");
    }

    [Fact]
    public async Task List_ARemovedMemberLosesAccessOnTheNextCall()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PrivateLaundry, "eco");
        Assert.Equal(HttpStatusCode.OK, (await world.Resident.GetAsync(Programs(world.PrivateLaundry))).StatusCode);

        var removed = await world.Owner.DeleteAsync($"/api/v1/laundries/{world.PrivateLaundry}/members/{world.Resident.Id}");
        Assert.Equal(HttpStatusCode.NoContent, removed.StatusCode);

        await AssertProblemAsync(await world.Resident.GetAsync(Programs(world.PrivateLaundry)), HttpStatusCode.NotFound, "laundry-not-found");
    }

    // ---- helpers

    private static async Task<List<string>> KeysAsync(MachineWorld world, Guid laundry)
    {
        var response = await world.Owner.GetAsync(Programs(laundry));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()!).ToList();
    }

    private static async Task<string?> NameOfAsync(MachineWorld world, Guid laundry, string key)
    {
        var response = await world.Owner.GetAsync(Programs(laundry));
        return (await JsonOf(response)).GetProperty("items").EnumerateArray()
            .Single(i => i.GetProperty("key").GetString() == key).GetProperty("name").GetString();
    }
}
