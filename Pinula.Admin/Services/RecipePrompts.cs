using System;
using System.Linq;
using System.Threading.Tasks;

using Microsoft.Extensions.Configuration;

using Pinula.Admin.Data;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

namespace Pinula.Admin.Services;

public sealed class RecipePrompts(IRecipeApiClient englishApi, ComfyUiClient comfyUi, IConfiguration configuration)
    : ImagePrompts("Images:Recipes", comfyUi, configuration)
{
    protected override async Task<(string Title, string Text)> DescribeAsync(QueuedItem item)
    {
        RecipeDetailsDto recipe = await englishApi.GetRecipeDetailsAsync(item.Id)
                                  ?? throw new ComfyUiException("Could not load the English recipe from the API.");
        return (recipe.Title, Describe(recipe));
    }

    private static string Describe(RecipeDetailsDto recipe)
    {
        var ingredients = recipe.RecipeIngredients
            .Select(ingredient => FormattableString.Invariant($"- {ingredient.Quantity:0.##} {ingredient.UnitName} {ingredient.IngredientName}"));
        var steps = recipe.RecipeSteps
            .OrderBy(step => step.StepNumber)
            .Select(step => $"{step.StepNumber}. {step.Description}");

        return $"""
                Title: {recipe.Title}

                Ingredients:
                {string.Join('\n', ingredients)}

                Steps:
                {string.Join('\n', steps)}
                """;
    }
}
