using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

namespace Laundry.Host.Proxy;

// Trust for X-Forwarded-For and X-Forwarded-Proto. Only a request that arrives from a trusted
// network may set them, and only the last value (the one the proxy added) is read.
public static class ForwardedHeadersExtensions
{
    public const string TrustedNetworksSection = "ForwardedHeaders:TrustedNetworks";

    // The switch ASPNETCORE_FORWARDEDHEADERS_ENABLED makes the host add its own middleware at the
    // very start of the pipeline, with every proxy trusted. That registration is removed here:
    // UseTrustedForwardedHeaders is the only place the headers are read, and it runs once.
    public static IServiceCollection AddTrustedForwardedHeaders(this IServiceCollection services)
    {
        for (var i = services.Count - 1; i >= 0; i--)
        {
            if (services[i].ServiceType == typeof(IStartupFilter)
                && services[i].ImplementationType?.Name == "ForwardedHeadersStartupFilter")
            {
                services.RemoveAt(i);
            }
        }

        services.AddOptions<ForwardedHeadersOptions>()
            .Configure<IConfiguration>((options, configuration) =>
            {
                options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
                options.ForwardLimit = 1;
                options.KnownProxies.Clear();
                options.KnownIPNetworks.Clear();

                var configured = configuration.GetSection(TrustedNetworksSection).Get<string[]>() ?? [];
                var networks = configured.Length == 0
                    ? ["127.0.0.0/8", "::1/128"]
                    : configured;
                foreach (var text in networks)
                {
                    if (!System.Net.IPNetwork.TryParse(text.Trim(), out var network))
                    {
                        throw new InvalidOperationException(
                            $"{TrustedNetworksSection} contains '{text}', which is not a CIDR network such as 172.16.0.0/12.");
                    }

                    options.KnownIPNetworks.Add(network);
                }
            });

        return services;
    }

    public static IApplicationBuilder UseTrustedForwardedHeaders(this IApplicationBuilder app) =>
        app.UseForwardedHeaders();
}
