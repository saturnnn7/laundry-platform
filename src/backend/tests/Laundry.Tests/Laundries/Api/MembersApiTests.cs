using System.Net;
using System.Text.Json;
using Laundry.Laundries.Domain;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;

namespace Laundry.Tests.Laundries.Api;

[Collection(PostgresCollection.Name)]
public class MembersApiTests(PostgresFixture postgres)
{
    private static string Members(Guid laundry) => $"/api/v1/laundries/{laundry}/members";

    private static string Member(Guid laundry, Guid account) => $"{Members(laundry)}/{account}";

    private static string Me(Guid laundry) => $"{Members(laundry)}/me";

    // The three routes that only an Admin may call, each with a target and a valid body.
    private static Task<HttpResponseMessage> AdminCallAsync(string call, Caller caller, Guid laundry, Guid target) => call switch
    {
        "list" => caller.GetAsync(Members(laundry)),
        "role" => caller.PatchAsync(Member(laundry, target), new { role = "technician" }),
        "remove" => caller.DeleteAsync(Member(laundry, target)),
        _ => throw new ArgumentOutOfRangeException(nameof(call)),
    };

    private static async Task<List<JsonElement>> ItemsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response)).GetProperty("items").EnumerateArray().ToList();
    }

    private static async Task<List<Guid>> AccountIdsAsync(HttpResponseMessage response) =>
        (await ItemsAsync(response)).Select(i => i.GetProperty("accountId").GetGuid()).ToList();

    private static async Task<string?> NextAsync(HttpResponseMessage response)
    {
        var next = (await JsonOf(response)).GetProperty("nextCursor");
        return next.ValueKind == JsonValueKind.Null ? null : next.GetString();
    }

    // The role the asker has in the laundry, read through the route of one laundry.
    private static async Task<string?> RoleOfAsync(Caller asker, Guid laundry)
    {
        var role = (await JsonOf(await asker.GetAsync($"/api/v1/laundries/{laundry}"))).GetProperty("role");
        return role.ValueKind == JsonValueKind.Null ? null : role.GetString();
    }

    private static string Word(LaundryRole role) => role.ToString().ToLowerInvariant();

    // ---- who may call what ----------------------------------------------------------------

    [Theory]
    [InlineData("GET", "/members")]
    [InlineData("PATCH", "/members/00000000-0000-0000-0000-000000000001")]
    [InlineData("DELETE", "/members/00000000-0000-0000-0000-000000000001")]
    [InlineData("DELETE", "/members/me")]
    public async Task EveryRoute_WithoutAToken_Answers401(string method, string tail)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);

        var response = await host.SendAsync(
            new HttpMethod(method), $"/api/v1/laundries/{Guid.NewGuid()}{tail}", null, method == "PATCH" ? new { role = "admin" } : null);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Theory]
    [InlineData("list")]
    [InlineData("role")]
    [InlineData("remove")]
    public async Task AdminRoutes_ForAnUnknownLaundryAndAPrivateOneOfSomeoneElse_AnswerTheSame404(string call)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var outsider = await host.NewCallerAsync("olga");
        var secret = await anna.CreateLaundryAsync("Secret", "private");

        var unknown = await AdminCallAsync(call, outsider, Guid.NewGuid(), anna.Id);
        var hidden = await AdminCallAsync(call, outsider, secret, anna.Id);

        await AssertProblemAsync(unknown, HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "laundry-not-found");
        Assert.Equal(await ProblemShapeAsync(unknown), await ProblemShapeAsync(hidden));
    }

    [Theory]
    [InlineData("list", "public", null)]
    [InlineData("role", "public", null)]
    [InlineData("remove", "public", null)]
    [InlineData("list", "public", LaundryRole.Resident)]
    [InlineData("role", "public", LaundryRole.Resident)]
    [InlineData("remove", "public", LaundryRole.Resident)]
    [InlineData("list", "private", LaundryRole.Resident)]
    [InlineData("role", "private", LaundryRole.Resident)]
    [InlineData("remove", "private", LaundryRole.Resident)]
    [InlineData("list", "public", LaundryRole.Technician)]
    [InlineData("role", "public", LaundryRole.Technician)]
    [InlineData("remove", "public", LaundryRole.Technician)]
    [InlineData("list", "private", LaundryRole.Technician)]
    [InlineData("role", "private", LaundryRole.Technician)]
    [InlineData("remove", "private", LaundryRole.Technician)]
    public async Task AdminRoutes_ForACallerWhoMaySeeTheLaundryButIsNotAnAdmin_Answer403_AndChangeNothing(
        string call, string visibility, LaundryRole? role)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var caller = await host.NewCallerAsync("carl");
        var laundry = await anna.CreateLaundryAsync("Campus", visibility);
        if (role is { } member)
        {
            await host.AddMemberAsync(laundry, caller, member);
        }

        var response = await AdminCallAsync(call, caller, laundry, anna.Id);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "laundry-admin-required");
        Assert.Equal("admin", await RoleOfAsync(anna, laundry));
        Assert.Equal(role is { } r ? Word(r) : null, await RoleOfAsync(caller, laundry));
    }

    [Fact]
    public async Task AdminRoutes_ThePermissionIsCheckedBeforeTheInput()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var resident = await host.NewCallerAsync("rita");
        var outsider = await host.NewCallerAsync("olga");
        var open = await anna.CreateLaundryAsync("Open", "public");
        var secret = await anna.CreateLaundryAsync("Secret", "private");
        await host.AddMemberAsync(open, resident, LaundryRole.Resident);

        var forbiddenList = await resident.GetAsync(Members(open) + "?limit=0&cursor=bad");
        var forbiddenRole = await resident.PatchAsync(Member(open, anna.Id), new { role = "nonsense" });
        var hiddenList = await outsider.GetAsync(Members(secret) + "?limit=0");
        var hiddenRole = await outsider.PatchAsync(Member(secret, anna.Id), new { role = "nonsense" });

        await AssertProblemAsync(forbiddenList, HttpStatusCode.Forbidden, "laundry-admin-required");
        await AssertProblemAsync(forbiddenRole, HttpStatusCode.Forbidden, "laundry-admin-required");
        await AssertProblemAsync(hiddenList, HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(hiddenRole, HttpStatusCode.NotFound, "laundry-not-found");
    }

    [Fact]
    public async Task AnAdminWithoutAConfirmedEmail_CanUseTheMemberRoutes()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var unconfirmed = await host.NewCallerAsync("ursula", confirmed: false);
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, unconfirmed, LaundryRole.Admin);

        Assert.Equal(2, (await ItemsAsync(await unconfirmed.GetAsync(Members(laundry)))).Count);
        Assert.Equal(HttpStatusCode.NoContent, (await unconfirmed.DeleteAsync(Me(laundry))).StatusCode);
    }

    // ---- the list --------------------------------------------------------------------------

    [Fact]
    public async Task List_ShowsEveryMemberWithEmailRoleAndJoinDate()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var cora = await host.NewCallerAsync("cora");
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, ben, LaundryRole.Resident);
        await host.AddMemberAsync(laundry, cora, LaundryRole.Technician);
        await anna.CreateLaundryAsync("Other");

        var response = await anna.GetAsync(Members(laundry));

        var items = await ItemsAsync(response);
        Assert.All(items, item => Assert.Equal(
            ["accountId", "email", "role", "joinedAt"],
            item.EnumerateObject().Select(p => p.Name).ToList()));
        var shown = items.ToDictionary(
            i => i.GetProperty("accountId").GetGuid(),
            i => $"{i.GetProperty("email").GetString()}/{i.GetProperty("role").GetString()}");
        Assert.Equal(
            new Dictionary<Guid, string>
            {
                [anna.Id] = "anna@example.com/admin",
                [ben.Id] = "ben@example.com/resident",
                [cora.Id] = "cora@example.com/technician",
            },
            shown);
        var ids = items.Select(i => i.GetProperty("accountId").GetGuid()).ToList();
        Assert.Equal(ids.Order().ToList(), ids);
        Assert.All(items, i => Assert.EndsWith("Z", i.GetProperty("joinedAt").GetString()));
        Assert.Null(await NextAsync(response));
    }

    [Fact]
    public async Task List_AMemberThatIdentityDoesNotKnow_HasANullEmail()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var stranger = Guid.NewGuid();
        await host.AddMemberAsync(laundry, stranger, LaundryRole.Resident);

        var items = await ItemsAsync(await anna.GetAsync(Members(laundry)));

        var unknown = items.Single(i => i.GetProperty("accountId").GetGuid() == stranger);
        Assert.Equal(JsonValueKind.Null, unknown.GetProperty("email").ValueKind);
        Assert.Equal("anna@example.com", items.Single(i => i.GetProperty("accountId").GetGuid() == anna.Id).GetProperty("email").GetString());
    }

    [Fact]
    public async Task List_ShowsTheMembersOfThatLaundryOnly()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var mine = await anna.CreateLaundryAsync("Mine");
        var his = await ben.CreateLaundryAsync("His");

        Assert.Equal([anna.Id], await AccountIdsAsync(await anna.GetAsync(Members(mine))));
        Assert.Equal([ben.Id], await AccountIdsAsync(await ben.GetAsync(Members(his))));
    }

    [Fact]
    public async Task List_PagesWithTheCursorWithoutGapsOrRepeats()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var everyone = new List<Guid> { anna.Id };
        for (var i = 0; i < 4; i++)
        {
            var id = Guid.NewGuid();
            everyone.Add(id);
            await host.AddMemberAsync(laundry, id, LaundryRole.Resident);
        }

        var first = await anna.GetAsync(Members(laundry) + "?limit=2");
        var firstIds = await AccountIdsAsync(first);
        var firstNext = await NextAsync(first);
        var second = await anna.GetAsync(Members(laundry) + $"?limit=2&cursor={firstNext}");
        var secondIds = await AccountIdsAsync(second);
        var secondNext = await NextAsync(second);
        var third = await anna.GetAsync(Members(laundry) + $"?limit=2&cursor={secondNext}");
        var thirdIds = await AccountIdsAsync(third);

        Assert.Equal(2, firstIds.Count);
        Assert.NotNull(firstNext);
        Assert.Equal(2, secondIds.Count);
        Assert.NotNull(secondNext);
        Assert.Single(thirdIds);
        Assert.Null(await NextAsync(third));
        Assert.Equal(everyone.Order().ToList(), [.. firstIds, .. secondIds, .. thirdIds]);
    }

    [Fact]
    public async Task List_APageThatEndsExactlyAtTheLastMember_HasNoCursor()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, Guid.NewGuid(), LaundryRole.Resident);

        var response = await anna.GetAsync(Members(laundry) + "?limit=2");

        Assert.Equal(2, (await ItemsAsync(response)).Count);
        Assert.Null(await NextAsync(response));
    }

    [Theory]
    [InlineData("?limit=0", "invalid-limit")]
    [InlineData("?limit=101", "invalid-limit")]
    [InlineData("?limit=-5", "invalid-limit")]
    [InlineData("?limit=abc", "bad-request")]
    [InlineData("?cursor=garbage", "invalid-cursor")]
    [InlineData("?cursor=", "invalid-cursor")]
    [InlineData("?limit=0&cursor=garbage", "invalid-limit")]
    public async Task List_WithABadLimitOrCursor_Answers400(string query, string slug)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        await AssertProblemAsync(await anna.GetAsync(Members(laundry) + query), HttpStatusCode.BadRequest, slug);
    }

    // ---- change a role ---------------------------------------------------------------------

    [Theory]
    [InlineData("technician", "technician")]
    [InlineData("Technician", "technician")]
    [InlineData("ADMIN", "admin")]
    [InlineData("resident", "resident")]
    public async Task ChangeRole_AnAdminChangesTheRoleOfAMember_InAnyLetterCase(string sent, string expected)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, ben, LaundryRole.Resident);

        var response = await anna.PatchAsync(Member(laundry, ben.Id), new { role = sent });

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        Assert.Equal(["accountId", "email", "role", "joinedAt"], json.EnumerateObject().Select(p => p.Name).ToList());
        Assert.Equal(ben.Id, json.GetProperty("accountId").GetGuid());
        Assert.Equal("ben@example.com", json.GetProperty("email").GetString());
        Assert.Equal(expected, json.GetProperty("role").GetString());
        Assert.Equal(expected, await RoleOfAsync(ben, laundry));
    }

    [Fact]
    public async Task ChangeRole_ADemotedAdmin_Gets403OnTheVeryNextRequestWithTheSameToken()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, ben, LaundryRole.Admin);
        Assert.Equal(HttpStatusCode.OK, (await ben.GetAsync(Members(laundry))).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await anna.PatchAsync(Member(laundry, ben.Id), new { role = "resident" })).StatusCode);

        await AssertProblemAsync(await ben.GetAsync(Members(laundry)), HttpStatusCode.Forbidden, "laundry-admin-required");
        await AssertProblemAsync(await ben.PatchAsync(Member(laundry, anna.Id), new { role = "resident" }), HttpStatusCode.Forbidden, "laundry-admin-required");
        await AssertProblemAsync(await ben.PatchAsync($"/api/v1/laundries/{laundry}", new { name = "Mine now" }), HttpStatusCode.Forbidden, "laundry-admin-required");
    }

    [Fact]
    public async Task ChangeRole_APromotedMember_GainsTheAdminRoutesOnTheNextRequest()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, ben, LaundryRole.Resident);
        await AssertProblemAsync(await ben.GetAsync(Members(laundry)), HttpStatusCode.Forbidden, "laundry-admin-required");

        await anna.PatchAsync(Member(laundry, ben.Id), new { role = "admin" });

        Assert.Equal(HttpStatusCode.OK, (await ben.GetAsync(Members(laundry))).StatusCode);
    }

    [Fact]
    public async Task ChangeRole_TheLastAdminCannotBeDemoted_ButCanBeSetToAdminAgain()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        await AssertProblemAsync(await anna.PatchAsync(Member(laundry, anna.Id), new { role = "resident" }), HttpStatusCode.Conflict, "last-admin");
        await AssertProblemAsync(await anna.PatchAsync(Member(laundry, anna.Id), new { role = "technician" }), HttpStatusCode.Conflict, "last-admin");
        Assert.Equal(HttpStatusCode.OK, (await anna.PatchAsync(Member(laundry, anna.Id), new { role = "admin" })).StatusCode);
        Assert.Equal("admin", await RoleOfAsync(anna, laundry));
    }

    [Fact]
    public async Task ChangeRole_AfterASecondAdminExists_TheFirstCanBeDemoted_AndThenTheSecondIsTheLast()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, ben, LaundryRole.Admin);

        Assert.Equal(HttpStatusCode.OK, (await anna.PatchAsync(Member(laundry, anna.Id), new { role = "resident" })).StatusCode);

        await AssertProblemAsync(await ben.PatchAsync(Member(laundry, ben.Id), new { role = "resident" }), HttpStatusCode.Conflict, "last-admin");
        Assert.Equal("admin", await RoleOfAsync(ben, laundry));
    }

    [Theory]
    [InlineData("")]
    [InlineData(" ")]
    [InlineData("owner")]
    [InlineData("admin ")]
    [InlineData("0")]
    [InlineData("2")]
    public async Task ChangeRole_WithABadRole_Answers400RoleInvalid_AndChangesNothing(string role)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, ben, LaundryRole.Resident);

        await AssertProblemAsync(await anna.PatchAsync(Member(laundry, ben.Id), new { role }), HttpStatusCode.BadRequest, "role-invalid");
        Assert.Equal("resident", await RoleOfAsync(ben, laundry));
    }

    [Fact]
    public async Task ChangeRole_WithoutARoleOrWithANull_Answers400RoleInvalid()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        await AssertProblemAsync(await anna.PatchAsync(Member(laundry, anna.Id), Patch()), HttpStatusCode.BadRequest, "role-invalid");
        await AssertProblemAsync(await anna.PatchAsync(Member(laundry, anna.Id), Patch(("role", null))), HttpStatusCode.BadRequest, "role-invalid");
    }

    [Fact]
    public async Task ChangeRole_WithAWrongJsonTypeOrNoBody_Answers400BadRequest()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        await AssertProblemAsync(await anna.PatchAsync(Member(laundry, anna.Id), new { role = 3 }), HttpStatusCode.BadRequest, "bad-request");
        await AssertProblemAsync(
            await host.SendAsync(HttpMethod.Patch, Member(laundry, anna.Id), anna.Token, null),
            HttpStatusCode.BadRequest,
            "bad-request");
    }

    [Fact]
    public async Task ChangeRole_TheInputIsCheckedBeforeTheMemberIsLookedUp()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var nobody = Guid.NewGuid();

        await AssertProblemAsync(await anna.PatchAsync(Member(laundry, nobody), new { role = "owner" }), HttpStatusCode.BadRequest, "role-invalid");
        await AssertProblemAsync(await anna.PatchAsync(Member(laundry, nobody), new { role = "admin" }), HttpStatusCode.NotFound, "member-not-found");
    }

    [Fact]
    public async Task ChangeRole_AMemberOfAnotherLaundryOnly_IsMemberNotFoundHere()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var here = await anna.CreateLaundryAsync("Here");
        await ben.CreateLaundryAsync("There");

        await AssertProblemAsync(await anna.PatchAsync(Member(here, ben.Id), new { role = "technician" }), HttpStatusCode.NotFound, "member-not-found");
    }

    // ---- remove a member -------------------------------------------------------------------

    [Fact]
    public async Task Remove_AnAdminRemovesAMember_WhoIsGoneFromTheListAndTheirLaundries()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Open", "public");
        await host.AddMemberAsync(laundry, ben, LaundryRole.Technician);

        var response = await anna.DeleteAsync(Member(laundry, ben.Id));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal(0, response.Content.Headers.ContentLength ?? 0);
        Assert.Equal([anna.Id], await AccountIdsAsync(await anna.GetAsync(Members(laundry))));
        Assert.Empty(await ItemsAsync(await ben.GetAsync("/api/v1/laundries/mine")));
        Assert.Null(await RoleOfAsync(ben, laundry));
    }

    [Fact]
    public async Task Remove_ARemovedMemberOfAPrivateLaundry_Gets404OnTheNextRequestWithTheSameToken()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Secret", "private");
        await host.AddMemberAsync(laundry, ben, LaundryRole.Resident);
        Assert.Equal(HttpStatusCode.OK, (await ben.GetAsync($"/api/v1/laundries/{laundry}")).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Member(laundry, ben.Id))).StatusCode);

        await AssertProblemAsync(await ben.GetAsync($"/api/v1/laundries/{laundry}"), HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(await ben.GetAsync(Members(laundry)), HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(await ben.DeleteAsync(Me(laundry)), HttpStatusCode.NotFound, "laundry-not-found");
    }

    [Fact]
    public async Task Remove_ARemovedAdmin_LosesTheAdminRoutes()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Open", "public");
        await host.AddMemberAsync(laundry, ben, LaundryRole.Admin);

        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Member(laundry, ben.Id))).StatusCode);

        await AssertProblemAsync(await ben.GetAsync(Members(laundry)), HttpStatusCode.Forbidden, "laundry-admin-required");
    }

    [Fact]
    public async Task Remove_AnAccountThatIsNotAMember_IsMemberNotFound()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var here = await anna.CreateLaundryAsync("Here");
        await ben.CreateLaundryAsync("There");

        await AssertProblemAsync(await anna.DeleteAsync(Member(here, ben.Id)), HttpStatusCode.NotFound, "member-not-found");
        await AssertProblemAsync(await anna.DeleteAsync(Member(here, Guid.NewGuid())), HttpStatusCode.NotFound, "member-not-found");
        await AssertProblemAsync(await anna.DeleteAsync(Member(here, Guid.Empty)), HttpStatusCode.NotFound, "member-not-found");
    }

    [Fact]
    public async Task Remove_TheLastAdminCannotBeRemoved_NotEvenByThemselvesThroughThisRoute()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, Guid.NewGuid(), LaundryRole.Resident);

        await AssertProblemAsync(await anna.DeleteAsync(Member(laundry, anna.Id)), HttpStatusCode.Conflict, "last-admin");
        Assert.Equal("admin", await RoleOfAsync(anna, laundry));
    }

    [Fact]
    public async Task Remove_AfterASecondAdminExists_TheFirstCanBeRemoved()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, ben, LaundryRole.Admin);

        Assert.Equal(HttpStatusCode.NoContent, (await ben.DeleteAsync(Member(laundry, anna.Id))).StatusCode);

        Assert.Equal([ben.Id], await AccountIdsAsync(await ben.GetAsync(Members(laundry))));
        await AssertProblemAsync(await ben.DeleteAsync(Member(laundry, ben.Id)), HttpStatusCode.Conflict, "last-admin");
    }

    // ---- leave -----------------------------------------------------------------------------

    [Theory]
    [InlineData(LaundryRole.Resident, "public")]
    [InlineData(LaundryRole.Technician, "public")]
    [InlineData(LaundryRole.Resident, "private")]
    [InlineData(LaundryRole.Technician, "private")]
    public async Task Leave_AnyNonAdminMemberLeaves(LaundryRole role, string visibility)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Campus", visibility);
        await host.AddMemberAsync(laundry, ben, role);

        var response = await ben.DeleteAsync(Me(laundry));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Empty(await ItemsAsync(await ben.GetAsync("/api/v1/laundries/mine")));
        Assert.Equal([anna.Id], await AccountIdsAsync(await anna.GetAsync(Members(laundry))));
    }

    [Fact]
    public async Task Leave_ASecondTimeOnAPublicLaundry_IsMemberNotFound_AndOnAPrivateOneLaundryNotFound()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var open = await anna.CreateLaundryAsync("Open", "public");
        var secret = await anna.CreateLaundryAsync("Secret", "private");
        await host.AddMemberAsync(open, ben, LaundryRole.Resident);
        await host.AddMemberAsync(secret, ben, LaundryRole.Resident);
        Assert.Equal(HttpStatusCode.NoContent, (await ben.DeleteAsync(Me(open))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ben.DeleteAsync(Me(secret))).StatusCode);

        await AssertProblemAsync(await ben.DeleteAsync(Me(open)), HttpStatusCode.NotFound, "member-not-found");
        await AssertProblemAsync(await ben.DeleteAsync(Me(secret)), HttpStatusCode.NotFound, "laundry-not-found");
    }

    [Fact]
    public async Task Leave_ANonMemberOfAPublicLaundry_IsMemberNotFound()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var olga = await host.NewCallerAsync("olga");
        var laundry = await anna.CreateLaundryAsync("Open", "public");

        await AssertProblemAsync(await olga.DeleteAsync(Me(laundry)), HttpStatusCode.NotFound, "member-not-found");
        Assert.Equal("admin", await RoleOfAsync(anna, laundry));
    }

    [Fact]
    public async Task Leave_ANonMemberOfAPrivateLaundryAndAnUnknownLaundry_GiveTheSame404()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var olga = await host.NewCallerAsync("olga");
        var secret = await anna.CreateLaundryAsync("Secret", "private");

        var hidden = await olga.DeleteAsync(Me(secret));
        var unknown = await olga.DeleteAsync(Me(Guid.NewGuid()));

        await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(unknown, HttpStatusCode.NotFound, "laundry-not-found");
        Assert.Equal(await ProblemShapeAsync(unknown), await ProblemShapeAsync(hidden));
    }

    [Fact]
    public async Task Leave_AMemberOfAnotherLaundryOnly_IsMemberNotFoundHere()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var here = await anna.CreateLaundryAsync("Here", "public");
        var there = await ben.CreateLaundryAsync("There", "public");

        await AssertProblemAsync(await ben.DeleteAsync(Me(here)), HttpStatusCode.NotFound, "member-not-found");
        Assert.Equal("admin", await RoleOfAsync(ben, there));
    }

    [Fact]
    public async Task Leave_TheLastAdminCannotLeave_UntilASecondAdminExists()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, ben, LaundryRole.Resident);

        await AssertProblemAsync(await anna.DeleteAsync(Me(laundry)), HttpStatusCode.Conflict, "last-admin");
        Assert.Equal(HttpStatusCode.OK, (await anna.PatchAsync(Member(laundry, ben.Id), new { role = "admin" })).StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Me(laundry))).StatusCode);
        Assert.Equal("admin", await RoleOfAsync(ben, laundry));
        await AssertProblemAsync(await ben.DeleteAsync(Me(laundry)), HttpStatusCode.Conflict, "last-admin");
    }

    [Fact]
    public async Task Leave_AnAdminWhoLeft_NoLongerHasTheAdminRoutes()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Open", "public");
        await host.AddMemberAsync(laundry, ben, LaundryRole.Admin);

        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Me(laundry))).StatusCode);

        await AssertProblemAsync(await anna.GetAsync(Members(laundry)), HttpStatusCode.Forbidden, "laundry-admin-required");
    }

    // ---- ids that are not GUIDs ------------------------------------------------------------

    [Fact]
    public async Task AnAccountIdThatIsNotAGuid_AndNotMe_Answers404NotFound()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        await AssertProblemAsync(await anna.DeleteAsync(Members(laundry) + "/nobody"), HttpStatusCode.NotFound, "not-found");
        await AssertProblemAsync(await anna.PatchAsync(Members(laundry) + "/nobody", new { role = "admin" }), HttpStatusCode.NotFound, "not-found");
    }

    // ---- save conflicts --------------------------------------------------------------------

    [Theory]
    [InlineData("role")]
    [InlineData("remove")]
    [InlineData("leave")]
    public async Task WhenAnotherSaveChangedTheLaundryFirst_TheAnswerIs409ConcurrentUpdate_AndNothingChanges(string call)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres, (services, connectionString) =>
            ConflictingUnitOfWork.Install(services, connectionString));
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, ben, LaundryRole.Resident);

        var response = call switch
        {
            "role" => await anna.PatchAsync(Member(laundry, ben.Id), new { role = "technician" }),
            "remove" => await anna.DeleteAsync(Member(laundry, ben.Id)),
            _ => await ben.DeleteAsync(Me(laundry)),
        };

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "concurrent-update");
        Assert.Equal("resident", await RoleOfAsync(ben, laundry));
    }
}
