using Microsoft.Extensions.Options;

namespace Laundry.Resources.Infrastructure.Seed;

internal sealed class ResourcesSeedOptionsValidator : IValidateOptions<ResourcesSeedOptions>
{
    public ValidateOptionsResult Validate(string? name, ResourcesSeedOptions options)
    {
        var failures = new List<string>();

        if (options.LocationId == Guid.Empty)
        {
            failures.Add("Seed:Resources:LocationId must not be empty.");
        }

        if (!options.TryGetKind(out _))
        {
            failures.Add("Seed:Resources:Kind must be washer or dryer.");
        }

        if (options.Count is < 1 or > ResourcesSeedOptions.MaxCount)
        {
            failures.Add($"Seed:Resources:Count must be between 1 and {ResourcesSeedOptions.MaxCount}.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
