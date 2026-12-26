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

    public Task AllocateForMealAsync(Guid groupId, IReadOnlyCollection<IngredientDemand> demands, ISet<Guid>? removedAllocationIds = null) =>
        AllocateNeedsAsync(
            groupId,
            demands.Select(d => new IngredientNeed(d.Ingredient, d.ShoppingCategoryId, d.Ingredient.Quantity * d.Ingredient.ConversionFactor)).ToList(),
            removedAllocationIds);

    public async Task ReleaseExcessAsync(Guid groupId, InventoryItem item, decimal availableGrams)
    {
        var allocations = await _db.InventoryMealPlanAllocations
            .Include(a => a.MealPlanIngredient).ThenInclude(i => i.MealPlan)
            .Include(a => a.MealPlanIngredient).ThenInclude(i => i.Ingredient)
            .Include(a => a.MealPlanIngredient).ThenInclude(i => i.Allocations)
            .Where(a => a.InventoryItemId == item.Id)
            .ToListAsync();

        var excessGrams = allocations.Sum(a => a.AllocatedQuantityInGrams) - availableGrams;
        if (excessGrams <= 0) return;

        var today = _timeProvider.GetUtcToday();
        var releaseOrder = allocations
            .OrderByDescending(a => a.MealPlanIngredient.MealPlan.Date < today)
            .ThenByDescending(a => a.MealPlanIngredient.MealPlan.Date)
            .ThenByDescending(a => a.MealPlanIngredient.MealPlan.MealType)
            .ThenByDescending(a => a.Id);

        var removedAllocationIds = new HashSet<Guid>();
        var affectedIngredients = new HashSet<MealPlanIngredient>();

        foreach (var allocation in releaseOrder)
        {
            if (excessGrams <= 0) break;

            var releasedGrams = Math.Min(allocation.AllocatedQuantityInGrams, excessGrams);
            excessGrams -= releasedGrams;
            affectedIngredients.Add(allocation.MealPlanIngredient);

            if (releasedGrams < allocation.AllocatedQuantityInGrams)
            {
                allocation.AllocatedQuantityInGrams -= releasedGrams;
                continue;
            }

            removedAllocationIds.Add(allocation.Id);
            _db.InventoryMealPlanAllocations.Remove(allocation);
        }

        var needs = affectedIngredients
            .Where(i => i.MealPlan.Date >= today)
            .OrderBy(i => i.MealPlan.Date)
            .ThenBy(i => i.MealPlan.MealType)
            .ThenBy(i => i.Id)
            .Select(i => new IngredientNeed(i, i.Ingredient.ShoppingCategoryId, RemainingNeed(i, removedAllocationIds)))
            .ToList();

        await AllocateNeedsAsync(groupId, needs, removedAllocationIds, item.Id);
    }

    private sealed record IngredientNeed(MealPlanIngredient Ingredient, Guid ShoppingCategoryId, decimal Grams);

    private async Task AllocateNeedsAsync(Guid groupId, IReadOnlyCollection<IngredientNeed> needs, ISet<Guid>? removedAllocationIds, Guid? excludedInventoryItemId = null)
    {
        if (needs.Count == 0) return;

        var ingredientIds = needs.Select(n => n.Ingredient.IngredientId).Distinct().ToList();

        var inventoryItems = await _db.InventoryItems
            .Include(ii => ii.Ingredient)
            .Include(ii => ii.Allocations)
            .Where(ii => ii.GroupId == groupId && ii.Id != excludedInventoryItemId)
            .WhereCoversAny(ingredientIds)
            .ToListAsync();

        var mealPlanIngredientIds = needs.Select(n => n.Ingredient.Id).ToList();
        var shoppingItems = await _db.ShoppingListItems
            .Where(s => s.MealPlanIngredientId.HasValue && mealPlanIngredientIds.Contains(s.MealPlanIngredientId.Value))
            .ToDictionaryAsync(s => s.MealPlanIngredientId!.Value);

        var allocator = new FefoAllocator(inventoryItems, removedAllocationIds, _timeProvider);

        foreach (var need in needs)
        {
            var outcome = allocator.Allocate(need.Ingredient.Id, MatchingStock(inventoryItems, need.Ingredient.IngredientId), need.Grams);
            SaveAllocations(inventoryItems, outcome.Allocations);

            SyncShoppingItem(groupId, need, shoppingItems.GetValueOrDefault(need.Ingredient.Id), outcome.ShortfallGrams);
        }
    }

    private void SyncShoppingItem(Guid groupId, IngredientNeed need, ShoppingListItem? shoppingItem, decimal shortfallGrams)
    {
        var ingredient = need.Ingredient;
        var quantity = shortfallGrams > 0 ? shortfallGrams / ingredient.ConversionFactor : 0;

        if (shortfallGrams.RoundQuantity() <= 0 || quantity.RoundQuantity() <= 0)
        {
            if (shoppingItem is { IsPurchased: false }) _db.ShoppingListItems.Remove(shoppingItem);
            return;
        }

        if (shoppingItem is { IsPurchased: true } && shoppingItem.QuantityInGrams.RoundQuantity() >= shortfallGrams.RoundQuantity()) return;

        if (shoppingItem is null)
        {
            shoppingItem = new ShoppingListItem
            {
                Id = Guid.NewGuid(),
                GroupId = groupId,
                IngredientId = ingredient.IngredientId,
                ShoppingCategoryId = need.ShoppingCategoryId,
                MealPlanIngredientId = ingredient.Id
            };
            _db.ShoppingListItems.Add(shoppingItem);
        }

        shoppingItem.UnitId = ingredient.UnitId;
        shoppingItem.Quantity = quantity;
        shoppingItem.QuantityInGrams = shortfallGrams;
        shoppingItem.IsPurchased = false;
    }

    private static decimal RemainingNeed(MealPlanIngredient ingredient, ISet<Guid>? removedAllocationIds = null)
    {
        var allocatedGrams = ingredient.Allocations
            .Where(a => removedAllocationIds is null || !removedAllocationIds.Contains(a.Id))
            .Sum(a => a.AllocatedQuantityInGrams);

        return (ingredient.Quantity * ingredient.ConversionFactor - allocatedGrams).RoundQuantity();
    }

    public async Task CoverShoppingListAsync(Guid groupId, IReadOnlyCollection<PurchasedStock> purchases)
    {
        if (purchases.Count == 0) return;

        var inventoryItemIds = purchases.Select(p => p.InventoryItemId).ToList();
        var inventoryItems = await _db.InventoryItems
            .Include(i => i.Ingredient)
            .Include(i => i.Allocations)
            .Where(i => i.GroupId == groupId && inventoryItemIds.Contains(i.Id))
            .ToListAsync();

        var coveredIngredientIds = inventoryItems.SelectMany(i => i.CoveredIngredientIds()).Distinct().ToList();
        var shoppingItems = await _db.ShoppingListItems
            .Include(s => s.MealPlanIngredient).ThenInclude(i => i.MealPlan)
            .Include(s => s.MealPlanIngredient).ThenInclude(i => i.Allocations)
            .Where(s => s.GroupId == groupId && coveredIngredientIds.Contains(s.IngredientId))
            .ToListAsync();

        var confirmedStock = purchases
            .Where(p => p.ShoppingListItemId.HasValue)
            .ToLookup(p => p.ShoppingListItemId!.Value, p => inventoryItems.First(i => i.Id == p.InventoryItemId));

        var today = _timeProvider.GetUtcToday();
        var byWaitingMeal = shoppingItems.ToLookup(s => s.MealPlanIngredientId.HasValue && !s.MealPlanIngredient.MealPlan.IsCooked && s.MealPlanIngredient.MealPlan.Date >= today);

        CoverMeals(byWaitingMeal[true], inventoryItems, confirmedStock);
        CoverOtherItems(byWaitingMeal[false], inventoryItems, confirmedStock);
        await _db.SaveChangesAsync();
    }

    private void CoverMeals(IEnumerable<ShoppingListItem> shoppingItems, List<InventoryItem> inventoryItems, ILookup<Guid, InventoryItem> confirmedStock)
    {
        var allocator = new FefoAllocator(inventoryItems, timeProvider: _timeProvider);
        var mealItems = shoppingItems
            .OrderBy(s => s.MealPlanIngredient.MealPlan.Date)
            .ThenBy(s => s.MealPlanIngredient.MealPlan.MealType)
            .ThenBy(s => s.Id)
            .ToList();

        foreach (var shoppingItem in mealItems)
            Cover(shoppingItem, confirmedStock[shoppingItem.Id].Where(i => i.Covers(shoppingItem.IngredientId)).ToList());

        foreach (var shoppingItem in mealItems.Where(s => _db.Entry(s).State != EntityState.Deleted))
            Cover(shoppingItem, MatchingStock(inventoryItems, shoppingItem.IngredientId));

        void Cover(ShoppingListItem shoppingItem, List<InventoryItem> stock)
        {
            if (stock.Count == 0) return;

            var neededGrams = Math.Min(shoppingItem.QuantityInGrams, shoppingItem.MealPlanIngredient.MissingGrams());
            var outcome = allocator.Allocate(shoppingItem.MealPlanIngredientId!.Value, stock, neededGrams);
            if (outcome.Allocations.Count == 0 && neededGrams > 0) return;

            SaveAllocations(inventoryItems, outcome.Allocations);
            ReduceShoppingItem(shoppingItem, outcome.ShortfallGrams);
        }
    }

    private void CoverOtherItems(IEnumerable<ShoppingListItem> shoppingItems, List<InventoryItem> inventoryItems, ILookup<Guid, InventoryItem> confirmedStock)
    {
        var otherItems = shoppingItems
            .OrderByDescending(s => s.IsPurchased)
            .ThenBy(s => s.Id)
            .ToList();
        var unusedGrams = inventoryItems.ToDictionary(i => i.Id, i => i.QuantityInGrams);

        foreach (var shoppingItem in otherItems)
            Cover(shoppingItem, confirmedStock[shoppingItem.Id].Where(i => i.Covers(shoppingItem.IngredientId)));

        foreach (var item in inventoryItems) unusedGrams[item.Id] -= item.Allocations.Sum(a => a.AllocatedQuantityInGrams);

        foreach (var shoppingItem in otherItems.Where(s => _db.Entry(s).State != EntityState.Deleted))
            Cover(shoppingItem, MatchingStock(inventoryItems, shoppingItem.IngredientId));

        void Cover(ShoppingListItem shoppingItem, IEnumerable<InventoryItem> stock)
        {
            var remainingGrams = shoppingItem.QuantityInGrams;
            foreach (var item in stock)
            {
                var grams = Math.Clamp(unusedGrams[item.Id], 0, remainingGrams);
                unusedGrams[item.Id] -= grams;
                remainingGrams -= grams;
            }

            if (remainingGrams < shoppingItem.QuantityInGrams) ReduceShoppingItem(shoppingItem, remainingGrams);
        }
    }

    private void ReduceShoppingItem(ShoppingListItem shoppingItem, decimal remainingGrams)
    {
        var remainingQuantity = (shoppingItem.Quantity * remainingGrams / shoppingItem.QuantityInGrams).RoundQuantity();
        remainingGrams = remainingGrams.RoundQuantity();

        if (remainingQuantity <= 0 || remainingGrams <= 0)
        {
            _db.ShoppingListItems.Remove(shoppingItem);
            return;
        }

        shoppingItem.Quantity = remainingQuantity;
        shoppingItem.QuantityInGrams = remainingGrams;
    }

    public async Task CoverShortfallsAsync(Guid groupId, IReadOnlyCollection<Guid> inventoryItemIds)
    {
        if (inventoryItemIds.Count == 0) return;

        var inventoryItems = await _db.InventoryItems
            .Include(i => i.Ingredient)
            .Include(i => i.Allocations)
            .Where(i => i.GroupId == groupId && inventoryItemIds.Contains(i.Id))
            .ToListAsync();

        var coveredIngredientIds = inventoryItems.SelectMany(i => i.CoveredIngredientIds()).Distinct().ToList();
        var today = _timeProvider.GetUtcToday();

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

            SaveAllocations(inventoryItems, outcome.Allocations);
            ReduceShoppingItem(shoppingItem, outcome.ShortfallGrams);
        }

        await _db.SaveChangesAsync();
    }

    public async Task CoverFromOtherStockAsync(Guid groupId, IReadOnlyCollection<Guid> mealPlanIngredientIds, Guid? excludedInventoryItemId = null)
    {
        var today = _timeProvider.GetUtcToday();
        var ingredients = await _db.MealPlanIngredients
            .Include(i => i.Ingredient)
            .Include(i => i.Allocations)
            .Where(i => mealPlanIngredientIds.Contains(i.Id) && !i.MealPlan.IsCooked && i.MealPlan.Date >= today)
            .OrderBy(i => i.MealPlan.Date)
            .ThenBy(i => i.MealPlan.MealType)
            .ThenBy(i => i.Id)
            .ToListAsync();

        var needs = ingredients.Select(i => new IngredientNeed(i, i.Ingredient.ShoppingCategoryId, i.MissingGrams())).ToList();
        await AllocateNeedsAsync(groupId, needs, null, excludedInventoryItemId);
        await _db.SaveChangesAsync();
    }

    public async Task<bool> HasPastMealsToReleaseAsync(Guid groupId, Guid? keptMealPlanId = null) =>
        await PastReservations(groupId, keptMealPlanId).AnyAsync() || await PastShoppingItems(groupId, keptMealPlanId).AnyAsync();

    public async Task ReleasePastMealsAsync(Guid groupId, Guid? keptMealPlanId = null)
    {
        var allocations = await PastReservations(groupId, keptMealPlanId).ToListAsync();
        var shoppingItems = await PastShoppingItems(groupId, keptMealPlanId).ToListAsync();
        if (allocations.Count == 0 && shoppingItems.Count == 0) return;

        _db.InventoryMealPlanAllocations.RemoveRange(allocations);
        _db.ShoppingListItems.RemoveOrUnlinkFromMeal(shoppingItems);
        await _db.SaveChangesAsync();
        await CoverShortfallsAsync(groupId, allocations.Select(a => a.InventoryItemId).ToHashSet());
    }

    public async Task ShrinkShoppingItemsAsync(Guid groupId, IReadOnlyCollection<Guid> mealPlanIngredientIds)
    {
        var shoppingItems = await _db.ShoppingListItems
            .Include(s => s.MealPlanIngredient).ThenInclude(i => i.Ingredient)
            .Include(s => s.MealPlanIngredient).ThenInclude(i => i.Allocations)
            .Where(s => s.GroupId == groupId && !s.IsPurchased && s.MealPlanIngredientId.HasValue && mealPlanIngredientIds.Contains(s.MealPlanIngredientId.Value))
            .ToListAsync();

        foreach (var shoppingItem in shoppingItems)
        {
            var ingredient = shoppingItem.MealPlanIngredient;
            var need = new IngredientNeed(ingredient, ingredient.Ingredient.ShoppingCategoryId, ingredient.MissingGrams());
            SyncShoppingItem(groupId, need, shoppingItem, need.Grams);
        }

        await _db.SaveChangesAsync();
    }

    private IQueryable<InventoryMealPlanAllocation> PastReservations(Guid groupId, Guid? keptMealPlanId)
    {
        var today = _timeProvider.GetUtcToday();
        return _db.InventoryMealPlanAllocations.Where(a => a.InventoryItem.GroupId == groupId && a.MealPlanIngredient.MealPlan.Date < today && a.MealPlanIngredient.MealPlanId != keptMealPlanId);
    }

    private IQueryable<ShoppingListItem> PastShoppingItems(Guid groupId, Guid? keptMealPlanId)
    {
        var today = _timeProvider.GetUtcToday();
        return _db.ShoppingListItems.Where(s => s.GroupId == groupId && s.MealPlanIngredientId.HasValue && s.MealPlanIngredient.MealPlan.Date < today && s.MealPlanIngredient.MealPlanId != keptMealPlanId);
    }

    private void SaveAllocations(IEnumerable<InventoryItem> inventoryItems, IEnumerable<InventoryMealPlanAllocation> allocations)
    {
        foreach (var allocation in allocations)
        {
            var existing = inventoryItems.First(i => i.Id == allocation.InventoryItemId).Allocations
                .FirstOrDefault(a => a.MealPlanIngredientId == allocation.MealPlanIngredientId && _db.Entry(a).State != EntityState.Deleted);

            if (existing is null) _db.InventoryMealPlanAllocations.Add(allocation);
            else existing.AllocatedQuantityInGrams += allocation.AllocatedQuantityInGrams;
        }
    }

    private static List<InventoryItem> MatchingStock(IEnumerable<InventoryItem> inventoryItems, Guid ingredientId) =>
        inventoryItems.Where(i => i.Covers(ingredientId)).ToList();
}
