using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;

namespace Laundry.BuildingBlocks.Api.RateLimiting;

public sealed class RateLimitingOptions
{
    public const string SectionName = "RateLimiting";

    public bool Enabled { get; set; } = true;
}

// Carried by an endpoint that must be limited.
public sealed record RateLimitPolicyMetadata(string Policy);

public static class RateLimitingExtensions
{
    public const string ProblemType = "too-many-requests";

    public static IServiceCollection AddRateLimiting(this IServiceCollection services, IConfiguration configuration)
    {
        services.Configure<RateLimitingOptions>(configuration.GetSection(RateLimitingOptions.SectionName));
        services.TryAddSingleton(TimeProvider.System);
        services.TryAddSingleton<IRateLimiter>(sp => new InMemoryRateLimiter(sp.GetRequiredService<TimeProvider>()));
        return services;
    }

    // Marks the route. The check itself runs in UseRateLimiting, before body binding and
    // before authorization.
    public static TBuilder RequireRateLimit<TBuilder>(this TBuilder builder, string policy)
        where TBuilder : IEndpointConventionBuilder =>
        builder.WithMetadata(new RateLimitPolicyMetadata(policy));

    // Must run after the forwarded headers middleware, so the client address is the real one,
    // and after routing, so the endpoint is known.
    public static IApplicationBuilder UseRateLimiting(this IApplicationBuilder app)
    {
        app.Use(async (context, next) =>
        {
            var policy = context.GetEndpoint()?.Metadata.GetMetadata<RateLimitPolicyMetadata>()?.Policy;
            var services = context.RequestServices;
            if (policy is null || !services.GetRequiredService<IOptions<RateLimitingOptions>>().Value.Enabled)
            {
                await next(context);
                return;
            }

            var key = RateLimitKey.For(context.Connection.RemoteIpAddress);
            var decision = services.GetRequiredService<IRateLimiter>().Check(policy, key);
            if (decision.Allowed)
            {
                await next(context);
                return;
            }

            services.GetRequiredService<ILoggerFactory>().CreateLogger("Laundry.RateLimiting")
                .LogInformation("Rate limit reached for policy {Policy} and key {Key}", policy, key);

            context.Response.Headers.RetryAfter = decision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
            await Results.Problem(
                type: ProblemType,
                detail: "Too many requests. Try again later.",
                statusCode: StatusCodes.Status429TooManyRequests).ExecuteAsync(context);
        });

        return app;
    }
}
