using Laundry.Identity.Application;
using Laundry.Identity.Contracts;
using Laundry.Identity.Domain;
using Laundry.Identity.Infrastructure.Accounts;
using Laundry.Identity.Infrastructure.Mail;
using Laundry.Identity.Infrastructure.Persistence;
using Laundry.Identity.Infrastructure.Tokens;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Options;
using Npgsql;

namespace Laundry.Identity.Infrastructure;

public static class IdentityInfrastructure
{
    public static IServiceCollection AddIdentityInfrastructure(this IServiceCollection services, IConfiguration configuration)
    {
        services.AddDbContext<IdentityDbContext>((provider, options) =>
            options.UseNpgsql(provider.GetRequiredService<NpgsqlDataSource>(), IdentityDbContext.ConfigureNpgsql));

        // One stateless hasher for the real check and for the dummy check of an unknown email.
        // Registered first, so the framework's scoped registration is skipped.
        services.AddSingleton<IPasswordHasher<ApplicationUser>, PasswordHasher<ApplicationUser>>();

        services
            .AddIdentityCore<ApplicationUser>(options =>
            {
                options.Password.RequiredLength = PasswordPolicy.MinLength;
                options.Password.RequireDigit = false;
                options.Password.RequireLowercase = false;
                options.Password.RequireUppercase = false;
                options.Password.RequireNonAlphanumeric = false;
                options.Password.RequiredUniqueChars = 1;
                options.User.RequireUniqueEmail = true;

                options.Lockout.AllowedForNewUsers = true;
                options.Lockout.MaxFailedAccessAttempts = LockoutRules.MaxFailedAttempts;
                options.Lockout.DefaultLockoutTimeSpan = LockoutRules.Duration;

                // Any address accepted by Email is allowed as a user name.
                options.User.AllowedUserNameCharacters = string.Empty;
            })
            .AddEntityFrameworkStores<IdentityDbContext>()
            .AddDefaultTokenProviders();

        services.AddDataProtection();
        services.Configure<DataProtectionTokenProviderOptions>(options => options.TokenLifespan = ConfirmationRules.TokenLifetime);
        services.Configure<EmailOptions>(configuration.GetSection(EmailOptions.SectionName));
        services.AddSingleton<IEmailSender, SmtpEmailSender>();

        services.AddSingleton<DummyPasswordHash>();
        services.AddScoped<IAccountService, AccountService>();
        services.AddScoped<IAccountEmails, AccountEmails>();
        services.AddSingleton<IValidateOptions<JwtOptions>, JwtOptionsValidator>();
        services.AddOptions<JwtOptions>()
            .Bind(configuration.GetSection(JwtOptions.SectionName))
            .ValidateOnStart();
        services.TryAddSingleton(TimeProvider.System);
        services.AddSingleton<ITokenService, JwtTokenService>();
        services.AddScoped<IRefreshTokenService, RefreshTokenService>();

        services.AddHostedService<IdentityMigrationService>();
        services.AddScoped<RefreshTokenCleaner>();
        services.AddHostedService<RefreshTokenCleanupService>();
        return services;
    }
}
