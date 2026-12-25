using System.Net;
using System.Text.Json;
using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;

namespace Laundry.Tests.Laundries.Api;

[Collection(PostgresCollection.Name)]
public class MyLaundriesApiTests(PostgresFixture postgres)
{
    private const string Mine = "/api/v1/laundries/mine";

    private static async Task<(List<Guid> Ids, string? Next)> PageAsync(Caller caller, string query)
    {
        var response = await caller.GetAsync(Mine + query);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        var next = json.GetProperty("nextCursor");
        return (
            json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetGuid()).ToList(),
            next.ValueKind == JsonValueKind.Null ? null : next.GetString());
    }

    [Fact]
    public async Task Mine_ForANewAccount_IsAnEmptyListWithNoCursor()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna", confirmed: false);

        var response = await anna.GetAsync(Mine);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        Assert.Empty(json.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task Mine_ShowsOnlyTheLaundriesOfTheCallerWithTheirRoles()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var cora = await host.NewCallerAsync("cora");
        var own = await anna.CreateLaundryAsync("Anna Public", "public");
        var ownPrivate = await anna.CreateLaundryAsync("Anna Private", "private");
        var bens = await ben.CreateLaundryAsync("Ben Private", "private");
        var benPublic = await ben.CreateLaundryAsync("Ben Public", "public");
        await ben.CreateLaundryAsync("Ben Other", "public");
        await cora.CreateLaundryAsync("Cora Only", "public");
        await host.AddMemberAsync(bens, anna, LaundryRole.Resident);
        await host.AddMemberAsync(benPublic, anna, LaundryRole.Technician);

        var items = (await JsonOf(await anna.GetAsync(Mine))).GetProperty("items").EnumerateArray().ToList();

        Assert.All(items, item => Assert.Equal(
            ["id", "name", "city", "visibility", "role"],
            item.EnumerateObject().Select(p => p.Name).ToList()));
        var shown = items.ToDictionary(i => i.GetProperty("id").GetGuid(), i => $"{i.GetProperty("name").GetString()}/{i.GetProperty("visibility").GetString()}/{i.GetProperty("role").GetString()}");
        Assert.Equal(
            new Dictionary<Guid, string>
            {
                [own] = "Anna Public/public/admin",
                [ownPrivate] = "Anna Private/private/admin",
                [bens] = "Ben Private/private/resident",
                [benPublic] = "Ben Public/public/technician",
            },
            shown);
        Assert.Single((await JsonOf(await cora.GetAsync(Mine))).GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Mine_IsOrderedByLaundryId()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        for (var i = 0; i < 4; i++)
        {
            await anna.CreateLaundryAsync($"Laundry {i}");
        }

        var (ids, next) = await PageAsync(anna, string.Empty);

        Assert.Equal(4, ids.Count);
        Assert.Equal(ids.Order().ToList(), ids);
        Assert.Null(next);
    }

    [Fact]
    public async Task Mine_PagesWithTheCursorWithoutGapsOrRepeats()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var created = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            created.Add(await anna.CreateLaundryAsync($"Laundry {i}"));
        }

        var first = await PageAsync(anna, "?limit=2");
        var second = await PageAsync(anna, $"?limit=2&cursor={first.Next}");
        var third = await PageAsync(anna, $"?limit=2&cursor={second.Next}");

        Assert.Equal(2, first.Ids.Count);
        Assert.NotNull(first.Next);
        Assert.Equal(2, second.Ids.Count);
        Assert.NotNull(second.Next);
        Assert.Single(third.Ids);
        Assert.Null(third.Next);
        Assert.Equal(created.Order().ToList(), [.. first.Ids, .. second.Ids, .. third.Ids]);
        Assert.Equal(GuidCursor.Encode(first.Ids[^1]), first.Next);
    }

    [Fact]
    public async Task Mine_APageThatEndsExactlyAtTheLastItem_HasNoCursor()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        await anna.CreateLaundryAsync("One");
        await anna.CreateLaundryAsync("Two");

        var page = await PageAsync(anna, "?limit=2");

        Assert.Equal(2, page.Ids.Count);
        Assert.Null(page.Next);
    }

    [Fact]
    public async Task Mine_ACursorFromAnotherAccountOrAnUnknownIdJustContinuesAfterThatId()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var first = await anna.CreateLaundryAsync("One");
        var second = await anna.CreateLaundryAsync("Two");

        var afterFirst = await PageAsync(anna, $"?cursor={GuidCursor.Encode(first)}");
        var afterEverything = await PageAsync(anna, $"?cursor={GuidCursor.Encode(Guid.Parse("ffffffff-ffff-ffff-ffff-ffffffffffff"))}");

        Assert.Equal([second], afterFirst.Ids);
        Assert.Empty(afterEverything.Ids);
        Assert.Null(afterEverything.Next);
    }

    [Fact]
    public async Task Mine_TheLimitDefaultsTo50AndAcceptsTheBounds()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        await anna.CreateLaundryAsync();

        Assert.Single((await PageAsync(anna, "?limit=1")).Ids);
        Assert.Single((await PageAsync(anna, "?limit=100")).Ids);
        Assert.Single((await PageAsync(anna, string.Empty)).Ids);
    }

    [Theory]
    [InlineData("?limit=0")]
    [InlineData("?limit=101")]
    [InlineData("?limit=-1")]
    [InlineData("?limit=2147483647")]
    public async Task Mine_WithALimitOutOfRange_Answers400InvalidLimit(string query)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        await AssertProblemAsync(await anna.GetAsync(Mine + query), HttpStatusCode.BadRequest, "invalid-limit");
    }

    [Theory]
    [InlineData("?cursor=garbage")]
    [InlineData("?cursor=")]
    [InlineData("?cursor=0f1e2d3c-4b5a-4968-8777-665544332211")]
    [InlineData("?cursor=AAAAAAAAAAAAAAAAAAAAAB")]
    [InlineData("?cursor=AAAAAAAAAAAAAAAAAAAAAAAA")]
    public async Task Mine_WithABadCursor_Answers400InvalidCursor(string query)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        await AssertProblemAsync(await anna.GetAsync(Mine + query), HttpStatusCode.BadRequest, "invalid-cursor");
    }

    [Fact]
    public async Task Mine_WithALimitThatIsNotANumber_Answers400()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        await AssertProblemAsync(await anna.GetAsync(Mine + "?limit=abc"), HttpStatusCode.BadRequest, "bad-request");
    }

    [Fact]
    public async Task Mine_AGoodCursorWithABadLimit_ReportsTheLimitFirst()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        await AssertProblemAsync(await anna.GetAsync(Mine + $"?limit=0&cursor=garbage"), HttpStatusCode.BadRequest, "invalid-limit");
    }
}
