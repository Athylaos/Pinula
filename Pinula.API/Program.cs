using System.Net.Http.Headers;

using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.EntityFrameworkCore;
using Microsoft.IdentityModel.Tokens;
using Npgsql;
using Pinula.API.Context;
using Pinula.API.Endpoints;
using Pinula.API.Interface;
using Pinula.API.Services;
using Mapster;
using System.Reflection;
using Pinula.Shared.Interface;
using Pinula.Shared.Services;
using Scalar.AspNetCore;
using System.Text;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Cors.Infrastructure;
using Microsoft.AspNetCore.HttpOverrides;
using Microsoft.Extensions.Options;

using Pinula.API.Extensions;
using Pinula.API.Options;
using Pinula.Shared.Constants;


var builder = WebApplication.CreateBuilder(args);

var connectionString = builder.Configuration.GetConnectionString("DefaultConnection");

var dataSourceBuilder = new NpgsqlDataSourceBuilder(connectionString);
dataSourceBuilder.EnableDynamicJson();
var dataSource = dataSourceBuilder.Build();


builder.Services.AddDbContext<PinulaDbContext>(options =>
    options.UseNpgsql(dataSource).UseSnakeCaseNamingConvention());

TypeAdapterConfig.GlobalSettings.Scan(Assembly.GetExecutingAssembly());
TypeAdapterConfig.GlobalSettings.Default.PreserveReference(true);

builder.Services.AddOpenApi();

builder.Services.AddAuthentication(JwtBearerDefaults.AuthenticationScheme)
    .AddJwtBearer();

builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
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
    });

builder.Services.AddAuthorization(options =>
{
    options.AddPolicy(AuthorizationPolicies.AdminOnly, policy => policy.RequireRole(Roles.Admin));
});

builder.Services.AddRateLimiter(options =>
{
    options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;

    options.AddPolicy(RateLimitPolicies.AuthStrict, httpContext =>
    {
        var clientIp = httpContext.Request.Headers["CF-Connecting-IP"].FirstOrDefault()
                       ?? httpContext.Connection.RemoteIpAddress?.ToString()
                       ?? "unknown";

        return RateLimitPartition.GetFixedWindowLimiter(clientIp, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 3,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 0
        });
    });

    options.AddPolicy(RateLimitPolicies.General, httpContext =>
    {
        var clientIp = httpContext.Request.Headers["CF-Connecting-IP"].FirstOrDefault()
                       ?? httpContext.Connection.RemoteIpAddress?.ToString()
                       ?? "unknown";

        return RateLimitPartition.GetFixedWindowLimiter(clientIp, _ => new FixedWindowRateLimiterOptions
        {
            PermitLimit = 100,
            Window = TimeSpan.FromMinutes(1),
            QueueLimit = 2
        });
    });
});
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();

builder.Services.AddHealthChecks();
builder.Services.AddLocalization();
builder.Services.AddSingleton<ITranslationService, TranslationService>();
builder.Services.AddHttpClient<IEmailService, EmailService>((sp, client) =>
{
    var resend = sp.GetRequiredService<IOptions<ResendOptions>>().Value;
    client.BaseAddress = new Uri("https://api.resend.com/");
    client.DefaultRequestHeaders.Authorization = new AuthenticationHeaderValue("Bearer", resend.ApiKey);
});
builder.Services.AddScoped<IImageProcessingService, ImageProcessingService>();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<ITokenService, TokenService>();
builder.Services.AddSingleton<IPublicUrlProvider, PublicUrlProvider>();

builder.Services.AddScoped<ICategoryBackendService, CategoryBackendService>();
builder.Services.AddScoped<IIngredientBackendService, IngredientBackendService>();
builder.Services.AddScoped<IInventoryBackendService, InventoryBackendService>();
builder.Services.AddScoped<IMealPlanBackendService, MealPlanBackendService>();
builder.Services.AddScoped<IRecipeBackendService, RecipeBackendService>();
builder.Services.AddScoped<IUnitBackendService, UnitBackendService>();
builder.Services.AddScoped<IUserBackendService, UserBackendService>();

builder.Services
    .AddValidatedOptions<PublicUrlOptions>(PublicUrlOptions.SectionName)
    .AddValidatedOptions<CorsOriginsOptions>(CorsOriginsOptions.SectionName)
    .AddValidatedOptions<JwtOptions>(JwtOptions.SectionName)
    .AddValidatedOptions<ResendOptions>(ResendOptions.SectionName)
    .AddValidatedOptions<DeepLOptions>(DeepLOptions.SectionName);

builder.Services.AddCors();

builder.Services.AddOptions<CorsOptions>()
    .Configure<IOptions<CorsOriginsOptions>>((cors, origins) =>
        cors.AddDefaultPolicy(policy => policy
            .WithOrigins(origins.Value.AllowedOrigins)
            .AllowAnyHeader()
            .AllowAnyMethod()
            .AllowCredentials()));

var app = builder.Build();

app.UseForwardedHeaders();
app.UseExceptionHandler();

if (!app.Environment.IsProduction())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

var supportedCultures = new[] { "cs", "en" };
var localizationOptions = new RequestLocalizationOptions()
    .SetDefaultCulture("en")
    .AddSupportedCultures(supportedCultures)
    .AddSupportedUICultures(supportedCultures);

app.UseRequestLocalization(localizationOptions);

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseCors();
app.UseRateLimiter();

app.UseAuthentication();
app.UseAuthorization();


app.MapUserEndpoints();
app.MapCategoryEndpoints();
app.MapRecipeEndpoints();
app.MapUnitEndpoints();
app.MapIngredientEndpoints();
app.MapMealPlanEndpoints();
app.MapInventoryEndpoints();
app.MapScriptEndpoints();

app.MapHealthChecks("/healthz");

app.Run();


