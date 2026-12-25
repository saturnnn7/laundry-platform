using Laundry.Laundries.Domain;
using Microsoft.EntityFrameworkCore.Storage.ValueConversion;

namespace Laundry.Laundries.Infrastructure.Persistence;

internal sealed class LaundryIdConverter()
    : ValueConverter<LaundryId, Guid>(id => id.Value, value => new LaundryId(value));

internal sealed class AccountIdConverter()
    : ValueConverter<AccountId, Guid>(id => id.Value, value => new AccountId(value));

internal sealed class InviteIdConverter()
    : ValueConverter<InviteId, Guid>(id => id.Value, value => new InviteId(value));
