using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Application;

namespace Laundry.Tests.Identity.Application;

public class LoginHandlerTests
{
    private readonly FakeAccountService _accounts = new();
    private readonly FakeTokenService _tokens = new();

    private Task<Result<LoginTokens>> RunAsync(string? email, string? password) =>
        new LoginHandler(_accounts, _tokens, new FakeRefreshTokenService()).HandleAsync(new LoginCommand(email, password), CancellationToken.None);

    [Theory]
    [InlineData("not-an-email", "a-long-enough-password")]
    [InlineData(null, "a-long-enough-password")]
    [InlineData("", "a-long-enough-password")]
    [InlineData("user@example.com", null)]
    [InlineData("user@example.com", "")]
    public async Task BadInput_ReturnsInvalidCredentialsWithoutCallingTheService(string? email, string? password)
    {
        var result = await RunAsync(email, password);

        Assert.True(result.IsFailure);
        Assert.Same(IdentityErrors.InvalidCredentials, result.Error);
        Assert.Equal("invalid-credentials", result.Error.Code);
        Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
        Assert.Empty(_accounts.VerifyCalls);
        Assert.Empty(_tokens.IssuedFor);
    }

    [Fact]
    public async Task WrongPassword_ReturnsTheSameErrorAndIssuesNoToken()
    {
        _accounts.VerifyResult = Result.Failure<AccountInfo>(IdentityErrors.InvalidCredentials);

        var result = await RunAsync("user@example.com", "wrong-password-1");

        Assert.True(result.IsFailure);
        Assert.Equal("invalid-credentials", result.Error.Code);
        Assert.Single(_accounts.VerifyCalls);
        Assert.Empty(_tokens.IssuedFor);
    }

    [Fact]
    public async Task ShortCorrectPassword_StillWorks()
    {
        _accounts.VerifyResult = Samples.Account();

        var result = await RunAsync("user@example.com", "abc");

        Assert.True(result.IsSuccess);
        Assert.Equal("abc", Assert.Single(_accounts.VerifyCalls).Password);
    }

    [Fact]
    public async Task Success_ReturnsTheTokenAndIssuesItForTheAccount()
    {
        var account = Samples.Account();
        _accounts.VerifyResult = account;

        var result = await RunAsync(" User@Example.com ", "a-long-enough-password");

        Assert.True(result.IsSuccess);
        Assert.Equal(_tokens.Token, result.Value.Access);
        Assert.Equal(account, Assert.Single(_tokens.IssuedFor));
        Assert.Equal("user@example.com", Assert.Single(_accounts.VerifyCalls).Email.Value);
    }

    [Fact]
    public void ToString_DoesNotPrintThePassword()
    {
        var text = new LoginCommand("user@example.com", "secret-password-123").ToString();

        Assert.DoesNotContain("secret-password-123", text);
        Assert.Contains("user@example.com", text);
        Assert.Contains("Password = ***", text);
    }

    [Fact]
    public void AccessToken_ToString_DoesNotPrintTheValue()
    {
        var text = new AccessToken("secret-token-value", new DateTimeOffset(2030, 1, 1, 0, 0, 0, TimeSpan.Zero)).ToString();

        Assert.DoesNotContain("secret-token-value", text);
        Assert.Contains("Value = ***", text);
        Assert.Contains("2030-01-01", text);
    }
}
