using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;
using Laundry.Tests.Laundries.Domain;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Tests.Laundries.Application;

// The handlers with hand-written fakes: the order of the checks and the pass-through of errors.
public class LaundryHandlerTests
{
    private static readonly AccountId Admin = LaundryData.Account(1);
    private static readonly AccountId Stranger = LaundryData.Account(50);

    private sealed class FakeRepository(LaundryAggregate? laundry = null) : ILaundryRepository
    {
        public List<LaundryAggregate> Added { get; } = [];

        public void Add(LaundryAggregate value) => Added.Add(value);

        public Task<LaundryAggregate?> FindAsync(LaundryId id, CancellationToken cancellationToken) =>
            Task.FromResult(laundry is not null && laundry.Id == id ? laundry : null);
    }

    private sealed class FakeUnitOfWork(Result? result = null) : ILaundriesUnitOfWork
    {
        public int Commits { get; private set; }

        public Task<Result> CommitAsync(CancellationToken cancellationToken)
        {
            Commits++;
            return Task.FromResult(result ?? Result.Success());
        }
    }

    private sealed class FakeQueries(LaundryView? view = null, IReadOnlyList<MyLaundryView>? mine = null) : ILaundryQueries
    {
        public int? RequestedLimit { get; private set; }

        public Guid? RequestedAfter { get; private set; }

        public Task<LaundryView?> FindAsync(LaundryId id, AccountId caller, CancellationToken cancellationToken) =>
            Task.FromResult(view);

        public Task<IReadOnlyList<MyLaundryView>> ListMineAsync(AccountId caller, Guid? afterLaundryId, int limit, CancellationToken cancellationToken)
        {
            RequestedLimit = limit;
            RequestedAfter = afterLaundryId;
            return Task.FromResult(mine ?? []);
        }

        public Task<IReadOnlyList<MemberRow>> ListMembersAsync(LaundryId laundryId, Guid? afterAccountId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<MemberRow>>([]);

        public Task<IReadOnlyList<InviteRow>> ListInvitesAsync(LaundryId laundryId, Guid? afterInviteId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InviteRow>>([]);
    }

    private sealed class FixedClock(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private static LaundryView ViewOf(Visibility visibility, LaundryRole? role) => new(
        Guid.NewGuid(), "Name", "City", "Europe/Warsaw", "PLN", new TimeOnly(8, 0), new TimeOnly(22, 0), visibility, LaundryData.Now, role);

    private static UpdateLaundryCommand Update(AccountId caller, LaundryAggregate laundry, string? name = null, string? opensAt = null) =>
        new(caller, laundry.Id.Value, name, null, null, null, opensAt, null, null);

    [Fact]
    public async Task Get_AMissingLaundryAndAHiddenOneGiveTheSameErrorObject()
    {
        var missing = await new GetLaundryHandler(new FakeQueries(null))
            .HandleAsync(new GetLaundryQuery(Stranger, Guid.NewGuid()), CancellationToken.None);
        var hidden = await new GetLaundryHandler(new FakeQueries(ViewOf(Visibility.Private, null)))
            .HandleAsync(new GetLaundryQuery(Stranger, Guid.NewGuid()), CancellationToken.None);

        Assert.Same(LaundryRequestErrors.NotFound, missing.Error);
        Assert.Same(LaundryRequestErrors.NotFound, hidden.Error);
        Assert.Equal(ErrorType.NotFound, hidden.Error.Type);
    }

    [Theory]
    [InlineData(Visibility.Public, null)]
    [InlineData(Visibility.Public, LaundryRole.Resident)]
    [InlineData(Visibility.Private, LaundryRole.Resident)]
    [InlineData(Visibility.Private, LaundryRole.Admin)]
    public async Task Get_WhenTheCallerMaySee_ReturnsTheView(Visibility visibility, LaundryRole? role)
    {
        var view = ViewOf(visibility, role);

        var result = await new GetLaundryHandler(new FakeQueries(view))
            .HandleAsync(new GetLaundryQuery(Stranger, view.Id), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Same(view, result.Value);
    }

    [Fact]
    public async Task Update_ChecksNotFoundBeforeAdminRequiredBeforeValidation()
    {
        var privateLaundry = LaundryData.TryCreate(visibility: Visibility.Private).Value;
        var publicLaundry = LaundryData.TryCreate(visibility: Visibility.Public).Value;
        publicLaundry.AddMember(LaundryData.Account(3), LaundryRole.Resident, LaundryData.Now);
        var uow = new FakeUnitOfWork();

        var hidden = await new UpdateLaundryHandler(new FakeRepository(privateLaundry), uow).HandleAsync(Update(Stranger, privateLaundry, name: ""), CancellationToken.None);
        var notAdmin = await new UpdateLaundryHandler(new FakeRepository(publicLaundry), uow).HandleAsync(Update(Stranger, publicLaundry, name: ""), CancellationToken.None);
        var resident = await new UpdateLaundryHandler(new FakeRepository(publicLaundry), uow).HandleAsync(Update(LaundryData.Account(3), publicLaundry, opensAt: "bad"), CancellationToken.None);
        var invalid = await new UpdateLaundryHandler(new FakeRepository(publicLaundry), uow).HandleAsync(Update(Admin, publicLaundry, name: ""), CancellationToken.None);

        Assert.Same(LaundryRequestErrors.NotFound, hidden.Error);
        Assert.Same(LaundryRequestErrors.AdminRequired, notAdmin.Error);
        Assert.Same(LaundryRequestErrors.AdminRequired, resident.Error);
        Assert.Equal("laundry-name-invalid", invalid.Error.Code);
        Assert.Equal(0, uow.Commits);
    }

    [Fact]
    public async Task Update_AnUnknownLaundry_IsNotFound()
    {
        var laundry = LaundryData.NewLaundry();

        var result = await new UpdateLaundryHandler(new FakeRepository(), new FakeUnitOfWork())
            .HandleAsync(Update(Admin, laundry, name: "New"), CancellationToken.None);

        Assert.Same(LaundryRequestErrors.NotFound, result.Error);
    }

    [Fact]
    public async Task Update_AFailedCommit_PassesItsErrorOn()
    {
        var laundry = LaundryData.NewLaundry();
        var uow = new FakeUnitOfWork(Result.Failure(LaundryRequestErrors.ConcurrentUpdate));

        var result = await new UpdateLaundryHandler(new FakeRepository(laundry), uow).HandleAsync(Update(Admin, laundry, name: "New"), CancellationToken.None);

        Assert.Same(LaundryRequestErrors.ConcurrentUpdate, result.Error);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Equal(1, uow.Commits);
    }

    [Fact]
    public async Task Update_KeepsEveryFieldThatIsNull()
    {
        var laundry = LaundryData.NewLaundry();

        var result = await new UpdateLaundryHandler(new FakeRepository(laundry), new FakeUnitOfWork())
            .HandleAsync(new UpdateLaundryCommand(Admin, laundry.Id.Value, null, null, null, null, null, null, null), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(("Campus Laundry", "Warsaw", "Europe/Warsaw", "PLN"), (laundry.Name, laundry.City, laundry.TimeZoneId, laundry.Currency));
        Assert.Equal(LaundryRole.Admin, result.Value.Role);
    }

    [Fact]
    public async Task Create_SavesTheLaundryOnceAndAnswersWithTheAdminRole()
    {
        var repository = new FakeRepository();
        var uow = new FakeUnitOfWork();
        var now = new DateTimeOffset(2027, 1, 10, 12, 0, 0, TimeSpan.Zero).AddTicks(1234567);
        var handler = new CreateLaundryHandler(repository, uow, new FixedClock(now));

        var result = await handler.HandleAsync(
            new CreateLaundryCommand(Admin, "Dorm", "Krakow", "Europe/Warsaw", "pln", "08:00", "22:00", "Private"),
            CancellationToken.None);

        Assert.True(result.IsSuccess);
        var stored = Assert.Single(repository.Added);
        Assert.Equal(stored.Id.Value, result.Value.Id);
        Assert.Equal(LaundryRole.Admin, result.Value.Role);
        Assert.Equal("PLN", result.Value.Currency);
        Assert.Equal(Visibility.Private, result.Value.Visibility);
        Assert.Equal(1, uow.Commits);
        // Cut to whole microseconds, as the database keeps it.
        Assert.Equal(0, result.Value.CreatedAt.Ticks % TimeSpan.TicksPerMicrosecond);
        Assert.Equal(now.AddTicks(-7), result.Value.CreatedAt);
    }

    [Theory]
    [InlineData("08:00", "22:00", "x", "laundry-visibility-invalid")]
    [InlineData("8:00", "22:00", "public", "laundry-time-format-invalid")]
    [InlineData("08:00", "22:00:00", "public", "laundry-time-format-invalid")]
    [InlineData("22:00", "08:00", "public", "laundry-hours-invalid")]
    public async Task Create_WithABadValue_SavesNothing(string opensAt, string closesAt, string visibility, string slug)
    {
        var repository = new FakeRepository();
        var uow = new FakeUnitOfWork();

        var result = await new CreateLaundryHandler(repository, uow, TimeProvider.System).HandleAsync(
            new CreateLaundryCommand(Admin, "Dorm", "Krakow", "Europe/Warsaw", "PLN", opensAt, closesAt, visibility),
            CancellationToken.None);

        Assert.Equal(slug, result.Error.Code);
        Assert.Empty(repository.Added);
        Assert.Equal(0, uow.Commits);
    }

    [Fact]
    public async Task ListMine_AsksForOneRowMoreThanTheLimitAndGivesACursorOnlyWhenThereIsMore()
    {
        var rows = Enumerable.Range(1, 4)
            .Select(i => new MyLaundryView(Guid.Parse($"00000000-0000-0000-0000-{i:D12}"), $"L{i}", "City", Visibility.Public, LaundryRole.Admin))
            .ToList();
        var queries = new FakeQueries(mine: rows);

        var page = (await new ListMyLaundriesHandler(queries).HandleAsync(new ListMyLaundriesQuery(Admin, null, 3), CancellationToken.None)).Value;

        Assert.Equal(4, queries.RequestedLimit);
        Assert.Equal(3, page.Items.Count);
        Assert.Equal(GuidCursor.Encode(rows[2].Id), page.NextCursor);

        var last = (await new ListMyLaundriesHandler(new FakeQueries(mine: rows)).HandleAsync(new ListMyLaundriesQuery(Admin, null, 4), CancellationToken.None)).Value;

        Assert.Equal(4, last.Items.Count);
        Assert.Null(last.NextCursor);
    }

    [Fact]
    public async Task ListMine_PassesTheDecodedCursorOn_AndRefusesBadInputBeforeAskingTheDatabase()
    {
        var after = Guid.Parse("0f1e2d3c-4b5a-4968-8777-665544332211");
        var queries = new FakeQueries();

        var good = await new ListMyLaundriesHandler(queries).HandleAsync(new ListMyLaundriesQuery(Admin, GuidCursor.Encode(after), null), CancellationToken.None);
        var badLimit = await new ListMyLaundriesHandler(queries).HandleAsync(new ListMyLaundriesQuery(Admin, null, 0), CancellationToken.None);
        var badCursor = await new ListMyLaundriesHandler(queries).HandleAsync(new ListMyLaundriesQuery(Admin, "nope", 5), CancellationToken.None);

        Assert.True(good.IsSuccess);
        Assert.Equal(after, queries.RequestedAfter);
        Assert.Equal(51, queries.RequestedLimit);
        Assert.Equal("invalid-limit", badLimit.Error.Code);
        Assert.Equal("invalid-cursor", badCursor.Error.Code);
    }
}
