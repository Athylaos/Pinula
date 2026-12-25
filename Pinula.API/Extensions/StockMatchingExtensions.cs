using Microsoft.EntityFrameworkCore;

using Pinula.API.Models;
using Pinula.Shared.DTOs;

namespace Pinula.API.Extensions;

public static class StockMatchingExtensions
{
    public static IQueryable<InventoryItem> WhereCoversAny(this IQueryable<InventoryItem> items, List<Guid> ingredientIds) =>
        items.Where(i => ingredientIds.Contains(i.IngredientId) ||
                         (i.Ingredient.BaseIngredientId.HasValue && ingredientIds.Contains(i.Ingredient.BaseIngredientId.Value)));

    public static IQueryable<InventoryItem> IncludeCurrentAllocations(this IQueryable<InventoryItem> items, DateTime today, Guid? mealPlanId = null) =>
        items.Include(i => i.Allocations.Where(a => a.MealPlanIngredient.MealPlan.Date >= today || a.MealPlanIngredient.MealPlanId == mealPlanId));

    public static bool Covers(this InventoryItem item, Guid ingredientId) =>
        item.IngredientId == ingredientId || item.Ingredient.BaseIngredientId == ingredientId;

    public static IEnumerable<Guid> CoveredIngredientIds(this InventoryItem item) =>
        item.Ingredient.BaseIngredientId is { } baseId ? [item.IngredientId, baseId] : [item.IngredientId];

    public static Guid KindId(this Ingredient ingredient) => ingredient.BaseIngredientId ?? ingredient.Id;

    public static decimal MissingGrams(this MealPlanIngredient ingredient) =>
        Math.Max((ingredient.Quantity * ingredient.ConversionFactor - ingredient.Allocations.Sum(a => a.AllocatedQuantityInGrams)).RoundQuantity(), 0);

    public static decimal UnreservedGrams(this InventoryItem item) =>
        Math.Max(item.QuantityInGrams - item.Allocations.Sum(a => a.AllocatedQuantityInGrams), 0);

    public static decimal FreeGrams(this InventoryItem item) =>
        Math.Max(item.UnreservedGrams() - item.SetAsideGrams, 0);

    public static void FillQuantityInInventory(this IEnumerable<RecipeIngredientPreviewDto> ingredients, IReadOnlyCollection<InventoryItem> stock, IEnumerable<MealPlanIngredient>? plannedIngredients = null)
    {
        var reservedGrams = (plannedIngredients ?? []).ToLookup(i => i.IngredientId, i => i.Allocations.Sum(a => a.AllocatedQuantityInGrams));

        foreach (var ingredient in ingredients)
        {
            var freeGrams = stock.Where(i => i.Covers(ingredient.IngredientId)).Sum(i => i.FreeGrams());
            ingredient.QuantityInInventory = ingredient.ConversionFactor > 0 ? (freeGrams + reservedGrams[ingredient.IngredientId].Sum()) / ingredient.ConversionFactor : 0;
        }
    }
}
