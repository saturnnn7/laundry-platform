using Laundry.BuildingBlocks.Api;
using Laundry.BuildingBlocks.Domain;
using Laundry.Identity.Infrastructure.Tokens;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Options;

namespace Laundry.Identity.Api.Authentication;

public static class IdentityAuthentication
{
    private static readonly Error Unauthorized =
        Error.Unauthorized("unauthorized", "Authentication is required.");

    public static IServiceCollection AddIdentityAuthentication(this IServiceCollection services)
    {
        services
            .AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
            .AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwt) =>
            {
                bearer.MapInboundClaims = false;
                bearer.TokenValidationParameters = jwt.Value.CreateValidationParameters();
                bearer.Events = new JwtBearerEvents { OnChallenge = WriteProblemAsync };
            });

        return services;
    }

    // One generic answer for a missing and for an invalid token, so it does not say why.
    private static async Task WriteProblemAsync(JwtBearerChallengeContext context)
    {
        context.HandleResponse();
        context.Response.Headers.WWWAuthenticate = JwtBearerDefaults.AuthenticationScheme;
        await Unauthorized.ToProblem().ExecuteAsync(context.HttpContext);
    }
}
