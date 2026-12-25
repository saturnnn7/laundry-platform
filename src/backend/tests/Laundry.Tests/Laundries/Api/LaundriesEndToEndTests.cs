using System.Net;
using System.Text.Json;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;

namespace Laundry.Tests.Laundries.Api;

// The whole story over HTTP on a real database: two people, one Private laundry, an invite, a hand
// over of the Admin role and a member who leaves. Registering, confirming by the captured mail and
// signing in are done through the real routes by NewCallerAsync.
[Collection(PostgresCollection.Name)]
public class LaundriesEndToEndTests(PostgresFixture postgres)
{
    [Fact]
    public async Task TwoAccounts_CreateInviteJoinPromoteAndLeave()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);

        // 1 Register both accounts, confirm both by the mail that was sent, sign in.
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");

        // 2 Anna creates a Private laundry and is its Admin.
        var created = await anna.PostAsync("/api/v1/laundries", Body(("name", "Dorm Laundry"), ("visibility", "private")));
        Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        var laundry = (await JsonOf(created)).GetProperty("id").GetGuid();
        Assert.Equal("admin", (await JsonOf(created)).GetProperty("role").GetString());

        // 3 Ben cannot see it, and cannot join it by id.
        await AssertProblemAsync(await ben.GetAsync($"/api/v1/laundries/{laundry}"), HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(await ben.PostAsync($"/api/v1/laundries/{laundry}/join", new { }), HttpStatusCode.NotFound, "laundry-not-found");

        // 4 Anna makes an invite for a Resident. The code is in this answer only.
        var invite = await anna.PostAsync(
            $"/api/v1/laundries/{laundry}/invites",
            new { role = "resident", maxUses = 1, expiresAt = DateTime.UtcNow.AddDays(3).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") });
        Assert.Equal(HttpStatusCode.Created, invite.StatusCode);
        var code = (await JsonOf(invite)).GetProperty("code").GetString()!;

        // 5 Ben joins with the code.
        var joined = await ben.PostAsync("/api/v1/laundries/join", new { code });
        Assert.Equal(HttpStatusCode.OK, joined.StatusCode);
        var joinedJson = await JsonOf(joined);
        Assert.Equal(laundry, joinedJson.GetProperty("id").GetGuid());
        Assert.Equal("resident", joinedJson.GetProperty("role").GetString());
        Assert.Equal("used-up", (await JsonOf(await anna.GetAsync($"/api/v1/laundries/{laundry}/invites")))
            .GetProperty("items").EnumerateArray().Single().GetProperty("state").GetString());

        // 6 Anna lists the members: both, with emails and roles. Ben cannot list them.
        var members = (await JsonOf(await anna.GetAsync($"/api/v1/laundries/{laundry}/members"))).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(
            new[] { "anna@example.com/admin", "ben@example.com/resident" },
            members.Select(m => $"{m.GetProperty("email").GetString()}/{m.GetProperty("role").GetString()}").Order().ToArray());
        await AssertProblemAsync(await ben.GetAsync($"/api/v1/laundries/{laundry}/members"), HttpStatusCode.Forbidden, "laundry-admin-required");

        // 7 Anna promotes Ben to Admin.
        var promoted = await anna.PatchAsync($"/api/v1/laundries/{laundry}/members/{ben.Id}", new { role = "admin" });
        Assert.Equal(HttpStatusCode.OK, promoted.StatusCode);
        Assert.Equal("admin", (await JsonOf(promoted)).GetProperty("role").GetString());

        // 8 Anna leaves. She was one of two Admins, so it is allowed.
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"/api/v1/laundries/{laundry}/members/me")).StatusCode);

        // 9 Anna, with the same token, now gets 404: the laundry is Private and she is not in it.
        await AssertProblemAsync(await anna.GetAsync($"/api/v1/laundries/{laundry}"), HttpStatusCode.NotFound, "laundry-not-found");
        Assert.Empty((await JsonOf(await anna.GetAsync("/api/v1/laundries/mine"))).GetProperty("items").EnumerateArray());

        // Ben is the Admin, and the only member.
        var benView = await JsonOf(await ben.GetAsync($"/api/v1/laundries/{laundry}"));
        Assert.Equal("admin", benView.GetProperty("role").GetString());
        Assert.Equal(
            [ben.Id],
            (await JsonOf(await ben.GetAsync($"/api/v1/laundries/{laundry}/members"))).GetProperty("items").EnumerateArray()
                .Select(m => m.GetProperty("accountId").GetGuid()).ToList());
    }
}
