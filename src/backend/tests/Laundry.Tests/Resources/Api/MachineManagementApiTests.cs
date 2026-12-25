using System.Net;
using System.Text.Json;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;
using static Laundry.Tests.Resources.Api.MachineWorld;

namespace Laundry.Tests.Resources.Api;

// What the three machine routes do for an Admin: the answers, the input rules and the storage.
[Collection(PostgresCollection.Name)]
public class MachineManagementApiTests(PostgresFixture postgres)
{
    private static async Task<JsonElement> MachineAsync(MachineWorld world, Guid machine)
    {
        var response = await world.Owner.GetAsync(One(machine));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return await JsonOf(response);
    }

    // ---- register

    [Fact]
    public async Task Register_Succeeds_With201_ALocationHeaderAndTheMachine()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Machines(world.PublicLaundry), Register("washer-01", "washer", "Washer 1"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var body = await JsonOf(response);
        var id = body.GetProperty("machineId").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal(world.PublicLaundry, body.GetProperty("locationId").GetGuid());
        Assert.Equal("washer-01", body.GetProperty("deviceId").GetString());
        Assert.Equal("washer", body.GetProperty("kind").GetString());
        Assert.Equal("Washer 1", body.GetProperty("name").GetString());
        Assert.Equal(5, body.EnumerateObject().Count());
        Assert.Equal(One(id), response.Headers.Location?.ToString());

        // The Location is the read route, and it shows the same machine, with its name.
        var read = await MachineAsync(world, id);
        Assert.Equal(id, read.GetProperty("machineId").GetGuid());
        Assert.Equal("Washer 1", read.GetProperty("name").GetString());
        Assert.Equal("washer", read.GetProperty("kind").GetString());
        Assert.False(read.GetProperty("online").GetBoolean());
    }

    [Theory]
    [InlineData("washer", "washer")]
    [InlineData("dryer", "dryer")]
    [InlineData("DRYER", "dryer")]
    [InlineData("Washer", "washer")]
    public async Task Register_Kind_IsWasherOrDryerInAnyCase(string sent, string stored)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Machines(world.PublicLaundry), Register("kind-test", sent));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(stored, (await JsonOf(response)).GetProperty("kind").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public async Task Register_WithoutAName_StoresNoName(string? name)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Machines(world.PublicLaundry), Register("no-name", name: name));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var created = await JsonOf(response);
        Assert.Equal(JsonValueKind.Null, created.GetProperty("name").ValueKind);
        var read = await MachineAsync(world, created.GetProperty("machineId").GetGuid());
        Assert.Equal(JsonValueKind.Null, read.GetProperty("name").ValueKind);
    }

    [Fact]
    public async Task Register_WithTheNameFieldAbsent_StoresNoName()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Machines(world.PublicLaundry), Patch(("deviceId", "absent-name"), ("kind", "dryer")));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonOf(response)).GetProperty("name").ValueKind);
    }

    [Fact]
    public async Task Register_TrimsTheName_AndAcceptsFortyCharacters()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var forty = new string('n', 40);

        var trimmed = await world.Owner.PostAsync(Machines(world.PublicLaundry), Register("trim-01", name: "  Dryer 7  "));
        var longest = await world.Owner.PostAsync(Machines(world.PublicLaundry), Register("trim-02", name: " " + forty + " "));

        Assert.Equal("Dryer 7", (await JsonOf(trimmed)).GetProperty("name").GetString());
        Assert.Equal(forty, (await JsonOf(longest)).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Register_TheListShowsTheNames_AndNullForAMachineWithoutOne()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.RegisterAsync(world.PublicLaundry, "list-01", name: "Named");
        await world.RegisterAsync(world.PublicLaundry, "list-02");

        var response = await world.Stranger.GetAsync(List(world.PublicLaundry));

        var items = (await JsonOf(response)).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        var byDevice = items.ToDictionary(i => i.GetProperty("deviceId").GetString()!, i => i.GetProperty("name"));
        Assert.Equal("Named", byDevice["list-01"].GetString());
        Assert.Equal(JsonValueKind.Null, byDevice["list-02"].ValueKind);
    }

    // ---- register: the input

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("ab")]
    [InlineData("a b")]
    [InlineData("device.01")]
    [InlineData("device/01")]
    [InlineData("caf\u00e9-01")]
    [InlineData("abc\n")]
    [InlineData("  abc  ")]
    public async Task Register_ABadDeviceId_Answers400(string? deviceId)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Machines(world.PublicLaundry), Patch(("deviceId", deviceId), ("kind", "washer")));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "device-id-invalid");
        Assert.Empty(await ListAsync(world, world.PublicLaundry));
    }

    [Fact]
    public async Task Register_DeviceIdLengths_ThreeAndSixtyFourPass_SixtyFiveFails()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var laundry = world.PublicLaundry;

        Assert.Equal(HttpStatusCode.Created, (await world.Owner.PostAsync(Machines(laundry), Register("abc"))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await world.Owner.PostAsync(Machines(laundry), Register(new string('a', 64)))).StatusCode);
        await AssertProblemAsync(
            await world.Owner.PostAsync(Machines(laundry), Register(new string('a', 65))), HttpStatusCode.BadRequest, "device-id-invalid");
    }

    [Fact]
    public async Task Register_ADeviceIdMayHoldUnderscoreHyphenDigitsAndBothCases()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Machines(world.PublicLaundry), Register("Dev_01-AbC"));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal("Dev_01-AbC", (await JsonOf(response)).GetProperty("deviceId").GetString());
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("oven")]
    [InlineData("washers")]
    [InlineData("1")]
    public async Task Register_ABadKind_Answers400(string? kind)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Machines(world.PublicLaundry), Register("kind-bad", kind));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "machine-kind-invalid");
        Assert.Empty(await ListAsync(world, world.PublicLaundry));
    }

    [Fact]
    public async Task Register_AKindThatIsNotText_Answers400()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Machines(world.PublicLaundry), Patch(("deviceId", "kind-num"), ("kind", 1)));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await ListAsync(world, world.PublicLaundry));
    }

    [Theory]
    [InlineData("a\u0001b")]
    [InlineData("a\tb")]
    [InlineData("a\nb")]
    [InlineData("a\u007Fb")]
    [InlineData("this-name-is-clearly-longer-than-forty-characters")]
    public async Task Register_ABadName_Answers400(string name)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Machines(world.PublicLaundry), Register("name-bad", name: name));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "machine-name-invalid");
        Assert.Empty(await ListAsync(world, world.PublicLaundry));
    }

    [Fact]
    public async Task Register_WhenSeveralFieldsAreWrong_TheOrderIsDeviceIdThenKindThenName()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var path = Machines(world.PublicLaundry);

        await AssertProblemAsync(
            await world.Owner.PostAsync(path, Register("x", "oven", "a\u0001b")), HttpStatusCode.BadRequest, "device-id-invalid");
        await AssertProblemAsync(
            await world.Owner.PostAsync(path, Register("good-id", "oven", "a\u0001b")), HttpStatusCode.BadRequest, "machine-kind-invalid");
        await AssertProblemAsync(
            await world.Owner.PostAsync(path, Register("good-id", "washer", "a\u0001b")), HttpStatusCode.BadRequest, "machine-name-invalid");
    }

    // ---- register: the device id is unique on the whole platform

    [Fact]
    public async Task Register_ATakenDeviceId_Answers409_InTheSameLaundry_AndKeepsTheFirstMachine()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var first = await world.RegisterAsync(world.PublicLaundry, "dup-01", "washer", "First");

        var second = await world.Owner.PostAsync(Machines(world.PublicLaundry), Register("dup-01", "dryer", "Second"));

        await AssertProblemAsync(second, HttpStatusCode.Conflict, "device-id-taken");
        var machines = await ListAsync(world, world.PublicLaundry);
        Assert.Equal([("dup-01", "First")], machines.Select(m => (m.DeviceId, m.Name)));
        Assert.Equal(first, machines.Single().MachineId);
    }

    [Fact]
    public async Task Register_ATakenDeviceId_Answers409_InAnotherLaundry_EvenOfAnotherAdmin()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.RegisterAsync(world.PrivateLaundry, "dup-02");

        // The same Admin, in a laundry of its own.
        await AssertProblemAsync(
            await world.Owner.PostAsync(Machines(world.PublicLaundry), Register("dup-02")), HttpStatusCode.Conflict, "device-id-taken");

        // Another Admin, in a laundry of its own: it learns that the id is taken.
        await AssertProblemAsync(
            await world.OtherAdmin.PostAsync(Machines(world.OtherLaundry), Register("dup-02")), HttpStatusCode.Conflict, "device-id-taken");
    }

    [Fact]
    public async Task Register_DeviceIdsThatDifferOnlyByCase_AreDifferent()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        await world.RegisterAsync(world.PublicLaundry, "Case-01");
        await world.RegisterAsync(world.PublicLaundry, "case-01");
    }

    [Fact]
    public async Task Register_TheSameDeviceIdAtTheSameTime_OneSucceedsAndTheRestAnswer409()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        // Ten requests, split between two laundries of the same Admin.
        var tasks = Enumerable.Range(0, 10)
            .Select(i => world.Owner.PostAsync(Machines(i % 2 == 0 ? world.PublicLaundry : world.PrivateLaundry), Register("race-01", "washer", $"Racer {i}")))
            .ToArray();
        var responses = await Task.WhenAll(tasks);

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        var losers = responses.Where(r => r.StatusCode != HttpStatusCode.Created).ToList();
        Assert.Equal(9, losers.Count);
        foreach (var loser in losers)
        {
            await AssertProblemAsync(loser, HttpStatusCode.Conflict, "device-id-taken");
        }

        var all = (await ListAsync(world, world.PublicLaundry)).Concat(await ListAsync(world, world.PrivateLaundry)).ToList();
        Assert.Equal(["race-01"], all.Select(m => m.DeviceId));
    }

    [Fact]
    public async Task Register_ManyDifferentDeviceIdsAtTheSameTime_AllSucceed()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8)
            .Select(i => world.Owner.PostAsync(Machines(world.PublicLaundry), Register($"many-{i:D2}"))));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(8, (await ListAsync(world, world.PublicLaundry)).Count);
    }

    // ---- rename

    [Fact]
    public async Task Rename_ChangesTheName_AndAnswers200WithTheMachine()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var id = await world.RegisterAsync(world.PublicLaundry, "ren-01", "dryer", "Before");

        var response = await world.Owner.PatchAsync(One(id), Patch(("name", "  After  ")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonOf(response);
        Assert.Equal(id, body.GetProperty("machineId").GetGuid());
        Assert.Equal(world.PublicLaundry, body.GetProperty("locationId").GetGuid());
        Assert.Equal("ren-01", body.GetProperty("deviceId").GetString());
        Assert.Equal("dryer", body.GetProperty("kind").GetString());
        Assert.Equal("After", body.GetProperty("name").GetString());
        Assert.Equal("After", (await MachineAsync(world, id)).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Rename_ANameThatIsAbsentOrNull_LeavesTheNameAsItIs()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var id = await world.RegisterAsync(world.PublicLaundry, "ren-02", name: "Keep");

        var absent = await world.Owner.PatchAsync(One(id), Patch());
        var nulled = await world.Owner.PatchAsync(One(id), Patch(("name", null)));

        foreach (var response in new[] { absent, nulled })
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal("Keep", (await JsonOf(response)).GetProperty("name").GetString());
        }

        Assert.Equal("Keep", (await MachineAsync(world, id)).GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData(" \t ")]
    public async Task Rename_AnEmptyOrBlankName_RemovesTheName(string name)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var id = await world.RegisterAsync(world.PublicLaundry, "ren-03", name: "Gone");

        var response = await world.Owner.PatchAsync(One(id), Patch(("name", name)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(JsonValueKind.Null, (await JsonOf(response)).GetProperty("name").ValueKind);
        Assert.Equal(JsonValueKind.Null, (await MachineAsync(world, id)).GetProperty("name").ValueKind);
    }

    [Fact]
    public async Task Rename_AMachineWithoutAName_CanGetOne()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var id = await world.RegisterAsync(world.PublicLaundry, "ren-04");

        var response = await world.Owner.PatchAsync(One(id), Patch(("name", new string('x', 40))));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(new string('x', 40), (await MachineAsync(world, id)).GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("a\u0001b")]
    [InlineData("a\tb")]
    [InlineData("this-name-is-clearly-longer-than-forty-characters")]
    public async Task Rename_ABadName_Answers400_AndKeepsTheName(string name)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var id = await world.RegisterAsync(world.PublicLaundry, "ren-05", name: "Keep");

        var response = await world.Owner.PatchAsync(One(id), Patch(("name", name)));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "machine-name-invalid");
        Assert.Equal("Keep", (await MachineAsync(world, id)).GetProperty("name").GetString());
    }

    [Theory]
    [InlineData("deviceId", "other-device")]
    [InlineData("deviceId", "ren-06")]
    [InlineData("kind", "dryer")]
    [InlineData("kind", "washer")]
    [InlineData("kind", "nonsense")]
    public async Task Rename_SendingTheDeviceIdOrTheKind_Answers400_EvenWithTheSameValue_AndChangesNothing(string field, string value)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var id = await world.RegisterAsync(world.PublicLaundry, "ren-06", "washer", "Keep");

        var alone = await world.Owner.PatchAsync(One(id), Patch((field, value)));
        var withName = await world.Owner.PatchAsync(One(id), Patch((field, value), ("name", "Changed")));

        await AssertProblemAsync(alone, HttpStatusCode.BadRequest, "machine-field-immutable");
        await AssertProblemAsync(withName, HttpStatusCode.BadRequest, "machine-field-immutable");
        var machine = await MachineAsync(world, id);
        Assert.Equal("Keep", machine.GetProperty("name").GetString());
        Assert.Equal("ren-06", machine.GetProperty("deviceId").GetString());
        Assert.Equal("washer", machine.GetProperty("kind").GetString());
    }

    [Fact]
    public async Task Rename_ADeviceIdOrKindThatIsNull_CountsAsAbsent()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var id = await world.RegisterAsync(world.PublicLaundry, "ren-07", name: "Before");

        var response = await world.Owner.PatchAsync(One(id), Patch(("deviceId", null), ("kind", null), ("name", "After")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("After", (await JsonOf(response)).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Rename_OtherUnknownFields_AreIgnored()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var id = await world.RegisterAsync(world.PublicLaundry, "ren-08", name: "Before");

        var response = await world.Owner.PatchAsync(One(id), Patch(("locationId", Guid.NewGuid()), ("id", Guid.NewGuid()), ("name", "After")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonOf(response);
        Assert.Equal(id, body.GetProperty("machineId").GetGuid());
        Assert.Equal(world.PublicLaundry, body.GetProperty("locationId").GetGuid());
    }

    // ---- delete

    [Fact]
    public async Task Delete_Answers204_AndTheMachineIsGone()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var id = await world.RegisterAsync(world.PublicLaundry, "del-01", name: "Doomed");
        var other = await world.RegisterAsync(world.PublicLaundry, "del-02");

        var response = await world.Owner.DeleteAsync(One(id));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, response.Content.Headers.ContentLength ?? 0);
        await AssertProblemAsync(await world.Owner.GetAsync(One(id)), HttpStatusCode.NotFound, "machine-not-found");
        await AssertProblemAsync(await world.Stranger.GetAsync(One(id)), HttpStatusCode.NotFound, "machine-not-found");
        Assert.Equal([other], (await ListAsync(world, world.PublicLaundry)).Select(m => m.MachineId));
        Assert.Equal(HttpStatusCode.OK, (await world.Owner.GetAsync(One(other))).StatusCode);
    }

    [Fact]
    public async Task Delete_ASecondTime_Answers404_AndSoDoRenameAfterwards()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var id = await world.RegisterAsync(world.PublicLaundry, "del-03");
        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.DeleteAsync(One(id))).StatusCode);

        await AssertProblemAsync(await world.Owner.DeleteAsync(One(id)), HttpStatusCode.NotFound, "machine-not-found");
        await AssertProblemAsync(await world.Owner.PatchAsync(One(id), Patch(("name", "x"))), HttpStatusCode.NotFound, "machine-not-found");
    }

    [Fact]
    public async Task Delete_AtTheSameTime_OneAnswers204AndTheRestAnswer404()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var id = await world.RegisterAsync(world.PublicLaundry, "del-04");

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => world.Owner.DeleteAsync(One(id))));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.NoContent));
        foreach (var loser in responses.Where(r => r.StatusCode != HttpStatusCode.NoContent))
        {
            await AssertProblemAsync(loser, HttpStatusCode.NotFound, "machine-not-found");
        }
    }

    [Fact]
    public async Task Delete_ThenRegisterTheSameDeviceId_GivesANewMachine_InTheSameOrAnotherLaundry()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var first = await world.RegisterAsync(world.PublicLaundry, "again-01", "washer", "First");
        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.DeleteAsync(One(first))).StatusCode);

        var second = await world.RegisterAsync(world.PublicLaundry, "again-01", "dryer", "Second");
        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.DeleteAsync(One(second))).StatusCode);
        var third = await world.RegisterAsync(world.PrivateLaundry, "again-01");

        Assert.Equal(3, new[] { first, second, third }.Distinct().Count());
        await AssertProblemAsync(await world.Owner.GetAsync(One(first)), HttpStatusCode.NotFound, "machine-not-found");
        await AssertProblemAsync(await world.Owner.GetAsync(One(second)), HttpStatusCode.NotFound, "machine-not-found");
        var read = await MachineAsync(world, third);
        Assert.Equal(world.PrivateLaundry, read.GetProperty("locationId").GetGuid());
        Assert.Equal(JsonValueKind.Null, read.GetProperty("name").ValueKind);
    }

    // ---- the routes do not collide with the read routes

    [Fact]
    public async Task TheReadRoutesStillWork_NextToTheNewOnes()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var id = await world.RegisterAsync(world.PublicLaundry, "read-01");

        Assert.Equal(HttpStatusCode.OK, (await world.Stranger.GetAsync(One(id))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await world.Stranger.GetAsync(List(world.PublicLaundry))).StatusCode);
        Assert.Equal(HttpStatusCode.MethodNotAllowed, (await world.Owner.GetAsync(Machines(world.PublicLaundry))).StatusCode);
    }

    private sealed record Listed(Guid MachineId, string DeviceId, string? Name);

    private static async Task<List<Listed>> ListAsync(MachineWorld world, Guid laundry)
    {
        var response = await world.Owner.GetAsync(List(laundry));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response)).GetProperty("items").EnumerateArray()
            .Select(i => new Listed(i.GetProperty("machineId").GetGuid(), i.GetProperty("deviceId").GetString()!, i.GetProperty("name").GetString()))
            .ToList();
    }
}
