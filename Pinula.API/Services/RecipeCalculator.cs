using Pinula.API.Models;
using Pinula.Shared.Constants;

namespace Pinula.API.Services;

public static class RecipeCalculator
{
    private const decimal KcalPerGram = 4m;
    private const decimal HighProteinMinEnergyShare = 0.20m;
    private const decimal LowCarbMaxEnergyShare = 0.26m;

    public static void ApplyIngredients(Recipe recipe, IReadOnlyCollection<RecipeIngredient> recipeIngredients, IReadOnlyDictionary<Guid, Ingredient> ingredients)
    {
        var items = recipeIngredients
            .Select(ri => (Ingredient: ingredients[ri.IngredientId], Factor: ri.ConversionFactor / 100 * (ri.Quantity / recipe.ServingsAmount)))
            .ToList();

        recipe.Calories = items.Sum(i => i.Factor * i.Ingredient.Calories);
        recipe.Proteins = items.Sum(i => i.Factor * i.Ingredient.Proteins);
        recipe.Fats = items.Sum(i => i.Factor * i.Ingredient.Fats);
        recipe.SaturatedFats = items.Sum(i => i.Factor * i.Ingredient.SaturatedFats);
        recipe.Carbohydrates = items.Sum(i => i.Factor * i.Ingredient.Carbohydrates);
        recipe.Sugars = items.Sum(i => i.Factor * i.Ingredient.Sugars);
        recipe.Fiber = items.Sum(i => i.Factor * i.Ingredient.Fiber);
        recipe.Salt = items.Sum(i => i.Factor * i.Ingredient.Salt);

        recipe.IsVegan = items.All(i => i.Ingredient.IsVegan == true);
        recipe.IsVegetarian = items.All(i => i.Ingredient.IsVegetarian == true);
        recipe.IsGlutenFree = items.All(i => i.Ingredient.IsGlutenFree == true);
        recipe.IsLactoseFree = items.All(i => i.Ingredient.IsLactoseFree == true);
    }

    public static void ApplyCategories(Recipe recipe, IReadOnlyCollection<Guid> selectedIds, IReadOnlyDictionary<Guid, Category> categories)
    {
        var dietCodes = GetDietCodes(recipe);
        var assigned = categories.Values.Where(c => CategoryCodes.IsAssignedDiet(c.Code)
            ? dietCodes.Contains(c.Code!)
            : c.Code != CategoryCodes.Diets && selectedIds.Contains(c.Id));

        var resultIds = new HashSet<Guid>();
        foreach (var category in assigned)
        {
            var current = category;
            while (current is not null && resultIds.Add(current.Id))
                current = current.ParentCategoryId is { } parentId ? categories.GetValueOrDefault(parentId) : null;
        }

        foreach (var category in recipe.Categories.Where(c => !resultIds.Contains(c.Id)).ToList())
            recipe.Categories.Remove(category);

        foreach (var id in resultIds.Except(recipe.Categories.Select(c => c.Id)).ToList())
            recipe.Categories.Add(categories[id]);
    }

    private static HashSet<string> GetDietCodes(Recipe recipe)
    {
        var codes = new HashSet<string>();

        if (recipe.IsVegan) codes.Add(CategoryCodes.Vegan);
        if (recipe.IsVegetarian) codes.Add(CategoryCodes.Vegetarian);
        if (recipe.IsGlutenFree) codes.Add(CategoryCodes.GlutenFree);
        if (recipe.IsLactoseFree) codes.Add(CategoryCodes.LactoseFree);

        if (recipe.Calories is > 0)
        {
            if (recipe.Proteins * KcalPerGram / recipe.Calories >= HighProteinMinEnergyShare) codes.Add(CategoryCodes.HighProtein);
            if (recipe.Carbohydrates * KcalPerGram / recipe.Calories <= LowCarbMaxEnergyShare) codes.Add(CategoryCodes.LowCarb);
        }

        return codes;
    }
}
