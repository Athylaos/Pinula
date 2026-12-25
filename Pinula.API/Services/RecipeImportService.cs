using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;
using Pinula.API.Extensions;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs.DataGenerator;
using Pinula.Shared.Enums;

namespace Pinula.API.Services;

public class RecipeImportService : IRecipeImportService
{
    private static readonly string[] Languages = ["cs", "en"];

    private readonly PinulaDbContext _db;
    private readonly TimeProvider _timeProvider;

    public RecipeImportService(PinulaDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public async Task<DGRecipeImportResultDto> ImportAsync(Guid userId, List<DGRecipeImportDto> dtos)
    {
        var recipeIds = dtos.Select(d => d.Id).ToList();
        var knownIds = await _db.Recipes.Where(r => recipeIds.Contains(r.Id)).Select(r => r.Id).ToHashSetAsync();

        var ingredientIds = dtos.SelectMany(d => d.Ingredients).Select(i => i.IngredientId).Distinct().ToList();
        var ingredients = await _db.Ingredients.Where(i => ingredientIds.Contains(i.Id) && !i.IsDeleted).ToDictionaryAsync(i => i.Id);
        var conversionFactors = await _db.GetConversionFactorsAsync(dtos.SelectMany(d => d.Ingredients).Select(i => (i.IngredientId, i.UnitId)).ToList());
        var servingUnitIds = await _db.Units.Where(u => u.IsServingUnit).Select(u => u.Id).ToHashSetAsync();
        var categories = await _db.Categories.ToDictionaryAsync(c => c.Id);

        var result = new DGRecipeImportResultDto();

        foreach (var dto in dtos)
        {
            if (knownIds.Contains(dto.Id))
            {
                result.AlreadyImported++;
                continue;
            }

            var errors = Validate(dto, ingredients, conversionFactors, servingUnitIds, categories);
            if (errors.Count > 0)
            {
                result.Rejected.Add(new() { Id = dto.Id, Title = dto.Titles.GetValueOrDefault("cs"), Errors = errors });
                continue;
            }

            var recipe = new Recipe
            {
                Id = dto.Id,
                UserId = userId,
                OriginalLanguage = "cs",
                Titles = Localized(dto.Titles),
                PhotoUrl = ImageConstants.DefaultRecipe,
                CookingTime = dto.CookingTime,
                ServingsAmount = dto.ServingsAmount,
                ServingUnitId = dto.ServingUnitId,
                Difficulty = dto.Difficulty,
                RecipeCreated = _timeProvider.GetUtcNow().UtcDateTime,
                Rating = 0,
                UsersRated = 0,
                IsApproved = false,
                RecipeIngredients = dto.Ingredients.Select(i => new RecipeIngredient
                {
                    RecipeId = dto.Id,
                    IngredientId = i.IngredientId,
                    UnitId = i.UnitId,
                    Quantity = i.Quantity,
                    ConversionFactor = conversionFactors[(i.IngredientId, i.UnitId)]
                }).ToList(),
                RecipeSteps = dto.Steps.Select((step, index) => new RecipeStep
                {
                    Id = Guid.NewGuid(),
                    RecipeId = dto.Id,
                    StepNumber = (short)(index + 1),
                    Descriptions = Localized(step)
                }).ToList()
            };

            RecipeCalculator.ApplyIngredients(recipe, recipe.RecipeIngredients.ToList(), ingredients);
            RecipeCalculator.ApplyCategories(recipe, dto.CategoryIds, categories);

            _db.Recipes.Add(recipe);
            knownIds.Add(recipe.Id);
            result.Created++;
        }

        await _db.SaveChangesAsync();
        return result;
    }

    public async Task<DGRecipeRecalculationDto> RecalculateAllAsync()
    {
        var recipes = await _db.Recipes
            .Include(r => r.RecipeIngredients).ThenInclude(ri => ri.Ingredient)
            .Include(r => r.Categories)
            .AsSplitQuery()
            .ToListAsync();
        var categories = await _db.Categories.ToDictionaryAsync(c => c.Id);

        var result = new DGRecipeRecalculationDto();

        foreach (var recipe in recipes)
        {
            if (recipe.ServingsAmount <= 0 || recipe.RecipeIngredients.Count == 0)
            {
                result.SkippedIds.Add(recipe.Id);
                continue;
            }

            var ingredients = recipe.RecipeIngredients.ToDictionary(ri => ri.IngredientId, ri => ri.Ingredient);
            RecipeCalculator.ApplyIngredients(recipe, recipe.RecipeIngredients.ToList(), ingredients);
            RecipeCalculator.ApplyCategories(recipe, recipe.Categories.Select(c => c.Id).ToList(), categories);
            result.Recalculated++;
        }

        await _db.SaveChangesAsync();
        return result;
    }

    private static List<string> Validate(
        DGRecipeImportDto dto,
        Dictionary<Guid, Ingredient> ingredients,
        Dictionary<(Guid IngredientId, Guid UnitId), decimal> conversionFactors,
        HashSet<Guid> servingUnitIds,
        Dictionary<Guid, Category> categories)
    {
        var errors = new List<string>();

        if (dto.Id == Guid.Empty) errors.Add("Id is missing.");
        if (!HasAllLanguages(dto.Titles)) errors.Add("Title must be filled in for cs and en.");
        if (dto.CookingTime <= 0) errors.Add("CookingTime must be positive.");
        if (dto.ServingsAmount <= 0) errors.Add("ServingsAmount must be positive.");
        if (!servingUnitIds.Contains(dto.ServingUnitId)) errors.Add($"Serving unit {dto.ServingUnitId} does not exist.");
        if (!Enum.IsDefined((DifficultyLevel)dto.Difficulty)) errors.Add($"Difficulty {dto.Difficulty} is not valid.");

        if (dto.Steps.Count == 0) errors.Add("Steps are missing.");
        if (!dto.Steps.All(HasAllLanguages)) errors.Add("Steps must be filled in for cs and en.");

        if (dto.CategoryIds.Count == 0) errors.Add("Categories are missing.");
        errors.AddRange(dto.CategoryIds.Where(id => !categories.ContainsKey(id)).Select(id => $"Category {id} does not exist."));

        if (dto.Ingredients.Count == 0) errors.Add("Ingredients are missing.");
        errors.AddRange(dto.Ingredients.GroupBy(i => i.IngredientId).Where(g => g.Count() > 1).Select(g => $"Ingredient {g.Key} is repeated."));

        foreach (var item in dto.Ingredients)
        {
            if (item.Quantity <= 0) errors.Add($"Ingredient {item.IngredientId} must have a positive quantity.");

            if (!ingredients.ContainsKey(item.IngredientId))
                errors.Add($"Ingredient {item.IngredientId} does not exist.");
            else if (conversionFactors.GetValueOrDefault((item.IngredientId, item.UnitId)) <= 0)
                errors.Add($"Unit {item.UnitId} is not defined for ingredient {item.IngredientId}.");
        }

        return errors;
    }

    private static bool HasAllLanguages(Dictionary<string, string> texts) =>
        Languages.All(lang => !string.IsNullOrWhiteSpace(texts.GetValueOrDefault(lang)));

    private static Dictionary<string, string> Localized(Dictionary<string, string> texts) =>
        Languages.ToDictionary(lang => lang, lang => texts[lang].Trim());
}
