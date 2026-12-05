using System.Reflection;

using Mapster;

using Pinula.API.Extensions;
using Pinula.API.Services;

using Scalar.AspNetCore;

var builder = WebApplication.CreateBuilder(args);

TypeAdapterConfig.GlobalSettings.Scan(Assembly.GetExecutingAssembly());
TypeAdapterConfig.GlobalSettings.Default.PreserveReference(true);

builder.Services
    .AddPinulaOptions()
    .AddPinulaDatabase(builder.Configuration)
    .AddPinulaForwardedHeaders()
    .AddPinulaAuthentication()
    .AddPinulaRateLimiting()
    .AddPinulaCors()
    .AddPinulaServices();

builder.Services.AddOpenApi();
builder.Services.AddExceptionHandler<GlobalExceptionHandler>();
builder.Services.AddProblemDetails();
builder.Services.AddHealthChecks();
builder.Services.AddLocalization();

var app = builder.Build();

// Middleware order matters: forwarded headers must run first.
app.UseForwardedHeaders();
app.UseExceptionHandler();

if (!app.Environment.IsProduction())
{
    app.MapOpenApi();
    app.MapScalarApiReference();
}

app.UseRequestLocalization(options => options
    .SetDefaultCulture("en")
    .AddSupportedCultures("cs", "en")
    .AddSupportedUICultures("cs", "en"));

app.UseHttpsRedirection();
app.UseStaticFiles();
app.UseRouting();
app.UseCors();
app.UseRateLimiter();
app.UseAuthentication();
app.UseAuthorization();

app.MapPinulaEndpoints();

app.Run();
