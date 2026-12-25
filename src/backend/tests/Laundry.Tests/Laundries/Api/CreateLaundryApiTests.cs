using System.Net;
using System.Text.Json;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;

namespace Laundry.Tests.Laundries.Api;

[Collection(PostgresCollection.Name)]
public class CreateLaundryApiTests(PostgresFixture postgres)
{
    private const string Laundries = "/api/v1/laundries";

    [Theory]
    [InlineData("POST", Laundries)]
    [InlineData("GET", Laundries)]
    [InlineData("GET", Laundries + "/mine")]
    [InlineData("GET", Laundries + "/0f1e2d3c-4b5a-4968-8777-665544332211")]
    [InlineData("PATCH", Laundries + "/0f1e2d3c-4b5a-4968-8777-665544332211")]
    public async Task EveryRoute_WithoutAToken_Answers401(string method, string path)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);

        var response = await host.SendAsync(new HttpMethod(method), path, null, method is "POST" or "PATCH" ? Body() : null);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
        Assert.Equal("Bearer", Assert.Single(response.Headers.WwwAuthenticate).Scheme);
    }

    [Fact]
    public async Task Create_ByAnUnconfirmedAccount_Answers403EmailNotConfirmed()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna", confirmed: false);

        var response = await anna.PostAsync(Laundries, Body());

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "email-not-confirmed");
        var mine = await JsonOf(await anna.GetAsync(Laundries + "/mine"));
        Assert.Empty(mine.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task Create_Answers201WithALocationHeaderAndTheLaundry()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var response = await anna.PostAsync(Laundries, Body(("visibility", "Private")));

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await JsonOf(response);
        var id = json.GetProperty("id").GetGuid();
        Assert.NotEqual(Guid.Empty, id);
        Assert.Equal($"/api/v1/laundries/{id}", response.Headers.Location?.ToString());
        Assert.Equal(
            ["id", "name", "city", "timeZone", "currency", "opensAt", "closesAt", "visibility", "createdAt", "role"],
            json.EnumerateObject().Select(p => p.Name).ToList());
        Assert.Equal("Campus Laundry", json.GetProperty("name").GetString());
        Assert.Equal("Warsaw", json.GetProperty("city").GetString());
        Assert.Equal("Europe/Warsaw", json.GetProperty("timeZone").GetString());
        Assert.Equal("PLN", json.GetProperty("currency").GetString());
        Assert.Equal("08:00", json.GetProperty("opensAt").GetString());
        Assert.Equal("22:00", json.GetProperty("closesAt").GetString());
        Assert.Equal("private", json.GetProperty("visibility").GetString());
        Assert.Equal("admin", json.GetProperty("role").GetString());
        Assert.EndsWith("Z", json.GetProperty("createdAt").GetString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Create_ThenRead_GivesTheSameLaundry()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var created = await anna.PostAsync(Laundries, Body());
        var id = (await JsonOf(created)).GetProperty("id").GetGuid();
        var read = await anna.GetAsync($"{Laundries}/{id}");

        Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        Assert.Equal((await JsonOf(created)).ToString(), (await JsonOf(read)).ToString());
    }

    [Fact]
    public async Task Create_TrimsTextAndStoresTheCurrencyUpperCase()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var json = await JsonOf(await anna.PostAsync(Laundries, Body(("name", "  Dorm 5  "), ("city", " Krakow "), ("currency", "eur"))));

        Assert.Equal("Dorm 5", json.GetProperty("name").GetString());
        Assert.Equal("Krakow", json.GetProperty("city").GetString());
        Assert.Equal("EUR", json.GetProperty("currency").GetString());
    }

    [Fact]
    public async Task Create_TheCallerComesFromTheTokenNotFromTheBody()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");

        var id = (await JsonOf(await anna.PostAsync(Laundries, Body(("accountId", ben.Id), ("role", "resident"))))).GetProperty("id").GetGuid();

        Assert.Equal("admin", (await JsonOf(await anna.GetAsync($"{Laundries}/{id}"))).GetProperty("role").GetString());
        Assert.Equal(JsonValueKind.Null, (await JsonOf(await ben.GetAsync($"{Laundries}/{id}"))).GetProperty("role").ValueKind);
        Assert.Empty((await JsonOf(await ben.GetAsync(Laundries + "/mine"))).GetProperty("items").EnumerateArray());
    }

    [Theory]
    [InlineData("name", "", "laundry-name-invalid")]
    [InlineData("name", "   ", "laundry-name-invalid")]
    [InlineData("name", null, "laundry-name-invalid")]
    [InlineData("city", "", "laundry-city-invalid")]
    [InlineData("city", null, "laundry-city-invalid")]
    [InlineData("timeZone", "europe/warsaw", "laundry-time-zone-invalid")]
    [InlineData("timeZone", "Central European Standard Time", "laundry-time-zone-invalid")]
    [InlineData("timeZone", "+01:00", "laundry-time-zone-invalid")]
    [InlineData("timeZone", "Europe/Nowhere", "laundry-time-zone-invalid")]
    [InlineData("timeZone", null, "laundry-time-zone-invalid")]
    [InlineData("currency", "PL", "laundry-currency-invalid")]
    [InlineData("currency", "P1N", "laundry-currency-invalid")]
    [InlineData("currency", null, "laundry-currency-invalid")]
    [InlineData("visibility", "secret", "laundry-visibility-invalid")]
    [InlineData("visibility", "1", "laundry-visibility-invalid")]
    [InlineData("visibility", "", "laundry-visibility-invalid")]
    [InlineData("visibility", null, "laundry-visibility-invalid")]
    [InlineData("opensAt", "8:00", "laundry-time-format-invalid")]
    [InlineData("opensAt", "08:00:30", "laundry-time-format-invalid")]
    [InlineData("opensAt", "24:00", "laundry-time-format-invalid")]
    [InlineData("opensAt", "abc", "laundry-time-format-invalid")]
    [InlineData("opensAt", null, "laundry-time-format-invalid")]
    [InlineData("closesAt", "25:00", "laundry-time-format-invalid")]
    [InlineData("closesAt", "", "laundry-time-format-invalid")]
    [InlineData("closesAt", null, "laundry-time-format-invalid")]
    public async Task Create_WithABadValue_Answers400WithTheSlug(string field, string? value, string slug)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var response = await anna.PostAsync(Laundries, Body((field, value)));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, slug);
        Assert.Empty((await JsonOf(await anna.GetAsync(Laundries + "/mine"))).GetProperty("items").EnumerateArray());
    }

    [Theory]
    [InlineData("08:00", "08:00")]
    [InlineData("22:00", "08:00")]
    [InlineData("08:01", "08:00")]
    public async Task Create_WithOpeningNotBeforeClosing_Answers400HoursInvalid(string opensAt, string closesAt)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var response = await anna.PostAsync(Laundries, Body(("opensAt", opensAt), ("closesAt", closesAt)));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, "laundry-hours-invalid");
    }

    [Theory]
    [InlineData("name", "A\0B")]
    [InlineData("name", "\0")]
    [InlineData("name", "Campus\tLaundry")]
    [InlineData("name", "Campus\nLaundry")]
    [InlineData("name", "Campus\u007fLaundry")]
    [InlineData("city", "War\0saw")]
    [InlineData("city", "\0")]
    [InlineData("city", "War\rsaw")]
    [InlineData("city", "War\u0085saw")]
    public async Task Create_WithAControlCharacter_Answers400_NotServerError(string field, string value)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var response = await anna.PostAsync(Laundries, Body((field, value)));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, field == "name" ? "laundry-name-invalid" : "laundry-city-invalid");
        var mine = await JsonOf(await anna.GetAsync(Laundries + "/mine"));
        Assert.Empty(mine.GetProperty("items").EnumerateArray());
    }

    [Theory]
    [InlineData("name")]
    [InlineData("city")]
    public async Task Create_WithATextOverTheLimit_Answers400(string field)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var tooLong = await anna.PostAsync(Laundries, Body((field, new string('a', 101))));
        var atLimit = await anna.PostAsync(Laundries, Body((field, new string('a', 100))));

        await AssertProblemAsync(tooLong, HttpStatusCode.BadRequest, field == "name" ? "laundry-name-invalid" : "laundry-city-invalid");
        Assert.Equal(HttpStatusCode.Created, atLimit.StatusCode);
    }

    [Fact]
    public async Task Create_WithAnAbsentField_Answers400WithTheSlugOfThatField()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        await AssertProblemAsync(await anna.PostAsync(Laundries, Body(("name", Omit))), HttpStatusCode.BadRequest, "laundry-name-invalid");
        await AssertProblemAsync(await anna.PostAsync(Laundries, Body(("opensAt", Omit))), HttpStatusCode.BadRequest, "laundry-time-format-invalid");
        await AssertProblemAsync(await anna.PostAsync(Laundries, Body(("visibility", Omit))), HttpStatusCode.BadRequest, "laundry-visibility-invalid");
    }

    [Fact]
    public async Task Create_WithoutABodyOrWithTheWrongJsonTypes_Answers400BadRequest()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        await AssertProblemAsync(await anna.PostAsync(Laundries, Body(("name", 42))), HttpStatusCode.BadRequest, "bad-request");
        var noBody = await host.SendAsync(HttpMethod.Post, Laundries, anna.Token, null);
        Assert.Equal(HttpStatusCode.BadRequest, noBody.StatusCode);
    }

    [Fact]
    public async Task Create_TheSameDataTwice_MakesTwoLaundries()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var first = await anna.CreateLaundryAsync();
        var second = await anna.CreateLaundryAsync();

        Assert.NotEqual(first, second);
        Assert.Equal(2, (await JsonOf(await anna.GetAsync(Laundries + "/mine"))).GetProperty("items").GetArrayLength());
    }
}
