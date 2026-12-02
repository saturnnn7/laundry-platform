using System.Net;
using Microsoft.Extensions.Options;

namespace Laundry.Telemetry.Infrastructure.Mqtt;

// The messages name the setting and the rule. They never contain a path or a key.
internal sealed class MqttOptionsValidator : IValidateOptions<MqttOptions>
{
    public ValidateOptionsResult Validate(string? name, MqttOptions options)
    {
        if (!options.Enabled)
        {
            return ValidateOptionsResult.Success;
        }

        var failures = new List<string>();

        if (string.IsNullOrWhiteSpace(options.Host))
        {
            failures.Add("Telemetry:Mqtt:Host must be set.");
        }
        else if (IPAddress.TryParse(options.Host.Trim('[', ']'), out _))
        {
            failures.Add("Telemetry:Mqtt:Host must be a host name, not an IP address.");
        }

        if (options.Port is < 1 or > 65535)
        {
            failures.Add("Telemetry:Mqtt:Port must be between 1 and 65535.");
        }

        if (string.IsNullOrWhiteSpace(options.ClientId))
        {
            failures.Add("Telemetry:Mqtt:ClientId must be set.");
        }

        if (options.KeepAliveSeconds is < 1 or > 65535)
        {
            failures.Add("Telemetry:Mqtt:KeepAliveSeconds must be between 1 and 65535.");
        }

        CheckFile(failures, "CaCertificatePath", options.CaCertificatePath);
        CheckFile(failures, "ClientCertificatePath", options.ClientCertificatePath);
        CheckFile(failures, "ClientKeyPath", options.ClientKeyPath);

        return failures.Count == 0 ? ValidateOptionsResult.Success : ValidateOptionsResult.Fail(failures);
    }

    private static void CheckFile(List<string> failures, string setting, string? path)
    {
        if (string.IsNullOrWhiteSpace(path))
        {
            failures.Add($"Telemetry:Mqtt:{setting} must be set.");
        }
        else if (!File.Exists(path))
        {
            failures.Add($"The file named by Telemetry:Mqtt:{setting} does not exist.");
        }
    }
}
