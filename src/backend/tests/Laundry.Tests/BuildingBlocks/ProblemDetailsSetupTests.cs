using Laundry.BuildingBlocks.Api;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.Options;

namespace Laundry.Tests.BuildingBlocks;

public class ProblemDetailsSetupTests
{
    [Fact]
    public void AddApiProblemDetails_TurnsOffThrowOnBadRequest_EvenIfItWasOn()
    {
        var services = new ServiceCollection();
        services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
        services.AddApiProblemDetails();

        using var provider = services.BuildServiceProvider();

        Assert.False(provider.GetRequiredService<IOptions<RouteHandlerOptions>>().Value.ThrowOnBadRequest);
    }
}
