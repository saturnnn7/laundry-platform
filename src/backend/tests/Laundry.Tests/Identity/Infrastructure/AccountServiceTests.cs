using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Application;
using Laundry.Identity.Domain;
using Microsoft.EntityFrameworkCore;

namespace Laundry.Tests.Identity.Infrastructure;

[Collection(PostgresCollection.Name)]
public class AccountServiceTests(PostgresFixture postgres)
{
    private const string Password = "correct-horse-battery";

    private static Email EmailOf(string value) => Email.Create(value).Value;

    private static Task<Result<AccountInfo>> RegisterAsync(IdentityTestHost host, string email, string password = Password) =>
        host.InScopeAsync((accounts, _) => accounts.RegisterAsync(EmailOf(email), password, CancellationToken.None));

    private static Task<Result<AccountInfo>> VerifyAsync(IdentityTestHost host, string email, string password) =>
        host.InScopeAsync((accounts, _) => accounts.VerifyCredentialsAsync(EmailOf(email), password, CancellationToken.None));

    [Fact]
    public async Task Register_CreatesAnUnconfirmedAccountWithAHashedPassword()
    {
        await using var host = await IdentityTestHost.CreateAsync(postgres);

        var result = await RegisterAsync(host, "User@Example.com");

        Assert.True(result.IsSuccess);
        Assert.Equal("user@example.com", result.Value.Email.Value);
        Assert.False(result.Value.EmailConfirmed);
        Assert.NotEqual(Guid.Empty, result.Value.Id.Value);

        var stored = await host.InScopeAsync(async (_, db) => await db.Users.SingleAsync());
        Assert.Equal(result.Value.Id.Value, stored.Id);
        Assert.Equal("user@example.com", stored.Email);
        Assert.False(stored.EmailConfirmed);
        Assert.False(string.IsNullOrEmpty(stored.PasswordHash));
        Assert.NotEqual(Password, stored.PasswordHash);
        Assert.DoesNotContain(Password, stored.PasswordHash);
    }

    [Theory]
    [InlineData("a+tag@example.com")]
    [InlineData("o'brien@example.com")]
    [InlineData("a!b#c@example.com")]
    public async Task Register_AcceptsEveryAddressTheDomainAccepts(string email)
    {
        await using var host = await IdentityTestHost.CreateAsync(postgres);

        var result = await RegisterAsync(host, email);

        Assert.True(result.IsSuccess, result.IsFailure ? result.Error.Code : null);
    }

    [Theory]
    [InlineData("user@example.com", "user@example.com")]
    [InlineData("user@example.com", "USER@Example.COM")]
    public async Task Register_SameEmailTwice_ReturnsConflict(string first, string second)
    {
        await using var host = await IdentityTestHost.CreateAsync(postgres);
        await RegisterAsync(host, first);

        var result = await RegisterAsync(host, second);

        Assert.True(result.IsFailure);
        Assert.Same(IdentityErrors.EmailTaken, result.Error);
        Assert.Equal(ErrorType.Conflict, result.Error.Type);
        Assert.Equal(1, await host.InScopeAsync(async (_, db) => await db.Users.CountAsync()));
    }

    [Fact]
    public async Task Register_ConcurrentSameEmail_ExactlyOneSucceeds()
    {
        await using var host = await IdentityTestHost.CreateAsync(postgres);

        for (var round = 0; round < 15; round++)
        {
            var email = $"race{round}@example.com";
            var results = await Task.WhenAll(
                Enumerable.Range(0, 2).Select(_ => Task.Run(() => RegisterAsync(host, email))));

            Assert.Equal(1, results.Count(r => r.IsSuccess));
            var failed = Assert.Single(results, r => r.IsFailure);
            Assert.Same(IdentityErrors.EmailTaken, failed.Error);
        }
    }

    [Fact]
    public async Task Verify_RightPassword_ReturnsTheAccount()
    {
        await using var host = await IdentityTestHost.CreateAsync(postgres);
        var registered = await RegisterAsync(host, "user@example.com");

        var result = await VerifyAsync(host, "user@example.com", Password);

        Assert.True(result.IsSuccess);
        Assert.Equal(registered.Value, result.Value);
    }

    [Fact]
    public async Task Verify_WrongPasswordUnknownEmailAndOtherAccountsPassword_ReturnTheSameError()
    {
        await using var host = await IdentityTestHost.CreateAsync(postgres);
        await RegisterAsync(host, "alice@example.com", "alice-password-1");
        await RegisterAsync(host, "bob@example.com", "bob-password-22");

        var wrong = await VerifyAsync(host, "alice@example.com", "not-the-password");
        var unknown = await VerifyAsync(host, "nobody@example.com", "alice-password-1");
        var other = await VerifyAsync(host, "alice@example.com", "bob-password-22");

        foreach (var result in new[] { wrong, unknown, other })
        {
            Assert.True(result.IsFailure);
            Assert.Same(IdentityErrors.InvalidCredentials, result.Error);
            Assert.Equal(ErrorType.Unauthorized, result.Error.Type);
        }

        Assert.Equal(wrong.Error, unknown.Error);
        Assert.Equal(wrong.Error, other.Error);
    }

    [Fact]
    public async Task Verify_IsCaseInsensitiveForTheEmail()
    {
        await using var host = await IdentityTestHost.CreateAsync(postgres);
        await RegisterAsync(host, "user@example.com");

        var result = await VerifyAsync(host, "USER@example.com", Password);

        Assert.True(result.IsSuccess);
    }

    [Fact]
    public async Task GetById_ReturnsTheAccount_AndUnknownIdIsNotFound()
    {
        await using var host = await IdentityTestHost.CreateAsync(postgres);
        var registered = await RegisterAsync(host, "user@example.com");

        var found = await host.InScopeAsync((accounts, _) => accounts.GetByIdAsync(registered.Value.Id, CancellationToken.None));
        var missing = await host.InScopeAsync((accounts, _) => accounts.GetByIdAsync(AccountId.New(), CancellationToken.None));

        Assert.True(found.IsSuccess);
        Assert.Equal(registered.Value, found.Value);
        Assert.True(missing.IsFailure);
        Assert.Same(IdentityErrors.AccountNotFound, missing.Error);
        Assert.Equal(ErrorType.NotFound, missing.Error.Type);
    }
}
