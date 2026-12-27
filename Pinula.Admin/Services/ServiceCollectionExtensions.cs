using System;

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

    public static IServiceCollection AddPinulaAdmin(this IServiceCollection services, IConfiguration configuration)
    {
        string apiBaseUrl = configuration["Api:BaseUrl"]
                            ?? throw new InvalidOperationException("Api:BaseUrl is missing in appsettings.json.");

        services.AddSingleton(configuration);
        services.AddLogging(logging => logging
            .AddConsole()
            .AddFilter("Microsoft.EntityFrameworkCore.Database.Command", LogLevel.Warning));

        services.AddSingleton<ILocalStorage, FileLocalStorage>();
        services.AddSingleton<SessionState>();
        services.AddSingleton<ReviewLanguage>();
        services.AddTransient<AuthHttpMessageHandler>();

        services.AddHttpClient(ApiClient, client => client.BaseAddress = new Uri(apiBaseUrl))
            .AddHttpMessageHandler<AuthHttpMessageHandler>();
        services.AddHttpClient<IUserApiClient, UserApiClient>(ApiClient);
        services.AddHttpClient<IRecipeApiClient, RecipeApiClient>(ApiClient);
        services.AddHttpClient<IIngredientApiClient, IngredientApiClient>(ApiClient);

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
