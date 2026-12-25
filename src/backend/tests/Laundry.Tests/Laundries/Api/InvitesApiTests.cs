using System.Net;
using System.Text.Json;
using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Persistence;
using Laundry.Tests.Identity.Infrastructure;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;

namespace Laundry.Tests.Laundries.Api;

[Collection(PostgresCollection.Name)]
public class InvitesApiTests(PostgresFixture postgres)
{
    private static string Invites(Guid laundry) => $"/api/v1/laundries/{laundry}/invites";

    private static string Invite(Guid laundry, Guid invite) => $"{Invites(laundry)}/{invite}";

    private static string In(int days) => DateTime.UtcNow.AddDays(days).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");

    private static object Valid(string role = "resident", int maxUses = 5, string? expiresAt = null) =>
        new { role, maxUses, expiresAt = expiresAt ?? In(7) };

    private static async Task<JsonElement> CreateAsync(Caller admin, Guid laundry, object? body = null)
    {
        var response = await admin.PostAsync(Invites(laundry), body ?? Valid());
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return await JsonOf(response);
    }

    private static async Task<List<JsonElement>> ItemsAsync(HttpResponseMessage response)
    {
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        return (await JsonOf(response)).GetProperty("items").EnumerateArray().ToList();
    }

    private static async Task<List<Guid>> IdsAsync(HttpResponseMessage response) =>
        (await ItemsAsync(response)).Select(i => i.GetProperty("id").GetGuid()).ToList();

    private static async Task<string?> NextAsync(HttpResponseMessage response)
    {
        var next = (await JsonOf(response)).GetProperty("nextCursor");
        return next.ValueKind == JsonValueKind.Null ? null : next.GetString();
    }

    private static async Task<string> StateOfAsync(Caller admin, Guid laundry, Guid invite) =>
        (await ItemsAsync(await admin.GetAsync(Invites(laundry))))
            .Single(i => i.GetProperty("id").GetGuid() == invite).GetProperty("state").GetString()!;

    // Changes a row behind the API, the way the later routes (join) will.
    private static async Task SqlAsync(LaundriesApiHost host, string sql, Guid invite)
    {
        await using var connection = new NpgsqlConnection(host.ConnectionString);
        await connection.OpenAsync();
        await using var command = new NpgsqlCommand(sql, connection);
        command.Parameters.AddWithValue("id", invite);
        Assert.Equal(1, await command.ExecuteNonQueryAsync());
    }

    private static Task ExpireAsync(LaundriesApiHost host, Guid invite) =>
        SqlAsync(host, "UPDATE laundries.invites SET \"ExpiresAt\" = now() - interval '1 hour' WHERE \"Id\" = @id", invite);

    private static Task UseUpAsync(LaundriesApiHost host, Guid invite) =>
        SqlAsync(host, "UPDATE laundries.invites SET \"UsedCount\" = \"MaxUses\" WHERE \"Id\" = @id", invite);

    private static Task<HttpResponseMessage> AdminCallAsync(string call, Caller caller, Guid laundry, Guid invite) => call switch
    {
        "create" => caller.PostAsync(Invites(laundry), Valid()),
        "list" => caller.GetAsync(Invites(laundry)),
        "revoke" => caller.DeleteAsync(Invite(laundry, invite)),
        _ => throw new ArgumentOutOfRangeException(nameof(call)),
    };

    // ---- who may call what ----------------------------------------------------------------

    [Theory]
    [InlineData("POST", "")]
    [InlineData("GET", "")]
    [InlineData("DELETE", "/00000000-0000-0000-0000-000000000001")]
    public async Task EveryRoute_WithoutAToken_Answers401(string method, string tail)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);

        var response = await host.SendAsync(
            new HttpMethod(method), $"/api/v1/laundries/{Guid.NewGuid()}/invites{tail}", null, method == "POST" ? Valid() : null);

        await AssertProblemAsync(response, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Theory]
    [InlineData("create")]
    [InlineData("list")]
    [InlineData("revoke")]
    public async Task EveryRoute_ForAnUnknownLaundryAndAPrivateOneOfSomeoneElse_AnswersTheSame404(string call)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var outsider = await host.NewCallerAsync("olga");
        var secret = await anna.CreateLaundryAsync("Secret", "private");
        var invite = (await CreateAsync(anna, secret)).GetProperty("id").GetGuid();

        var unknown = await AdminCallAsync(call, outsider, Guid.NewGuid(), invite);
        var hidden = await AdminCallAsync(call, outsider, secret, invite);

        await AssertProblemAsync(unknown, HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(hidden, HttpStatusCode.NotFound, "laundry-not-found");
        Assert.Equal(await ProblemShapeAsync(unknown), await ProblemShapeAsync(hidden));
    }

    [Theory]
    [InlineData("create", "public", null)]
    [InlineData("list", "public", null)]
    [InlineData("revoke", "public", null)]
    [InlineData("create", "public", LaundryRole.Resident)]
    [InlineData("list", "public", LaundryRole.Resident)]
    [InlineData("revoke", "public", LaundryRole.Resident)]
    [InlineData("create", "private", LaundryRole.Resident)]
    [InlineData("list", "private", LaundryRole.Resident)]
    [InlineData("revoke", "private", LaundryRole.Resident)]
    [InlineData("create", "public", LaundryRole.Technician)]
    [InlineData("list", "public", LaundryRole.Technician)]
    [InlineData("revoke", "public", LaundryRole.Technician)]
    [InlineData("create", "private", LaundryRole.Technician)]
    [InlineData("list", "private", LaundryRole.Technician)]
    [InlineData("revoke", "private", LaundryRole.Technician)]
    public async Task EveryRoute_ForACallerWhoMaySeeTheLaundryButIsNotAnAdmin_Answers403_AndChangesNothing(
        string call, string visibility, LaundryRole? role)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var caller = await host.NewCallerAsync("carl");
        var laundry = await anna.CreateLaundryAsync("Campus", visibility);
        var invite = (await CreateAsync(anna, laundry)).GetProperty("id").GetGuid();
        if (role is { } member)
        {
            await host.AddMemberAsync(laundry, caller, member);
        }

        var response = await AdminCallAsync(call, caller, laundry, invite);

        await AssertProblemAsync(response, HttpStatusCode.Forbidden, "laundry-admin-required");
        Assert.Equal(["active"], (await ItemsAsync(await anna.GetAsync(Invites(laundry)))).Select(i => i.GetProperty("state").GetString()));
    }

    [Fact]
    public async Task EveryRoute_ThePermissionIsCheckedBeforeTheInputAndBeforeTheInvite()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var resident = await host.NewCallerAsync("rita");
        var outsider = await host.NewCallerAsync("olga");
        var open = await anna.CreateLaundryAsync("Open", "public");
        var secret = await anna.CreateLaundryAsync("Secret", "private");
        await host.AddMemberAsync(open, resident, LaundryRole.Resident);
        var bad = new { role = "admin", maxUses = 0, expiresAt = "never" };

        await AssertProblemAsync(await resident.PostAsync(Invites(open), bad), HttpStatusCode.Forbidden, "laundry-admin-required");
        await AssertProblemAsync(await outsider.PostAsync(Invites(secret), bad), HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(await resident.GetAsync(Invites(open) + "?limit=0"), HttpStatusCode.Forbidden, "laundry-admin-required");
        await AssertProblemAsync(await outsider.GetAsync(Invites(secret) + "?limit=0"), HttpStatusCode.NotFound, "laundry-not-found");
        await AssertProblemAsync(await resident.DeleteAsync(Invite(open, Guid.NewGuid())), HttpStatusCode.Forbidden, "laundry-admin-required");
        await AssertProblemAsync(await outsider.DeleteAsync(Invite(secret, Guid.NewGuid())), HttpStatusCode.NotFound, "laundry-not-found");
    }

    [Fact]
    public async Task AnAdminWithoutAConfirmedEmail_CanUseTheInviteRoutes()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var unconfirmed = await host.NewCallerAsync("ursula", confirmed: false);
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, unconfirmed, LaundryRole.Admin);

        var invite = (await CreateAsync(unconfirmed, laundry)).GetProperty("id").GetGuid();

        Assert.Single(await ItemsAsync(await unconfirmed.GetAsync(Invites(laundry))));
        Assert.Equal(HttpStatusCode.NoContent, (await unconfirmed.DeleteAsync(Invite(laundry, invite))).StatusCode);
    }

    // ---- create ----------------------------------------------------------------------------

    [Fact]
    public async Task Create_Answers201WithTheCode_AndNoStore()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var expiresAt = DateTime.UtcNow.AddDays(7);

        var response = await anna.PostAsync(Invites(laundry), new { role = "resident", maxUses = 5, expiresAt = expiresAt.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'") });

        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl?.ToString());
        var json = await JsonOf(response);
        Assert.Equal(
            ["id", "code", "role", "maxUses", "uses", "expiresAt", "state", "createdAt"],
            json.EnumerateObject().Select(p => p.Name).ToList());
        var code = json.GetProperty("code").GetString()!;
        Assert.Equal(InviteCodes.Length, code.Length);
        Assert.All(code, c => Assert.Contains(c, InviteCodes.Alphabet));
        Assert.Equal("resident", json.GetProperty("role").GetString());
        Assert.Equal(5, json.GetProperty("maxUses").GetInt32());
        Assert.Equal(0, json.GetProperty("uses").GetInt32());
        Assert.Equal("active", json.GetProperty("state").GetString());
        Assert.EndsWith("Z", json.GetProperty("expiresAt").GetString());
        Assert.EndsWith("Z", json.GetProperty("createdAt").GetString());
        Assert.True(Math.Abs((json.GetProperty("expiresAt").GetDateTime() - expiresAt).TotalSeconds) < 2);
        Assert.True(Math.Abs((json.GetProperty("createdAt").GetDateTime() - DateTime.UtcNow).TotalMinutes) < 2);
    }

    [Theory]
    [InlineData("resident", "resident")]
    [InlineData("Technician", "technician")]
    [InlineData("TECHNICIAN", "technician")]
    public async Task Create_TheRoleIsAcceptedInAnyLetterCase(string sent, string expected)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        var json = await CreateAsync(anna, laundry, Valid(role: sent));

        Assert.Equal(expected, json.GetProperty("role").GetString());
    }

    [Theory]
    [InlineData(1)]
    [InlineData(1000)]
    public async Task Create_TheBoundsOfTheUsesAreAccepted(int maxUses)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        var json = await CreateAsync(anna, laundry, Valid(maxUses: maxUses));

        Assert.Equal(maxUses, json.GetProperty("maxUses").GetInt32());
    }

    [Fact]
    public async Task Create_AnOffsetIsAcceptedAndTheAnswerIsInUtc()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var local = DateTimeOffset.UtcNow.AddDays(3).ToOffset(TimeSpan.FromHours(2));

        var json = await CreateAsync(anna, laundry, Valid(expiresAt: local.ToString("yyyy-MM-dd'T'HH:mm:ss.fffzzz")));

        var shown = json.GetProperty("expiresAt").GetString()!;
        Assert.EndsWith("Z", shown);
        Assert.True(Math.Abs((DateTimeOffset.Parse(shown) - local).TotalMilliseconds) < 1);
    }

    [Fact]
    public async Task Create_ThirtyDaysLessAMinuteIsAccepted()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        var json = await CreateAsync(anna, laundry, Valid(expiresAt: DateTime.UtcNow.AddDays(30).AddMinutes(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'")));

        Assert.Equal("active", json.GetProperty("state").GetString());
    }

    [Fact]
    public async Task Create_EveryInviteGetsItsOwnCode()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        var codes = new HashSet<string>();
        var ids = new HashSet<Guid>();
        for (var i = 0; i < 5; i++)
        {
            var json = await CreateAsync(anna, laundry);
            codes.Add(json.GetProperty("code").GetString()!);
            ids.Add(json.GetProperty("id").GetGuid());
        }

        Assert.Equal(5, codes.Count);
        Assert.Equal(5, ids.Count);
    }

    // ---- validation ------------------------------------------------------------------------

    public static TheoryData<string, object> BadBodies()
    {
        var past = DateTime.UtcNow.AddMinutes(-1).ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        var now = DateTime.UtcNow.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'");
        var far = In(31);
        var noOffset = DateTime.UtcNow.AddDays(2).ToString("yyyy-MM-dd'T'HH:mm:ss");
        return new TheoryData<string, object>
        {
            { "invite-role-invalid", new { role = "admin", maxUses = 5, expiresAt = In(7) } },
            { "invite-role-invalid", new { role = "ADMIN", maxUses = 5, expiresAt = In(7) } },
            { "invite-role-invalid", new { role = "owner", maxUses = 5, expiresAt = In(7) } },
            { "invite-role-invalid", new { role = "", maxUses = 5, expiresAt = In(7) } },
            { "invite-role-invalid", new { role = " resident", maxUses = 5, expiresAt = In(7) } },
            { "invite-role-invalid", new { role = (string?)null, maxUses = 5, expiresAt = In(7) } },
            { "invite-role-invalid", new { maxUses = 5, expiresAt = In(7) } },
            { "invite-max-uses-invalid", new { role = "resident", maxUses = 0, expiresAt = In(7) } },
            { "invite-max-uses-invalid", new { role = "resident", maxUses = 1001, expiresAt = In(7) } },
            { "invite-max-uses-invalid", new { role = "resident", maxUses = -1, expiresAt = In(7) } },
            { "invite-max-uses-invalid", new { role = "resident", maxUses = (int?)null, expiresAt = In(7) } },
            { "invite-max-uses-invalid", new { role = "resident", expiresAt = In(7) } },
            { "invite-expiry-invalid", new { role = "resident", maxUses = 5, expiresAt = past } },
            { "invite-expiry-invalid", new { role = "resident", maxUses = 5, expiresAt = now } },
            { "invite-expiry-invalid", new { role = "resident", maxUses = 5, expiresAt = far } },
            { "invite-expiry-invalid", new { role = "resident", maxUses = 5, expiresAt = "2001-01-01T00:00:00Z" } },
            { "invite-expires-at-format-invalid", new { role = "resident", maxUses = 5, expiresAt = noOffset } },
            { "invite-expires-at-format-invalid", new { role = "resident", maxUses = 5, expiresAt = "2099-01-01T10:00" } },
            { "invite-expires-at-format-invalid", new { role = "resident", maxUses = 5, expiresAt = "2099-01-01" } },
            { "invite-expires-at-format-invalid", new { role = "resident", maxUses = 5, expiresAt = "2099-13-01T10:00:00Z" } },
            { "invite-expires-at-format-invalid", new { role = "resident", maxUses = 5, expiresAt = "tomorrow" } },
            { "invite-expires-at-format-invalid", new { role = "resident", maxUses = 5, expiresAt = "" } },
            { "invite-expires-at-format-invalid", new { role = "resident", maxUses = 5, expiresAt = (string?)null } },
            { "invite-expires-at-format-invalid", new { role = "resident", maxUses = 5 } },
            { "invite-role-invalid", new { role = "admin", maxUses = 0, expiresAt = "never" } },
            { "invite-max-uses-invalid", new { role = "resident", maxUses = 0, expiresAt = "never" } },
        };
    }

    [Theory]
    [MemberData(nameof(BadBodies))]
    public async Task Create_WithABadValue_Answers400WithTheSlug_AndSavesNothing(string slug, object body)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        await AssertProblemAsync(await anna.PostAsync(Invites(laundry), body), HttpStatusCode.BadRequest, slug);

        Assert.Empty(await ItemsAsync(await anna.GetAsync(Invites(laundry))));
    }

    [Fact]
    public async Task Create_WithAWrongJsonTypeOrNoBody_Answers400BadRequest()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        await AssertProblemAsync(await anna.PostAsync(Invites(laundry), new { role = 3, maxUses = 5, expiresAt = In(7) }), HttpStatusCode.BadRequest, "bad-request");
        await AssertProblemAsync(await anna.PostAsync(Invites(laundry), new { role = "resident", maxUses = 1.5, expiresAt = In(7) }), HttpStatusCode.BadRequest, "bad-request");
        await AssertProblemAsync(await anna.PostAsync(Invites(laundry), new { role = "resident", maxUses = 5, expiresAt = 20990101 }), HttpStatusCode.BadRequest, "bad-request");
        await AssertProblemAsync(await host.SendAsync(HttpMethod.Post, Invites(laundry), anna.Token, null), HttpStatusCode.BadRequest, "bad-request");
        Assert.Empty(await ItemsAsync(await anna.GetAsync(Invites(laundry))));
    }

    // ---- the code is shown once and stored as a hash ---------------------------------------

    [Fact]
    public async Task TheCode_IsInTheCreateAnswerOnly_AndTheDatabaseHoldsTheHash()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var created = await CreateAsync(anna, laundry);
        var code = created.GetProperty("code").GetString()!;
        var id = created.GetProperty("id").GetGuid();

        var list = await anna.GetAsync(Invites(laundry));
        var listText = await list.Content.ReadAsStringAsync();
        var revoke = await anna.DeleteAsync(Invite(laundry, id));
        var laundryText = await (await anna.GetAsync($"/api/v1/laundries/{laundry}")).Content.ReadAsStringAsync();
        var membersText = await (await anna.GetAsync($"/api/v1/laundries/{laundry}/members")).Content.ReadAsStringAsync();
        var mineText = await (await anna.GetAsync("/api/v1/laundries/mine")).Content.ReadAsStringAsync();

        Assert.DoesNotContain(code, listText);
        Assert.DoesNotContain(InviteCodes.Hash(code), listText);
        Assert.DoesNotContain("code", listText, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, revoke.Content.Headers.ContentLength ?? 0);
        Assert.DoesNotContain(code, laundryText + membersText + mineText);
        Assert.Equal(
            ["id", "role", "maxUses", "uses", "expiresAt", "state", "createdAt"],
            (await ItemsAsync(list)).Single().EnumerateObject().Select(p => p.Name).ToList());

        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LaundriesDbContext>();
        var stored = await context.Invites.AsNoTracking().SingleAsync();
        Assert.Equal(id, stored.Id.Value);
        Assert.Equal(InviteCodes.Hash(code), stored.CodeHash);
        Assert.NotEqual(code, stored.CodeHash);
        Assert.Equal(64, stored.CodeHash.Length);
        Assert.DoesNotContain(code, stored.CodeHash, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(laundry, stored.LaundryId.Value);
    }

    [Fact]
    public async Task TheCode_HashesTheSameWhenTypedInLowerCaseWithSpaces()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var code = (await CreateAsync(anna, laundry)).GetProperty("code").GetString()!;

        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LaundriesDbContext>();
        var hash = (await context.Invites.AsNoTracking().SingleAsync()).CodeHash;

        Assert.Equal(hash, InviteCodes.Hash("  " + code.ToLowerInvariant() + " "));
    }

    // ---- list ------------------------------------------------------------------------------

    [Fact]
    public async Task List_OfALaundryWithoutInvites_IsEmpty()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        var response = await anna.GetAsync(Invites(laundry));

        Assert.Empty(await ItemsAsync(response));
        Assert.Null(await NextAsync(response));
    }

    [Fact]
    public async Task List_ShowsTheInvitesOfThatLaundryOnly_OldestFirst()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var here = await anna.CreateLaundryAsync("Here");
        var there = await anna.CreateLaundryAsync("There");
        var created = new List<Guid>();
        for (var i = 0; i < 4; i++)
        {
            created.Add((await CreateAsync(anna, here, Valid(maxUses: i + 1))).GetProperty("id").GetGuid());
            await Task.Delay(5);
        }

        await CreateAsync(anna, there);

        var items = await ItemsAsync(await anna.GetAsync(Invites(here)));

        Assert.Equal(created, items.Select(i => i.GetProperty("id").GetGuid()).ToList());
        Assert.Equal([1, 2, 3, 4], items.Select(i => i.GetProperty("maxUses").GetInt32()).ToList());
        var createdAt = items.Select(i => i.GetProperty("createdAt").GetDateTime()).ToList();
        Assert.Equal(createdAt.Order().ToList(), createdAt);
    }

    [Fact]
    public async Task List_ShowsTheFourStates_AndKeepsRevokedAndExpiredInvitesListed()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var active = (await CreateAsync(anna, laundry)).GetProperty("id").GetGuid();
        var expired = (await CreateAsync(anna, laundry)).GetProperty("id").GetGuid();
        var revoked = (await CreateAsync(anna, laundry)).GetProperty("id").GetGuid();
        var usedUp = (await CreateAsync(anna, laundry)).GetProperty("id").GetGuid();
        var revokedAndExpired = (await CreateAsync(anna, laundry)).GetProperty("id").GetGuid();
        var usedUpAndExpired = (await CreateAsync(anna, laundry)).GetProperty("id").GetGuid();
        await ExpireAsync(host, expired);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Invite(laundry, revoked))).StatusCode);
        await UseUpAsync(host, usedUp);
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Invite(laundry, revokedAndExpired))).StatusCode);
        await ExpireAsync(host, revokedAndExpired);
        await UseUpAsync(host, usedUpAndExpired);
        await ExpireAsync(host, usedUpAndExpired);

        var items = await ItemsAsync(await anna.GetAsync(Invites(laundry)));

        var states = items.ToDictionary(i => i.GetProperty("id").GetGuid(), i => i.GetProperty("state").GetString());
        Assert.Equal(6, states.Count);
        Assert.Equal("active", states[active]);
        Assert.Equal("expired", states[expired]);
        Assert.Equal("revoked", states[revoked]);
        Assert.Equal("used-up", states[usedUp]);
        Assert.Equal("revoked", states[revokedAndExpired]);
        Assert.Equal("used-up", states[usedUpAndExpired]);
        var usedItem = items.Single(i => i.GetProperty("id").GetGuid() == usedUp);
        Assert.Equal(usedItem.GetProperty("maxUses").GetInt32(), usedItem.GetProperty("uses").GetInt32());
    }

    [Fact]
    public async Task List_PagesWithTheCursorWithoutGapsOrRepeats()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var created = new List<Guid>();
        for (var i = 0; i < 5; i++)
        {
            created.Add((await CreateAsync(anna, laundry)).GetProperty("id").GetGuid());
            await Task.Delay(5);
        }

        var first = await anna.GetAsync(Invites(laundry) + "?limit=2");
        var firstIds = await IdsAsync(first);
        var firstNext = await NextAsync(first);
        var second = await anna.GetAsync(Invites(laundry) + $"?limit=2&cursor={firstNext}");
        var secondIds = await IdsAsync(second);
        var secondNext = await NextAsync(second);
        var third = await anna.GetAsync(Invites(laundry) + $"?limit=2&cursor={secondNext}");
        var thirdIds = await IdsAsync(third);

        Assert.Equal(2, firstIds.Count);
        Assert.NotNull(firstNext);
        Assert.Equal(2, secondIds.Count);
        Assert.NotNull(secondNext);
        Assert.Single(thirdIds);
        Assert.Null(await NextAsync(third));
        Assert.Equal(created, [.. firstIds, .. secondIds, .. thirdIds]);
    }

    [Fact]
    public async Task List_APageThatEndsExactlyAtTheLastInvite_HasNoCursor()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        await CreateAsync(anna, laundry);
        await CreateAsync(anna, laundry);

        var response = await anna.GetAsync(Invites(laundry) + "?limit=2");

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

        await AssertProblemAsync(await anna.GetAsync(Invites(laundry) + query), HttpStatusCode.BadRequest, slug);
    }

    // ---- revoke ----------------------------------------------------------------------------

    [Fact]
    public async Task Revoke_Answers204_AndTheInviteStaysListedAsRevoked()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var invite = (await CreateAsync(anna, laundry)).GetProperty("id").GetGuid();

        var response = await anna.DeleteAsync(Invite(laundry, invite));

        Assert.Equal(HttpStatusCode.NoContent, response.StatusCode);
        Assert.Equal("revoked", await StateOfAsync(anna, laundry, invite));
    }

    [Fact]
    public async Task Revoke_ASecondTimeAnswers204Again_AndKeepsTheFirstTime()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var invite = (await CreateAsync(anna, laundry)).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Invite(laundry, invite))).StatusCode);
        var first = await RevokedAtAsync(host, invite);
        await Task.Delay(20);

        var again = await anna.DeleteAsync(Invite(laundry, invite));

        Assert.Equal(HttpStatusCode.NoContent, again.StatusCode);
        Assert.NotNull(first);
        Assert.Equal(first, await RevokedAtAsync(host, invite));
        Assert.Equal("revoked", await StateOfAsync(anna, laundry, invite));
    }

    private static async Task<DateTimeOffset?> RevokedAtAsync(LaundriesApiHost host, Guid invite)
    {
        await using var scope = host.Services.CreateAsyncScope();
        var context = scope.ServiceProvider.GetRequiredService<LaundriesDbContext>();
        return (await context.Invites.AsNoTracking().SingleAsync(i => i.Id == new InviteId(invite))).RevokedAt;
    }

    [Theory]
    [InlineData("expired")]
    [InlineData("used-up")]
    public async Task Revoke_AnExpiredOrUsedUpInvite_BecomesRevoked(string before)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();
        var invite = (await CreateAsync(anna, laundry)).GetProperty("id").GetGuid();
        await (before == "expired" ? ExpireAsync(host, invite) : UseUpAsync(host, invite));
        Assert.Equal(before, await StateOfAsync(anna, laundry, invite));

        Assert.Equal(HttpStatusCode.NoContent, (await anna.DeleteAsync(Invite(laundry, invite))).StatusCode);

        Assert.Equal("revoked", await StateOfAsync(anna, laundry, invite));
    }

    [Fact]
    public async Task Revoke_AnUnknownInvite_Is404InviteNotFound()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        await AssertProblemAsync(await anna.DeleteAsync(Invite(laundry, Guid.NewGuid())), HttpStatusCode.NotFound, "invite-not-found");
        await AssertProblemAsync(await anna.DeleteAsync(Invite(laundry, Guid.Empty)), HttpStatusCode.NotFound, "invite-not-found");
    }

    [Theory]
    [InlineData("public")]
    [InlineData("private")]
    public async Task Revoke_AnInviteOfAnotherLaundry_Is404InviteNotFound_AndStaysActive(string visibility)
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var here = await anna.CreateLaundryAsync("Here", visibility);
        var there = await anna.CreateLaundryAsync("There", visibility);
        var inThere = (await CreateAsync(anna, there)).GetProperty("id").GetGuid();

        await AssertProblemAsync(await anna.DeleteAsync(Invite(here, inThere)), HttpStatusCode.NotFound, "invite-not-found");

        Assert.Equal("active", await StateOfAsync(anna, there, inThere));
        Assert.Empty(await ItemsAsync(await anna.GetAsync(Invites(here))));
    }

    [Fact]
    public async Task Revoke_TheAdminOfAnotherLaundryCannotReachTheInvite()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var annas = await anna.CreateLaundryAsync("Annas", "public");
        var bens = await ben.CreateLaundryAsync("Bens", "public");
        var invite = (await CreateAsync(anna, annas)).GetProperty("id").GetGuid();

        await AssertProblemAsync(await ben.DeleteAsync(Invite(annas, invite)), HttpStatusCode.Forbidden, "laundry-admin-required");
        await AssertProblemAsync(await ben.DeleteAsync(Invite(bens, invite)), HttpStatusCode.NotFound, "invite-not-found");
        Assert.Equal("active", await StateOfAsync(anna, annas, invite));
    }

    [Fact]
    public async Task Revoke_AnInviteIdThatIsNotAGuid_Answers404NotFound()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var laundry = await anna.CreateLaundryAsync();

        await AssertProblemAsync(await anna.DeleteAsync(Invites(laundry) + "/nobody"), HttpStatusCode.NotFound, "not-found");
    }

    [Fact]
    public async Task ADemotedAdmin_LosesTheInviteRoutesOnTheNextRequest()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var anna = await host.NewCallerAsync("anna");
        var ben = await host.NewCallerAsync("ben");
        var laundry = await anna.CreateLaundryAsync();
        await host.AddMemberAsync(laundry, ben, LaundryRole.Admin);
        Assert.Equal(HttpStatusCode.Created, (await ben.PostAsync(Invites(laundry), Valid())).StatusCode);

        await anna.PatchAsync($"/api/v1/laundries/{laundry}/members/{ben.Id}", new { role = "resident" });

        await AssertProblemAsync(await ben.PostAsync(Invites(laundry), Valid()), HttpStatusCode.Forbidden, "laundry-admin-required");
        await AssertProblemAsync(await ben.GetAsync(Invites(laundry)), HttpStatusCode.Forbidden, "laundry-admin-required");
    }
}
