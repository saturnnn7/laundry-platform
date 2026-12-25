using Laundry.Laundries.Contracts;

namespace Laundry.Resources.Application;

// Who may read what a laundry owns: a laundry that does not exist, nobody; Public, any signed-in
// account; Private, a member with any role. The same rule as LocationAccess in Telemetry, asked
// through ILaundryLookup.
public sealed class LaundryReadAccess(ILaundryLookup laundries)
{
    public async Task<bool> CanReadAsync(Guid laundryId, Guid accountId, CancellationToken cancellationToken)
    {
        switch (await laundries.GetExistenceAsync(laundryId, cancellationToken))
        {
            case LaundryExistence.Public:
                return true;
            case LaundryExistence.Private:
                return await laundries.GetRoleAsync(laundryId, accountId, cancellationToken) is not null;
            default:
                return false;
        }
    }
}
