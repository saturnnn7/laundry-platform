using System.Reflection;
using System.Text.Json;
using LateApexEarlySpeed.Json.Schema;
using LateApexEarlySpeed.Json.Schema.Common;
using Laundry.Telemetry.Application.Messages;

namespace Laundry.Telemetry.Infrastructure;

// Checks payloads against the contract schemas (JSON Schema draft 2020-12). The schemas are embedded
// from docs/api/contracts and parsed once. The library gives no thread-safety guarantee, so each
// schema is used under its own lock.
internal sealed class MessageSchemaValidator : IMessageSchemaValidator
{
    private readonly Dictionary<DeviceChannel, Schema> _schemas;

    public MessageSchemaValidator()
        : this(ReadEmbedded)
    {
    }

    // The reader returns the schema text for a name such as "telemetry".
    public MessageSchemaValidator(Func<string, string> readSchema)
    {
        _schemas = new Dictionary<DeviceChannel, Schema>
        {
            [DeviceChannel.Telemetry] = new(new JsonValidator(readSchema("telemetry"))),
            [DeviceChannel.Status] = new(new JsonValidator(readSchema("status"))),
            [DeviceChannel.Event] = new(new JsonValidator(readSchema("event"))),
        };
    }

    public SchemaCheck Validate(DeviceChannel channel, JsonElement payload)
    {
        if (!_schemas.TryGetValue(channel, out var schema))
        {
            return SchemaCheck.Invalid($"No schema for the channel {channel}.");
        }

        ValidationResult result;
        lock (schema)
        {
            result = schema.Validator.Validate(payload);
        }

        if (result.IsValid)
        {
            return SchemaCheck.Valid;
        }

        // Keyword and location only. The error text may repeat payload values.
        var first = result.ValidationErrors?.FirstOrDefault();
        return SchemaCheck.Invalid(first is null
            ? "The payload does not match the schema."
            : $"The payload does not match the schema: keyword {first.Keyword} at {first.InstanceLocation}.");
    }

    private static string ReadEmbedded(string name)
    {
        var assembly = typeof(MessageSchemaValidator).Assembly;
        using var stream = assembly.GetManifestResourceStream($"schemas/{name}.schema.json")
            ?? throw new InvalidOperationException($"The embedded schema {name} is missing.");
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private sealed record Schema(JsonValidator Validator);
}
