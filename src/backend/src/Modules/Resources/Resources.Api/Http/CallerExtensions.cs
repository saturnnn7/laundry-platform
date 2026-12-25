using System.Security.Claims;

namespace Laundry.Resources.Api.Http;

internal static class CallerExtensions
{
    // The caller is always the account of the token, never a value from the request.
    public static bool TryGetAccountId(this ClaimsPrincipal user, out Guid accountId)
    {
        accountId = Guid.Empty;
        return Guid.TryParse(user.FindFirst("sub")?.Value, out accountId) && accountId != Guid.Empty;
    }
}
