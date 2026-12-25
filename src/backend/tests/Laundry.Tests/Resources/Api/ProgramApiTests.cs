using System.Net;
using System.Text.Json;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;
using static Laundry.Tests.Resources.Api.MachineWorld;

namespace Laundry.Tests.Resources.Api;

// What the four program routes do for an Admin: the answers, every limit and the storage.
[Collection(PostgresCollection.Name)]
public class ProgramApiTests(PostgresFixture postgres)
{
    private static async Task<List<JsonElement>> ItemsAsync(MachineWorld world, Guid laundry, string query = "")
    {
        var response = await world.Owner.GetAsync(Programs(laundry) + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response)).GetProperty("items").EnumerateArray().ToList();
    }

    private static async Task<JsonElement> ProgramAsync(MachineWorld world, Guid laundry, string key) =>
        (await ItemsAsync(world, laundry)).Single(i => i.GetProperty("key").GetString() == key);

    // ---- create

    [Fact]
    public async Task Create_Answers201WithTheProgram_AndNoLocationHeader()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("cotton-40", "washer", "Cotton 40", 95));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Null(response.Headers.Location);
        var body = await JsonOf(response);
        Assert.Equal("cotton-40", body.GetProperty("key").GetString());
        Assert.Equal("washer", body.GetProperty("kind").GetString());
        Assert.Equal("Cotton 40", body.GetProperty("name").GetString());
        Assert.Equal(95, body.GetProperty("minutes").GetInt32());
        Assert.Equal(4, body.EnumerateObject().Count());
        Assert.Equal("cotton-40", (await ProgramAsync(world, world.PublicLaundry, "cotton-40")).GetProperty("key").GetString());
    }

    [Theory]
    [InlineData("washer", "washer")]
    [InlineData("DRYER", "dryer")]
    [InlineData("Dryer", "dryer")]
    public async Task Create_KindIsWasherOrDryerInAnyCase(string sent, string stored)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("k", sent));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(stored, (await JsonOf(response)).GetProperty("kind").GetString());
    }

    [Theory]
    [InlineData("a")]
    [InlineData("0")]
    [InlineData("a-b")]
    [InlineData("eco-40-2")]
    [InlineData("40")]
    public async Task Create_AValidKey_Passes(string key)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        Assert.Equal(HttpStatusCode.Created, (await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram(key))).StatusCode);
    }

    [Fact]
    public async Task Create_KeyLength_SixtyFourPasses_SixtyFiveFails()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        Assert.Equal(HttpStatusCode.Created, (await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram(new string('k', 64)))).StatusCode);
        await AssertProblemAsync(
            await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram(new string('k', 65))), HttpStatusCode.BadRequest, "program-key-invalid");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("Cotton")]
    [InlineData("cotton_40")]
    [InlineData("cotton 40")]
    [InlineData("-cotton")]
    [InlineData("cotton-")]
    [InlineData("cotton--40")]
    [InlineData("cotton.40")]
    [InlineData("cotton/40")]
    [InlineData("cotton\n")]
    [InlineData("caf\u00e9")]
    public async Task Create_ABadKey_Answers400(string? key)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Programs(world.PublicLaundry), Patch(("key", key), ("kind", "washer"), ("name", "N"), ("minutes", 60)));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "program-key-invalid");
        Assert.Empty(await ItemsAsync(world, world.PublicLaundry));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("oven")]
    [InlineData("washers")]
    [InlineData("1")]
    public async Task Create_ABadKind_Answers400(string? kind)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("eco", kind));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "program-kind-invalid");
        Assert.Empty(await ItemsAsync(world, world.PublicLaundry));
    }

    [Fact]
    public async Task Create_NameLength_OneAndFortyPass_FortyOneFails()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        Assert.Equal(HttpStatusCode.Created, (await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("one", name: "a"))).StatusCode);
        var forty = await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("forty", name: " " + new string('n', 40) + " "));
        Assert.Equal(HttpStatusCode.Created, forty.StatusCode);
        Assert.Equal(new string('n', 40), (await JsonOf(forty)).GetProperty("name").GetString());
        await AssertProblemAsync(
            await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("long", name: new string('n', 41))), HttpStatusCode.BadRequest, "program-name-invalid");
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\u0001b")]
    [InlineData("a\tb")]
    [InlineData("a\nb")]
    [InlineData("a\u007Fb")]
    public async Task Create_ABadName_Answers400(string? name)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("eco", name: name));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "program-name-invalid");
        Assert.Empty(await ItemsAsync(world, world.PublicLaundry));
    }

    [Theory]
    [InlineData(5)]
    [InlineData(6)]
    [InlineData(239)]
    [InlineData(240)]
    public async Task Create_MinutesInRange_Pass(int minutes)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("eco", minutes: minutes));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Equal(minutes, (await JsonOf(response)).GetProperty("minutes").GetInt32());
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(0)]
    [InlineData(4)]
    [InlineData(241)]
    [InlineData(100000)]
    public async Task Create_MinutesOutOfRange_Answers400(int minutes)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("eco", minutes: minutes));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "program-minutes-invalid");
        Assert.Empty(await ItemsAsync(world, world.PublicLaundry));
    }

    [Fact]
    public async Task Create_MinutesMissingOrNull_Answers400()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var missing = await world.Owner.PostAsync(Programs(world.PublicLaundry), Patch(("key", "eco"), ("kind", "washer"), ("name", "Eco")));
        var nulled = await world.Owner.PostAsync(Programs(world.PublicLaundry), Patch(("key", "eco"), ("kind", "washer"), ("name", "Eco"), ("minutes", null)));

        await AssertProblemAsync(missing, HttpStatusCode.BadRequest, "program-minutes-invalid");
        await AssertProblemAsync(nulled, HttpStatusCode.BadRequest, "program-minutes-invalid");
    }

    [Fact]
    public async Task Create_MinutesThatIsNotAWholeNumber_Answers400()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("eco", minutes: 10.5));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        Assert.Empty(await ItemsAsync(world, world.PublicLaundry));
    }

    [Fact]
    public async Task Create_WhenSeveralFieldsAreWrong_TheOrderIsKeyKindNameMinutes()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var path = Programs(world.PublicLaundry);

        await AssertProblemAsync(await world.Owner.PostAsync(path, NewProgram("BAD", "oven", "", 1)), HttpStatusCode.BadRequest, "program-key-invalid");
        await AssertProblemAsync(await world.Owner.PostAsync(path, NewProgram("ok", "oven", "", 1)), HttpStatusCode.BadRequest, "program-kind-invalid");
        await AssertProblemAsync(await world.Owner.PostAsync(path, NewProgram("ok", "washer", "", 1)), HttpStatusCode.BadRequest, "program-name-invalid");
        await AssertProblemAsync(await world.Owner.PostAsync(path, NewProgram("ok", "washer", "Ok", 1)), HttpStatusCode.BadRequest, "program-minutes-invalid");
    }

    // ---- create: the key is unique in the laundry

    [Fact]
    public async Task Create_ATakenKey_Answers409_ForTheSameKindAndForTheOtherKind_AndKeepsTheFirst()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", "washer", "First", 30);

        await AssertProblemAsync(
            await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("eco", "washer", "Second", 40)), HttpStatusCode.Conflict, "program-key-taken");
        await AssertProblemAsync(
            await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("eco", "dryer", "Third", 50)), HttpStatusCode.Conflict, "program-key-taken");

        var items = await ItemsAsync(world, world.PublicLaundry);
        Assert.Equal("First", Assert.Single(items).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Create_TheSameKeyInTwoLaundries_IsAllowed_EvenForAnotherAdmin()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        await world.CreateProgramAsync(world.PublicLaundry, "eco", "washer", "A");
        await world.CreateProgramAsync(world.PrivateLaundry, "eco", "dryer", "B");
        Assert.Equal(HttpStatusCode.Created, (await world.OtherAdmin.PostAsync(Programs(world.OtherLaundry), NewProgram("eco"))).StatusCode);

        Assert.Equal("A", (await ProgramAsync(world, world.PublicLaundry, "eco")).GetProperty("name").GetString());
        Assert.Equal("B", (await ProgramAsync(world, world.PrivateLaundry, "eco")).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Create_TheSameKeyAtTheSameTime_OneSucceedsAndTheRestAnswer409()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var responses = await Task.WhenAll(Enumerable.Range(0, 10)
            .Select(i => world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("race", i % 2 == 0 ? "washer" : "dryer", $"Racer {i}", 10 + i))));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.Created));
        foreach (var loser in responses.Where(r => r.StatusCode != HttpStatusCode.Created))
        {
            await AssertProblemAsync(loser, HttpStatusCode.Conflict, "program-key-taken");
        }

        Assert.Equal(["race"], (await ItemsAsync(world, world.PublicLaundry)).Select(i => i.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task Create_TheSameKeyAtTheSameTimeInTwoLaundries_BothSucceed()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var responses = await Task.WhenAll(
            world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram("both")),
            world.Owner.PostAsync(Programs(world.PrivateLaundry), NewProgram("both")));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
    }

    [Fact]
    public async Task Create_ManyDifferentKeysAtTheSameTime_AllSucceed()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var responses = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram($"many-{i}"))));

        Assert.All(responses, r => Assert.Equal(HttpStatusCode.Created, r.StatusCode));
        Assert.Equal(8, (await ItemsAsync(world, world.PublicLaundry)).Count);
    }

    // ---- update

    [Fact]
    public async Task Update_ChangesTheNameAndTheMinutes_AndAnswers200WithTheProgram()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", "dryer", "Before", 30);

        var response = await world.Owner.PatchAsync(ProgramOf(world.PublicLaundry, "eco"), Patch(("name", "  After "), ("minutes", 45)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonOf(response);
        Assert.Equal(("eco", "dryer", "After", 45), (body.GetProperty("key").GetString(), body.GetProperty("kind").GetString(), body.GetProperty("name").GetString(), body.GetProperty("minutes").GetInt32()));
        var stored = await ProgramAsync(world, world.PublicLaundry, "eco");
        Assert.Equal(("After", 45), (stored.GetProperty("name").GetString(), stored.GetProperty("minutes").GetInt32()));
    }

    [Fact]
    public async Task Update_OneFieldAtATime_LeavesTheOtherAlone()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", "washer", "Before", 30);

        await world.Owner.PatchAsync(ProgramOf(world.PublicLaundry, "eco"), Patch(("name", "Named")));
        var afterName = await ProgramAsync(world, world.PublicLaundry, "eco");
        Assert.Equal(("Named", 30), (afterName.GetProperty("name").GetString(), afterName.GetProperty("minutes").GetInt32()));

        await world.Owner.PatchAsync(ProgramOf(world.PublicLaundry, "eco"), Patch(("minutes", 90)));
        var afterMinutes = await ProgramAsync(world, world.PublicLaundry, "eco");
        Assert.Equal(("Named", 90), (afterMinutes.GetProperty("name").GetString(), afterMinutes.GetProperty("minutes").GetInt32()));
    }

    [Fact]
    public async Task Update_AbsentOrNullFields_LeaveEverythingAsItIs()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", "washer", "Keep", 30);
        var path = ProgramOf(world.PublicLaundry, "eco");

        foreach (var body in new[] { Patch(), Patch(("name", null), ("minutes", null)), Patch(("key", null), ("kind", null)) })
        {
            var response = await world.Owner.PatchAsync(path, body);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await JsonOf(response);
            Assert.Equal(("Keep", 30), (json.GetProperty("name").GetString(), json.GetProperty("minutes").GetInt32()));
        }
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("a\u0001b")]
    [InlineData("a\tb")]
    public async Task Update_ABadName_Answers400_AnEmptyNameDoesNotClearIt(string name)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", name: "Keep");

        var response = await world.Owner.PatchAsync(ProgramOf(world.PublicLaundry, "eco"), Patch(("name", name)));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "program-name-invalid");
        Assert.Equal("Keep", (await ProgramAsync(world, world.PublicLaundry, "eco")).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Update_NameLength_FortyPasses_FortyOneFails()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", name: "Keep");
        var path = ProgramOf(world.PublicLaundry, "eco");

        await AssertProblemAsync(await world.Owner.PatchAsync(path, Patch(("name", new string('n', 41)))), HttpStatusCode.BadRequest, "program-name-invalid");
        Assert.Equal(HttpStatusCode.OK, (await world.Owner.PatchAsync(path, Patch(("name", new string('n', 40))))).StatusCode);
    }

    [Theory]
    [InlineData(5, true)]
    [InlineData(240, true)]
    [InlineData(4, false)]
    [InlineData(241, false)]
    [InlineData(0, false)]
    [InlineData(-5, false)]
    public async Task Update_MinutesBoundaries(int minutes, bool valid)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", minutes: 60);

        var response = await world.Owner.PatchAsync(ProgramOf(world.PublicLaundry, "eco"), Patch(("minutes", minutes)));

        if (valid)
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(minutes, (await ProgramAsync(world, world.PublicLaundry, "eco")).GetProperty("minutes").GetInt32());
        }
        else
        {
            await AssertProblemAsync(response, HttpStatusCode.BadRequest, "program-minutes-invalid");
            Assert.Equal(60, (await ProgramAsync(world, world.PublicLaundry, "eco")).GetProperty("minutes").GetInt32());
        }
    }

    [Fact]
    public async Task Update_OneBadFieldChangesNothing_NotEvenTheGoodOne()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", name: "Keep", minutes: 60);

        var response = await world.Owner.PatchAsync(ProgramOf(world.PublicLaundry, "eco"), Patch(("name", "Changed"), ("minutes", 1)));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "program-minutes-invalid");
        var stored = await ProgramAsync(world, world.PublicLaundry, "eco");
        Assert.Equal(("Keep", 60), (stored.GetProperty("name").GetString(), stored.GetProperty("minutes").GetInt32()));
    }

    [Theory]
    [InlineData("key", "other-key")]
    [InlineData("key", "eco")]
    [InlineData("kind", "dryer")]
    [InlineData("kind", "washer")]
    [InlineData("kind", "nonsense")]
    public async Task Update_SendingTheKeyOrTheKind_Answers400_EvenWithTheSameValue_AndChangesNothing(string field, string value)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", "washer", "Keep", 60);
        var path = ProgramOf(world.PublicLaundry, "eco");

        var alone = await world.Owner.PatchAsync(path, Patch((field, value)));
        var withName = await world.Owner.PatchAsync(path, Patch((field, value), ("name", "Changed"), ("minutes", 99)));
        var withBadName = await world.Owner.PatchAsync(path, Patch((field, value), ("name", "")));

        await AssertProblemAsync(alone, HttpStatusCode.BadRequest, "program-field-immutable");
        await AssertProblemAsync(withName, HttpStatusCode.BadRequest, "program-field-immutable");
        await AssertProblemAsync(withBadName, HttpStatusCode.BadRequest, "program-field-immutable");
        var stored = await ProgramAsync(world, world.PublicLaundry, "eco");
        Assert.Equal(("eco", "washer", "Keep", 60), (stored.GetProperty("key").GetString(), stored.GetProperty("kind").GetString(), stored.GetProperty("name").GetString(), stored.GetProperty("minutes").GetInt32()));
    }

    [Fact]
    public async Task Update_OtherUnknownFields_AreIgnored()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", name: "Keep");

        var response = await world.Owner.PatchAsync(ProgramOf(world.PublicLaundry, "eco"), Patch(("price", 100), ("name", "After")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("After", (await JsonOf(response)).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Update_AKeyWithUppercaseInThePath_IsNotFound()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco");

        await AssertProblemAsync(
            await world.Owner.PatchAsync(ProgramOf(world.PublicLaundry, "ECO"), Patch(("name", "x"))), HttpStatusCode.NotFound, "program-not-found");
    }

    // ---- delete

    [Fact]
    public async Task Delete_Answers204_AndTheProgramIsGone_ButTheOthersStay()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco");
        await world.CreateProgramAsync(world.PublicLaundry, "spin");

        var response = await world.Owner.DeleteAsync(ProgramOf(world.PublicLaundry, "eco"));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, response.Content.Headers.ContentLength ?? 0);
        Assert.Equal(["spin"], (await ItemsAsync(world, world.PublicLaundry)).Select(i => i.GetProperty("key").GetString()));
    }

    [Fact]
    public async Task Delete_ASecondTime_Answers404_AndSoDoesUpdate()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco");
        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.DeleteAsync(ProgramOf(world.PublicLaundry, "eco"))).StatusCode);

        await AssertProblemAsync(await world.Owner.DeleteAsync(ProgramOf(world.PublicLaundry, "eco")), HttpStatusCode.NotFound, "program-not-found");
        await AssertProblemAsync(
            await world.Owner.PatchAsync(ProgramOf(world.PublicLaundry, "eco"), Patch(("name", "x"))), HttpStatusCode.NotFound, "program-not-found");
    }

    [Fact]
    public async Task Delete_OnlyTouchesTheOwnLaundry()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco");
        await world.CreateProgramAsync(world.PrivateLaundry, "eco");

        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.DeleteAsync(ProgramOf(world.PublicLaundry, "eco"))).StatusCode);

        Assert.Empty(await ItemsAsync(world, world.PublicLaundry));
        Assert.Single(await ItemsAsync(world, world.PrivateLaundry));
    }

    [Fact]
    public async Task Delete_AtTheSameTime_OneAnswers204AndTheRestAnswer404()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco");

        var responses = await Task.WhenAll(Enumerable.Range(0, 6).Select(_ => world.Owner.DeleteAsync(ProgramOf(world.PublicLaundry, "eco"))));

        Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.NoContent));
        foreach (var loser in responses.Where(r => r.StatusCode != HttpStatusCode.NoContent))
        {
            await AssertProblemAsync(loser, HttpStatusCode.NotFound, "program-not-found");
        }
    }

    [Fact]
    public async Task Delete_ThenCreateTheSameKey_Works_AlsoForTheOtherKind()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", "washer");
        Assert.Equal(HttpStatusCode.NoContent, (await world.Owner.DeleteAsync(ProgramOf(world.PublicLaundry, "eco"))).StatusCode);

        await world.CreateProgramAsync(world.PublicLaundry, "eco", "dryer", "Again", 20);

        Assert.Equal("dryer", (await ProgramAsync(world, world.PublicLaundry, "eco")).GetProperty("kind").GetString());
    }

    // ---- list

    [Fact]
    public async Task List_AnEmptyLaundry_GivesAnEmptyList()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        var response = await world.Owner.GetAsync(Programs(world.PublicLaundry));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await JsonOf(response);
        Assert.Empty(body.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, body.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task List_ShowsOnlyTheProgramsOfTheLaundry_WithAllFields()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco", "dryer", "Eco dry", 25);
        await world.CreateProgramAsync(world.PrivateLaundry, "other");

        var items = await ItemsAsync(world, world.PublicLaundry);

        var item = Assert.Single(items);
        Assert.Equal(("eco", "dryer", "Eco dry", 25), (item.GetProperty("key").GetString(), item.GetProperty("kind").GetString(), item.GetProperty("name").GetString(), item.GetProperty("minutes").GetInt32()));
        Assert.Equal(4, item.EnumerateObject().Count());
    }

    [Theory]
    [InlineData("washer", new[] { "w1", "w2" })]
    [InlineData("dryer", new[] { "d1" })]
    [InlineData("DRYER", new[] { "d1" })]
    public async Task List_TheKindFilter_ShowsOneKind(string kind, string[] expected)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "w1", "washer");
        await world.CreateProgramAsync(world.PublicLaundry, "d1", "dryer");
        await world.CreateProgramAsync(world.PublicLaundry, "w2", "washer");

        var items = await ItemsAsync(world, world.PublicLaundry, $"?kind={kind}");

        Assert.Equal(expected.Order(), items.Select(i => i.GetProperty("key").GetString()!).Order());
    }

    [Theory]
    [InlineData("?kind=oven")]
    [InlineData("?kind=")]
    [InlineData("?kind=1")]
    public async Task List_ABadKindFilter_Answers400(string query)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        await AssertProblemAsync(await world.Owner.GetAsync(Programs(world.PublicLaundry) + query), HttpStatusCode.BadRequest, "program-kind-invalid");
    }

    [Theory]
    [InlineData("?limit=0", "invalid-limit")]
    [InlineData("?limit=101", "invalid-limit")]
    [InlineData("?limit=-1", "invalid-limit")]
    [InlineData("?cursor=", "invalid-cursor")]
    [InlineData("?cursor=nope", "invalid-cursor")]
    [InlineData("?cursor=AAAAAAAAAAAAAAAAAAAAAA-", "invalid-cursor")]
    public async Task List_ABadLimitOrCursor_Answers400(string query, string slug)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);

        await AssertProblemAsync(await world.Owner.GetAsync(Programs(world.PublicLaundry) + query), HttpStatusCode.BadRequest, slug);
    }

    [Fact]
    public async Task List_LimitBoundaries_OneAndHundredPass_AndALimitThatIsNotANumberIsBadRequest()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        await world.CreateProgramAsync(world.PublicLaundry, "eco");

        Assert.Single(await ItemsAsync(world, world.PublicLaundry, "?limit=1"));
        Assert.Single(await ItemsAsync(world, world.PublicLaundry, "?limit=100"));
        await AssertProblemAsync(await world.Owner.GetAsync(Programs(world.PublicLaundry) + "?limit=abc"), HttpStatusCode.BadRequest, "bad-request");
    }

    [Fact]
    public async Task List_Pages_CoverEveryProgramOnce_AndTheLastPageHasNoCursor()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        foreach (var i in Enumerable.Range(0, 7))
        {
            await world.CreateProgramAsync(world.PublicLaundry, $"p-{i}", i % 2 == 0 ? "washer" : "dryer");
        }

        await world.CreateProgramAsync(world.PrivateLaundry, "elsewhere");
        var seen = new List<string>();
        var pages = 0;
        string? cursor = null;
        do
        {
            var response = await world.Owner.GetAsync(Programs(world.PublicLaundry) + "?limit=3" + (cursor is null ? "" : $"&cursor={cursor}"));
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await JsonOf(response);
            var keys = body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()!).ToList();
            seen.AddRange(keys);
            pages++;
            cursor = body.GetProperty("nextCursor").GetString();
            Assert.True(cursor is null || keys.Count == 3);
        }
        while (cursor is not null && pages < 10);

        Assert.Equal(3, pages);
        Assert.Equal(7, seen.Count);
        Assert.Equal(7, seen.Distinct().Count());
        Assert.DoesNotContain("elsewhere", seen);
    }

    [Fact]
    public async Task List_PagesWithAKindFilter_StayInsideTheKind()
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        foreach (var i in Enumerable.Range(0, 5))
        {
            await world.CreateProgramAsync(world.PublicLaundry, $"w-{i}", "washer");
            await world.CreateProgramAsync(world.PublicLaundry, $"d-{i}", "dryer");
        }

        var first = await JsonOf(await world.Owner.GetAsync(Programs(world.PublicLaundry) + "?kind=dryer&limit=2"));
        var second = await JsonOf(await world.Owner.GetAsync(Programs(world.PublicLaundry) + $"?kind=dryer&limit=4&cursor={first.GetProperty("nextCursor").GetString()}"));

        var keys = first.GetProperty("items").EnumerateArray().Concat(second.GetProperty("items").EnumerateArray())
            .Select(i => i.GetProperty("key").GetString()!).ToList();
        Assert.Equal(5, keys.Count);
        Assert.All(keys, k => Assert.StartsWith("d-", k, StringComparison.Ordinal));
        Assert.Equal(JsonValueKind.Null, second.GetProperty("nextCursor").ValueKind);
    }
}
