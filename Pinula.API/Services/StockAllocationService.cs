using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;
using Pinula.API.Extensions;
using Pinula.API.Interface;
using Pinula.API.Models;

namespace Pinula.API.Services;

public class StockAllocationService : IStockAllocationService
{
    private readonly PinulaDbContext _db;
    private readonly TimeProvider _timeProvider;

    public StockAllocationService(PinulaDbContext db, TimeProvider timeProvider)
    {
        _db = db;
        _timeProvider = timeProvider;
    }

    public async Task AllocateForMealAsync(Guid groupId, IReadOnlyCollection<IngredientDemand> demands, ISet<Guid>? removedAllocationIds = null)
    {
        if (demands.Count == 0) return;

        var ingredientIds = demands.Select(d => d.Ingredient.IngredientId).Distinct().ToList();

        var inventoryItems = await _db.InventoryItems
            .Include(ii => ii.Ingredient)
            .Include(ii => ii.Allocations)
            .Where(ii => ii.GroupId == groupId &&
                         (ingredientIds.Contains(ii.IngredientId) ||
                          (ii.Ingredient.BaseIngredientId.HasValue && ingredientIds.Contains(ii.Ingredient.BaseIngredientId.Value))))
            .ToListAsync();

        var mealPlanIngredientIds = demands.Select(d => d.Ingredient.Id).ToList();
        var purchasedItems = await _db.ShoppingListItems
            .Where(s => s.IsPurchased && s.MealPlanIngredientId.HasValue && mealPlanIngredientIds.Contains(s.MealPlanIngredientId.Value))
            .ToDictionaryAsync(s => s.MealPlanIngredientId!.Value);

        var allocator = new FefoAllocator(inventoryItems, removedAllocationIds, _timeProvider);

        foreach (var (ingredient, shoppingCategoryId) in demands)
        {
            var outcome = allocator.Allocate(ingredient.Id, MatchingStock(inventoryItems, ingredient.IngredientId), ingredient.Quantity * ingredient.ConversionFactor);
            _db.InventoryMealPlanAllocations.AddRange(outcome.Allocations);

            if (outcome.ShortfallGrams <= 0) continue;

            var shortfallQuantity = outcome.ShortfallGrams / ingredient.ConversionFactor;

            if (purchasedItems.TryGetValue(ingredient.Id, out var purchasedItem))
            {
                if (purchasedItem.QuantityInGrams.RoundQuantity() >= outcome.ShortfallGrams.RoundQuantity()) continue;

                purchasedItem.UnitId = ingredient.UnitId;
                purchasedItem.Quantity = shortfallQuantity;
                purchasedItem.QuantityInGrams = outcome.ShortfallGrams;
                purchasedItem.IsPurchased = false;
                continue;
            }

            _db.ShoppingListItems.Add(new ShoppingListItem
            {
                Id = Guid.NewGuid(),
                GroupId = groupId,
                IngredientId = ingredient.IngredientId,
                UnitId = ingredient.UnitId,
                Quantity = shortfallQuantity,
                QuantityInGrams = outcome.ShortfallGrams,
                ShoppingCategoryId = shoppingCategoryId,
                IsPurchased = false,
                MealPlanIngredientId = ingredient.Id
            });
        }
    }

    public async Task AllocateMovedStockAsync(IReadOnlyCollection<MovedStock> movedStock)
    {
        if (movedStock.Count == 0) return;

        var mealPlanIngredientIds = movedStock.Select(m => m.MealPlanIngredientId).Distinct().ToList();
        var mealPlanIngredients = await _db.MealPlanIngredients
            .Include(i => i.Allocations)
            .Where(i => mealPlanIngredientIds.Contains(i.Id))
            .ToListAsync();

        var neededGrams = mealPlanIngredients.ToDictionary(
            i => i.Id,
            i => (i.Quantity * i.ConversionFactor - i.Allocations.Sum(a => a.AllocatedQuantityInGrams)).RoundQuantity());

        foreach (var (item, mealPlanIngredientId) in movedStock)
        {
            var grams = Math.Min(item.QuantityInGrams, neededGrams[mealPlanIngredientId]);
            if (grams <= 0) continue;

            neededGrams[mealPlanIngredientId] -= grams;

            _db.InventoryMealPlanAllocations.Add(new InventoryMealPlanAllocation
            {
                Id = Guid.NewGuid(),
                InventoryItemId = item.Id,
                MealPlanIngredientId = mealPlanIngredientId,
                AllocatedQuantityInGrams = grams,
                AllocatedAt = _timeProvider.GetUtcNow().UtcDateTime
            });
        }
    }

    public async Task CoverShortfallsAsync(Guid groupId, IReadOnlyCollection<Guid> inventoryItemIds)
    {
        if (inventoryItemIds.Count == 0) return;

        var inventoryItems = await _db.InventoryItems
            .Include(i => i.Ingredient)
            .Include(i => i.Allocations)
            .Where(i => i.GroupId == groupId && inventoryItemIds.Contains(i.Id))
            .ToListAsync();

        var coveredIngredientIds = inventoryItems.Select(i => i.IngredientId)
            .Concat(inventoryItems.Select(i => i.Ingredient.BaseIngredientId).OfType<Guid>())
            .Distinct()
            .ToList();
        var today = _timeProvider.GetUtcNow().UtcDateTime.Date;

        var shoppingItems = await _db.ShoppingListItems
            .Where(s => s.GroupId == groupId && !s.IsPurchased && s.MealPlanIngredientId.HasValue &&
                        coveredIngredientIds.Contains(s.IngredientId) &&
                        !s.MealPlanIngredient.MealPlan.IsCooked && s.MealPlanIngredient.MealPlan.Date >= today)
            .OrderBy(s => s.MealPlanIngredient.MealPlan.Date)
            .ThenBy(s => s.MealPlanIngredient.MealPlan.MealType)
            .ThenBy(s => s.Id)
            .ToListAsync();

        var allocator = new FefoAllocator(inventoryItems, timeProvider: _timeProvider);

        foreach (var shoppingItem in shoppingItems)
        {
            var outcome = allocator.Allocate(shoppingItem.MealPlanIngredientId!.Value, MatchingStock(inventoryItems, shoppingItem.IngredientId), shoppingItem.QuantityInGrams);
            if (outcome.Allocations.Count == 0) continue;

            _db.InventoryMealPlanAllocations.AddRange(outcome.Allocations);

            var remainingQuantity = (shoppingItem.Quantity * outcome.ShortfallGrams / shoppingItem.QuantityInGrams).RoundQuantity();
            var remainingGrams = outcome.ShortfallGrams.RoundQuantity();

            if (remainingQuantity <= 0 || remainingGrams <= 0)
            {
                _db.ShoppingListItems.Remove(shoppingItem);
                continue;
            }

            shoppingItem.Quantity = remainingQuantity;
            shoppingItem.QuantityInGrams = remainingGrams;
        }

        await _db.SaveChangesAsync();
    }

    private static List<InventoryItem> MatchingStock(IEnumerable<InventoryItem> inventoryItems, Guid ingredientId) =>
        inventoryItems.Where(i => i.IngredientId == ingredientId || i.Ingredient.BaseIngredientId == ingredientId).ToList();
}
