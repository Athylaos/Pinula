using System;
using System.Net.Http;

using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

using Pinula.Admin.Data;
using Pinula.Admin.ViewModels;
using Pinula.Shared.Interface;
using Pinula.Shared.Services;

namespace Pinula.Admin.Services;

public static class ServiceCollectionExtensions
{
    private const string ApiClient = "PinulaApi";
    private const string EnglishApiClient = "PinulaApiEnglish";

    public static IServiceCollection AddPinulaAdmin(this IServiceCollection services, IConfiguration configuration)
    {
        string apiBaseUrl = configuration["Api:BaseUrl"]
                            ?? throw new InvalidOperationException("Api:BaseUrl is missing in appsettings.json.");

        services.AddSingleton(configuration);
        services.AddLogging(logging => logging
            .AddConsole()
            .AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning)
            .AddFilter("System.Net.Http.HttpClient.ComfyUiClient", LogLevel.Warning));

        services.AddSingleton<ILocalStorage, FileLocalStorage>();
        services.AddSingleton<SessionState>();
        services.AddSingleton<ReviewLanguage>();
        services.AddTransient<AuthHttpMessageHandler>();

        services.AddHttpClient(ApiClient, client => client.BaseAddress = new Uri(apiBaseUrl))
            .AddHttpMessageHandler<AuthHttpMessageHandler>();
        services.AddHttpClient<IUserApiClient, UserApiClient>(ApiClient);
        services.AddHttpClient<IRecipeApiClient, RecipeApiClient>(ApiClient);
        services.AddHttpClient<IIngredientApiClient, IngredientApiClient>(ApiClient);

        services.AddHttpClient(EnglishApiClient, client =>
            {
                client.BaseAddress = new Uri(apiBaseUrl);
                client.DefaultRequestHeaders.AcceptLanguage.ParseAdd("en");
            })
            .AddHttpMessageHandler<AuthHttpMessageHandler>();
        services.AddSingleton(provider => new ImagePrompts(
            new RecipeApiClient(
                provider.GetRequiredService<IHttpClientFactory>().CreateClient(EnglishApiClient),
                provider.GetRequiredService<ILogger<RecipeApiClient>>()),
            provider.GetRequiredService<ComfyUiClient>(),
            configuration));

        services.AddHttpClient<ComfyUiClient>(client =>
        {
            client.BaseAddress = new Uri(configuration["ComfyUi:BaseUrl"]
                                         ?? throw new InvalidOperationException("ComfyUi:BaseUrl is missing in appsettings.json."));
            client.Timeout = TimeSpan.FromSeconds(30);
        });
        services.AddSingleton<RecipeImages>();
        services.AddSingleton<ImageGenerator>();

        services.AddDbContextFactory<AdminDbContext>(options =>
            options.UseSqlite($"Data Source={AppFolder.GetFile("admin.db")}"));
        services.AddSingleton<RecipeQueue>();

        services.AddSingleton<MainViewModel>();
        services.AddSingleton<LoginViewModel>();
        services.AddSingleton<RecipesViewModel>();
        services.AddSingleton<IngredientsViewModel>();
        services.AddSingleton<ProductsViewModel>();

        return services;
    }
}
