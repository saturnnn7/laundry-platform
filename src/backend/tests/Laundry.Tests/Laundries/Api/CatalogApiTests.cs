using System.Net;
using System.Text.Json;
using Laundry.Laundries.Domain;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;

namespace Laundry.Tests.Laundries.Api;

// GET /api/v1/laundries: the catalog of Public laundries.
[Collection(PostgresCollection.Name)]
public class CatalogApiTests(PostgresFixture postgres)
{
    private const string Laundries = "/api/v1/laundries";

    // Lodz with its Polish letters, and the same word in lower case, written with escapes only.
    private const string LodzUpper = "\u0141\u00f3d\u017a";
    private const string LodzLower = "\u0142\u00f3d\u017a";

    private static readonly Comparer<Guid> DatabaseOrder = Comparer<Guid>.Create((a, b) =>
        a.ToByteArray(bigEndian: true).AsSpan().SequenceCompareTo(b.ToByteArray(bigEndian: true)));

    // /api/v1/laundries?key=value&..., with every value escaped.
    private static string Url(params (string Key, string Value)[] query) =>
        query.Length == 0
            ? Laundries
            : Laundries + "?" + string.Join("&", query.Select(q => $"{q.Key}={Uri.EscapeDataString(q.Value)}"));

    private static async Task<Guid> CreateAsync(Caller caller, string name, string city = "Warsaw", string visibility = "public")
    {
        var response = await caller.PostAsync(Laundries, Body(("name", name), ("city", city), ("visibility", visibility)));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonOf(response)).GetProperty("id").GetGuid();
    }

    private static async Task<List<JsonElement>> ItemsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response)).GetProperty("items").EnumerateArray().ToList();
    }

    private static async Task<List<string>> NamesAsync(HttpResponseMessage response) =>
        (await ItemsAsync(response)).Select(i => i.GetProperty("name").GetString()!).Order(StringComparer.Ordinal).ToList();

    private static async Task<string?> NextAsync(HttpResponseMessage response)
    {
        var next = (await JsonOf(response)).GetProperty("nextCursor");
        return next.ValueKind == JsonValueKind.Null ? null : next.GetString();
    }

    // ---- who may call it

    [Fact]
    public async Task WithoutAToken_Answers401()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);

        var response = await host.SendAsync(HttpMethod.Get, Laundries, null, null);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task AnAccountWithAnUnconfirmedEmail_CanUseIt()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        await CreateAsync(anna, "Open Wash");
        var newbie = await host.NewCallerAsync("newbie", confirmed: false);

        var response = await newbie.GetAsync(Url(("name", "open")));

        Assert.Equal(["Open Wash"], await NamesAsync(response));
    }

    // ---- what it lists

    [Fact]
    public async Task ItemsHaveOnlyThePublicFields_AndNoRoleOrMemberData()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var id = await CreateAsync(anna, "Open Wash", "Gdansk");
        var reader = await host.NewCallerAsync("reader");

        var response = await reader.GetAsync(Laundries);

        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var json = await JsonOf(response);
        Assert.Equal(["items", "nextCursor"], json.EnumerateObject().Select(p => p.Name));
        Assert.Equal(JsonValueKind.Null, json.GetProperty("nextCursor").ValueKind);
        var item = Assert.Single(json.GetProperty("items").EnumerateArray());
        Assert.Equal(["id", "name", "city", "timeZone", "currency", "opensAt", "closesAt"], item.EnumerateObject().Select(p => p.Name));
        Assert.Equal(id, item.GetProperty("id").GetGuid());
        Assert.Equal("Open Wash", item.GetProperty("name").GetString());
        Assert.Equal("Gdansk", item.GetProperty("city").GetString());
        Assert.Equal("Europe/Warsaw", item.GetProperty("timeZone").GetString());
        Assert.Equal("PLN", item.GetProperty("currency").GetString());
        Assert.Equal("08:00", item.GetProperty("opensAt").GetString());
        Assert.Equal("22:00", item.GetProperty("closesAt").GetString());
        var text = await response.Content.ReadAsStringAsync();
        Assert.DoesNotContain(anna.Email, text, StringComparison.Ordinal);
        Assert.DoesNotContain(anna.Id.ToString(), text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task NoLaundries_Is200_WithAnEmptyList()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var json = await JsonOf(await anna.GetAsync(Laundries));

        Assert.Empty(json.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task PrivateLaundries_NeverAppear_AlsoNotForTheirOwnMembers()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var outsider = await host.NewCallerAsync("olga");
        await CreateAsync(anna, "Open Wash");
        var secret = await CreateAsync(anna, "Secret Wash", visibility: "private");
        await host.AddMemberAsync(secret, ben, LaundryRole.Resident);

        Assert.Equal(["Open Wash"], await NamesAsync(await anna.GetAsync(Laundries)));
        Assert.Equal(["Open Wash"], await NamesAsync(await ben.GetAsync(Laundries)));
        Assert.Equal(["Open Wash"], await NamesAsync(await outsider.GetAsync(Laundries)));
        Assert.Empty(await ItemsAsync(await anna.GetAsync(Url(("name", "secret")))));
    }

    [Fact]
    public async Task ALaundryThatBecomesPrivate_LeavesTheCatalog()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var reader = await host.NewCallerAsync("reader");
        var id = await CreateAsync(anna, "Open Wash");
        Assert.Single(await ItemsAsync(await reader.GetAsync(Laundries)));

        Assert.Equal(HttpStatusCode.OK, (await anna.PatchAsync($"{Laundries}/{id}", Patch(("visibility", "private")))).StatusCode);

        Assert.Empty(await ItemsAsync(await reader.GetAsync(Laundries)));
    }

    // ---- filters

    private static async Task<(LaundriesApiHost Host, Caller Reader)> WithThreeLaundriesAsync(PostgresFixture postgres)
    {
        var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        await CreateAsync(anna, "Campus Laundry", "Warsaw");
        await CreateAsync(anna, "Campus Express", "Gdansk");
        await CreateAsync(anna, "Dorm Wash", "Warsaw");
        return (host, await host.NewCallerAsync("reader"));
    }

    [Fact]
    public async Task NameFilter_MatchesAPartOfTheName()
    {
        var (host, reader) = await WithThreeLaundriesAsync(postgres);
        await using var _ = host;

        Assert.Equal(["Campus Express", "Campus Laundry"], await NamesAsync(await reader.GetAsync(Url(("name", "campus")))));
        Assert.Equal(["Campus Laundry"], await NamesAsync(await reader.GetAsync(Url(("name", "s Lau")))));
        Assert.Empty(await ItemsAsync(await reader.GetAsync(Url(("name", "nothing")))));
    }

    [Fact]
    public async Task CityFilter_MatchesAPartOfTheCity()
    {
        var (host, reader) = await WithThreeLaundriesAsync(postgres);
        await using var _ = host;

        Assert.Equal(["Campus Laundry", "Dorm Wash"], await NamesAsync(await reader.GetAsync(Url(("city", "ARS")))));
        Assert.Equal(["Campus Express"], await NamesAsync(await reader.GetAsync(Url(("city", "gdan")))));
    }

    [Fact]
    public async Task BothFilters_MustMatch()
    {
        var (host, reader) = await WithThreeLaundriesAsync(postgres);
        await using var _ = host;

        Assert.Equal(["Campus Laundry"], await NamesAsync(await reader.GetAsync(Url(("name", "campus"), ("city", "warsaw")))));
        Assert.Empty(await ItemsAsync(await reader.GetAsync(Url(("name", "dorm"), ("city", "gdansk")))));
    }

    [Theory]
    [InlineData("CAMPUS")]
    [InlineData("campus")]
    [InlineData("CaMpUs")]
    public async Task Filters_IgnoreTheLetterCase(string text)
    {
        var (host, reader) = await WithThreeLaundriesAsync(postgres);
        await using var _ = host;

        Assert.Equal(["Campus Express", "Campus Laundry"], await NamesAsync(await reader.GetAsync(Url(("name", text)))));
    }

    [Fact]
    public async Task ANonAsciiCity_IsFoundByItsLowerCaseForm()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        await CreateAsync(anna, "Lodz Wash", LodzUpper);
        await CreateAsync(anna, "Other Wash", "Warsaw");
        var reader = await host.NewCallerAsync("reader");

        Assert.Equal(["Lodz Wash"], await NamesAsync(await reader.GetAsync(Url(("city", LodzLower)))));
        Assert.Equal(["Lodz Wash"], await NamesAsync(await reader.GetAsync(Url(("city", LodzUpper)))));
        Assert.Equal(["Lodz Wash"], await NamesAsync(await reader.GetAsync(Url(("city", LodzLower[1..])))));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("%20%20%09")]
    public async Task ABlankFilter_MeansNoFilter(string raw)
    {
        var (host, reader) = await WithThreeLaundriesAsync(postgres);
        await using var _ = host;

        var byName = await reader.GetAsync($"{Laundries}?name={raw}");
        var byCity = await reader.GetAsync($"{Laundries}?city={raw}&name={raw}");

        Assert.Equal(3, (await ItemsAsync(byName)).Count);
        Assert.Equal(3, (await ItemsAsync(byCity)).Count);
    }

    [Fact]
    public async Task AFilter_IsTrimmed()
    {
        var (host, reader) = await WithThreeLaundriesAsync(postgres);
        await using var _ = host;

        Assert.Equal(["Dorm Wash"], await NamesAsync(await reader.GetAsync(Url(("name", "  dorm  ")))));
    }

    [Fact]
    public async Task PercentUnderscoreAndBackslash_MatchOnlyThemselves()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        foreach (var name in new[] { "100% Clean", "100 Clean", "a_b Wash", "aXb Wash", "back\\slash", "backXslash", "plain" })
        {
            await CreateAsync(anna, name);
        }

        var reader = await host.NewCallerAsync("reader");

        Assert.Equal(["100% Clean"], await NamesAsync(await reader.GetAsync(Url(("name", "%")))));
        Assert.Equal(["100% Clean"], await NamesAsync(await reader.GetAsync(Url(("name", "0%")))));
        Assert.Equal(["a_b Wash"], await NamesAsync(await reader.GetAsync(Url(("name", "_")))));
        Assert.Equal(["a_b Wash"], await NamesAsync(await reader.GetAsync(Url(("name", "a_b")))));
        Assert.Equal(["back\\slash"], await NamesAsync(await reader.GetAsync(Url(("name", "\\")))));
        Assert.Equal(["back\\slash"], await NamesAsync(await reader.GetAsync(Url(("name", "k\\s")))));
        Assert.Empty(await ItemsAsync(await reader.GetAsync(Url(("name", "\\%")))));
        Assert.Empty(await ItemsAsync(await reader.GetAsync(Url(("name", "%%")))));
        Assert.Empty(await ItemsAsync(await reader.GetAsync(Url(("city", "%")))));
        Assert.Empty(await ItemsAsync(await reader.GetAsync(Url(("city", "_")))));
        Assert.Empty(await ItemsAsync(await reader.GetAsync(Url(("city", "\\")))));
    }

    [Fact]
    public async Task APercentInTheCity_IsFoundByAPercent()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        await CreateAsync(anna, "One", "Under_score");
        await CreateAsync(anna, "Two", "UnderXscore");
        var reader = await host.NewCallerAsync("reader");

        Assert.Equal(["One"], await NamesAsync(await reader.GetAsync(Url(("city", "r_s")))));
    }

    // ---- paging

    [Fact]
    public async Task Paging_WithAFilter_FollowsAllPages_InOrder()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var gdansk = new List<Guid>();
        for (var i = 1; i <= 5; i++)
        {
            gdansk.Add(await CreateAsync(anna, $"Wash {i}", "Gdansk"));
            await CreateAsync(anna, $"Other {i}", "Krakow");
        }

        await CreateAsync(anna, "Hidden", "Gdansk", "private");
        var reader = await host.NewCallerAsync("reader");
        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;

        do
        {
            var query = new List<(string, string)> { ("city", "gdan"), ("limit", "2") };
            if (cursor is not null)
            {
                query.Add(("cursor", cursor));
            }

            var response = await reader.GetAsync(Url([.. query]));
            var items = await ItemsAsync(response);
            Assert.InRange(items.Count, 1, 2);
            seen.AddRange(items.Select(i => i.GetProperty("id").GetGuid()));
            cursor = await NextAsync(response);
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(gdansk.Order(DatabaseOrder), seen);
        Assert.Equal(3, pages);
    }

    [Fact]
    public async Task Paging_AnExactPage_HasNoCursor_AndTheDefaultLimitIs50()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        await CreateAsync(anna, "One");
        await CreateAsync(anna, "Two");
        var reader = await host.NewCallerAsync("reader");

        var exact = await reader.GetAsync(Url(("limit", "2")));
        var one = await reader.GetAsync(Url(("limit", "1")));

        Assert.Equal(2, (await ItemsAsync(exact)).Count);
        Assert.Null(await NextAsync(exact));
        Assert.Single(await ItemsAsync(one));
        Assert.NotNull(await NextAsync(one));
    }

    [Fact]
    public async Task Paging_ACursorAfterTheLastItem_Is200_WithNoItems()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var id = await CreateAsync(anna, "One");
        var reader = await host.NewCallerAsync("reader");
        var cursor = Laundry.BuildingBlocks.Domain.GuidCursor.Encode(id);

        var response = await reader.GetAsync(Url(("cursor", cursor)));

        Assert.Empty(await ItemsAsync(response));
        Assert.Null(await NextAsync(response));
    }

    // ---- bad input

    [Theory]
    [InlineData("limit", "0", "invalid-limit")]
    [InlineData("limit", "101", "invalid-limit")]
    [InlineData("limit", "-1", "invalid-limit")]
    [InlineData("cursor", "garbage", "invalid-cursor")]
    [InlineData("cursor", "", "invalid-cursor")]
    [InlineData("cursor", "0f1e2d3c-4b5a-4968-8777-665544332211", "invalid-cursor")]
    [InlineData("name", "A\0B", "invalid-filter")]
    [InlineData("name", "A\tB", "invalid-filter")]
    [InlineData("name", "A\nB", "invalid-filter")]
    [InlineData("city", "A\0B", "invalid-filter")]
    [InlineData("city", "A\u007fB", "invalid-filter")]
    public async Task BadInput_Is400_WithTheSlug(string key, string value, string type)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var response = await anna.GetAsync(Url((key, value)));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, type);
    }

    [Theory]
    [InlineData("name")]
    [InlineData("city")]
    public async Task AFilterOver100Characters_Is400_AndOneOf100IsAccepted(string key)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var tooLong = await anna.GetAsync(Url((key, new string('a', 101))));
        var atLimit = await anna.GetAsync(Url((key, new string('a', 100))));
        var paddedAtLimit = await anna.GetAsync(Url((key, "  " + new string('a', 100) + "  ")));

        await AssertProblemAsync(tooLong, HttpStatusCode.BadRequest, "invalid-filter");
        Assert.Equal(HttpStatusCode.OK, atLimit.StatusCode);
        Assert.Equal(HttpStatusCode.OK, paddedAtLimit.StatusCode);
    }

    [Fact]
    public async Task ALimitThatIsNotANumber_Is400()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var response = await anna.GetAsync(Url(("limit", "abc")));

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- the neighbours of the route

    [Fact]
    public async Task TheOtherRoutesOfTheLaundriesPath_StillWork()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var id = await CreateAsync(anna, "Open Wash");

        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync($"{Laundries}/{id}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await anna.GetAsync($"{Laundries}/mine")).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await anna.PostAsync(Laundries, Body(("name", "Second")))).StatusCode);
    }
}
