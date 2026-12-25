using Laundry.Laundries.Contracts;

namespace Laundry.Telemetry.Application.Machines;

// The one rule for who may read the machines of a location. The location id is the id of a laundry.
// A laundry that does not exist: nobody. Public: any signed-in account. Private: a member with
// any role. Both machine handlers ask it first, so a caller who may not see a laundry gets the
// same answer as for a laundry that is not there.
public sealed class LocationAccess(ILaundryLookup laundries)
{
    public async Task<bool> CanReadAsync(Guid locationId, Guid accountId, CancellationToken cancellationToken)
    {
        var existence = await laundries.GetExistenceAsync(locationId, cancellationToken);
        switch (existence)
        {
            case LaundryExistence.Public:
                return true;
            case LaundryExistence.Private:
                return await laundries.GetRoleAsync(locationId, accountId, cancellationToken) is not null;
            default:
                return false;
        }
    }
}
