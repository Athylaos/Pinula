using Microsoft.AspNetCore.Components.Authorization;
using Microsoft.AspNetCore.Components.Web;
using Microsoft.AspNetCore.Components.WebAssembly.Hosting;

using Pinula.Shared.Interface;
using Pinula.Shared.Services;
using Pinula.WASM;
using Pinula.WASM.Services;

using System.Globalization;

var builder = WebAssemblyHostBuilder.CreateDefault(args);
builder.RootComponents.Add<App>("#app");
builder.RootComponents.Add<HeadOutlet>("head::after");

builder.Services.AddSingleton<ILocalStorage, BlazorLocalStorage>();
builder.Services.AddTransient<AuthHttpMessageHandler>();
builder.Services.AddAuthorizationCore();

var apiBaseUrl = builder.Configuration["Api:BaseUrl"]
                 ?? throw new InvalidOperationException("Api:BaseUrl is missing in wwwroot/appsettings.json.");

builder.Services.AddHttpClient("CookApi", client => client.BaseAddress = new Uri(apiBaseUrl))
    .AddHttpMessageHandler<AuthHttpMessageHandler>();


builder.Services.AddLocalization(options => options.ResourcesPath = "Resources");

builder.Services.AddHttpClient<IIngredientApiClient, IngredientApiClient>("CookApi");
builder.Services.AddHttpClient<IRecipeApiClient, RecipeApiClient>("CookApi");
builder.Services.AddHttpClient<ICategoryApiClient, CategoryApiClient>("CookApi");
builder.Services.AddHttpClient<IUserApiClient, UserApiClient>("CookApi");
builder.Services.AddHttpClient<IUnitApiClient, UnitApiClient>("CookApi");
builder.Services.AddHttpClient<IMealPlanApiClient, MealPlanApiClient>("CookApi");
builder.Services.AddHttpClient<IInventoryApiClient, InventoryApiClient>("CookApi");
builder.Services.AddHttpClient<OFFService>(client =>
{
    client.DefaultRequestHeaders.Clear();
    client.DefaultRequestHeaders.Add("User-Agent", "PinulaApp/0.4 (davidhykys88@gmail.com)");
    client.DefaultRequestHeaders.Add("Accept", "application/json");
});


builder.Services.AddSingleton<ApiAuthenticationStateProvider>();
builder.Services.AddSingleton<AuthenticationStateProvider>(sp => sp.GetRequiredService<ApiAuthenticationStateProvider>());

var host = builder.Build();

var localStorage = host.Services.GetRequiredService<ILocalStorage>();

var localCulture = await localStorage.GetStringAsync("culture");

var cultureCode = string.IsNullOrEmpty(localCulture) ? "en" : localCulture;

var culture = new CultureInfo(cultureCode);
CultureInfo.DefaultThreadCurrentCulture = culture;
CultureInfo.DefaultThreadCurrentUICulture = culture;

await host.RunAsync();
