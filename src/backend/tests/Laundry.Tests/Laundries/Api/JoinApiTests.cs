using System.Net;
using System.Text.Json;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Persistence;
using Laundry.Tests.Identity.Infrastructure;
using Laundry.Tests.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;

namespace Laundry.Tests.Laundries.Api;

[Collection(PostgresCollection.Name)]
public class JoinApiTests(PostgresFixture postgres)
{
    private const string JoinWithCode = "/api/v1/laundries/join";

    private static string JoinById(Guid laundry) => $"/api/v1/laundries/{laundry}/join";

    private static string Members(Guid laundry) => $"/api/v1/laundries/{laundry}/members";

    private static string Invites(Guid laundry) => $"/api/v1/laundries/{laundry}/invites";

    private static string In(int days) => DateTime.UtcNow.AddDays(days).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

    // Makes an invite through the route. Returns its id and its code.
    private static async Task<(Guid Id, string Code)> InviteAsync(Caller admin, Guid laundry, string role = "resident", int maxUses = 5)
    {
        var response = await admin.PostAsync(Invites(laundry), new { role, maxUses, expiresAt = In(7) });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var json = await JsonOf(response);
        return (json.GetProperty("id").GetGuid(), json.GetProperty("code").GetString()!);
    }

    private static Task<HttpResponseMessage> JoinAsync(Caller caller, string? code) =>
        caller.PostAsync(JoinWithCode, new { code });

    private static async Task<string?> RoleOfAsync(Caller asker, Guid laundry)
    {
        // A Private laundry the asker is not in answers 404, which is "no role" here.
        var response = await asker.GetAsync($"/api/v1/laundries/{laundry}");
        if (response.StatusCode == HttpStatusCode.NotFound)
        {
            return null;
        }

        var role = (await JsonOf(response)).GetProperty("role");
        return role.ValueKind == JsonValueKind.Null ? null : role.GetString();
    }

    private static async Task<int> UsesAsync(LaundriesApiHost host, Guid invite)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LaundriesDbContext>();
        return (await context.Invites.AsNoTracking().SingleAsync(i => i.Id == new InviteId(invite))).UsedCount;
    }

    private static async Task<(int Version, int Members)> LaundryStateAsync(LaundriesApiHost host, Guid laundry)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LaundriesDbContext>();
        var version = await context.Laundries.AsNoTracking().Where(l => l.Id == new LaundryId(laundry)).Select(l => l.Version).SingleAsync();
        var members = await context.Memberships.AsNoTracking().CountAsync(m => m.LaundryId == new LaundryId(laundry));
        return (version, members);
    }

    private static async Task SqlAsync(LaundriesApiHost host, string sql, Guid invite)
    {
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", invite);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private static async Task AssertJoinedAsync(HttpResponseMessage response, Guid laundry, string name, string visibility, string role)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        Assert.Equal(["id", "name", "city", "visibility", "role"], json.EnumerateObject().Select(p => p.Name).ToList());
        Assert.Equal(laundry, json.GetProperty("id").GetGuid());
        Assert.Equal(name, json.GetProperty("name").GetString());
        Assert.Equal("Warsaw", json.GetProperty("city").GetString());
        Assert.Equal(visibility, json.GetProperty("visibility").GetString());
        Assert.Equal(role, json.GetProperty("role").GetString());
    }

    // ---- who may call ----------------------------------------------------------------------

    [Theory]
    [InlineData("code")]
    [InlineData("id")]
    public async Task Join_WithoutAToken_Answers401(string route)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);

        var response = route == "code"
            ? await host.SendAsync(HttpMethod.Post, JoinWithCode, null, new { code = "ABCDEFGHJK" })
            : await host.SendAsync(HttpMethod.Post, JoinById(Guid.NewGuid()), null, null);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Theory]
    [InlineData("code")]
    [InlineData("id")]
    public async Task Join_WithoutAConfirmedEmail_Answers403_AndSpendsNoUse(string route)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var unconfirmed = await host.NewCallerAsync("ursula", confirmed: false);
        var laundry = await anna.CreateLaundryAsync("Open", "public");
        var (invite, code) = await InviteAsync(anna, laundry);

        var response = route == "code" ? await JoinAsync(unconfirmed, code) : await unconfirmed.PostAsync(JoinById(laundry), new { });

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "email-not-confirmed");
        Assert.Equal(0, await UsesAsync(host, invite));
        Assert.Equal(1, (await LaundryStateAsync(host, laundry)).Members);
    }

    // ---- join with a code ------------------------------------------------------------------

    [Theory]
    [InlineData("resident", "public")]
    [InlineData("technician", "public")]
    [InlineData("resident", "private")]
    [InlineData("technician", "private")]
    public async Task JoinWithCode_GivesTheRoleOfTheInvite_ForPublicAndPrivateLaundries(string role, string visibility)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Campus", visibility);
        var (invite, code) = await InviteAsync(anna, laundry, role);

        var response = await JoinAsync(ben, code);

        await AssertJoinedAsync(response, laundry, "Campus", visibility, role);
        Assert.Equal(role, await RoleOfAsync(ben, laundry));
        Assert.Equal(1, await UsesAsync(host, invite));
        Assert.Equal(2, (await LaundryStateAsync(host, laundry)).Members);
        var mine = (await JsonOf(await ben.GetAsync("/api/v1/laundries/mine"))).GetProperty("items").EnumerateArray().ToList();
        Assert.Equal([laundry], mine.Select(i => i.GetProperty("id").GetGuid()));
    }

    [Theory]
    [InlineData("lower")]
    [InlineData("spaces")]
    [InlineData("both")]
    public async Task JoinWithCode_AcceptsTheCodeInLowerCaseAndWithSpacesAround(string style)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Campus", "private");
        var (_, code) = await InviteAsync(anna, laundry);
        var typed = style switch
        {
            "lower" => code.ToLowerInvariant(),
            "spaces" => $"  {code}\t ",
            _ => $" {code.ToLowerInvariant()} ",
        };

        var response = await JoinAsync(ben, typed);

        await AssertJoinedAsync(response, laundry, "Campus", "private", "resident");
    }

    [Fact]
    public async Task JoinWithCode_DoesNotChangeTheVersionOfTheLaundry()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync();
        var (_, code) = await InviteAsync(anna, laundry);
        var before = await LaundryStateAsync(host, laundry);

        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(ben, code)).StatusCode);

        Assert.Equal(before.Version, (await LaundryStateAsync(host, laundry)).Version);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\t\n")]
    public async Task JoinWithCode_WithAMissingOrEmptyCode_Answers400(string? code)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var ben = await host.NewCallerAsync("ben");

        await AssertProblemAsync(await JoinAsync(ben, code), HttpStatusCode.BadRequest, "invite-code-required");
        await AssertProblemAsync(await ben.PostAsync(JoinWithCode, new { }), HttpStatusCode.BadRequest, "invite-code-required");
    }

    [Fact]
    public async Task JoinWithCode_WithAWrongJsonTypeOrNoBody_Answers400BadRequest()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var ben = await host.NewCallerAsync("ben");

        await AssertProblemAsync(await ben.PostAsync(JoinWithCode, new { code = 12345 }), HttpStatusCode.BadRequest, "bad-request");
        await AssertProblemAsync(await host.SendAsync(HttpMethod.Post, JoinWithCode, ben.Token, null), HttpStatusCode.BadRequest, "bad-request");
    }

    [Fact]
    public async Task JoinWithCode_EachKindOfDeadCode_GivesTheSame404_AndAddsNoMember()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Campus", "private");
        var (expiredId, expired) = await InviteAsync(anna, laundry);
        var (revokedId, revoked) = await InviteAsync(anna, laundry);
        var (usedUpId, usedUp) = await InviteAsync(anna, laundry);
        await SqlAsync(host, "UPDATE laundries.invites SET \"ExpiresAt\" = now() - interval '1 hour' WHERE \"Id\" = @id", expiredId);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{Invites(laundry)}/{revokedId}")).StatusCode);
        await SqlAsync(host, "UPDATE laundries.invites SET \"UsedCount\" = \"MaxUses\" WHERE \"Id\" = @id", usedUpId);

        var unknown = await JoinAsync(ben, "ZZZZZZZZZZ");
        var unknownShape = await ProblemShapeAsync(unknown);
        await AssertProblemAsync(unknown, HttpStatusCode.NotFound, "invite-not-found");
        foreach (var code in new[] { expired, revoked, usedUp, expired.ToLowerInvariant(), "x" })
        {
            var response = await JoinAsync(ben, code);

            await AssertProblemAsync(response, HttpStatusCode.NotFound, "invite-not-found");
            Assert.Equal(unknownShape, await ProblemShapeAsync(response));
        }

        Assert.Null(await RoleOfAsync(ben, laundry));
        Assert.Equal(1, (await LaundryStateAsync(host, laundry)).Members);
        Assert.Equal(0, await UsesAsync(host, expiredId));
        Assert.Equal(0, await UsesAsync(host, revokedId));
    }

    [Fact]
    public async Task JoinWithCode_WhenAlreadyAMember_Answers409_AndSpendsNoUse()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Campus", "private");
        var (invite, code) = await InviteAsync(anna, laundry, "technician");
        await host.AddMemberAsync(laundry, ben, LaundryRole.Resident);

        await AssertProblemAsync(await JoinAsync(ben, code), HttpStatusCode.Conflict, "already-member");
        await AssertProblemAsync(await JoinAsync(anna, code), HttpStatusCode.Conflict, "already-member");

        Assert.Equal(0, await UsesAsync(host, invite));
        Assert.Equal("resident", await RoleOfAsync(ben, laundry));
        Assert.Equal("admin", await RoleOfAsync(anna, laundry));
    }

    [Fact]
    public async Task JoinWithCode_ADeadCodeIsReportedBeforeAMembership()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var (invite, code) = await InviteAsync(anna, laundry);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{Invites(laundry)}/{invite}")).StatusCode);

        await AssertProblemAsync(await JoinAsync(anna, code), HttpStatusCode.NotFound, "invite-not-found");
    }

    [Fact]
    public async Task JoinWithCode_TheCounterGoesUpAndTheInviteIsUsedUpAtTheLimit()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var cora = await host.NewCallerAsync("cora");
        var laundry = await anna.CreateLaundryAsync();
        var (invite, code) = await InviteAsync(anna, laundry, maxUses: 1);

        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(ben, code)).StatusCode);
        await AssertProblemAsync(await JoinAsync(cora, code), HttpStatusCode.NotFound, "invite-not-found");

        Assert.Equal(1, await UsesAsync(host, invite));
        var item = (await JsonOf(await anna.GetAsync(Invites(laundry)))).GetProperty("items").EnumerateArray().Single();
        Assert.Equal("used-up", item.GetProperty("state").GetString());
        Assert.Equal(1, item.GetProperty("uses").GetInt32());
        Assert.Null(await RoleOfAsync(cora, laundry));
    }

    [Fact]
    public async Task JoinWithCode_ARemovedMemberRejoinsWithANewInvite()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Campus", "private");
        var (_, first) = await InviteAsync(anna, laundry);
        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(ben, first)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{Members(laundry)}/{ben.Id}")).StatusCode);
        Assert.Null(await RoleOfAsync(ben, laundry));
        var (_, second) = await InviteAsync(anna, laundry, "technician");

        var response = await JoinAsync(ben, second);

        await AssertJoinedAsync(response, laundry, "Campus", "private", "technician");
        Assert.Equal("technician", await RoleOfAsync(ben, laundry));
    }

    [Fact]
    public async Task JoinWithCode_AMemberWhoLeftRejoinsWithAnInvite()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Campus", "private");
        var (_, code) = await InviteAsync(anna, laundry);
        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(ben, code)).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await ben.DeleteAsync($"{Members(laundry)}/me")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await JoinAsync(ben, code)).StatusCode);

        Assert.Equal("resident", await RoleOfAsync(ben, laundry));
    }

    // ---- join a Public laundry by id -------------------------------------------------------

    [Fact]
    public async Task JoinById_APublicLaundry_MakesTheCallerAResident()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Open", "public");
        var before = await LaundryStateAsync(host, laundry);

        var response = await ben.PostAsync(JoinById(laundry), new { });

        await AssertJoinedAsync(response, laundry, "Open", "public", "resident");
        Assert.Equal("resident", await RoleOfAsync(ben, laundry));
        var after = await LaundryStateAsync(host, laundry);
        Assert.Equal(before.Version, after.Version);
        Assert.Equal(before.Members + 1, after.Members);
    }

    [Fact]
    public async Task JoinById_WorksWithoutABody()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Open", "public");

        var response = await host.SendAsync(HttpMethod.Post, JoinById(laundry), ben.Token, null);

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task JoinById_APrivateLaundry_Is404LikeAnUnknownOne()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var secret = await anna.CreateLaundryAsync("Secret", "private");

        var hidden = await ben.PostAsync(JoinById(secret), new { });
        var unknown = await ben.PostAsync(JoinById(Guid.NewGuid()), new { });

        await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(unknown, HttpStatusCode.NotFound, "laundry-not-found");
        Assert.Equal(await ProblemShapeAsync(unknown), await ProblemShapeAsync(hidden));
        Assert.Null(await RoleOfAsync(ben, secret));
    }

    [Theory]
    [InlineData("public", LaundryRole.Resident)]
    [InlineData("public", LaundryRole.Technician)]
    [InlineData("public", LaundryRole.Admin)]
    [InlineData("private", LaundryRole.Resident)]
    [InlineData("private", LaundryRole.Admin)]
    public async Task JoinById_WhenAlreadyAMember_Answers409_AndKeepsTheRole(string visibility, LaundryRole role)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Campus", visibility);
        await host.AddMemberAsync(laundry, ben, role);

        await AssertProblemAsync(await ben.PostAsync(JoinById(laundry), new { }), HttpStatusCode.Conflict, "already-member");

        Assert.Equal(role.ToString().ToLowerInvariant(), await RoleOfAsync(ben, laundry));
        Assert.Equal(2, (await LaundryStateAsync(host, laundry)).Members);
    }

    [Fact]
    public async Task JoinById_ARemovedMemberOfAPublicLaundryJoinsAgain()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Open", "public");
        Assert.Equal(HttpStatusCode.OK, (await ben.PostAsync(JoinById(laundry), new { })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync($"{Members(laundry)}/{ben.Id}")).StatusCode);

        Assert.Equal(HttpStatusCode.OK, (await ben.PostAsync(JoinById(laundry), new { })).StatusCode);

        Assert.Equal("resident", await RoleOfAsync(ben, laundry));
    }

    [Fact]
    public async Task JoinById_AnIdThatIsNotAGuid_Answers404NotFound()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var ben = await host.NewCallerAsync("ben");

        await AssertProblemAsync(await ben.PostAsync("/api/v1/laundries/nobody/join", new { }), HttpStatusCode.NotFound, "not-found");
    }

    // ---- at the same time ------------------------------------------------------------------

    [Fact]
    public async Task Parallel_TenAccountsJoinWithAnInviteOfThreeUses_ExactlyThreeSucceed()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var joiners = new List<Caller>();
        for (var i = 0; i < 10; i++)
        {
            joiners.Add(await host.NewCallerAsync($"joiner{i}"));
        }

        // Several rounds, each with a new laundry and a new invite, so a rare interleaving has more chances.
        for (var round = 0; round < 4; round++)
        {
            var laundry = await anna.CreateLaundryAsync($"Round {round}", round % 2 == 0 ? "private" : "public");
            var (invite, code) = await InviteAsync(anna, laundry, "technician", maxUses: 3);

            var responses = await Task.WhenAll(joiners.Select(j => JoinAsync(j, code)));

            Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
            Assert.Equal(7, responses.Count(r => r.StatusCode == HttpStatusCode.NotFound));
            foreach (var refused in responses.Where(r => r.StatusCode == HttpStatusCode.NotFound))
            {
                await AssertProblemAsync(refused, HttpStatusCode.NotFound, "invite-not-found");
            }

            Assert.Equal(3, await UsesAsync(host, invite));
            Assert.Equal(4, (await LaundryStateAsync(host, laundry)).Members);
            var roles = new List<string?>();
            foreach (var joiner in joiners)
            {
                roles.Add(await RoleOfAsync(joiner, laundry));
            }

            Assert.Equal(3, roles.Count(r => r == "technician"));
            Assert.Equal(7, roles.Count(r => r is null));
        }
    }

    [Fact]
    public async Task Parallel_TheSameAccountJoinsTwiceAtOnce_OneMembershipAndOneUse()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");

        for (var round = 0; round < 5; round++)
        {
            var laundry = await anna.CreateLaundryAsync($"Round {round}", "private");
            var (invite, code) = await InviteAsync(anna, laundry, maxUses: 5);

            var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => JoinAsync(ben, code)));

            Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
            Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
            foreach (var refused in responses.Where(r => r.StatusCode == HttpStatusCode.Conflict))
            {
                await AssertProblemAsync(refused, HttpStatusCode.Conflict, "already-member");
            }

            Assert.Equal(1, await UsesAsync(host, invite));
            Assert.Equal(2, (await LaundryStateAsync(host, laundry)).Members);
        }
    }

    [Fact]
    public async Task Parallel_TheSameAccountJoinsAPublicLaundryTwiceAtOnce_OneMembership()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");

        for (var round = 0; round < 3; round++)
        {
            var laundry = await anna.CreateLaundryAsync($"Open {round}", "public");

            var responses = await Task.WhenAll(Enumerable.Range(0, 4).Select(_ => ben.PostAsync(JoinById(laundry), new { })));

            Assert.Equal(1, responses.Count(r => r.StatusCode == HttpStatusCode.OK));
            Assert.Equal(3, responses.Count(r => r.StatusCode == HttpStatusCode.Conflict));
            Assert.Equal(2, (await LaundryStateAsync(host, laundry)).Members);
        }
    }

    // ---- the database duplicate path, made certain -----------------------------------------

    // The handler asks "is the caller a member?" first. Here that question is answered "no" for
    // an account that is a member, so only the primary key of the table can stop the second row.
    private sealed class BlindToMembershipQueries(ILaundryQueries inner, Blindness blindness) : ILaundryQueries
    {
        public async Task<LaundryView?> FindAsync(LaundryId id, AccountId caller, CancellationToken cancellationToken)
        {
            var view = await inner.FindAsync(id, caller, cancellationToken);
            return view is not null && blindness.On ? view with { Role = null } : view;
        }

        public Task<IReadOnlyList<MyLaundryView>> ListMineAsync(AccountId caller, Guid? afterLaundryId, int limit, CancellationToken cancellationToken) =>
            inner.ListMineAsync(caller, afterLaundryId, limit, cancellationToken);

        public Task<IReadOnlyList<PublicLaundryView>> ListPublicAsync(string? name, string? city, Guid? afterLaundryId, int limit, CancellationToken cancellationToken) =>
            inner.ListPublicAsync(name, city, afterLaundryId, limit, cancellationToken);

        public Task<IReadOnlyList<MemberRow>> ListMembersAsync(LaundryId laundryId, Guid? afterAccountId, int limit, CancellationToken cancellationToken) =>
            inner.ListMembersAsync(laundryId, afterAccountId, limit, cancellationToken);

        public Task<IReadOnlyList<InviteRow>> ListInvitesAsync(LaundryId laundryId, Guid? afterInviteId, int limit, CancellationToken cancellationToken) =>
            inner.ListInvitesAsync(laundryId, afterInviteId, limit, cancellationToken);
    }

    // Switched on by the test only for the call under test; the set-up and the checks see the truth.
    private sealed class Blindness
    {
        public bool On { get; set; }
    }

    private static Action<IServiceCollection, string> Blind(Blindness blindness) => (services, _) =>
    {
        services.AddSingleton(blindness);
        services.AddScoped<ILaundryQueries>(provider => new BlindToMembershipQueries(
            new Laundry.Laundries.Infrastructure.Laundries.LaundryQueries(provider.GetRequiredService<LaundriesDbContext>()),
            blindness));
    };

    [Fact]
    public async Task DatabaseDuplicate_ByCode_Answers409AlreadyMember_AndTheUseIsRolledBack()
    {
        var blindness = new Blindness();
        await using var host = await LaundriesApiHost.CreateAsync(postgres, Blind(blindness));
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Campus", "private");
        var (invite, code) = await InviteAsync(anna, laundry, "technician");
        await host.AddMemberAsync(laundry, ben, LaundryRole.Resident);

        blindness.On = true;
        var response = await JoinAsync(ben, code);
        blindness.On = false;

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "already-member");
        Assert.Equal(0, await UsesAsync(host, invite));
        Assert.Equal("resident", await RoleOfAsync(ben, laundry));
        Assert.Equal(2, (await LaundryStateAsync(host, laundry)).Members);
    }

    [Fact]
    public async Task DatabaseDuplicate_ById_Answers409AlreadyMember()
    {
        var blindness = new Blindness();
        await using var host = await LaundriesApiHost.CreateAsync(postgres, Blind(blindness));
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync("Open", "public");
        await host.AddMemberAsync(laundry, ben, LaundryRole.Technician);

        blindness.On = true;
        var response = await ben.PostAsync(JoinById(laundry), new { });
        blindness.On = false;

        await AssertProblemAsync(response, HttpStatusCode.Conflict, "already-member");
        Assert.Equal("technician", await RoleOfAsync(ben, laundry));
    }

    // ---- limits ----------------------------------------------------------------------------

    private static void FrozenLimiter(IServiceCollection services, string connectionString) =>
        services.AddSingleton<IRateLimiter>(new InMemoryRateLimiter(new FakeClock()));

    private static async Task AssertTooManyAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.TooManyRequests, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal("60", Assert.Single(response.Headers.GetValues("Retry-After")));
        Assert.Equal("too-many-requests", (await JsonOf(response)).GetProperty("type").GetString());
    }

    [Fact]
    public async Task Limit_PerAccount_TheSixthJoinInAMinuteAnswers429_ForBothRoutesTogether()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres, FrozenLimiter, rateLimiting: true);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var cora = await host.NewCallerAsync("cora");
        var open = await anna.CreateLaundryAsync("Open", "public");

        for (var i = 0; i < RateLimitRules.JoinAccountPermits; i++)
        {
            var response = i % 2 == 0 ? await JoinAsync(ben, "ZZZZZZZZZZ") : await ben.PostAsync(JoinById(Guid.NewGuid()), new { });
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        await AssertTooManyAsync(await JoinAsync(ben, "ZZZZZZZZZZ"));
        await AssertTooManyAsync(await ben.PostAsync(JoinById(open), new { }));
        Assert.Null(await RoleOfAsync(ben, open));
        Assert.Equal(HttpStatusCode.OK, (await cora.PostAsync(JoinById(open), new { })).StatusCode);
    }

    [Fact]
    public async Task Limit_PerAccount_AnAnswerOfTheRouteIsCountedWhateverItIs()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres, FrozenLimiter, rateLimiting: true);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var open = await anna.CreateLaundryAsync("Open", "public");
        Assert.Equal(HttpStatusCode.OK, (await ben.PostAsync(JoinById(open), new { })).StatusCode);

        for (var i = 1; i < RateLimitRules.JoinAccountPermits; i++)
        {
            Assert.Equal(HttpStatusCode.Conflict, (await ben.PostAsync(JoinById(open), new { })).StatusCode);
        }

        await AssertTooManyAsync(await ben.PostAsync(JoinById(open), new { }));
    }

    [Fact]
    public async Task Limit_PerAddress_TheTwentyFirstJoinInAMinuteAnswers429_WhicheverAccountMakesIt()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres, FrozenLimiter, rateLimiting: true);
        var callers = new List<Caller>();
        for (var i = 0; i < 6; i++)
        {
            callers.Add(await host.NewCallerAsync($"caller{i}"));
        }

        // Five accounts make four calls each: 20 calls from one address, none over the budget of its account.
        for (var round = 0; round < 4; round++)
        {
            foreach (var caller in callers.Take(5))
            {
                var response = round % 2 == 0 ? await JoinAsync(caller, "ZZZZZZZZZZ") : await caller.PostAsync(JoinById(Guid.NewGuid()), new { });
                Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            }
        }

        // The sixth account has used nothing, so only the address budget can refuse it.
        await AssertTooManyAsync(await JoinAsync(callers[5], "ZZZZZZZZZZ"));
        await AssertTooManyAsync(await callers[5].PostAsync(JoinById(Guid.NewGuid()), new { }));
    }

    [Fact]
    public async Task Limit_IsOffWhenRateLimitingIsOff()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var ben = await host.NewCallerAsync("ben");

        for (var i = 0; i < RateLimitRules.JoinPermits + 5; i++)
        {
            Assert.Equal(HttpStatusCode.NotFound, (await JoinAsync(ben, "ZZZZZZZZZZ")).StatusCode);
        }
    }
}
