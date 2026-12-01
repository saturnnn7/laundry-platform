using System.Globalization;
using Laundry.Identity.Domain;

namespace Laundry.Identity.Application;

public sealed record AccountInfo(AccountId Id, Email Email, bool EmailConfirmed);

public sealed record AccessToken(string Value, DateTimeOffset ExpiresAt)
{
    public override string ToString() =>
        $"AccessToken {{ ExpiresAt = {ExpiresAt.ToString("O", CultureInfo.InvariantCulture)}, Value = *** }}";
}
