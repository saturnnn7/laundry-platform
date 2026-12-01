using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Application;
using Laundry.Identity.Domain;

namespace Laundry.Tests.Identity.Application;

public class GetMeHandlerTests
{
    private readonly FakeAccountService _accounts = new();

    [Fact]
    public async Task Found_ReturnsTheAccount()
    {
        var account = Samples.Account();
        _accounts.GetByIdResult = account;

        var result = await new GetMeHandler(_accounts).HandleAsync(new GetMeQuery(account.Id), CancellationToken.None);

        Assert.True(result.IsSuccess);
        Assert.Equal(account, result.Value);
        Assert.Equal(account.Id, Assert.Single(_accounts.GetByIdCalls));
    }

    [Fact]
    public async Task Missing_ReturnsNotFound()
    {
        var result = await new GetMeHandler(_accounts).HandleAsync(new GetMeQuery(AccountId.New()), CancellationToken.None);

        Assert.True(result.IsFailure);
        Assert.Equal("account-not-found", result.Error.Code);
        Assert.Equal(ErrorType.NotFound, result.Error.Type);
    }
}
