using Laundry.Laundries.Contracts;
using Laundry.Laundries.Domain;
using Laundry.Laundries.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace Laundry.Laundries.Infrastructure.Laundries;

// The answer to other modules. Two small reads with no tracking.
internal sealed class LaundryLookup(LaundriesDbContext context) : ILaundryLookup
{
    public async Task<LaundryMemberRole?> GetRoleAsync(Guid laundryId, Guid accountId, CancellationToken cancellationToken)
    {
        var laundry = new LaundryId(laundryId);
        var account = new AccountId(accountId);
        var role = await context.Memberships
            .AsNoTracking()
            .Where(m => m.LaundryId == laundry && m.AccountId == account)
            .Select(m => (LaundryRole?)m.Role)
            .FirstOrDefaultAsync(cancellationToken);

        return role switch
        {
            LaundryRole.Resident => LaundryMemberRole.Resident,
            LaundryRole.Technician => LaundryMemberRole.Technician,
            LaundryRole.Admin => LaundryMemberRole.Admin,
            _ => null,
        };
    }

    public async Task<LaundryExistence> GetExistenceAsync(Guid laundryId, CancellationToken cancellationToken)
    {
        var id = new LaundryId(laundryId);
        var visibility = await context.Laundries
            .AsNoTracking()
            .Where(l => l.Id == id)
            .Select(l => (Visibility?)l.Visibility)
            .FirstOrDefaultAsync(cancellationToken);

        return visibility switch
        {
            Visibility.Public => LaundryExistence.Public,
            Visibility.Private => LaundryExistence.Private,
            _ => LaundryExistence.Missing,
        };
    }
}
