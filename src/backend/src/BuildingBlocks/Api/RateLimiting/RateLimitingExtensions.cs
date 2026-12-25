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

    // For a limit that needs the account, so it cannot run in the middleware: the route calls it
    // after the sign-in. Counts one call for the account under the policy. It answers null when the
    // call may go on, and the 429 answer when it may not. It does nothing while limiting is off.
    public static IResult? LimitByAccount(this HttpContext context, string policy, Guid account)
    {
        var services = context.RequestServices;
        if (!services.GetRequiredService<IOptions<RateLimitingOptions>>().Value.Enabled)
        {
            return null;
        }

        var key = "account:" + account;
        var decision = services.GetRequiredService<IRateLimiter>().Check(policy, key);
        if (decision.Allowed)
        {
            return null;
        }

        services.GetRequiredService<ILoggerFactory>().CreateLogger("Laundry.RateLimiting")
            .LogInformation("Rate limit reached for policy {Policy} and key {Key}", policy, key);
        return Refuse(context, decision);
    }

    // The one 429 answer, with Retry-After.
    private static IResult Refuse(HttpContext context, RateLimitDecision decision)
    {
        context.Response.Headers.RetryAfter = decision.RetryAfterSeconds.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Results.Problem(
            type: ProblemType,
            detail: "Too many requests. Try again later.",
            statusCode: StatusCodes.Status429TooManyRequests);
    }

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

            await Refuse(context, decision).ExecuteAsync(context);
        });

        return app;
    }
}
