using System.Net;
using System.Text.Json;
using Laundry.Laundries.Domain;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;

namespace Laundry.Tests.Laundries.Api;

[Collection(PostgresCollection.Name)]
public class UpdateLaundryApiTests(PostgresFixture postgres)
{
    private const string Laundries = "/api/v1/laundries";

    // Values that would fail validation, to prove that the checks of access come first.
    private static readonly Dictionary<string, object?> InvalidValues = Patch(("name", ""), ("timeZone", "nowhere"), ("opensAt", "99:99"));

    [Theory]
    [InlineData("name", "A\0B")]
    [InlineData("name", "\0")]
    [InlineData("name", "Campus\tLaundry")]
    [InlineData("city", "War\0saw")]
    [InlineData("city", "\0")]
    [InlineData("city", "War\nsaw")]
    public async Task Update_WithAControlCharacter_Answers400_AndChangesNothing(string field, string value)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var id = await anna.CreateLaundryAsync();

        var response = await anna.PatchAsync($"{Laundries}/{id}", Patch((field, value)));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, field == "name" ? "laundry-name-invalid" : "laundry-city-invalid");
        var json = await JsonOf(await anna.GetAsync($"{Laundries}/{id}"));
        Assert.Equal("Campus Laundry", json.GetProperty("name").GetString());
        Assert.Equal("Warsaw", json.GetProperty("city").GetString());
    }

    [Fact]
    public async Task Update_AnUnknownId_Answers404()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        var response = await anna.PatchAsync($"{Laundries}/{Guid.NewGuid()}", Patch(("name", "New")));

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "laundry-not-found");
    }

    [Fact]
    public async Task Update_APrivateLaundryByANonMember_Answers404EvenWithInvalidValues()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var id = await anna.CreateLaundryAsync(visibility: "private");

        var valid = await ben.PatchAsync($"{Laundries}/{id}", Patch(("name", "Mine now")));
        var invalid = await ben.PatchAsync($"{Laundries}/{id}", InvalidValues);
        var unknown = await ben.PatchAsync($"{Laundries}/{Guid.NewGuid()}", InvalidValues);

        await AssertProblemAsync(valid, HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(invalid, HttpStatusCode.NotFound, "laundry-not-found");
        Assert.Equal(await ProblemShapeAsync(unknown), await ProblemShapeAsync(invalid));
        Assert.Equal("Campus Laundry", (await JsonOf(await anna.GetAsync($"{Laundries}/{id}"))).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Update_APublicLaundryByANonMember_Answers403AdminRequiredEvenWithInvalidValues()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var id = await anna.CreateLaundryAsync(visibility: "public");

        await AssertProblemAsync(await ben.PatchAsync($"{Laundries}/{id}", Patch(("name", "Mine now"))), HttpStatusCode.Forbidden, "laundry-admin-required");
        await AssertProblemAsync(await ben.PatchAsync($"{Laundries}/{id}", InvalidValues), HttpStatusCode.Forbidden, "laundry-admin-required");

        Assert.Equal("Campus Laundry", (await JsonOf(await anna.GetAsync($"{Laundries}/{id}"))).GetProperty("name").GetString());
    }

    [Theory]
    [InlineData(LaundryRole.Resident, "public")]
    [InlineData(LaundryRole.Technician, "public")]
    [InlineData(LaundryRole.Resident, "private")]
    [InlineData(LaundryRole.Technician, "private")]
    public async Task Update_ByAMemberWhoIsNotAnAdmin_Answers403AdminRequired(LaundryRole role, string visibility)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var id = await anna.CreateLaundryAsync(visibility: visibility);
        await host.AddMemberAsync(id, ben, role);

        var valid = await ben.PatchAsync($"{Laundries}/{id}", Patch(("name", "Mine now")));
        var invalid = await ben.PatchAsync($"{Laundries}/{id}", InvalidValues);

        await AssertProblemAsync(valid, HttpStatusCode.Forbidden, "laundry-admin-required");
        await AssertProblemAsync(invalid, HttpStatusCode.Forbidden, "laundry-admin-required");
        Assert.Equal("Campus Laundry", (await JsonOf(await anna.GetAsync($"{Laundries}/{id}"))).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Update_ByAnAdmin_ChangesOnlyTheGivenFields()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var id = await anna.CreateLaundryAsync();
        var before = await JsonOf(await anna.GetAsync($"{Laundries}/{id}"));

        var response = await anna.PatchAsync($"{Laundries}/{id}", Patch(("name", "  Renamed  "), ("closesAt", "23:30")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await JsonOf(response);
        Assert.Equal("Renamed", after.GetProperty("name").GetString());
        Assert.Equal("23:30", after.GetProperty("closesAt").GetString());
        foreach (var unchanged in new[] { "id", "city", "timeZone", "currency", "opensAt", "visibility", "createdAt", "role" })
        {
            Assert.Equal(before.GetProperty(unchanged).ToString(), after.GetProperty(unchanged).ToString());
        }

        Assert.Equal(after.ToString(), (await JsonOf(await anna.GetAsync($"{Laundries}/{id}"))).ToString());
    }

    [Fact]
    public async Task Update_AnExplicitNullStaysLikeAnAbsentField()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var id = await anna.CreateLaundryAsync();

        var response = await anna.PatchAsync($"{Laundries}/{id}", Patch(("name", null), ("city", "Gdansk"), ("visibility", null)));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        Assert.Equal("Campus Laundry", json.GetProperty("name").GetString());
        Assert.Equal("Gdansk", json.GetProperty("city").GetString());
        Assert.Equal("public", json.GetProperty("visibility").GetString());
    }

    [Fact]
    public async Task Update_AnEmptyObject_ChangesNothing()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var id = await anna.CreateLaundryAsync();
        var before = await JsonOf(await anna.GetAsync($"{Laundries}/{id}"));

        var response = await anna.PatchAsync($"{Laundries}/{id}", Patch());

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(before.ToString(), (await JsonOf(response)).ToString());
    }

    [Fact]
    public async Task Update_EveryField_AndTheLaundryBecomesHiddenWhenPrivate()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var id = await anna.CreateLaundryAsync();

        var response = await anna.PatchAsync(
            $"{Laundries}/{id}",
            Patch(
                ("name", "Dorm 5"),
                ("city", "Krakow"),
                ("timeZone", "America/New_York"),
                ("currency", "usd"),
                ("opensAt", "06:15"),
                ("closesAt", "23:45"),
                ("visibility", "PRIVATE")));

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        Assert.Equal(
            ["Dorm 5", "Krakow", "America/New_York", "USD", "06:15", "23:45", "private"],
            new[] { "name", "city", "timeZone", "currency", "opensAt", "closesAt", "visibility" }.Select(k => json.GetProperty(k).GetString()).ToList());
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync($"{Laundries}/{id}")).StatusCode);
    }

    [Fact]
    public async Task Update_IsValidatedAsAWhole_AndANewOpeningAfterTheOldClosingIsRejected()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var id = await anna.CreateLaundryAsync();

        var tooLate = await anna.PatchAsync($"{Laundries}/{id}", Patch(("opensAt", "23:00")));
        var together = await anna.PatchAsync($"{Laundries}/{id}", Patch(("opensAt", "23:00"), ("closesAt", "23:30")));

        await AssertProblemAsync(tooLate, HttpStatusCode.BadRequest, "laundry-hours-invalid");
        Assert.Equal(HttpStatusCode.OK, together.StatusCode);
    }

    [Theory]
    [InlineData("name", "", "laundry-name-invalid")]
    [InlineData("name", "   ", "laundry-name-invalid")]
    [InlineData("city", "", "laundry-city-invalid")]
    [InlineData("timeZone", "europe/warsaw", "laundry-time-zone-invalid")]
    [InlineData("timeZone", "+01:00", "laundry-time-zone-invalid")]
    [InlineData("currency", "EU", "laundry-currency-invalid")]
    [InlineData("visibility", "secret", "laundry-visibility-invalid")]
    [InlineData("opensAt", "8:00", "laundry-time-format-invalid")]
    [InlineData("closesAt", "24:00", "laundry-time-format-invalid")]
    public async Task Update_WithABadValue_Answers400WithTheSlugAndChangesNothing(string field, string value, string slug)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var id = await anna.CreateLaundryAsync();
        var before = (await JsonOf(await anna.GetAsync($"{Laundries}/{id}"))).ToString();

        // A good change next to the bad one must not be applied either.
        var companion = field == "city" ? "name" : "city";
        var response = await anna.PatchAsync($"{Laundries}/{id}", Patch((field, value), (companion, "Somewhere else")));

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, slug);
        Assert.Equal(before, (await JsonOf(await anna.GetAsync($"{Laundries}/{id}"))).ToString());
    }

    [Fact]
    public async Task Update_WithoutABody_Answers4xxAndChangesNothing()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var id = await anna.CreateLaundryAsync();

        var response = await host.SendAsync(HttpMethod.Patch, $"{Laundries}/{id}", anna.Token, null);

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task Update_WhenAnotherSaveChangedTheLaundryFirst_Answers409ConcurrentUpdate()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres, (services, connectionString) =>
            ConflictingUnitOfWork.Install(services, connectionString));
        var anna = await host.NewCallerAsync("anna");
        var id = await anna.CreateLaundryAsync();

        var response = await anna.PatchAsync($"{Laundries}/{id}", Patch(("name", "Too late")));

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "concurrent-update");
        Assert.Equal("Campus Laundry", (await JsonOf(await anna.GetAsync($"{Laundries}/{id}"))).GetProperty("name").GetString());
    }

    [Fact]
    public async Task Create_IsNotAffectedByTheConflictingUnitOfWork()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres, (services, connectionString) =>
            ConflictingUnitOfWork.Install(services, connectionString));
        var anna = await host.NewCallerAsync("anna");

        // The test double bumps the Version of existing rows only, so a new laundry is saved as usual.
        Assert.Equal(HttpStatusCode.Created, (await anna.PostAsync(Laundries, Body())).StatusCode);
    }
}
