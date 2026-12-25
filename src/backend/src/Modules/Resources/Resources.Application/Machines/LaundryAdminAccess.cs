using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Contracts;

namespace Laundry.Resources.Application;

// The one rule for who may change the machines of a laundry. It asks the Laundries module only
// through ILaundryLookup. The order is fixed: a laundry that is missing, or Private with the
// caller not a member, answers notFound (so a hidden laundry looks like a missing one); a caller
// who is not an Admin of it is refused; only an Admin passes.
public sealed class LaundryAdminAccess(ILaundryLookup laundries)
{
    public async Task<Result> RequireAdminAsync(Guid laundryId, Guid accountId, Error notFound, CancellationToken cancellationToken)
    {
        var existence = await laundries.GetExistenceAsync(laundryId, cancellationToken);
        if (existence == LaundryExistence.Missing)
        {
            return Result.Failure(notFound);
        }

        var role = await laundries.GetRoleAsync(laundryId, accountId, cancellationToken);
        if (existence == LaundryExistence.Private && role is null)
        {
            return Result.Failure(notFound);
        }

        return role == LaundryMemberRole.Admin ? Result.Success() : Result.Failure(MachineErrors.AdminRequired);
    }
}
