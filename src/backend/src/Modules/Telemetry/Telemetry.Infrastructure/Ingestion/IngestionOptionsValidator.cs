using Microsoft.Extensions.Options;

namespace Laundry.Telemetry.Infrastructure.Ingestion;

internal sealed class IngestionOptionsValidator : IValidateOptions<IngestionOptions>
{
    public ValidateOptionsResult Validate(string? name, IngestionOptions options) =>
        options.QueueCapacity is >= 1 and <= IngestionOptions.MaxQueueCapacity
            ? ValidateOptionsResult.Success
            : ValidateOptionsResult.Fail($"Telemetry:Ingestion:QueueCapacity must be between 1 and {IngestionOptions.MaxQueueCapacity}.");
}
