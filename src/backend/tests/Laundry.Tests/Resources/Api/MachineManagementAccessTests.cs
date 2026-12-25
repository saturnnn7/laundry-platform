using System.Net;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;
using static Laundry.Tests.Resources.Api.MachineWorld;

namespace Laundry.Tests.Resources.Api;

// Who may register, rename and delete machines, over HTTP with real accounts and memberships.
// Public laundry: a caller who is not an Admin gets 403. Private laundry: a caller who is not a
// member gets 404 (it must look like a laundry that is not there); a member who is not an Admin
// gets 403. Access is always checked before the input.
[Collection(PostgresCollection.Name)]
public class MachineManagementAccessTests(PostgresFixture postgres)
{
    private const string AdminRequired = "laundry-admin-required";

    private static int _counter;

    private static string NextDevice() => $"acc-{Interlocked.Increment(ref _counter):D5}";

    // ---- register

    [Fact]
    public async Task Register_WithoutAToken_Answers401_ForPublicPrivateAndMissingLaundries()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        foreach (var laundry in new[] { world.PublicLaundry, world.PrivateLaundry, Guid.NewGuid() })
        {
            var response = await world.SendAsync(HttpMethod.Post, Machines(laundry), null, Register(NextDevice()));
            await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
        }
    }

    [Fact]
    public async Task Register_InAPublicLaundry_OnlyAnAdminMay()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        foreach (var (label, caller) in new[]
        {
            ("stranger", world.Stranger), ("resident", world.Resident),
            ("technician", world.Technician), ("admin of another laundry", world.OtherAdmin),
        })
        {
            var response = await caller.PostAsync(Machines(world.PublicLaundry), Register(NextDevice()));
            Assert.True(response.StatusCode == HttpStatusCode.Forbidden, label);
            await AssertProblemAsync(response, HttpStatusCode.Forbidden, AdminRequired);
        }

        Assert.Empty(await ItemsAsync(world, world.PublicLaundry));

        var created = await world.Owner.PostAsync(Machines(world.PublicLaundry), Register(NextDevice()));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
    }

    [Fact]
    public async Task Register_InAPrivateLaundry_ANonMemberSeesNotFound_AMemberWhoIsNotAnAdminIsRefused()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        foreach (var (label, caller) in new[] { ("stranger", world.Stranger), ("admin of another laundry", world.OtherAdmin) })
        {
            var response = await caller.PostAsync(Machines(world.PrivateLaundry), Register(NextDevice()));
            Assert.True(response.StatusCode == HttpStatusCode.NotFound, label);
            await AssertProblemAsync(response, HttpStatusCode.NotFound, "laundry-not-found");
        }

        foreach (var caller in new[] { world.Resident, world.Technician })
        {
            await AssertProblemAsync(
                await caller.PostAsync(Machines(world.PrivateLaundry), Register(NextDevice())), HttpStatusCode.Forbidden, AdminRequired);
        }

        Assert.Empty(await ItemsAsync(world, world.PrivateLaundry));
        Assert.Equal(HttpStatusCode.Created, (await world.Owner.PostAsync(Machines(world.PrivateLaundry), Register(NextDevice()))).StatusCode);
    }

    [Fact]
    public async Task Register_InAMissingLaundry_Answers404()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        await AssertProblemAsync(
            await world.Owner.PostAsync(Machines(Guid.NewGuid()), Register(NextDevice())), HttpStatusCode.NotFound, "laundry-not-found");
    }

    [Fact]
    public async Task Register_HiddenLaundryAndMissingLaundry_GiveTheSameAnswer()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var hidden = await world.Stranger.PostAsync(Machines(world.PrivateLaundry), Register(NextDevice()));
        var missing = await world.Stranger.PostAsync(Machines(Guid.NewGuid()), Register(NextDevice()));

        Assert.Equal(await ProblemShapeWithoutIdsAsync(missing), await ProblemShapeWithoutIdsAsync(hidden));
        Assert.Equal(HttpStatusCode.NotFound, hidden.StatusCode);
    }

    [Fact]
    public async Task Register_AccessIsCheckedBeforeInput_AndInputBeforeTheDuplicate()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.RegisterAsync(world.PublicLaundry, "taken-01");
        var bad = Register("x", "oven", new string('n', 99));

        // A caller who may not do it never learns about the input or the duplicate.
        await AssertProblemAsync(await world.Stranger.PostAsync(Machines(world.PrivateLaundry), bad), HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(await world.Resident.PostAsync(Machines(world.PublicLaundry), bad), HttpStatusCode.Forbidden, AdminRequired);
        await AssertProblemAsync(
            await world.Resident.PostAsync(Machines(world.PublicLaundry), Register("taken-01")), HttpStatusCode.Forbidden, AdminRequired);
        await AssertProblemAsync(
            await world.Stranger.PostAsync(Machines(world.PrivateLaundry), Register("taken-01")), HttpStatusCode.NotFound, "laundry-not-found");

        // An Admin gets the input error before the duplicate.
        await AssertProblemAsync(
            await world.Owner.PostAsync(Machines(world.PublicLaundry), Register("taken-01", "oven")), HttpStatusCode.BadRequest, "machine-kind-invalid");
    }

    // ---- rename

    [Fact]
    public async Task Rename_WithoutAToken_Answers401_ForAKnownAndAnUnknownMachine()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var machine = await world.RegisterAsync(world.PublicLaundry, NextDevice(), name: "Before");

        foreach (var id in new[] { machine, Guid.NewGuid() })
        {
            var response = await world.SendAsync(HttpMethod.Patch, One(id), null, Patch(("name", "After")));
            await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
        }

        Assert.Equal("Before", await NameOfAsync(world, machine));
    }

    [Fact]
    public async Task Rename_InAPublicLaundry_OnlyAnAdminMay()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var machine = await world.RegisterAsync(world.PublicLaundry, NextDevice(), name: "Before");

        foreach (var caller in new[] { world.Stranger, world.Resident, world.Technician, world.OtherAdmin })
        {
            await AssertProblemAsync(await caller.PatchAsync(One(machine), Patch(("name", "After"))), HttpStatusCode.Forbidden, AdminRequired);
        }

        Assert.Equal("Before", await NameOfAsync(world, machine));
        Assert.Equal(HttpStatusCode.OK, (await world.Owner.PatchAsync(One(machine), Patch(("name", "After")))).StatusCode);
        Assert.Equal("After", await NameOfAsync(world, machine));
    }

    [Fact]
    public async Task Rename_InAPrivateLaundry_ANonMemberSeesNotFound_AMemberWhoIsNotAnAdminIsRefused()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var machine = await world.RegisterAsync(world.PrivateLaundry, NextDevice(), name: "Before");

        foreach (var caller in new[] { world.Stranger, world.OtherAdmin })
        {
            await AssertProblemAsync(await caller.PatchAsync(One(machine), Patch(("name", "After"))), HttpStatusCode.NotFound, "machine-not-found");
        }

        foreach (var caller in new[] { world.Resident, world.Technician })
        {
            await AssertProblemAsync(await caller.PatchAsync(One(machine), Patch(("name", "After"))), HttpStatusCode.Forbidden, AdminRequired);
        }

        Assert.Equal("Before", await NameOfAsync(world, machine));
        Assert.Equal(HttpStatusCode.OK, (await world.Owner.PatchAsync(One(machine), Patch(("name", "After")))).StatusCode);
    }

    [Fact]
    public async Task Rename_UnknownAndHiddenMachines_GiveTheSameAnswer()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var hiddenMachine = await world.RegisterAsync(world.PrivateLaundry, NextDevice());

        var hidden = await world.Stranger.PatchAsync(One(hiddenMachine), Patch(("name", "x")));
        var unknown = await world.Stranger.PatchAsync(One(Guid.NewGuid()), Patch(("name", "x")));

        await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "machine-not-found");
        Assert.Equal(await ProblemShapeWithoutIdsAsync(unknown), await ProblemShapeWithoutIdsAsync(hidden));
    }

    [Fact]
    public async Task Rename_AccessIsCheckedBeforeInput()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var open = await world.RegisterAsync(world.PublicLaundry, NextDevice());
        var secret = await world.RegisterAsync(world.PrivateLaundry, NextDevice());
        var bad = Patch(("name", new string('n', 99)), ("deviceId", "other-device"));

        await AssertProblemAsync(await world.Resident.PatchAsync(One(open), bad), HttpStatusCode.Forbidden, AdminRequired);
        await AssertProblemAsync(await world.Stranger.PatchAsync(One(secret), bad), HttpStatusCode.NotFound, "machine-not-found");
        await AssertProblemAsync(await world.Owner.PatchAsync(One(Guid.NewGuid()), bad), HttpStatusCode.NotFound, "machine-not-found");
    }

    // ---- delete

    [Fact]
    public async Task Delete_WithoutAToken_Answers401_ForAKnownAndAnUnknownMachine()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var machine = await world.RegisterAsync(world.PublicLaundry, NextDevice());

        foreach (var id in new[] { machine, Guid.NewGuid() })
        {
            await AssertProblemAsync(await world.SendAsync(HttpMethod.Delete, One(id), null), HttpStatusCode.Unauthorized, "unauthorized");
        }

        Assert.Equal(HttpStatusCode.OK, (await world.Owner.GetAsync(One(machine))).StatusCode);
    }

    [Fact]
    public async Task Delete_InAPublicLaundry_OnlyAnAdminMay()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var machine = await world.RegisterAsync(world.PublicLaundry, NextDevice());

        foreach (var caller in new[] { world.Stranger, world.Resident, world.Technician, world.OtherAdmin })
        {
            await AssertProblemAsync(await caller.DeleteAsync(One(machine)), HttpStatusCode.Forbidden, AdminRequired);
        }

        Assert.Equal(HttpStatusCode.OK, (await world.Owner.GetAsync(One(machine))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.DeleteAsync(One(machine))).StatusCode);
    }

    [Fact]
    public async Task Delete_InAPrivateLaundry_ANonMemberSeesNotFound_AMemberWhoIsNotAnAdminIsRefused()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var machine = await world.RegisterAsync(world.PrivateLaundry, NextDevice());

        foreach (var caller in new[] { world.Stranger, world.OtherAdmin })
        {
            await AssertProblemAsync(await caller.DeleteAsync(One(machine)), HttpStatusCode.NotFound, "machine-not-found");
        }

        foreach (var caller in new[] { world.Resident, world.Technician })
        {
            await AssertProblemAsync(await caller.DeleteAsync(One(machine)), HttpStatusCode.Forbidden, AdminRequired);
        }

        Assert.Equal(HttpStatusCode.OK, (await world.Owner.GetAsync(One(machine))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.DeleteAsync(One(machine))).StatusCode);
    }

    [Fact]
    public async Task Delete_UnknownAndHiddenMachines_GiveTheSameAnswer()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var hiddenMachine = await world.RegisterAsync(world.PrivateLaundry, NextDevice());

        var hidden = await world.Stranger.DeleteAsync(One(hiddenMachine));
        var unknown = await world.Stranger.DeleteAsync(One(Guid.NewGuid()));

        await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "machine-not-found");
        Assert.Equal(await ProblemShapeWithoutIdsAsync(unknown), await ProblemShapeWithoutIdsAsync(hidden));
    }

    // ---- an Admin of one laundry cannot touch the machines of another

    [Fact]
    public async Task AnAdminOfAnotherLaundry_CannotRegisterRenameOrDelete_InTheFirstOne()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var machine = await world.RegisterAsync(world.PublicLaundry, NextDevice(), name: "Before");

        // The other Admin owns a laundry of its own and may use it.
        var own = await world.OtherAdmin.PostAsync(Machines(world.OtherLaundry), Register(NextDevice()));
        Assert.Equal(HttpStatusCode.Created, own.StatusCode);

        await AssertProblemAsync(
            await world.OtherAdmin.PostAsync(Machines(world.PublicLaundry), Register(NextDevice())), HttpStatusCode.Forbidden, AdminRequired);
        await AssertProblemAsync(
            await world.OtherAdmin.PatchAsync(One(machine), Patch(("name", "Stolen"))), HttpStatusCode.Forbidden, AdminRequired);
        await AssertProblemAsync(await world.OtherAdmin.DeleteAsync(One(machine)), HttpStatusCode.Forbidden, AdminRequired);
        Assert.Equal("Before", await NameOfAsync(world, machine));
    }

    // ---- helpers

    private static async Task<List<string>> ItemsAsync(MachineWorld world, Guid laundry)
    {
        var response = await world.Owner.GetAsync(List(laundry));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response)).GetProperty("items").EnumerateArray().Select(i => i.GetProperty("deviceId").GetString()!).ToList();
    }

    private static async Task<string?> NameOfAsync(MachineWorld world, Guid machine)
    {
        var response = await world.Owner.GetAsync(One(machine));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response)).GetProperty("name").GetString();
    }

    // The problem body without the trace id and the ids in the text, which differ between requests.
    private static async Task<string> ProblemShapeWithoutIdsAsync(HttpResponseMessage response)
    {
        var body = await JsonOf(response);
        return $"{(int)response.StatusCode}|{body.GetProperty("type").GetString()}|{body.GetProperty("title").GetString()}|{body.GetProperty("detail").GetString()}";
    }
}
