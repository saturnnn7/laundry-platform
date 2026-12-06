using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using Laundry.Resources.Application;
using Laundry.Resources.Domain;
using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Domain;
using Laundry.Tests.Api;
using Laundry.Tests.Identity.Infrastructure;
using Laundry.Tests.Telemetry.Infrastructure;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using static Laundry.Tests.Telemetry.Infrastructure.TelemetryTestHost;

namespace Laundry.Tests.Telemetry.Api;

// The machine routes over HTTP on a real PostgreSQL database and a clock the test moves.
[Collection(PostgresCollection.Name)]
public class MachineApiTests(PostgresFixture postgres)
{
    private static readonly Guid Location = Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211");

    private static readonly Comparer<Guid> DatabaseOrder = Comparer<Guid>.Create((a, b) =>
        a.ToByteArray(bigEndian: true).AsSpan().SequenceCompareTo(b.ToByteArray(bigEndian: true)));

    private sealed class Setup(WebApplicationFactory<Program> factory, FakeTimeProvider clock, HttpClient client) : IAsyncDisposable
    {
        public WebApplicationFactory<Program> Factory { get; } = factory;

        public FakeTimeProvider Clock { get; } = clock;

        public HttpClient Client { get; } = client;

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await Factory.DisposeAsync();
        }
    }

    private async Task<Setup> CreateAsync()
    {
        var connectionString = await postgres.CreateDatabaseAsync();
        // Whole milliseconds: PostgreSQL keeps microseconds, so the threshold test is exact.
        var clock = new FakeTimeProvider(DateTimeOffset.FromUnixTimeMilliseconds(DateTimeOffset.UtcNow.ToUnixTimeMilliseconds()));
        var factory = new WebApplicationFactory<Program>().WithWebHostBuilder(builder =>
        {
            builder.UseEnvironment("Testing");
            TestHostSettings.Apply(builder);
            builder.UseSetting("ConnectionStrings:Postgres", connectionString);
            builder.UseSetting("Database:MigrateOnStartup", "true");
            builder.ConfigureTestServices(services => services.AddSingleton<TimeProvider>(clock));
        });
        var client = factory.CreateClient();
        client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", TestJwt.CreateToken(Guid.NewGuid().ToString()));
        return new Setup(factory, clock, client);
    }

    private static async Task<Machine> AddMachineAsync(Setup setup, int number, Guid? location = null, Laundry.Resources.Domain.MachineKind kind = Laundry.Resources.Domain.MachineKind.Washer)
    {
        var machine = Machine.Create(location ?? Location, DeviceId.Create($"dev-{number:D3}").Value, kind, $"Machine {number}").Value;
        using var scope = setup.Factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IMachineRepository>().Add(machine);
        await scope.ServiceProvider.GetRequiredService<IResourcesUnitOfWork>().SaveChangesAsync(CancellationToken.None);
        return machine;
    }

    private static async Task SaveStateAsync(Setup setup, Guid machineId, DeviceSample sample)
    {
        using var scope = setup.Factory.Services.CreateScope();
        scope.ServiceProvider.GetRequiredService<IMachineStateRepository>().Add(MachineState.Start(machineId, sample, setup.Clock.Now));
        await scope.ServiceProvider.GetRequiredService<ITelemetryUnitOfWork>().SaveChangesAsync(CancellationToken.None);
    }

    private static async Task<JsonElement> JsonOf(HttpResponseMessage response) =>
        JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement.Clone();

    private static async Task AssertProblemAsync(HttpResponseMessage response, HttpStatusCode status, string type)
    {
        Assert.Equal(status, response.StatusCode);
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        Assert.Equal(type, (await JsonOf(response)).GetProperty("type").GetString());
    }

    private static DeviceSample RunningSample() =>
        Sample(3, MachinePhase.Running, step: MachineStep.Wash, programId: "eco", remainingSec: 600, full: true);

    // ---- one machine

    [Fact]
    public async Task WithoutAToken_BothRoutesAnswer401()
    {
        await using var setup = await CreateAsync();
        var machine = await AddMachineAsync(setup, 1);
        setup.Client.DefaultRequestHeaders.Authorization = null;

        var one = await setup.Client.GetAsync($"/api/v1/machines/{machine.Id.Value}");
        var list = await setup.Client.GetAsync($"/api/v1/locations/{Location}/machines");

        await AssertProblemAsync(one, HttpStatusCode.Unauthorized, "unauthorized");
        await AssertProblemAsync(list, HttpStatusCode.Unauthorized, "unauthorized");
    }

    [Fact]
    public async Task MachineNeverSeen_IsOfflineAndUnknown()
    {
        await using var setup = await CreateAsync();
        var machine = await AddMachineAsync(setup, 1, kind: Laundry.Resources.Domain.MachineKind.Dryer);

        var response = await setup.Client.GetAsync($"/api/v1/machines/{machine.Id.Value}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        Assert.Equal(machine.Id.Value, json.GetProperty("machineId").GetGuid());
        Assert.Equal(Location, json.GetProperty("locationId").GetGuid());
        Assert.Equal("dev-001", json.GetProperty("deviceId").GetString());
        Assert.Equal("Machine 1", json.GetProperty("name").GetString());
        Assert.Equal("dryer", json.GetProperty("kind").GetString());
        Assert.False(json.GetProperty("online").GetBoolean());
        Assert.Equal("unknown", json.GetProperty("cycleState").GetString());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("lastSeenAt").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("lastReading").ValueKind);
    }

    [Fact]
    public async Task FreshRunningMachine_IsOnline_WithTheReadings_AndTheExpectedJsonShape()
    {
        await using var setup = await CreateAsync();
        var machine = await AddMachineAsync(setup, 1);
        await SaveStateAsync(setup, machine.Id.Value, RunningSample());
        setup.Clock.Now = setup.Clock.Now.AddSeconds(10);

        var response = await setup.Client.GetAsync($"/api/v1/machines/{machine.Id.Value}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal("application/json", response.Content.Headers.ContentType?.MediaType);
        var json = await JsonOf(response);
        Assert.Equal(
            ["machineId", "locationId", "deviceId", "name", "kind", "online", "cycleState", "lastSeenAt", "lastReading"],
            json.EnumerateObject().Select(p => p.Name));
        Assert.True(json.GetProperty("online").GetBoolean());
        Assert.Equal("running", json.GetProperty("cycleState").GetString());
        Assert.Equal("washer", json.GetProperty("kind").GetString());

        var seen = json.GetProperty("lastSeenAt").GetString()!;
        Assert.EndsWith("Z", seen, StringComparison.Ordinal);
        Assert.True(DateTimeOffset.TryParse(seen, out var parsed));
        Assert.True(Math.Abs((parsed - setup.Clock.Now.AddSeconds(-10)).TotalMilliseconds) < 5);

        var reading = json.GetProperty("lastReading");
        Assert.Equal(
            ["step", "programId", "remainingSec", "doorClosed", "locked", "vibration", "currentA", "temperatureC", "faultCode"],
            reading.EnumerateObject().Select(p => p.Name));
        Assert.Equal("wash", reading.GetProperty("step").GetString());
        Assert.Equal("eco", reading.GetProperty("programId").GetString());
        Assert.Equal(600, reading.GetProperty("remainingSec").GetInt32());
        Assert.True(reading.GetProperty("doorClosed").GetBoolean());
        Assert.False(reading.GetProperty("locked").GetBoolean());
        Assert.Equal(0.75, reading.GetProperty("vibration").GetDouble());
        Assert.Equal(3.5, reading.GetProperty("currentA").GetDouble());
        Assert.Equal(41.25, reading.GetProperty("temperatureC").GetDouble());
        Assert.Equal(JsonValueKind.Null, reading.GetProperty("faultCode").ValueKind);
        Assert.DoesNotContain("bootId", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("\"seq\"", await response.Content.ReadAsStringAsync(), StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public async Task AfterTheSilenceThreshold_TheMachineIsOffline_ButKeepsItsLastReading()
    {
        await using var setup = await CreateAsync();
        var machine = await AddMachineAsync(setup, 1);
        await SaveStateAsync(setup, machine.Id.Value, RunningSample());
        var savedAt = setup.Clock.Now;

        setup.Clock.Now = savedAt.AddSeconds(30);
        var atThreshold = await JsonOf(await setup.Client.GetAsync($"/api/v1/machines/{machine.Id.Value}"));
        setup.Clock.Now = savedAt.AddSeconds(31);
        var json = await JsonOf(await setup.Client.GetAsync($"/api/v1/machines/{machine.Id.Value}"));

        Assert.True(atThreshold.GetProperty("online").GetBoolean());
        Assert.False(json.GetProperty("online").GetBoolean());
        Assert.Equal("unknown", json.GetProperty("cycleState").GetString());
        Assert.True(DateTimeOffset.TryParse(json.GetProperty("lastSeenAt").GetString(), out var seen));
        Assert.True(Math.Abs((seen - savedAt).TotalMilliseconds) < 5);
        Assert.Equal("wash", json.GetProperty("lastReading").GetProperty("step").GetString());
        Assert.Equal(600, json.GetProperty("lastReading").GetProperty("remainingSec").GetInt32());
    }

    [Fact]
    public async Task UnknownMachine_Is404_WithTheSlug()
    {
        await using var setup = await CreateAsync();

        var response = await setup.Client.GetAsync($"/api/v1/machines/{Guid.NewGuid()}");

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "machine-not-found");
    }

    [Theory]
    [InlineData("/api/v1/machines/not-a-guid")]
    [InlineData("/api/v1/machines/123")]
    [InlineData("/api/v1/locations/not-a-guid/machines")]
    public async Task ANonGuidId_DoesNotMatchTheRoute(string path)
    {
        await using var setup = await CreateAsync();

        var response = await setup.Client.GetAsync(path);

        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // ---- list

    [Fact]
    public async Task List_WithFiveMachinesAndLimitTwo_FollowsAllCursors()
    {
        await using var setup = await CreateAsync();
        var machines = new List<Machine>();
        for (var i = 1; i <= 5; i++)
        {
            machines.Add(await AddMachineAsync(setup, i));
        }

        await SaveStateAsync(setup, machines[2].Id.Value, RunningSample());
        var expected = machines.Select(m => m.Id.Value).Order(DatabaseOrder).ToList();
        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;
        string? lastNext = "start";

        do
        {
            var url = $"/api/v1/locations/{Location}/machines?limit=2" + (cursor is null ? string.Empty : $"&cursor={cursor}");
            var response = await setup.Client.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var json = await JsonOf(response);
            Assert.Equal(["items", "nextCursor"], json.EnumerateObject().Select(p => p.Name));
            var items = json.GetProperty("items").EnumerateArray().ToList();
            Assert.InRange(items.Count, 1, 2);
            seen.AddRange(items.Select(i => i.GetProperty("machineId").GetGuid()));
            var next = json.GetProperty("nextCursor");
            lastNext = next.ValueKind == JsonValueKind.Null ? null : next.GetString();
            cursor = lastNext;
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(expected, seen);
        Assert.Equal(3, pages);
        Assert.Null(lastNext);
    }

    [Fact]
    public async Task List_ShowsTheStateOfEachMachine()
    {
        await using var setup = await CreateAsync();
        var seen = await AddMachineAsync(setup, 1);
        var never = await AddMachineAsync(setup, 2);
        await SaveStateAsync(setup, seen.Id.Value, RunningSample());

        var json = await JsonOf(await setup.Client.GetAsync($"/api/v1/locations/{Location}/machines"));

        var items = json.GetProperty("items").EnumerateArray().ToDictionary(i => i.GetProperty("machineId").GetGuid());
        Assert.Equal("running", items[seen.Id.Value].GetProperty("cycleState").GetString());
        Assert.True(items[seen.Id.Value].GetProperty("online").GetBoolean());
        Assert.Equal("unknown", items[never.Id.Value].GetProperty("cycleState").GetString());
        Assert.Equal(JsonValueKind.Null, items[never.Id.Value].GetProperty("lastReading").ValueKind);
        Assert.Equal(JsonValueKind.Null, json.GetProperty("nextCursor").ValueKind);
    }

    [Theory]
    [InlineData("limit=0", "invalid-limit")]
    [InlineData("limit=101", "invalid-limit")]
    [InlineData("limit=-5", "invalid-limit")]
    [InlineData("cursor=garbage", "invalid-cursor")]
    [InlineData("cursor=", "invalid-cursor")]
    [InlineData("cursor=0f1e2d3c-4b5a-4968-8777-665544332211", "invalid-cursor")]
    public async Task List_BadQuery_Is400_WithTheSlug(string query, string type)
    {
        await using var setup = await CreateAsync();
        await AddMachineAsync(setup, 1);

        var response = await setup.Client.GetAsync($"/api/v1/locations/{Location}/machines?{query}");

        await AssertProblemAsync(response, HttpStatusCode.BadRequest, type);
    }

    [Fact]
    public async Task List_LimitThatIsNotANumber_Is400()
    {
        await using var setup = await CreateAsync();
        await AddMachineAsync(setup, 1);

        var response = await setup.Client.GetAsync($"/api/v1/locations/{Location}/machines?limit=abc");

        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task List_LimitAtTheBounds_Is200()
    {
        await using var setup = await CreateAsync();
        await AddMachineAsync(setup, 1);

        Assert.Equal(HttpStatusCode.OK, (await setup.Client.GetAsync($"/api/v1/locations/{Location}/machines?limit=1")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await setup.Client.GetAsync($"/api/v1/locations/{Location}/machines?limit=100")).StatusCode);
    }

    [Fact]
    public async Task List_UnknownLocation_Is404()
    {
        await using var setup = await CreateAsync();
        await AddMachineAsync(setup, 1);

        var response = await setup.Client.GetAsync($"/api/v1/locations/{Guid.NewGuid()}/machines");

        await AssertProblemAsync(response, HttpStatusCode.NotFound, "location-not-found");
    }

    [Fact]
    public async Task List_CursorAfterTheLastItem_Is200_WithNoItems()
    {
        await using var setup = await CreateAsync();
        var machines = new List<Machine> { await AddMachineAsync(setup, 1), await AddMachineAsync(setup, 2) };
        var last = machines.Select(m => m.Id.Value).Order(DatabaseOrder).Last();
        var cursor = Laundry.Telemetry.Application.Machines.MachineCursor.Encode(last);

        var response = await setup.Client.GetAsync($"/api/v1/locations/{Location}/machines?cursor={cursor}");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var json = await JsonOf(response);
        Assert.Empty(json.GetProperty("items").EnumerateArray());
        Assert.Equal(JsonValueKind.Null, json.GetProperty("nextCursor").ValueKind);
    }

    [Fact]
    public async Task List_MachinesOfAnotherLocation_AreNotListed()
    {
        await using var setup = await CreateAsync();
        var other = Guid.Parse("11111111-1111-4111-8111-111111111111");
        var mine = await AddMachineAsync(setup, 1);
        var theirs = await AddMachineAsync(setup, 2, other);

        var json = await JsonOf(await setup.Client.GetAsync($"/api/v1/locations/{Location}/machines"));

        Assert.Equal([mine.Id.Value], json.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("machineId").GetGuid()));
        var otherJson = await JsonOf(await setup.Client.GetAsync($"/api/v1/locations/{other}/machines"));
        Assert.Equal([theirs.Id.Value], otherJson.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("machineId").GetGuid()));
    }

    // ---- documentation

    [Fact]
    public async Task OpenApi_ListsBothRoutesUnderMachines()
    {
        await using var setup = await CreateAsync();

        var json = await JsonOf(await setup.Client.GetAsync("/openapi/v1.json"));

        var paths = json.GetProperty("paths");
        foreach (var path in new[] { "/api/v1/machines/{machineId}", "/api/v1/locations/{locationId}/machines" })
        {
            var operation = paths.GetProperty(path).GetProperty("get");
            Assert.Equal("Machines", operation.GetProperty("tags")[0].GetString());
            Assert.False(string.IsNullOrWhiteSpace(operation.GetProperty("summary").GetString()));
            Assert.True(operation.GetProperty("responses").TryGetProperty("200", out _));
            Assert.True(operation.GetProperty("responses").TryGetProperty("404", out _));
        }
    }
}
