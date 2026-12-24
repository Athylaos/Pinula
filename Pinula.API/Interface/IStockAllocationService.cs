using Pinula.API.Models;

namespace Pinula.API.Interface;

public sealed record IngredientDemand(MealPlanIngredient Ingredient, Guid ShoppingCategoryId);

public sealed record MovedStock(InventoryItem Item, Guid MealPlanIngredientId);

public interface IStockAllocationService
{
    Task AllocateForMealAsync(Guid groupId, IReadOnlyCollection<IngredientDemand> demands, ISet<Guid>? removedAllocationIds = null);

    Task AllocateMovedStockAsync(IReadOnlyCollection<MovedStock> movedStock);

    Task ReleaseExcessAsync(Guid groupId, InventoryItem item, decimal availableGrams);

    Task CoverShortfallsAsync(Guid groupId, IReadOnlyCollection<Guid> inventoryItemIds);

    Task<bool> HasPastReservationsAsync(Guid groupId);

    Task ReleasePastReservationsAsync(Guid groupId);

    Task ReserveForPastMealAsync(Guid groupId, IReadOnlyCollection<Guid> mealPlanIngredientIds);

    Task CoverFromOtherStockAsync(Guid groupId, IReadOnlyCollection<Guid> mealPlanIngredientIds, Guid excludedInventoryItemId);
}
