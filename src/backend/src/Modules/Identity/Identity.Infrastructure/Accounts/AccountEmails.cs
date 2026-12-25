using Laundry.Identity.Contracts;
using Laundry.Identity.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Laundry.Identity.Infrastructure.Accounts;

internal sealed class AccountEmails(IdentityDbContext context) : IAccountEmails
{
    public async Task<IReadOnlyDictionary<Guid, string>> GetEmailsAsync(
        IReadOnlyCollection<Guid> accountIds, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(accountIds);
        if (accountIds.Count == 0)
        {
            return new Dictionary<Guid, string>();
        }

        var ids = accountIds.Distinct().ToArray();
        var rows = await context.Users
            .AsNoTracking()
            .Where(u => ids.Contains(u.Id) && u.Email != null)
            .Select(u => new { u.Id, u.Email })
            .ToListAsync(cancellationToken);

        return rows.ToDictionary(r => r.Id, r => r.Email!);
    }
}
