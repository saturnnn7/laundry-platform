namespace Laundry.Telemetry.Infrastructure.Mqtt;

// Section "Telemetry:Mqtt". Paths only: key content never goes into a setting.
internal sealed class MqttOptions
{
    public const string SectionName = "Telemetry:Mqtt";

    public bool Enabled { get; set; } = true;

    // A name, not an IP address: the broker certificate has no IP entry.
    public string Host { get; set; } = "localhost";

    public int Port { get; set; } = 8883;

    public string ClientId { get; set; } = "laundry-backend";

    public string? CaCertificatePath { get; set; }

    public string? ClientCertificatePath { get; set; }

    public string? ClientKeyPath { get; set; }

    public int KeepAliveSeconds { get; set; } = 30;
}
