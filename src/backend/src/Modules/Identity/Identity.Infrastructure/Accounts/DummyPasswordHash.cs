using Laundry.Identity.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.Extensions.Options;

namespace Laundry.Identity.Infrastructure.Accounts;

// A hash of a random password, created once. Login checks the given password against it when
// the email is unknown, so an unknown email costs the same time as a wrong password.
// The framework registers its hasher as scoped, so this singleton builds an identical one
// from the same options.
internal sealed class DummyPasswordHash
{
    private readonly PasswordHasher<ApplicationUser> _hasher;
    private readonly ApplicationUser _user = new();
    private readonly Lazy<string> _hash;

    public DummyPasswordHash(IOptions<PasswordHasherOptions> options)
    {
        _hasher = new PasswordHasher<ApplicationUser>(options);
        _hash = new Lazy<string>(
            () => _hasher.HashPassword(_user, Guid.NewGuid().ToString("N")),
            LazyThreadSafetyMode.ExecutionAndPublication);
    }

    public void Verify(string password) => _hasher.VerifyHashedPassword(_user, _hash.Value, password);
}
