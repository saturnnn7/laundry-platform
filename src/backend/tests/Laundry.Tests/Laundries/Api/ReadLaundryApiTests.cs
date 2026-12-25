using System.Net;
using System.Text.Json;
using Laundry.Laundries.Domain;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;

namespace Laundry.Tests.Laundries.Api;

[Collection(PostgresCollection.Name)]
public class ReadLaundryApiTests(PostgresFixture postgres)
{
    private const string Laundries = "/api/v1/laundries";

    [Fact]
    public async Task Read_ByAnAdmin_ShowsTheLaundryAndTheRole()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var id = await anna.CreateLaundryAsync("Dorm 5", "private");

        var response = await anna.GetAsync($"{Laundries}/{id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        Assert.Equal(id, json.GetProperty("id").GetGuid());
        Assert.Equal("Dorm 5", json.GetProperty("name").GetString());
        Assert.Equal("private", json.GetProperty("visibility").GetString());
        Assert.Equal("admin", json.GetProperty("role").GetString());
    }

    [Fact]
    public async Task Read_ByAnUnconfirmedAccount_ShowsAPublicLaundryWithANullRole()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var visitor = await host.NewCallerAsync("visitor", confirmed: false);
        var id = await anna.CreateLaundryAsync("Open Laundry", "public");

        var response = await visitor.GetAsync($"{Laundries}/{id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        Assert.Equal("Open Laundry", json.GetProperty("name").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("role").ValueKind);
    }

    [Fact]
    public async Task Read_ByAConfirmedNonMember_ShowsAPublicLaundryWithANullRole()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var id = await anna.CreateLaundryAsync();

        var json = await JsonOf(await ben.GetAsync($"{Laundries}/{id}"));

        Assert.Equal(JsonValueKind.Null, json.GetProperty("role").ValueKind);
    }

    [Theory]
    [InlineData(LaundryRole.Resident, "resident")]
    [InlineData(LaundryRole.Technician, "technician")]
    [InlineData(LaundryRole.Admin, "admin")]
    public async Task Read_ByAMemberOfAPrivateLaundry_ShowsItWithTheRoleOfTheCaller(LaundryRole role, string expected)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var id = await anna.CreateLaundryAsync(visibility: "private");
        await host.AddMemberAsync(id, ben, role);

        var response = await ben.GetAsync($"{Laundries}/{id}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(expected, (await JsonOf(response)).GetProperty("role").GetString());
    }

    [Fact]
    public async Task Read_AnUnknownIdAndAPrivateLaundryOfSomeoneElse_GiveTheSame404()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var privateId = await anna.CreateLaundryAsync(visibility: "private");

        var unknown = await ben.GetAsync($"{Laundries}/{Guid.NewGuid()}");
        var hidden = await ben.GetAsync($"{Laundries}/{privateId}");

        await AssertProblemAsync(unknown, HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "laundry-not-found");
        Assert.Equal(await ProblemShapeAsync(unknown), await ProblemShapeAsync(hidden));
    }

    [Fact]
    public async Task Read_APrivateLaundryTurnedPublic_BecomesVisible()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var id = await anna.CreateLaundryAsync(visibility: "private");
        Assert.Equal(HttpStatusCode.NotFound, (await ben.GetAsync($"{Laundries}/{id}")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await anna.PatchAsync($"{Laundries}/{id}", Patch(("visibility", "public")))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await ben.GetAsync($"{Laundries}/{id}")).StatusCode);
    }

    [Fact]
    public async Task Read_WithAnIdThatIsNotAGuid_Answers404NotFound()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");

        await AssertProblemAsync(await anna.GetAsync($"{Laundries}/not-a-guid"), HttpStatusCode.NotFound, "not-found");
    }
}
