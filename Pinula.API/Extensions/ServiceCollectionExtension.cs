using System.Net.Http.Headers;
using System.Text;
using System.Threading.RateLimiting;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Options;
using Microsoft.IdentityModel.Tokens;

using Npgsql;

using Pinula.API.Context;
using Pinula.API.Interface;
using Pinula.API.Options;
using Pinula.API.Services;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;

namespace Pinula.API.Extensions;

public static class ServiceCollectionExtensions
{
    public static IServiceCollection AddPinulaOptions(this IServiceCollection services) => services
        .AddValidatedOptions<PublicUrlOptions>(PublicUrlOptions.SectionName)
        .AddValidatedOptions<CorsOriginsOptions>(CorsOriginsOptions.SectionName)
        .AddValidatedOptions<JwtOptions>(JwtOptions.SectionName)
        .AddValidatedOptions<ResendOptions>(ResendOptions.SectionName)
        .AddValidatedOptions<DeepLOptions>(DeepLOptions.SectionName);

    public static IServiceCollection AddPinulaDatabase(this IServiceCollection services, IConfiguration configuration)
    {
        var dataSourceBuilder = new NpgsqlDataSourceBuilder(configuration.GetConnectionString("DefaultConnection"));
        dataSourceBuilder.EnableDynamicJson();
        var dataSource = dataSourceBuilder.Build();

        services.AddDbContext<PinulaDbContext>(options =>
            options.UseNpgsql(dataSource).UseSnakeCaseNamingConvention());
        return services;
    }

    public static IServiceCollection AddPinulaAuthentication(this IServiceCollection services)
    {
        services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme).AddJwtBearer();

        services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IOptions<JwtOptions>>((bearer, jwt) =>
            {
                bearer.TokenValidationParameters = new TokenValidationParameters
                {
                    ValidateIssuerSigningKey = true,
                    IssuerSigningKey = new SymmetricSecurityKey(Encoding.UTF8.GetBytes(jwt.Value.Key)),
                    ValidateIssuer = true,
                    ValidIssuer = jwt.Value.Issuer,
                    ValidateAudience = true,
                    ValidAudience = jwt.Value.Audience,
                    ClockSkew = TimeSpan.FromSeconds(30)
                };
                bearer.Events ??= new JwtBearerEvents();
                bearer.Events.OnTokenValidated = SecurityStampValidator.OnTokenValidated;
            });

        services.AddAuthorizationBuilder()
            .AddPolicy(AuthorizationPolicies.AdminOnly, policy => policy.RequireRole(Roles.Admin));

        return services;
    }

    public static IServiceCollection AddPinulaRateLimiting(this IServiceCollection services)
    {
        services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.OnRejected = WriteRateLimitRejectionAsync;

            options.AddPolicy(RateLimitPolicies.AuthStrict, ctx =>
                FixedWindowPerClient(ctx, 10, TimeSpan.FromMinutes(1)));
            options.AddPolicy(RateLimitPolicies.VerificationSend, ctx =>
                FixedWindowPerClient(ctx, 5, TimeSpan.FromMinutes(10)));
            options.AddPolicy(RateLimitPolicies.EmailLookup, ctx =>
                FixedWindowPerClient(ctx, 10, TimeSpan.FromMinutes(1)));
            options.AddPolicy(RateLimitPolicies.BarcodeLookup, ctx =>
                FixedWindowPerClient(ctx, 20, TimeSpan.FromMinutes(1)));
            options.AddPolicy(RateLimitPolicies.General, ctx =>
                FixedWindowPerClient(ctx, 100, TimeSpan.FromMinutes(1), queueLimit: 2));
        });
        return services;
    }

    private static async ValueTask WriteRateLimitRejectionAsync(OnRejectedContext context, CancellationToken cancellationToken)
    {
        if (context.Lease.TryGetMetadata(MetadataName.RetryAfter, out var retryAfter))
            context.HttpContext.Response.Headers.RetryAfter = ((int)Math.Ceiling(retryAfter.TotalSeconds)).ToString();

        await context.HttpContext.Response.WriteAsJsonAsync(
            new GeneralResponse { Successful = false, StatusCode = StatusCodes.Status429TooManyRequests, ErrorCode = ApiErrors.RateLimited },
            cancellationToken);
    }

    private static RateLimitPartition<string> FixedWindowPerClient(HttpContext ctx, int permitLimit, TimeSpan window, int queueLimit = 0) =>
        RateLimitPartition.GetFixedWindowLimiter(
            ctx.Connection.RemoteIpAddress?.ToString() ?? "unknown",
            _ => new FixedWindowRateLimiterOptions
            {
                PermitLimit = permitLimit,
                Window = window,
                QueueLimit = queueLimit
            });

    public static IServiceCollection AddPinulaCors(this IServiceCollection services)
    {
        services.AddCors();
        services.AddOptions<CorsOptions>()
            .Configure<IOptions<CorsOriginsOptions>>((cors, origins) =>
                cors.AddDefaultPolicy(policy => policy
                    .WithOrigins(origins.Value.AllowedOrigins)
                    .AllowAnyHeader()
                    .AllowAnyMethod()
                    .AllowCredentials()));
        return services;
    }

    public static IServiceCollection AddPinulaForwardedHeaders(this IServiceCollection services) =>
        services.Configure<ForwardedHeadersOptions>(options =>
        {
            options.ForwardedHeaders = ForwardedHeaders.XForwardedFor | ForwardedHeaders.XForwardedProto;
            options.ForwardedForHeaderName = "CF-Connecting-IP";
            options.KnownIPNetworks.Clear();
            options.KnownProxies.Clear();
        });

    public static IServiceCollection AddPinulaServices(this IServiceCollection services)
    {
        services.AddSingleton(TimeProvider.System);
        services.AddSingleton<ITokenService, TokenService>();
        services.AddSingleton<IPublicUrlProvider, PublicUrlProvider>();
        services.AddSingleton<ITranslationService, TranslationService>();
        services.AddScoped<IImageProcessingService, ImageProcessingService>();

        services.AddHttpClient<IEmailService, EmailService>((sp, client) =>
        {
            var resend = sp.GetRequiredService<IOptions<ResendOptions>>().Value;
            client.BaseAddress = new Uri("https://api.resend.com/");
            client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", resend.ApiKey);
        });

        services.AddHttpClient<IOpenFoodFactsClient, OpenFoodFactsClient>(client =>
        {
            client.BaseAddress = new Uri("https://world.openfoodfacts.org/");
            client.Timeout = TimeSpan.FromSeconds(8);
            client.DefaultRequestHeaders.UserAgent.ParseAdd("Pinula/1.0 (support@pinula.app)");
        });

        services.AddScoped<IGroupLock, PostgresGroupLock>();
        services.AddScoped<IStockAllocationService, StockAllocationService>();
        services.AddScoped<ICategoryBackendService, CategoryBackendService>();
        services.AddScoped<IIngredientBackendService, IngredientBackendService>();
        services.AddScoped<IBarcodeLookupService, BarcodeLookupService>();
        services.AddScoped<IInventoryBackendService, InventoryBackendService>();
        services.AddScoped<IAllocationBackendService, AllocationBackendService>();
        services.AddScoped<IMealPlanBackendService, MealPlanBackendService>();
        services.AddScoped<IRecipeBackendService, RecipeBackendService>();
        services.AddScoped<IRecipeImportService, RecipeImportService>();
        services.AddScoped<IUnitBackendService, UnitBackendService>();
        services.AddScoped<IUserBackendService, UserBackendService>();
        return services;
    }
}
