using System;
using System.IO;
using System.Linq;
using System.Text.Json;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

using Microsoft.Extensions.Configuration;

using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

namespace Pinula.Admin.Services;

public sealed class ImagePrompts(IRecipeApiClient englishApi, ComfyUiClient comfyUi, IConfiguration configuration)
{
    private const string PhotoMarker = "PHOTO:";
    private const string DescriptionPlaceholder = "{description}";

    public async Task<string> WriteAsync(Guid recipeId, CancellationToken ct)
    {
        RecipeDetailsDto recipe = await englishApi.GetRecipeDetailsAsync(recipeId)
                                  ?? throw new ComfyUiException("Could not load the English recipe from the API.");

        string file = configuration["Images:PromptInstructions"]
                      ?? throw new ComfyUiException("Images:PromptInstructions is missing in appsettings.json.");
        string instructions = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, file), ct);

        string text = ReplaceFoodWords(recipe.Title, Describe(recipe), await LoadFoodWordsAsync(ct));
        string answer = await comfyUi.WriteTextAsync(instructions, text, ct);
        int start = answer.LastIndexOf(PhotoMarker, StringComparison.Ordinal);
        string description = start < 0 ? "" : answer[(start + PhotoMarker.Length)..].Trim().Trim('*').Trim();
        if (description.Length == 0)
            throw new ComfyUiException($"The text model did not return the {PhotoMarker} part.");

        return description;
    }

    public string AddStyle(string description)
    {
        string style = configuration["Images:Style"] ?? "";
        return style.Contains(DescriptionPlaceholder)
            ? style.Replace(DescriptionPlaceholder, description)
            : throw new ComfyUiException($"Images:Style in appsettings.json must contain {DescriptionPlaceholder}.");
    }

    private async Task<FoodWord[]> LoadFoodWordsAsync(CancellationToken ct)
    {
        string file = configuration["Images:FoodWords"]
                      ?? throw new ComfyUiException("Images:FoodWords is missing in appsettings.json.");
        string json = await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, file), ct);
        return JsonSerializer.Deserialize<FoodWord[]>(json, JsonSerializerOptions.Web)!;
    }

    private static string ReplaceFoodWords(string title, string text, FoodWord[] words)
    {
        // the last entry in food-words.json must stay the general one
        FoodWord[] specific = words[..^1];
        string? generalLook = FindLook(title, specific) ?? FindLook(text, words);
        if (generalLook is null) return text;

        foreach (FoodWord word in specific)
            text = Regex.Replace(text, word.WholeWord, word.Look, RegexOptions.IgnoreCase);

        return Regex.Replace(text, words[^1].WholeWord, _ => generalLook, RegexOptions.IgnoreCase);
    }

    private static string? FindLook(string text, FoodWord[] words) => words
        .Select(word => (word.Look, Match: Regex.Match(text, word.WholeWord, RegexOptions.IgnoreCase)))
        .Where(found => found.Match.Success)
        .Select(found => found.Match.Result(found.Look))
        .FirstOrDefault();

    private sealed record FoodWord(string Pattern, string Look)
    {
        public string WholeWord => $@"\b(?:{Pattern})\b";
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
