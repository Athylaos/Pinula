using Pinula.API.Endpoints;

namespace Pinula.API.Extensions;

public static class EndpointRouteBuilderExtensions
{
    public static IEndpointRouteBuilder MapPinulaEndpoints(this IEndpointRouteBuilder app)
    {
        app.MapUserEndpoints();
        app.MapCategoryEndpoints();
        app.MapRecipeEndpoints();
        app.MapUnitEndpoints();
        app.MapIngredientEndpoints();
        app.MapMealPlanEndpoints();
        app.MapInventoryEndpoints();
        app.MapScriptEndpoints();
        app.MapHealthChecks("/healthz");
        return app;
    }
}
