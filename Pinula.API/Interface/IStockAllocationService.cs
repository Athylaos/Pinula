using Pinula.API.Models;

namespace Pinula.API.Interface;

public sealed record IngredientDemand(MealPlanIngredient Ingredient, Guid ShoppingCategoryId);

public sealed record MovedStock(InventoryItem Item, Guid MealPlanIngredientId);

public interface IStockAllocationService
{
    Task AllocateForMealAsync(Guid groupId, IReadOnlyCollection<IngredientDemand> demands, ISet<Guid>? removedAllocationIds = null);

    Task AllocateMovedStockAsync(IReadOnlyCollection<MovedStock> movedStock);

    Task CoverShortfallsAsync(Guid groupId, IReadOnlyCollection<Guid> inventoryItemIds);
}
