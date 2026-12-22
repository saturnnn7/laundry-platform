using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Laundry.Identity.Api.Auth;

internal static class NoStoreExtensions
{
    // Answers that hold tokens must not be kept by a browser or a proxy.
    public static TBuilder NoStore<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
}
