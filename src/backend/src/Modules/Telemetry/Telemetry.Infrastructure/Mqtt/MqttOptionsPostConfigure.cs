using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Options;

namespace Laundry.Telemetry.Infrastructure.Mqtt;

// A relative path starts at the content root of the Host.
internal sealed class MqttOptionsPostConfigure(IHostEnvironment? environment = null) : IPostConfigureOptions<MqttOptions>
{
    public void PostConfigure(string? name, MqttOptions options)
    {
        var root = environment?.ContentRootPath ?? Directory.GetCurrentDirectory();
        options.CaCertificatePath = Resolve(root, options.CaCertificatePath);
        options.ClientCertificatePath = Resolve(root, options.ClientCertificatePath);
        options.ClientKeyPath = Resolve(root, options.ClientKeyPath);
    }

    private static string? Resolve(string root, string? path) =>
        string.IsNullOrWhiteSpace(path) ? path : Path.GetFullPath(path, root);
}
