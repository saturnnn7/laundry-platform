using Microsoft.Extensions.Options;

namespace Laundry.Telemetry.Infrastructure.Retention;

internal sealed class ReadingRetentionOptionsValidator : IValidateOptions<ReadingRetentionOptions>
{
    public ValidateOptionsResult Validate(string? name, ReadingRetentionOptions options)
    {
        var failures = new List<string>();

        if (options.ReadingsAge <= TimeSpan.Zero)
        {
            failures.Add("Telemetry:Retention:ReadingsAge must be positive.");
        }

        if (options.Interval <= TimeSpan.Zero)
        {
            failures.Add("Telemetry:Retention:Interval must be positive.");
        }

        if (options.BatchSize <= 0)
        {
            failures.Add("Telemetry:Retention:BatchSize must be positive.");
        }

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }
}
