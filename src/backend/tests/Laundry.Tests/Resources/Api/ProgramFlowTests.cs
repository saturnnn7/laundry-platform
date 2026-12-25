using System.Net;
using System.Text.Json;
using System.Text.Json.Nodes;
using LateApexEarlySpeed.Json.Schema;
using LateApexEarlySpeed.Json.Schema.Common;
using Laundry.Telemetry.Application.Ingestion;
using Laundry.Tests.Identity.Infrastructure;
using Laundry.Tests.Laundries.Api;
using Microsoft.Extensions.DependencyInjection;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;
using static Laundry.Tests.Resources.Api.MachineWorld;
using static Laundry.Tests.Telemetry.TelemetryTestData;

namespace Laundry.Tests.Resources.Api;

// A program at its limits fits the start command of the device contract, and the whole flow of a
// laundry Admin works through the real Host with no direct database access.
[Collection(PostgresCollection.Name)]
public class ProgramFlowTests(PostgresFixture postgres)
{
    // The params of a start command, as the backend would build them from a stored program.
    private static JsonObject StartCommand(JsonElement program) => new()
    {
        ["schemaVersion"] = 1,
        ["commandId"] = Guid.NewGuid().ToString(),
        ["command"] = "start",
        ["issuedAt"] = "2026-12-25T12:00:00.000Z",
        ["expiresAt"] = "2026-12-25T12:00:30.000Z",
        ["params"] = new JsonObject
        {
            ["programId"] = program.GetProperty("key").GetString(),
            ["programName"] = program.GetProperty("name").GetString(),
            ["minutes"] = program.GetProperty("minutes").GetInt32(),
        },
    };

    private static ValidationResult Validate(JsonObject command) =>
        new JsonValidator(ReadSchemaFile("command")).Validate(JsonDocument.Parse(command.ToJsonString()));

    [Theory]
    [InlineData(64, 40, 240)]
    [InlineData(1, 1, 5)]
    [InlineData(64, 40, 5)]
    [InlineData(1, 40, 240)]
    public async Task AProgramAtItsLimits_MakesAStartCommandThatPassesTheSchema(int keyLength, int nameLength, int minutes)
    {
        await using var world = await MachineWorld.CreateAsync(postgres);
        var key = new string('k', keyLength);
        var name = new string('n', nameLength);
        var response = await world.Owner.PostAsync(Programs(world.PublicLaundry), NewProgram(key, "washer", name, minutes));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);

        var stored = (await JsonOf(await world.Owner.GetAsync(Programs(world.PublicLaundry))))
            .GetProperty("items").EnumerateArray().Single();
        var result = Validate(StartCommand(stored));

        Assert.True(result.IsValid);
    }

    [Fact]
    public void TheSchemaCheck_RefusesWhatTheProgramRulesRefuse()
    {
        // The check is real: a program that breaks a rule of the API would also break the schema.
        var good = JsonDocument.Parse("""{"key":"eco","name":"Eco","minutes":30}""").RootElement;
        Assert.True(Validate(StartCommand(good)).IsValid);

        var tooLong = JsonDocument.Parse($$"""{"key":"{{new string('k', 65)}}","name":"Eco","minutes":30}""").RootElement;
        var nameTooLong = JsonDocument.Parse($$"""{"key":"eco","name":"{{new string('n', 41)}}","minutes":30}""").RootElement;
        var tooShort = JsonDocument.Parse("""{"key":"eco","name":"Eco","minutes":4}""").RootElement;
        var tooMany = JsonDocument.Parse("""{"key":"eco","name":"Eco","minutes":241}""").RootElement;
        Assert.False(Validate(StartCommand(tooLong)).IsValid);
        Assert.False(Validate(StartCommand(nameTooLong)).IsValid);
        Assert.False(Validate(StartCommand(tooShort)).IsValid);
        Assert.False(Validate(StartCommand(tooMany)).IsValid);
    }

    [Fact]
    public async Task AnAdminSetsUpALaundry_FromTheFirstRequestToTheProgramList()
    {
        await using var host = await LaundriesApiHost.CreateAsync(postgres);
        var admin = await host.NewCallerAsync("admin");
        var resident = await host.NewCallerAsync("resident");

        // The Admin creates a laundry and registers a machine, all through the routes.
        var laundry = await admin.CreateLaundryAsync("Flow Laundry", "public");
        var registered = await admin.PostAsync(Machines(laundry), Patch(("deviceId", "flow-0001"), ("kind", "washer"), ("name", "Flow washer")));
        Assert.Equal(HttpStatusCode.Created, registered.StatusCode);
        var machine = (await JsonOf(registered)).GetProperty("machineId").GetGuid();

        // A telemetry message of the device is handled as the broker reader would hand it over.
        using (var scope = host.Services.CreateScope())
        {
            var message = DeletedMachineTelemetryTests.Reading(laundry, Guid.NewGuid(), 1, "flow-0001");
            var result = await scope.ServiceProvider.GetRequiredService<ITelemetryMessageHandler>().HandleAsync(message, CancellationToken.None);
            Assert.Equal(HandleOutcome.Applied, result.Outcome);
        }

        // Anyone signed in reads the state of the machine.
        var state = await JsonOf(await resident.GetAsync(One(machine)));
        Assert.Equal("Flow washer", state.GetProperty("name").GetString());
        Assert.True(state.GetProperty("online").GetBoolean());
        Assert.Equal("running", state.GetProperty("cycleState").GetString());

        // The Admin creates programs; the resident reads them; the resident cannot change them.
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync(Programs(laundry), NewProgram("cotton-40", "washer", "Cotton 40", 95))).StatusCode);
        Assert.Equal(HttpStatusCode.Created, (await admin.PostAsync(Programs(laundry), NewProgram("tumble-low", "dryer", "Tumble low", 45))).StatusCode);
        var listed = await JsonOf(await resident.GetAsync(Programs(laundry)));
        Assert.Equal(["cotton-40", "tumble-low"], listed.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("key").GetString()).Order());
        await AssertProblemAsync(await resident.DeleteAsync(ProgramOf(laundry, "cotton-40")), HttpStatusCode.Forbidden, "laundry-admin-required");

        // The Admin changes and removes one.
        Assert.Equal(HttpStatusCode.OK, (await admin.PatchAsync(ProgramOf(laundry, "cotton-40"), Patch(("minutes", 100)))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await admin.DeleteAsync(ProgramOf(laundry, "tumble-low"))).StatusCode);
        var after = await JsonOf(await admin.GetAsync(Programs(laundry)));
        var left = Assert.Single(after.GetProperty("items").EnumerateArray());
        Assert.Equal(("cotton-40", 100), (left.GetProperty("key").GetString(), left.GetProperty("minutes").GetInt32()));
    }
}
