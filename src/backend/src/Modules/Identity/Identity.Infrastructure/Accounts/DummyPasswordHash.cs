using Laundry.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;

namespace Laundry.Identity.Infrastructure.Accounts;

// A hash of a random password, created once with the same hasher as the real accounts.
// Login checks the given password against it when the email is unknown, so an unknown
// email costs the same time as a wrong password.
internal sealed class DummyPasswordHash(IPasswordHasher<ApplicationUser> hasher)
{
    private readonly ApplicationUser _user = new();
    private readonly Lazy<string> _hash = new(
        () => hasher.HashPassword(new ApplicationUser(), Guid.NewGuid().ToString("N")),
        LazyThreadSafetyMode.ExecutionAndPublication);

    public void Verify(string password) => hasher.VerifyHashedPassword(_user, _hash.Value, password);
}
