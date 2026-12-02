namespace Laundry.Host.Routing;

public static class UnmatchedRouteExtensions
{
    // The fallback policy also applies to requests that match no endpoint. An unknown
    // route must answer 404 for everybody, not 401, so it is answered before authorization.
    public static IApplicationBuilder UseNotFoundForUnmatchedRoutes(this IApplicationBuilder app)
    {
        app.Use(async (context, next) =>
        {
            if (context.GetEndpoint() is null)
            {
                context.Response.StatusCode = StatusCodes.Status404NotFound;
                return;
            }

            await next(context);
        });

        return app;
    }
}
