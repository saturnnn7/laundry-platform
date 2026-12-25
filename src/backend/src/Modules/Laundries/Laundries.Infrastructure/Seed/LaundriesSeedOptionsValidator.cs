using Microsoft.Extensions.Options;

namespace Laundry.Laundries.Infrastructure.Seed;

internal sealed class LaundriesSeedOptionsValidator : IValidateOptions<LaundriesSeedOptions>
{
    public ValidateOptionsResult Validate(string? name, LaundriesSeedOptions options) =>
        options.LaundryId == Guid.Empty
            ? ValidateOptionsResult.Fail("Seed:Laundries:LaundryId must not be empty.")
            : ValidateOptionsResult.Success;
}
