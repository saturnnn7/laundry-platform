using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Domain;

namespace Laundry.Identity.Application;

public sealed record GetMeQuery(AccountId AccountId);

public sealed class GetMeHandler(IAccountService accounts)
{
    public Task<Result<AccountInfo>> HandleAsync(GetMeQuery query, CancellationToken cancellationToken) =>
        accounts.GetByIdAsync(query.AccountId, cancellationToken);
}
