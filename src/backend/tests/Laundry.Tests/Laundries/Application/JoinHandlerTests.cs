using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;
using Laundry.Tests.Laundries.Domain;

namespace Laundry.Tests.Laundries.Application;

// The join handlers with hand-written fakes: the order of the checks and what is passed on.
public class JoinHandlerTests
{
    private static readonly DateTimeOffset Now = new(2027, 1, 10, 12, 0, 0, TimeSpan.Zero);
    private static readonly AccountId Caller = LaundryData.Account(7);

    private sealed class FixedClock : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Now.AddTicks(7);
    }

    private sealed class FakeInvites(Invite? invite) : IInviteRepository
    {
        public string? AskedHash { get; private set; }

        public void Add(Invite value) => throw new NotSupportedException();

        public Task<Invite?> FindAsync(LaundryId laundryId, InviteId id, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<Invite?> FindByCodeHashAsync(string codeHash, CancellationToken cancellationToken)
        {
            AskedHash = codeHash;
            return Task.FromResult(invite);
        }
    }

    private sealed class FakeJoins(Result? result = null) : ILaundryJoins
    {
        public List<(InviteId? Invite, LaundryId Laundry, LaundryRole Role, AccountId Account, DateTimeOffset Now)> Calls { get; } = [];

        public Task<Result> JoinWithInviteAsync(InviteId inviteId, LaundryId laundryId, LaundryRole role, AccountId account, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Calls.Add((inviteId, laundryId, role, account, now));
            return Task.FromResult(result ?? Result.Success());
        }

        public Task<Result> JoinPublicAsync(LaundryId laundryId, AccountId account, DateTimeOffset now, CancellationToken cancellationToken)
        {
            Calls.Add((null, laundryId, LaundryRole.Resident, account, now));
            return Task.FromResult(result ?? Result.Success());
        }
    }

    private sealed class FakeQueries(LaundryView? view) : ILaundryQueries
    {
        public Task<LaundryView?> FindAsync(LaundryId id, AccountId caller, CancellationToken cancellationToken) =>
            Task.FromResult(view);

        public Task<IReadOnlyList<MyLaundryView>> ListMineAsync(AccountId caller, Guid? afterLaundryId, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<PublicLaundryView>> ListPublicAsync(string? name, string? city, Guid? afterLaundryId, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MemberRow>> ListMembersAsync(LaundryId laundryId, Guid? afterAccountId, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<InviteRow>> ListInvitesAsync(LaundryId laundryId, Guid? afterInviteId, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();
    }

    private static LaundryView ViewOf(Visibility visibility, LaundryRole? role) =>
        new(Guid.NewGuid(), "Campus", "Warsaw", "Europe/Warsaw", "PLN", new TimeOnly(8, 0), new TimeOnly(22, 0), visibility, Now, role);

    private static Invite LiveInvite(LaundryRole role = LaundryRole.Technician) =>
        Invite.Create(LaundryId.New(), InviteCodes.Hash("ABCDEFGHJK"), role, 3, Now.AddDays(1), Now).Value;

    private static JoinWithCodeHandler CodeHandler(Invite? invite, LaundryView? view, FakeJoins joins, FakeInvites? invites = null) =>
        new(invites ?? new FakeInvites(invite), new FakeQueries(view), joins, new FixedClock());

    // ---- by code ---------------------------------------------------------------------------

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("  \t ")]
    public async Task Code_AMissingOrEmptyCode_IsRefusedBeforeAnythingIsRead(string? code)
    {
        var invites = new FakeInvites(LiveInvite());
        var joins = new FakeJoins();

        var result = await CodeHandler(null, null, joins, invites).HandleAsync(new JoinWithCodeCommand(Caller, code), CancellationToken.None);

        Assert.Same(LaundryRequestErrors.InviteCodeRequired, result.Error);
        Assert.Equal(ErrorType.Validation, result.Error.Type);
        Assert.Null(invites.AskedHash);
        Assert.Empty(joins.Calls);
    }

    [Fact]
    public async Task Code_IsLookedUpByTheHashOfTheNormalizedCode()
    {
        var invites = new FakeInvites(null);

        await CodeHandler(null, null, new FakeJoins(), invites).HandleAsync(new JoinWithCodeCommand(Caller, "  abcdefghjk "), CancellationToken.None);

        Assert.Equal(InviteCodes.Hash("ABCDEFGHJK"), invites.AskedHash);
    }

    [Fact]
    public async Task Code_UnknownExpiredRevokedAndUsedUp_AllGiveTheSameErrorObject()
    {
        var expired = Invite.Create(LaundryId.New(), InviteCodes.Hash("A"), LaundryRole.Resident, 1, Now.AddDays(-1), Now.AddDays(-2)).Value;
        var revoked = LiveInvite();
        revoked.Revoke(Now);
        var joins = new FakeJoins();
        var view = ViewOf(Visibility.Private, null);

        var results = new[]
        {
            await CodeHandler(null, view, joins).HandleAsync(new JoinWithCodeCommand(Caller, "ABCDEFGHJK"), CancellationToken.None),
            await CodeHandler(expired, view, joins).HandleAsync(new JoinWithCodeCommand(Caller, "ABCDEFGHJK"), CancellationToken.None),
            await CodeHandler(revoked, view, joins).HandleAsync(new JoinWithCodeCommand(Caller, "ABCDEFGHJK"), CancellationToken.None),
        };

        Assert.All(results, r => Assert.Same(LaundryRequestErrors.InviteNotFound, r.Error));
        Assert.Equal(ErrorType.NotFound, results[0].Error.Type);
        Assert.Empty(joins.Calls);
    }

    [Fact]
    public async Task Code_ADeadCodeIsReportedBeforeAMembership()
    {
        var revoked = LiveInvite();
        revoked.Revoke(Now);

        var result = await CodeHandler(revoked, ViewOf(Visibility.Private, LaundryRole.Resident), new FakeJoins())
            .HandleAsync(new JoinWithCodeCommand(Caller, "ABCDEFGHJK"), CancellationToken.None);

        Assert.Same(LaundryRequestErrors.InviteNotFound, result.Error);
    }

    [Fact]
    public async Task Code_AMemberIsRefusedWithAlreadyMember_AndNothingIsSpent()
    {
        var joins = new FakeJoins();

        var result = await CodeHandler(LiveInvite(), ViewOf(Visibility.Private, LaundryRole.Resident), joins)
            .HandleAsync(new JoinWithCodeCommand(Caller, "ABCDEFGHJK"), CancellationToken.None);

        Assert.Same(LaundryErrors.AlreadyMember, result.Error);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Empty(joins.Calls);
    }

    [Fact]
    public async Task Code_Joins_WithTheRoleOfTheInvite_AndTheClockCutToMicroseconds()
    {
        var invite = LiveInvite(LaundryRole.Technician);
        var joins = new FakeJoins();
        var view = ViewOf(Visibility.Private, null);

        var result = await CodeHandler(invite, view, joins).HandleAsync(new JoinWithCodeCommand(Caller, "ABCDEFGHJK"), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(new MyLaundryView(view.Id, "Campus", "Warsaw", Visibility.Private, LaundryRole.Technician), result.Value);
        var call = Assert.Single(joins.Calls);
        Assert.Equal((invite.Id, invite.LaundryId, LaundryRole.Technician, Caller), (call.Invite!.Value, call.Laundry, call.Role, call.Account));
        Assert.Equal(Now, call.Now);
    }

    [Fact]
    public async Task Code_AFailureOfTheJoinIsPassedOn()
    {
        var joins = new FakeJoins(Result.Failure(LaundryErrors.AlreadyMember));

        var result = await CodeHandler(LiveInvite(), ViewOf(Visibility.Public, null), joins)
            .HandleAsync(new JoinWithCodeCommand(Caller, "ABCDEFGHJK"), CancellationToken.None);

        Assert.Same(LaundryErrors.AlreadyMember, result.Error);
    }

    // ---- by id -----------------------------------------------------------------------------

    private static Task<Result<MyLaundryView>> PublicAsync(LaundryView? view, FakeJoins joins) =>
        new JoinPublicLaundryHandler(new FakeQueries(view), joins, new FixedClock())
            .HandleAsync(new JoinPublicLaundryCommand(Caller, Guid.NewGuid()), CancellationToken.None);

    [Fact]
    public async Task Public_AnUnknownLaundryAndAPrivateOneGiveTheSameNotFound()
    {
        var joins = new FakeJoins();

        var unknown = await PublicAsync(null, joins);
        var hidden = await PublicAsync(ViewOf(Visibility.Private, null), joins);

        Assert.Same(LaundryRequestErrors.NotFound, unknown.Error);
        Assert.Same(LaundryRequestErrors.NotFound, hidden.Error);
        Assert.Empty(joins.Calls);
    }

    [Theory]
    [InlineData(Visibility.Public, LaundryRole.Resident)]
    [InlineData(Visibility.Public, LaundryRole.Admin)]
    [InlineData(Visibility.Private, LaundryRole.Technician)]
    public async Task Public_AMemberIsRefusedWithAlreadyMember(Visibility visibility, LaundryRole role)
    {
        var joins = new FakeJoins();

        var result = await PublicAsync(ViewOf(visibility, role), joins);

        Assert.Same(LaundryErrors.AlreadyMember, result.Error);
        Assert.Empty(joins.Calls);
    }

    [Fact]
    public async Task Public_JoinsAsAResident()
    {
        var joins = new FakeJoins();
        var view = ViewOf(Visibility.Public, null);

        var result = await PublicAsync(view, joins);

        Assert.True(result.IsSuccess);
        Assert.Equal(new MyLaundryView(view.Id, "Campus", "Warsaw", Visibility.Public, LaundryRole.Resident), result.Value);
        var call = Assert.Single(joins.Calls);
        Assert.Null(call.Invite);
        Assert.Equal((LaundryRole.Resident, Caller, Now), (call.Role, call.Account, call.Now));
    }

    [Fact]
    public async Task Public_AFailureOfTheJoinIsPassedOn()
    {
        var result = await PublicAsync(ViewOf(Visibility.Public, null), new FakeJoins(Result.Failure(LaundryErrors.AlreadyMember)));

        Assert.Same(LaundryErrors.AlreadyMember, result.Error);
    }
}
