using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Contracts;
using Laundry.Laundries.Application;
using Laundry.Laundries.Domain;
using Laundry.Tests.Laundries.Domain;
using LaundryAggregate = Laundry.Laundries.Domain.Laundry;

namespace Laundry.Tests.Laundries.Application;

// The member handlers with hand-written fakes: the order of the checks and what is saved.
public class MemberHandlerTests
{
    private static readonly AccountId Admin = LaundryData.Account(1);
    private static readonly AccountId Resident = LaundryData.Account(3);
    private static readonly AccountId Stranger = LaundryData.Account(50);

    private sealed class FakeRepository(LaundryAggregate? laundry) : ILaundryRepository
    {
        public void Add(LaundryAggregate value) => throw new NotSupportedException();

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

    private sealed class FakeEmails(Dictionary<Guid, string>? known = null) : IAccountEmails
    {
        public int Calls { get; private set; }

        public IReadOnlyCollection<Guid> Asked { get; private set; } = [];

        public Task<IReadOnlyDictionary<Guid, string>> GetEmailsAsync(IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken)
        {
            Calls++;
            Asked = accountIds;
            return Task.FromResult<IReadOnlyDictionary<Guid, string>>(
                (known ?? []).Where(p => accountIds.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value));
        }
    }

    private sealed class FakeQueries(LaundryView? view, IReadOnlyList<MemberRow>? members = null) : ILaundryQueries
    {
        public int? RequestedLimit { get; private set; }

        public Guid? RequestedAfter { get; private set; }

        public int MemberCalls { get; private set; }

        public Task<LaundryView?> FindAsync(LaundryId id, AccountId caller, CancellationToken cancellationToken) =>
            Task.FromResult(view);

        public Task<IReadOnlyList<MyLaundryView>> ListMineAsync(AccountId caller, Guid? afterLaundryId, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<PublicLaundryView>> ListPublicAsync(string? name, string? city, Guid? afterLaundryId, int limit, CancellationToken cancellationToken) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<MemberRow>> ListMembersAsync(LaundryId laundryId, Guid? afterAccountId, int limit, CancellationToken cancellationToken)
        {
            MemberCalls++;
            RequestedLimit = limit;
            RequestedAfter = afterAccountId;
            return Task.FromResult(members ?? []);
        }

        public Task<IReadOnlyList<InviteRow>> ListInvitesAsync(LaundryId laundryId, Guid? afterInviteId, int limit, CancellationToken cancellationToken) =>
            Task.FromResult<IReadOnlyList<InviteRow>>([]);
    }

    private static LaundryView ViewOf(Visibility visibility, LaundryRole? role) => new(
        Guid.NewGuid(), "Name", "City", "Europe/Warsaw", "PLN", new TimeOnly(8, 0), new TimeOnly(22, 0), visibility, LaundryData.Now, role);

    private static LaundryAggregate LaundryWith(Visibility visibility, params (AccountId Account, LaundryRole Role)[] members)
    {
        var laundry = LaundryData.TryCreate(visibility: visibility).Value;
        foreach (var (account, role) in members)
        {
            Assert.True(laundry.AddMember(account, role, LaundryData.Now).IsSuccess);
        }

        return laundry;
    }

    private static MemberRow Row(int number, LaundryRole role = LaundryRole.Resident) =>
        new(LaundryData.Account(number).Value, role, LaundryData.Now);

    // ---- list ------------------------------------------------------------------------------

    [Fact]
    public async Task List_ChecksNotFoundThenAdminRequiredThenTheInput()
    {
        var queries = new FakeQueries(null);
        var emails = new FakeEmails();

        var missing = await new ListMembersHandler(queries, emails).HandleAsync(new ListMembersQuery(Stranger, Guid.NewGuid(), "bad", 0), CancellationToken.None);
        var hidden = await new ListMembersHandler(new FakeQueries(ViewOf(Visibility.Private, null)), emails).HandleAsync(new ListMembersQuery(Stranger, Guid.NewGuid(), "bad", 0), CancellationToken.None);
        var resident = await new ListMembersHandler(new FakeQueries(ViewOf(Visibility.Public, LaundryRole.Resident)), emails).HandleAsync(new ListMembersQuery(Resident, Guid.NewGuid(), "bad", 0), CancellationToken.None);
        var badLimit = await new ListMembersHandler(new FakeQueries(ViewOf(Visibility.Private, LaundryRole.Admin)), emails).HandleAsync(new ListMembersQuery(Admin, Guid.NewGuid(), "bad", 0), CancellationToken.None);
        var badCursor = await new ListMembersHandler(new FakeQueries(ViewOf(Visibility.Private, LaundryRole.Admin)), emails).HandleAsync(new ListMembersQuery(Admin, Guid.NewGuid(), "bad", null), CancellationToken.None);

        Assert.Same(LaundryRequestErrors.NotFound, missing.Error);
        Assert.Same(LaundryRequestErrors.NotFound, hidden.Error);
        Assert.Same(LaundryRequestErrors.AdminRequired, resident.Error);
        Assert.Equal("invalid-limit", badLimit.Error.Code);
        Assert.Equal("invalid-cursor", badCursor.Error.Code);
        Assert.Equal(0, emails.Calls);
    }

    [Fact]
    public async Task List_AsksForOneRowMore_AddsTheEmailsOfThePageOnly_AndGivesACursorWhenThereIsMore()
    {
        var rows = new[] { Row(1, LaundryRole.Admin), Row(2), Row(3), Row(4) };
        var queries = new FakeQueries(ViewOf(Visibility.Public, LaundryRole.Admin), rows);
        var emails = new FakeEmails(new Dictionary<Guid, string> { [rows[0].AccountId] = "a@example.com", [rows[2].AccountId] = "c@example.com", [rows[3].AccountId] = "d@example.com" });

        var page = (await new ListMembersHandler(queries, emails).HandleAsync(new ListMembersQuery(Admin, Guid.NewGuid(), null, 3), CancellationToken.None)).Value;

        Assert.Equal(4, queries.RequestedLimit);
        Assert.Equal(3, page.Items.Count);
        Assert.Equal(GuidCursor.Encode(rows[2].AccountId), page.NextCursor);
        Assert.Equal(1, emails.Calls);
        Assert.Equal(rows.Take(3).Select(r => r.AccountId), emails.Asked);
        Assert.Equal(["a@example.com", null, "c@example.com"], page.Items.Select(i => i.Email));
        Assert.Equal([LaundryRole.Admin, LaundryRole.Resident, LaundryRole.Resident], page.Items.Select(i => i.Role));
    }

    [Fact]
    public async Task List_AFullLastPage_HasNoCursor_AndTheDecodedCursorIsPassedOn()
    {
        var rows = new[] { Row(2), Row(3) };
        var after = LaundryData.Account(1).Value;
        var queries = new FakeQueries(ViewOf(Visibility.Public, LaundryRole.Admin), rows);

        var page = (await new ListMembersHandler(queries, new FakeEmails()).HandleAsync(
            new ListMembersQuery(Admin, Guid.NewGuid(), GuidCursor.Encode(after), 2), CancellationToken.None)).Value;

        Assert.Equal(after, queries.RequestedAfter);
        Assert.Equal(2, page.Items.Count);
        Assert.Null(page.NextCursor);
    }

    // ---- change a role ---------------------------------------------------------------------

    private static Task<Result<MemberView>> ChangeAsync(
        LaundryAggregate? laundry, AccountId caller, Guid target, string? role, FakeUnitOfWork uow, FakeEmails? emails = null) =>
        new ChangeMemberRoleHandler(new FakeRepository(laundry), uow, emails ?? new FakeEmails())
            .HandleAsync(new ChangeMemberRoleCommand(caller, laundry?.Id.Value ?? Guid.NewGuid(), target, role), CancellationToken.None);

    [Fact]
    public async Task ChangeRole_ChecksNotFound_AdminRequired_Input_MemberNotFound_LastAdmin_InThatOrder()
    {
        var uow = new FakeUnitOfWork();
        var hiddenLaundry = LaundryWith(Visibility.Private);
        var publicLaundry = LaundryWith(Visibility.Public, (Resident, LaundryRole.Resident));
        var oneAdmin = LaundryWith(Visibility.Public);

        var unknown = await ChangeAsync(null, Admin, Stranger.Value, "nonsense", uow);
        var hidden = await ChangeAsync(hiddenLaundry, Stranger, Admin.Value, "nonsense", uow);
        var notAdmin = await ChangeAsync(publicLaundry, Resident, Admin.Value, "nonsense", uow);
        var badRole = await ChangeAsync(oneAdmin, Admin, Stranger.Value, "nonsense", uow);
        var noMember = await ChangeAsync(oneAdmin, Admin, Stranger.Value, "resident", uow);
        var lastAdmin = await ChangeAsync(oneAdmin, Admin, Admin.Value, "resident", uow);

        Assert.Same(LaundryRequestErrors.NotFound, unknown.Error);
        Assert.Same(LaundryRequestErrors.NotFound, hidden.Error);
        Assert.Same(LaundryRequestErrors.AdminRequired, notAdmin.Error);
        Assert.Equal("role-invalid", badRole.Error.Code);
        Assert.Equal("member-not-found", noMember.Error.Code);
        Assert.Equal("last-admin", lastAdmin.Error.Code);
        Assert.Equal(0, uow.Commits);
    }

    [Fact]
    public async Task ChangeRole_Saves_AndAnswersWithTheMemberAndTheEmail()
    {
        var laundry = LaundryWith(Visibility.Public, (Resident, LaundryRole.Resident));
        var uow = new FakeUnitOfWork();
        var emails = new FakeEmails(new Dictionary<Guid, string> { [Resident.Value] = "rita@example.com" });

        var result = await ChangeAsync(laundry, Admin, Resident.Value, "TECHNICIAN", uow, emails);

        Assert.True(result.IsSuccess);
        Assert.Equal(new MemberView(Resident.Value, "rita@example.com", LaundryRole.Technician, LaundryData.Now), result.Value);
        Assert.Equal(1, uow.Commits);
        Assert.Equal(LaundryRole.Technician, laundry.RoleOf(Resident));
    }

    [Fact]
    public async Task ChangeRole_AFailedCommit_PassesItsErrorOn()
    {
        var laundry = LaundryWith(Visibility.Public, (Resident, LaundryRole.Resident));
        var uow = new FakeUnitOfWork(Result.Failure(LaundryRequestErrors.ConcurrentUpdate));

        var result = await ChangeAsync(laundry, Admin, Resident.Value, "admin", uow);

        Assert.Same(LaundryRequestErrors.ConcurrentUpdate, result.Error);
    }

    // ---- remove and leave ------------------------------------------------------------------

    [Fact]
    public async Task Remove_ChecksNotFound_AdminRequired_MemberNotFound_LastAdmin_InThatOrder()
    {
        var uow = new FakeUnitOfWork();
        var hiddenLaundry = LaundryWith(Visibility.Private);
        var publicLaundry = LaundryWith(Visibility.Public, (Resident, LaundryRole.Resident));

        Task<Result> Remove(LaundryAggregate? laundry, AccountId caller, AccountId target) =>
            new RemoveMemberHandler(new FakeRepository(laundry), uow)
                .HandleAsync(new RemoveMemberCommand(caller, laundry?.Id.Value ?? Guid.NewGuid(), target.Value), CancellationToken.None);

        Assert.Same(LaundryRequestErrors.NotFound, (await Remove(null, Admin, Resident)).Error);
        Assert.Same(LaundryRequestErrors.NotFound, (await Remove(hiddenLaundry, Stranger, Admin)).Error);
        Assert.Same(LaundryRequestErrors.AdminRequired, (await Remove(publicLaundry, Resident, Admin)).Error);
        Assert.Same(LaundryRequestErrors.AdminRequired, (await Remove(publicLaundry, Stranger, Admin)).Error);
        Assert.Equal("member-not-found", (await Remove(publicLaundry, Admin, Stranger)).Error.Code);
        Assert.Equal("last-admin", (await Remove(publicLaundry, Admin, Admin)).Error.Code);
        Assert.Equal(0, uow.Commits);

        Assert.True((await Remove(publicLaundry, Admin, Resident)).IsSuccess);
        Assert.Equal(1, uow.Commits);
        Assert.Null(publicLaundry.RoleOf(Resident));
    }

    [Fact]
    public async Task Leave_ChecksNotFound_MemberNotFound_LastAdmin_InThatOrder()
    {
        var uow = new FakeUnitOfWork();
        var privateLaundry = LaundryWith(Visibility.Private, (Resident, LaundryRole.Resident));
        var publicLaundry = LaundryWith(Visibility.Public);

        Task<Result> Leave(LaundryAggregate? laundry, AccountId caller) =>
            new LeaveLaundryHandler(new FakeRepository(laundry), uow)
                .HandleAsync(new LeaveLaundryCommand(caller, laundry?.Id.Value ?? Guid.NewGuid()), CancellationToken.None);

        Assert.Same(LaundryRequestErrors.NotFound, (await Leave(null, Admin)).Error);
        Assert.Same(LaundryRequestErrors.NotFound, (await Leave(privateLaundry, Stranger)).Error);
        Assert.Equal("member-not-found", (await Leave(publicLaundry, Stranger)).Error.Code);
        Assert.Equal("last-admin", (await Leave(publicLaundry, Admin)).Error.Code);
        Assert.Equal(0, uow.Commits);

        Assert.True((await Leave(privateLaundry, Resident)).IsSuccess);
        Assert.Equal(1, uow.Commits);
        Assert.Null(privateLaundry.RoleOf(Resident));
    }

    [Fact]
    public async Task Leave_AFailedCommit_PassesItsErrorOn()
    {
        var laundry = LaundryWith(Visibility.Public, (Resident, LaundryRole.Resident));
        var uow = new FakeUnitOfWork(Result.Failure(LaundryRequestErrors.ConcurrentUpdate));

        var result = await new LeaveLaundryHandler(new FakeRepository(laundry), uow)
            .HandleAsync(new LeaveLaundryCommand(Resident, laundry.Id.Value), CancellationToken.None);

        Assert.Same(LaundryRequestErrors.ConcurrentUpdate, result.Error);
    }
}
