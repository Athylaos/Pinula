using Pinula.API.Models;

namespace Pinula.API.Services;

public record AllocationOutcome(IReadOnlyList<InventoryMealPlanAllocation> Allocations, decimal ShortfallGrams);

public class FefoAllocator
{
    private readonly Dictionary<Guid, decimal> _freeGrams;
    private readonly TimeProvider _timeProvider;

    public FefoAllocator(IEnumerable<InventoryItem> items, ISet<Guid>? ignoredAllocationIds = null, TimeProvider? timeProvider = null)
    {
        _timeProvider = timeProvider ?? TimeProvider.System;
        _freeGrams = items.ToDictionary(i => i.Id, i => i.QuantityInGrams - i.SetAsideGrams - i.Allocations.Where(a => ignoredAllocationIds is null || !ignoredAllocationIds.Contains(a.Id)).Sum(a => a.AllocatedQuantityInGrams));
    }

    public AllocationOutcome Allocate(Guid mealPlanIngredientId, IReadOnlyCollection<InventoryItem> candidates, decimal gramsNeeded)
    {
        var allocations = new List<InventoryMealPlanAllocation>();
        var remaining = Math.Max(gramsNeeded, 0);

        var sortedItems = candidates
            .OrderBy(i => !i.ExpirationDate.HasValue)
            .ThenBy(i => i.ExpirationDate)
            .ThenBy(i => i.Id);

        foreach (var item in sortedItems)
        {
            if (remaining <= 0) break;

            var grams = Math.Min(_freeGrams[item.Id], remaining);
            if (grams <= 0) continue;

            _freeGrams[item.Id] -= grams;
            remaining -= grams;

            allocations.Add(new InventoryMealPlanAllocation
            {
                Id = Guid.NewGuid(),
                InventoryItemId = item.Id,
                MealPlanIngredientId = mealPlanIngredientId,
                AllocatedQuantityInGrams = grams,
                AllocatedAt = _timeProvider.GetUtcNow().UtcDateTime
            });
        }

        return new AllocationOutcome(allocations, remaining);
    }
}
