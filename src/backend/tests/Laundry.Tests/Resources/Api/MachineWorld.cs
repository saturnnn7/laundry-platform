using System.Net;
using Laundry.Laundries.Domain;
using Laundry.Tests.Identity.Infrastructure;
using static Laundry.Tests.Laundries.Api.LaundriesApiHost;
using LaundriesApiHost = Laundry.Tests.Laundries.Api.LaundriesApiHost;

namespace Laundry.Tests.Resources.Api;

// The real Host on a real PostgreSQL database with the accounts the machine routes are tried with:
//   Owner       Admin of the Public laundry and of the Private laundry
//   Resident    Resident of both          Technician  Technician of both
//   Stranger    member of nothing         OtherAdmin  Admin of one other laundry only
internal sealed class MachineWorld : IAsyncDisposable
{
    private MachineWorld(LaundriesApiHost host)
    {
        Host = host;
    }

    public LaundriesApiHost Host { get; }

    public Caller Owner { get; private set; } = null!;

    public Caller Resident { get; private set; } = null!;

    public Caller Technician { get; private set; } = null!;

    public Caller Stranger { get; private set; } = null!;

    public Caller OtherAdmin { get; private set; } = null!;

    public Guid PublicLaundry { get; private set; }

    public Guid PrivateLaundry { get; private set; }

    public Guid OtherLaundry { get; private set; }

    public static async Task<MachineWorld> CreateAsync(PostgresFixture postgres)
    {
        var world = new MachineWorld(await LaundriesApiHost.CreateAsync(postgres));
        var host = world.Host;
        world.Owner = await host.NewCallerAsync("owner");
        world.Resident = await host.NewCallerAsync("resident");
        world.Technician = await host.NewCallerAsync("technician");
        world.Stranger = await host.NewCallerAsync("stranger");
        world.OtherAdmin = await host.NewCallerAsync("otheradmin");
        world.PublicLaundry = await world.Owner.CreateLaundryAsync("Public One", "public");
        world.PrivateLaundry = await world.Owner.CreateLaundryAsync("Private One", "private");
        world.OtherLaundry = await world.OtherAdmin.CreateLaundryAsync("Other", "private");
        foreach (var laundry in new[] { world.PublicLaundry, world.PrivateLaundry })
        {
            await host.AddMemberAsync(laundry, world.Resident, LaundryRole.Resident);
            await host.AddMemberAsync(laundry, world.Technician, LaundryRole.Technician);
        }

        return world;
    }

    public static string Machines(Guid laundry) => $"/api/v1/laundries/{laundry}/machines";

    public static string One(Guid machine) => $"/api/v1/machines/{machine}";

    public static string List(Guid laundry) => $"/api/v1/locations/{laundry}/machines";

    public static string Programs(Guid laundry) => $"/api/v1/laundries/{laundry}/programs";

    public static string ProgramOf(Guid laundry, string key) => $"{Programs(laundry)}/{key}";

    public static Dictionary<string, object?> NewProgram(string key, string? kind = "washer", string? name = "Cotton", object? minutes = null) =>
        Patch(("key", key), ("kind", kind), ("name", name), ("minutes", minutes ?? 60));

    // Creates a program as the Owner and checks the answer.
    public async Task CreateProgramAsync(Guid laundry, string key, string kind = "washer", string name = "Cotton", int minutes = 60)
    {
        var response = await Owner.PostAsync(Programs(laundry), NewProgram(key, kind, name, minutes));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
    }

    public Task<HttpResponseMessage> SendAsync(HttpMethod method, string path, Caller? caller, object? body = null) =>
        Host.SendAsync(method, path, caller?.Token, body);

    public static Dictionary<string, object?> Register(string deviceId, string? kind = "washer", string? name = null) =>
        Patch(("deviceId", deviceId), ("kind", kind), ("name", name));

    // Registers a machine as the Owner and checks the answer.
    public async Task<Guid> RegisterAsync(Guid laundry, string deviceId, string kind = "washer", string? name = null)
    {
        var response = await Owner.PostAsync(Machines(laundry), Register(deviceId, kind, name));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (await JsonOf(response)).GetProperty("machineId").GetGuid();
    }

    public ValueTask DisposeAsync() => Host.DisposeAsync();
}
