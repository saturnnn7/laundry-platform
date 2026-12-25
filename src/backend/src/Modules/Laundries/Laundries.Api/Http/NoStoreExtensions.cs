using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;

namespace Laundry.Laundries.Api.Http;

internal static class NoStoreExtensions
{
    // An answer that holds an invite code must not be kept by a browser or a proxy.
    public static TBuilder NoStore<TBuilder>(this TBuilder builder) where TBuilder : IEndpointConventionBuilder =>
        builder.AddEndpointFilter(async (context, next) =>
        {
            context.HttpContext.Response.Headers.CacheControl = "no-store";
            return await next(context);
        });
}
