using Laundry.Laundries.Contracts;
using Laundry.Resources.Contracts;
using Laundry.Telemetry.Application.Machines;
using Laundry.Telemetry.Application.Storage;
using Laundry.Telemetry.Domain;
using Laundry.Tests.Telemetry.Infrastructure;
using static Laundry.Tests.Telemetry.Infrastructure.TelemetryTestHost;

namespace Laundry.Tests.Telemetry.Machines;

public class MachineHandlerTests
{
    private static readonly Guid Location = Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211");
    private static readonly Guid Caller = Guid.Parse("c0ffee00-0000-4000-8000-000000000001");
    private static readonly DateTimeOffset Now = new(2026, 12, 10, 12, 0, 0, TimeSpan.Zero);

    // Ids that grow with the number, in any ordering.
    private static Guid IdOf(int number) => Guid.Parse($"00000000-0000-0000-0000-{number:D12}");

    private static MachineDetails Machine(int number, Guid? location = null) =>
        new(IdOf(number), location ?? Location, $"sim-{number:D4}", $"Simulator {number:D4}", Laundry.Resources.Contracts.MachineKind.Washer);

    private sealed class FakeCatalog(params MachineDetails[] machines) : IMachineCatalog
    {
        public List<(Guid Location, Guid? After, int Limit)> ListCalls { get; } = [];

        public Task<MachineDetails?> FindByIdAsync(Guid machineId, CancellationToken cancellationToken) =>
            Task.FromResult(machines.FirstOrDefault(m => m.MachineId == machineId));

        public Task<IReadOnlyList<MachineDetails>> ListByLocationAsync(Guid locationId, Guid? afterMachineId, int limit, CancellationToken cancellationToken)
        {
            ListCalls.Add((locationId, afterMachineId, limit));
            IReadOnlyList<MachineDetails> result = machines
                .Where(m => m.LocationId == locationId && (afterMachineId is null || m.MachineId.CompareTo(afterMachineId.Value) > 0))
                .OrderBy(m => m.MachineId)
                .Take(limit)
                .ToList();
            return Task.FromResult(result);
        }
    }

    // A laundry per id: its visibility and the accounts that are members. Nothing else exists.
    private sealed class FakeLaundries : ILaundryLookup
    {
        private readonly Dictionary<Guid, LaundryExistence> _laundries = [];
        private readonly Dictionary<(Guid Laundry, Guid Account), LaundryMemberRole> _members = [];

        public int Calls { get; private set; }

        public static FakeLaundries WithPublic(Guid laundryId) => new FakeLaundries().Add(laundryId, LaundryExistence.Public);

        public FakeLaundries Add(Guid laundryId, LaundryExistence existence)
        {
            _laundries[laundryId] = existence;
            return this;
        }

        public FakeLaundries Member(Guid laundryId, Guid accountId, LaundryMemberRole role)
        {
            _members[(laundryId, accountId)] = role;
            return this;
        }

        public Task<LaundryMemberRole?> GetRoleAsync(Guid laundryId, Guid accountId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_members.TryGetValue((laundryId, accountId), out var role) ? (LaundryMemberRole?)role : null);
        }

        public Task<LaundryExistence> GetExistenceAsync(Guid laundryId, CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(_laundries.GetValueOrDefault(laundryId, LaundryExistence.Missing));
        }
    }

    private sealed class FakeReader(params MachineState[] states) : IMachineStateReader
    {
        public List<Guid[]> Calls { get; } = [];

        public Task<IReadOnlyDictionary<Guid, MachineState>> GetByIdsAsync(IReadOnlyCollection<Guid> machineIds, CancellationToken cancellationToken)
        {
            Calls.Add([.. machineIds]);
            IReadOnlyDictionary<Guid, MachineState> result = states.Where(s => machineIds.Contains(s.MachineId)).ToDictionary(s => s.MachineId);
            return Task.FromResult(result);
        }
    }

    private static MachineState Running(int number, DateTimeOffset receivedAt) =>
        MachineState.Start(
            IdOf(number),
            Sample(3, MachinePhase.Running, step: MachineStep.Rinse, programId: "eco", remainingSec: 420, full: true),
            receivedAt);

    private static ListLocationMachinesHandler ListHandler(FakeCatalog catalog, FakeReader reader, FakeLaundries? laundries = null) =>
        new(catalog, new LocationAccess(laundries ?? FakeLaundries.WithPublic(Location)), reader, new FakeTimeProvider(Now));

    private static GetMachineStatusHandler StatusHandler(FakeCatalog catalog, FakeReader reader, DateTimeOffset? now = null, FakeLaundries? laundries = null) =>
        new(catalog, new LocationAccess(laundries ?? FakeLaundries.WithPublic(Location)), reader, new FakeTimeProvider(now ?? Now));

    // ---- one machine

    [Fact]
    public async Task Status_UnknownMachine_IsNotFound()
    {
        var handler = StatusHandler(new FakeCatalog(Machine(1)), new FakeReader());

        var result = await handler.HandleAsync(new GetMachineStatusQuery(Caller, IdOf(9)), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("machine-not-found", result.Error.Code);
        Assert.Equal(Laundry.BuildingBlocks.Domain.ErrorType.NotFound, result.Error.Type);
    }

    [Fact]
    public async Task Status_MachineNeverSeen_IsOfflineAndUnknown()
    {
        var reader = new FakeReader();
        var handler = StatusHandler(new FakeCatalog(Machine(1)), reader);

        var view = (await handler.HandleAsync(new GetMachineStatusQuery(Caller, IdOf(1)), CancellationToken.None)).Value;

        Assert.False(view.Online);
        Assert.Equal(CycleState.Unknown, view.CycleState);
        Assert.Null(view.LastSeenAt);
        Assert.Null(view.LastReading);
        Assert.Equal("sim-0001", view.DeviceId);
        Assert.Single(reader.Calls);
    }

    [Fact]
    public async Task Status_FreshRunningMachine_ShowsTheReadings()
    {
        var handler = StatusHandler(new FakeCatalog(Machine(1)), new FakeReader(Running(1, Now)), Now.AddSeconds(5));

        var view = (await handler.HandleAsync(new GetMachineStatusQuery(Caller, IdOf(1)), CancellationToken.None)).Value;

        Assert.True(view.Online);
        Assert.Equal(CycleState.Running, view.CycleState);
        Assert.Equal(Now, view.LastSeenAt);
        Assert.Equal(MachineStep.Rinse, view.LastReading!.Step);
        Assert.Equal("eco", view.LastReading.ProgramId);
        Assert.Equal(420, view.LastReading.RemainingSec);
        Assert.Equal(0.75, view.LastReading.Vibration);
    }

    [Fact]
    public async Task Status_OfflineMachine_KeepsItsLastReadingAndLastSeen()
    {
        var handler = StatusHandler(new FakeCatalog(Machine(1)), new FakeReader(Running(1, Now)), Now.AddSeconds(31));

        var view = (await handler.HandleAsync(new GetMachineStatusQuery(Caller, IdOf(1)), CancellationToken.None)).Value;

        Assert.False(view.Online);
        Assert.Equal(CycleState.Unknown, view.CycleState);
        Assert.Equal(Now, view.LastSeenAt);
        Assert.Equal(MachineStep.Rinse, view.LastReading!.Step);
    }

    // ---- list

    [Fact]
    public async Task List_FollowsAllPages_InOrder_WithOneStateReadPerPage()
    {
        var catalog = new FakeCatalog(Enumerable.Range(1, 5).Select(n => Machine(n)).ToArray());
        var reader = new FakeReader(Running(2, Now));
        var handler = ListHandler(catalog, reader);
        var seen = new List<Guid>();
        string? cursor = null;
        var pages = 0;

        do
        {
            var page = (await handler.HandleAsync(new ListLocationMachinesQuery(Caller, Location, cursor, 2), CancellationToken.None)).Value;
            seen.AddRange(page.Items.Select(i => i.MachineId));
            cursor = page.NextCursor;
            pages++;
        }
        while (cursor is not null);

        Assert.Equal(Enumerable.Range(1, 5).Select(IdOf), seen);
        Assert.Equal(3, pages);
        Assert.Equal(3, reader.Calls.Count);
        Assert.Equal([[IdOf(1), IdOf(2)], [IdOf(3), IdOf(4)], [IdOf(5)]], reader.Calls);
        Assert.All(catalog.ListCalls, c => Assert.Equal(3, c.Limit));
        Assert.Null(catalog.ListCalls[0].After);
        Assert.Equal(IdOf(2), catalog.ListCalls[1].After);
        Assert.Equal(IdOf(4), catalog.ListCalls[2].After);
    }

    [Fact]
    public async Task List_ExactlyOnePage_HasNoNextCursor()
    {
        var handler = ListHandler(new FakeCatalog(Machine(1), Machine(2)), new FakeReader());

        var page = (await handler.HandleAsync(new ListLocationMachinesQuery(Caller, Location, null, 2), CancellationToken.None)).Value;

        Assert.Equal(2, page.Items.Count);
        Assert.Null(page.NextCursor);
    }

    [Fact]
    public async Task List_MixesMachinesWithAndWithoutState()
    {
        var handler = ListHandler(new FakeCatalog(Machine(1), Machine(2)), new FakeReader(Running(2, Now)));

        var page = (await handler.HandleAsync(new ListLocationMachinesQuery(Caller, Location, null, null), CancellationToken.None)).Value;

        Assert.False(page.Items[0].Online);
        Assert.Equal(CycleState.Unknown, page.Items[0].CycleState);
        Assert.Null(page.Items[0].LastReading);
        Assert.True(page.Items[1].Online);
        Assert.Equal(CycleState.Running, page.Items[1].CycleState);
    }

    [Fact]
    public async Task List_DefaultLimitIs50()
    {
        var catalog = new FakeCatalog(Machine(1));
        var handler = ListHandler(catalog, new FakeReader());

        await handler.HandleAsync(new ListLocationMachinesQuery(Caller, Location, null, null), CancellationToken.None);

        Assert.Equal(51, catalog.ListCalls[0].Limit);
    }

    [Theory]
    [InlineData(1)]
    [InlineData(100)]
    public async Task List_LimitAtTheBounds_IsAccepted(int limit)
    {
        var handler = ListHandler(new FakeCatalog(Machine(1)), new FakeReader());

        Assert.True((await handler.HandleAsync(new ListLocationMachinesQuery(Caller, Location, null, limit), CancellationToken.None)).IsSuccess);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(101)]
    public async Task List_BadLimit_IsInvalidLimit_AndNothingIsRead(int limit)
    {
        var catalog = new FakeCatalog(Machine(1));
        var reader = new FakeReader();
        var handler = ListHandler(catalog, reader);

        var result = await handler.HandleAsync(new ListLocationMachinesQuery(Caller, Location, null, limit), CancellationToken.None);

        Assert.Equal("invalid-limit", result.Error.Code);
        Assert.Equal(Laundry.BuildingBlocks.Domain.ErrorType.Validation, result.Error.Type);
        Assert.Empty(catalog.ListCalls);
        Assert.Empty(reader.Calls);
    }

    [Theory]
    [InlineData("")]
    [InlineData("garbage")]
    [InlineData("0f1e2d3c-4b5a-4968-8777-665544332211")]
    public async Task List_BadCursor_IsInvalidCursor(string cursor)
    {
        var catalog = new FakeCatalog(Machine(1));
        var handler = ListHandler(catalog, new FakeReader());

        var result = await handler.HandleAsync(new ListLocationMachinesQuery(Caller, Location, cursor, null), CancellationToken.None);

        Assert.Equal("invalid-cursor", result.Error.Code);
        Assert.Empty(catalog.ListCalls);
    }

    [Fact]
    public async Task List_VisibleLocationWithNoMachines_IsAnEmptyPage()
    {
        var reader = new FakeReader();
        var handler = ListHandler(new FakeCatalog(Machine(1, location: Guid.NewGuid())), reader);

        var result = await handler.HandleAsync(new ListLocationMachinesQuery(Caller, Location, null, null), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Items);
        Assert.Null(result.Value.NextCursor);
        Assert.Empty(reader.Calls);
    }

    [Fact]
    public async Task List_EmptyLaterPage_IsOk_AndReadsNoStates()
    {
        var reader = new FakeReader();
        var handler = ListHandler(new FakeCatalog(Machine(1), Machine(2)), reader);

        var result = await handler.HandleAsync(new ListLocationMachinesQuery(Caller, Location, MachineCursor.Encode(IdOf(2)), 10), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Empty(result.Value.Items);
        Assert.Null(result.Value.NextCursor);
        Assert.Empty(reader.Calls);
    }

    [Fact]
    public async Task List_OtherLocationsAreNotListed()
    {
        var other = Guid.NewGuid();
        var handler = ListHandler(new FakeCatalog(Machine(1), Machine(2, other), Machine(3)), new FakeReader());

        var page = (await handler.HandleAsync(new ListLocationMachinesQuery(Caller, Location, null, null), CancellationToken.None)).Value;

        Assert.Equal([IdOf(1), IdOf(3)], page.Items.Select(i => i.MachineId));
    }

    // ---- access

    private static readonly Guid Other = Guid.Parse("c0ffee00-0000-4000-8000-000000000002");

    public static TheoryData<string> Denied => new() { "missing", "private-stranger", "private-other-member" };

    // The laundry of the machines in each case, as the caller sees it.
    private static FakeLaundries LaundriesFor(string scenario) => scenario switch
    {
        "missing" => new FakeLaundries(),
        "private-stranger" => new FakeLaundries().Add(Location, LaundryExistence.Private),
        "private-other-member" => new FakeLaundries().Add(Location, LaundryExistence.Private).Member(Location, Other, LaundryMemberRole.Admin),
        "public" => FakeLaundries.WithPublic(Location),
        "public-member" => FakeLaundries.WithPublic(Location).Member(Location, Caller, LaundryMemberRole.Resident),
        "private-resident" => new FakeLaundries().Add(Location, LaundryExistence.Private).Member(Location, Caller, LaundryMemberRole.Resident),
        "private-technician" => new FakeLaundries().Add(Location, LaundryExistence.Private).Member(Location, Caller, LaundryMemberRole.Technician),
        "private-admin" => new FakeLaundries().Add(Location, LaundryExistence.Private).Member(Location, Caller, LaundryMemberRole.Admin),
        _ => throw new ArgumentOutOfRangeException(nameof(scenario)),
    };

    [Theory]
    [InlineData("public")]
    [InlineData("public-member")]
    [InlineData("private-resident")]
    [InlineData("private-technician")]
    [InlineData("private-admin")]
    public async Task Access_IsGranted_ForBothRoutes(string scenario)
    {
        var catalog = new FakeCatalog(Machine(1));
        var laundries = LaundriesFor(scenario);

        var status = await StatusHandler(catalog, new FakeReader(), laundries: laundries)
            .HandleAsync(new GetMachineStatusQuery(Caller, IdOf(1)), CancellationToken.None);
        var list = await ListHandler(catalog, new FakeReader(), laundries)
            .HandleAsync(new ListLocationMachinesQuery(Caller, Location, null, null), CancellationToken.None);

        Assert.True(status.IsSuccess);
        Assert.Single(list.Value.Items);
    }

    [Theory]
    [MemberData(nameof(Denied))]
    public async Task Access_IsDenied_AsNotFound_ForBothRoutes(string scenario)
    {
        var catalog = new FakeCatalog(Machine(1));
        var reader = new FakeReader();
        var laundries = LaundriesFor(scenario);

        var status = await StatusHandler(catalog, reader, laundries: laundries)
            .HandleAsync(new GetMachineStatusQuery(Caller, IdOf(1)), CancellationToken.None);
        var list = await ListHandler(catalog, reader, laundries)
            .HandleAsync(new ListLocationMachinesQuery(Caller, Location, null, null), CancellationToken.None);

        Assert.Same(MachineErrors.MachineNotFound, status.Error);
        Assert.Same(MachineErrors.LocationNotFound, list.Error);
        Assert.Empty(catalog.ListCalls);
        Assert.Empty(reader.Calls);
    }

    [Fact]
    public async Task Status_MachineOfAHiddenLaundry_GivesTheSameErrorAsAnUnknownMachine()
    {
        var handler = StatusHandler(new FakeCatalog(Machine(1)), new FakeReader(), laundries: LaundriesFor("private-stranger"));

        var hidden = await handler.HandleAsync(new GetMachineStatusQuery(Caller, IdOf(1)), CancellationToken.None);
        var unknown = await handler.HandleAsync(new GetMachineStatusQuery(Caller, IdOf(9)), CancellationToken.None);

        Assert.Same(unknown.Error, hidden.Error);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(101, null)]
    [InlineData(null, "garbage")]
    public async Task List_BadInputOnAHiddenLocation_IsStillLocationNotFound(int? limit, string? cursor)
    {
        var handler = ListHandler(new FakeCatalog(Machine(1)), new FakeReader(), LaundriesFor("private-stranger"));

        var result = await handler.HandleAsync(new ListLocationMachinesQuery(Caller, Location, cursor, limit), CancellationToken.None);

        Assert.Same(MachineErrors.LocationNotFound, result.Error);
    }

    [Fact]
    public async Task List_AsksAboutTheLocationOfTheQuery_AndTheCaller()
    {
        var laundries = new FakeLaundries().Add(Location, LaundryExistence.Private).Member(Location, Caller, LaundryMemberRole.Resident);
        var handler = ListHandler(new FakeCatalog(Machine(1)), new FakeReader(), laundries);

        var asMember = await handler.HandleAsync(new ListLocationMachinesQuery(Caller, Location, null, null), CancellationToken.None);
        var asOther = await handler.HandleAsync(new ListLocationMachinesQuery(Other, Location, null, null), CancellationToken.None);

        Assert.True(asMember.IsSuccess);
        Assert.True(asOther.IsFailure);
    }
}
