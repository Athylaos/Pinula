using Pinula.API.Models;

namespace Pinula.API.Interface;

public sealed record IngredientDemand(MealPlanIngredient Ingredient, Guid ShoppingCategoryId);

public sealed record PurchasedStock(Guid InventoryItemId, Guid? ShoppingListItemId);

public interface IStockAllocationService
{
    Task AllocateForMealAsync(Guid groupId, IReadOnlyCollection<IngredientDemand> demands, ISet<Guid>? removedAllocationIds = null);

    Task CoverShoppingListAsync(Guid groupId, IReadOnlyCollection<PurchasedStock> purchases);

    Task ReleaseExcessAsync(Guid groupId, InventoryItem item, decimal availableGrams);

    Task CoverShortfallsAsync(Guid groupId, IReadOnlyCollection<Guid> inventoryItemIds);

    Task<bool> HasPastMealsToReleaseAsync(Guid groupId, Guid? keptMealPlanId = null);

    Task ReleasePastMealsAsync(Guid groupId, Guid? keptMealPlanId = null);

    Task CoverFromOtherStockAsync(Guid groupId, IReadOnlyCollection<Guid> mealPlanIngredientIds, Guid? excludedInventoryItemId = null);

    Task ShrinkShoppingItemsAsync(Guid groupId, IReadOnlyCollection<Guid> mealPlanIngredientIds);
}
