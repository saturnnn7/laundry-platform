using Laundry.BuildingBlocks.Domain;
using Laundry.Laundries.Domain;

namespace Laundry.Laundries.Application;

public sealed record GetLaundryQuery(AccountId Caller, Guid LaundryId);

public sealed class GetLaundryHandler(ILaundryQueries queries)
{
    // A laundry that does not exist and a Private laundry of someone else give the same error.
    public async Task<Result<LaundryView>> HandleAsync(GetLaundryQuery query, CancellationToken cancellationToken)
    {
        var view = await queries.FindAsync(new LaundryId(query.LaundryId), query.Caller, cancellationToken);
        if (view is null || !LaundryAccess.CanSee(view.Visibility, view.Role))
        {
            return LaundryRequestErrors.NotFound;
        }

        return view;
    }
}
