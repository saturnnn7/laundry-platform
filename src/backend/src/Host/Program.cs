using Laundry.BuildingBlocks.Api;
using Laundry.BuildingBlocks.Api.RateLimiting;
using Laundry.Host;
using Laundry.Host.Database;
using Laundry.Host.Health;
using Laundry.Host.OpenApi;
using Laundry.Host.Proxy;
using Laundry.Host.Routing;
using Laundry.Laundries.Api;
using Laundry.Resources.Api;
using Microsoft.AspNetCore.Authorization;

var builder = WebApplication.CreateBuilder(args);

builder.Services.AddApiProblemDetails();
builder.Services.AddTrustedForwardedHeaders();
builder.Services.AddRateLimiting(builder.Configuration);
builder.Services.AddEndpoints(typeof(Program).Assembly);
builder.Services.AddDatabase(builder.Configuration);
builder.Services.AddModules(builder.Configuration);
if (builder.Environment.IsDevelopment())
{
    builder.Services.AddResourcesDevelopmentSeed(builder.Configuration);
    builder.Services.AddLaundriesDevelopmentSeed(builder.Configuration);
}

builder.Services.AddHealth();
builder.Services.AddApiDocs();
builder.Services.AddAuthorization(options =>
    options.FallbackPolicy = new AuthorizationPolicyBuilder().RequireAuthenticatedUser().Build());

var app = builder.Build();

app.UseTrustedForwardedHeaders();
app.UseApiProblemDetails();
app.UseRateLimiting();
app.UseApiDocs();
app.UseAuthentication();
app.UseNotFoundForUnmatchedRoutes();
app.UseAuthorization();
app.MapHealth();
app.MapApiDocs();
app.MapGroup("/api/v1").MapEndpoints();

app.Run();

public partial class Program;
