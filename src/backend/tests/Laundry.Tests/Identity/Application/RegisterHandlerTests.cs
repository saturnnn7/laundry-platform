using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Application;

namespace Laundry.Tests.Identity.Application;

public class RegisterHandlerTests
{
    private readonly FakeAccountService _accounts = new();

    private Task<Result<AccountInfo>> RunAsync(string? email, string? password) =>
        new RegisterHandler(_accounts).HandleAsync(new RegisterCommand(email, password), CancellationToken.None);

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("not-an-email")]
    public async Task InvalidEmail_FailsAndServiceIsNotCalled(string? email)
    {
        var result = await RunAsync(email, "a-long-enough-password");

        Assert.True(result.IsFailure);
        Assert.Equal("email-invalid", result.Error.Code);
        Assert.Empty(_accounts.RegisterCalls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("short")]
    [InlineData("123456789")]
    public async Task ShortPassword_FailsAndServiceIsNotCalled(string? password)
    {
        var result = await RunAsync("user@example.com", password);

        Assert.True(result.IsFailure);
        Assert.Equal("password-too-short", result.Error.Code);
        Assert.Empty(_accounts.RegisterCalls);
    }

    [Fact]
    public async Task InvalidEmailAndShortPassword_ReturnsOnlyTheEmailError()
    {
        var result = await RunAsync("bad", "short");

        Assert.Equal("email-invalid", result.Error.Code);
    }

    [Fact]
    public async Task DuplicateEmail_PassesTheConflictThrough()
    {
        _accounts.RegisterResult = Result.Failure<AccountInfo>(IdentityErrors.EmailTaken);

        var result = await RunAsync("user@example.com", "a-long-enough-password");

        Assert.True(result.IsFailure);
        Assert.Equal("email-taken", result.Error.Code);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Single(_accounts.RegisterCalls);
    }

    [Fact]
    public async Task Success_SendsNormalizedEmailAndReturnsTheAccount()
    {
        var account = Samples.Account();
        _accounts.RegisterResult = account;

        var result = await RunAsync("  User@Example.COM ", "a-long-enough-password");

        Assert.True(result.IsSuccess);
        Assert.Equal(account, result.Value);
        var call = Assert.Single(_accounts.RegisterCalls);
        Assert.Equal("user@example.com", call.Email.Value);
        Assert.Equal("a-long-enough-password", call.Password);
    }

    [Fact]
    public void ToString_DoesNotPrintThePassword()
    {
        var text = new RegisterCommand("user@example.com", "secret-password-123").ToString();

        Assert.DoesNotContain("secret-password-123", text);
        Assert.Contains("user@example.com", text);
        Assert.Contains("Password = ***", text);
    }
}
