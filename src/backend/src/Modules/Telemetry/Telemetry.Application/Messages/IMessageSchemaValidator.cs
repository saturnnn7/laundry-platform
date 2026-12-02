using System.Text.Json;

namespace Laundry.Telemetry.Application.Messages;

public interface IMessageSchemaValidator
{
    // Checks a payload against the schema of the channel (Telemetry, Event or Status).
    // The detail names the failing keyword and location only, never a value.
    SchemaCheck Validate(DeviceChannel channel, JsonElement payload);
}

public readonly record struct SchemaCheck(bool IsValid, string? Detail)
{
    public static SchemaCheck Valid { get; } = new(true, null);

    public static SchemaCheck Invalid(string detail) => new(false, detail);
}
