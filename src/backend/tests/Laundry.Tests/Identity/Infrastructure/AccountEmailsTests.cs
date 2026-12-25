using Laundry.Identity.Application;
using Laundry.Identity.Contracts;
using Laundry.Identity.Domain;
using Microsoft.Extensions.DependencyInjection;

namespace Laundry.Tests.Identity.Infrastructure;

[Collection(PostgresCollection.Name)]
public class AccountEmailsTests(PostgresFixture postgres)
{
    private static async Task<Guid> RegisterAsync(IdentityTestHost host, string email)
    {
        var result = await host.InScopeAsync((accounts, _) =>
            accounts.RegisterAsync(Email.Create(email).Value, "correct-horse-battery", CancellationToken.None));
        return result.Value.Id.Value;
    }

    private static async Task<IReadOnlyDictionary<Guid, string>> AskAsync(IdentityTestHost host, params Guid[] ids)
    {
        using var scope = host.CreateScope();
        return await scope.ServiceProvider.GetRequiredService<IAccountEmails>().GetEmailsAsync(ids, CancellationToken.None);
    }

    [Fact]
    public async Task GetEmails_GivesTheEmailOfEachKnownAccount()
    {
        await using var host = await IdentityTestHost.CreateAsync(postgres);
        var anna = await RegisterAsync(host, "Anna@Example.com");
        var ben = await RegisterAsync(host, "ben@example.com");
        await RegisterAsync(host, "cora@example.com");

        var emails = await AskAsync(host, anna, ben);

        Assert.Equal(2, emails.Count);
        Assert.Equal("anna@example.com", emails[anna]);
        Assert.Equal("ben@example.com", emails[ben]);
    }

    [Fact]
    public async Task GetEmails_LeavesOutAnUnknownId()
    {
        await using var host = await IdentityTestHost.CreateAsync(postgres);
        var anna = await RegisterAsync(host, "anna@example.com");
        var unknown = Guid.NewGuid();

        var emails = await AskAsync(host, anna, unknown);

        Assert.Equal([anna], emails.Keys);
        Assert.False(emails.ContainsKey(unknown));
    }

    [Fact]
    public async Task GetEmails_AnEmptySetGivesAnEmptyResult_AndARepeatedIdIsHarmless()
    {
        await using var host = await IdentityTestHost.CreateAsync(postgres);
        var anna = await RegisterAsync(host, "anna@example.com");

        Assert.Empty(await AskAsync(host));
        Assert.Single(await AskAsync(host, anna, anna, anna));
    }
}
