using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;
using Pinula.API.Extensions;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;

namespace Pinula.API.Services;

public class AllocationBackendService(PinulaDbContext db, IGroupLock groupLock, IStockAllocationService stockAllocation, TimeProvider timeProvider) : IAllocationBackendService
{
    public async Task<List<WaitingMealDto>?> GetWaitingMealsAsync(Guid groupId, Guid inventoryItemId, string lang)
    {
        var item = await db.InventoryItems.AsNoTracking().Include(i => i.Ingredient).FirstOrDefaultAsync(i => i.Id == inventoryItemId && i.GroupId == groupId);
        if (item is null) return null;

        var kindId = item.Ingredient.KindId();
        var ingredients = await UpcomingIngredients(groupId)
            .AsNoTracking()
            .Include(i => i.Ingredient)
            .Include(i => i.Allocations)
            .Include(i => i.ShoppingListItem)
            .Include(i => i.MealPlan).ThenInclude(m => m.Recipe)
            .Where(i => i.IngredientId == kindId || i.Ingredient.BaseIngredientId == kindId)
            .OrderBy(i => i.MealPlan.Date)
            .ThenBy(i => i.MealPlan.MealType)
            .ThenBy(i => i.Id)
            .ToListAsync();

        return ingredients
            .Where(i => i.MissingGrams() > 0)
            .Select(i => new WaitingMealDto
            {
                MealPlanIngredientId = i.Id,
                MealPlanId = i.MealPlanId,
                RecipeName = HelperFunctions.GetLocalizedName(i.MealPlan.Recipe.Titles, lang),
                Date = DateOnly.FromDateTime(i.MealPlan.Date),
                MealType = i.MealPlan.MealType,
                IngredientName = HelperFunctions.GetLocalizedName(i.Ingredient.Names, lang),
                Brand = i.Ingredient.Brand,
                MissingGrams = i.MissingGrams(),
                IsOnShoppingList = i.ShoppingListItem is not null
            })
            .ToList();
    }

    public Task<GeneralResponse> ReduceAllocationAsync(Guid groupId, Guid id, AllocationUpdateDto dto) =>
        db.ExecuteLockedAsync(groupLock, groupId, () => ReduceAllocationCoreAsync(groupId, id, dto));

    private async Task<GeneralResponse> ReduceAllocationCoreAsync(Guid groupId, Guid id, AllocationUpdateDto dto)
    {
        var allocation = await FindAllocationAsync(groupId, id);
        if (allocation is null) return Failure(404, "Allocation not found", ApiErrors.Allocation.NotFound);

        var grams = dto.Grams.RoundQuantity();
        if (grams < 0 || grams >= allocation.AllocatedQuantityInGrams) return Failure(400, "Allocation can only be reduced", ApiErrors.Allocation.InvalidQuantity);

        var item = allocation.InventoryItem;
        MealPlanIngredient? receiver = null;
        if (dto.GiveToMealPlanIngredientId is { } receiverId)
        {
            receiver = await UpcomingIngredients(groupId)
                .Include(i => i.Ingredient)
                .Include(i => i.Allocations)
                .FirstOrDefaultAsync(i => i.Id == receiverId && i.Id != allocation.MealPlanIngredientId);
            if (receiver is null || receiver.MissingGrams() <= 0 || receiver.Ingredient.KindId() != item.Ingredient.KindId())
                return Failure(409, "Meal does not wait for this stock", ApiErrors.Allocation.MealNotWaiting);
        }

        var releasedGrams = allocation.AllocatedQuantityInGrams - grams;
        SetGrams(allocation, grams);

        var affectedIngredientIds = new List<Guid> { allocation.MealPlanIngredientId };
        if (receiver is not null)
        {
            var givenGrams = Math.Min(item.UnreservedGrams(), receiver.MissingGrams());
            Reserve(item, receiver, givenGrams);
            releasedGrams = Math.Max(releasedGrams - givenGrams, 0);
            affectedIngredientIds.Add(receiver.Id);
        }

        SetAside(item, releasedGrams);
        await db.SaveChangesAsync();
        await stockAllocation.CoverFromOtherStockAsync(groupId, affectedIngredientIds, item.Id);

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Allocation reduced" };
    }

    public Task<GeneralResponse> MoveAllocationAsync(Guid groupId, Guid id, AllocationMoveDto dto) =>
        db.ExecuteLockedAsync(groupLock, groupId, () => MoveAllocationCoreAsync(groupId, id, dto));

    private async Task<GeneralResponse> MoveAllocationCoreAsync(Guid groupId, Guid id, AllocationMoveDto dto)
    {
        var allocation = await FindAllocationAsync(groupId, id);
        if (allocation is null) return Failure(404, "Allocation not found", ApiErrors.Allocation.NotFound);

        var target = await db.InventoryItems
            .Include(i => i.Ingredient)
            .Include(i => i.Allocations)
            .FirstOrDefaultAsync(i => i.Id == dto.InventoryItemId && i.GroupId == groupId);
        if (target is null) return Failure(404, "Inventory item not found", ApiErrors.Inventory.NotFound);

        if (target.Id == allocation.InventoryItemId || target.Ingredient.KindId() != allocation.InventoryItem.Ingredient.KindId())
            return Failure(400, "Allocation can only be moved to another item of the same kind", ApiErrors.Allocation.InvalidTarget);

        var grams = dto.Grams.RoundQuantity();
        if (grams <= 0 || grams > allocation.AllocatedQuantityInGrams) return Failure(400, "Invalid quantity", ApiErrors.Allocation.InvalidQuantity);

        var movedGrams = Math.Min(grams, target.UnreservedGrams());
        if (movedGrams <= 0) return Failure(409, "Target item has no free stock", ApiErrors.Allocation.NoFreeStock);

        Reserve(target, allocation.MealPlanIngredient, movedGrams);
        SetGrams(allocation, allocation.AllocatedQuantityInGrams - movedGrams);
        SetAside(target, 0);
        await db.SaveChangesAsync();
        await stockAllocation.CoverShortfallsAsync(groupId, [allocation.InventoryItemId]);

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Allocation moved" };
    }

    public async Task<List<AllocationProposalDto>?> GetProposalAsync(Guid groupId, Guid mealPlanId, string lang)
    {
        if (await stockAllocation.HasPastMealsToReleaseAsync(groupId, mealPlanId))
        {
            await db.ExecuteLockedAsync(groupLock, groupId, async () =>
            {
                await stockAllocation.ReleasePastMealsAsync(groupId, mealPlanId);
                return true;
            });
        }

        var mealPlan = await db.MealPlans
            .AsNoTracking()
            .Include(m => m.MealPlanIngredients).ThenInclude(i => i.Ingredient)
            .Include(m => m.MealPlanIngredients).ThenInclude(i => i.Unit)
            .Include(m => m.MealPlanIngredients).ThenInclude(i => i.Allocations)
            .FirstOrDefaultAsync(m => m.Id == mealPlanId && m.GroupId == groupId);
        if (mealPlan is null) return null;

        var missing = mealPlan.IsCooked ? [] : mealPlan.MealPlanIngredients.Where(i => i.MissingGrams() > 0).ToList();
        var kindIds = missing.Select(i => i.Ingredient.KindId()).Distinct().ToList();

        var stock = await db.InventoryItems
            .AsNoTracking()
            .Include(i => i.Ingredient)
            .Include(i => i.Allocations).ThenInclude(a => a.MealPlanIngredient).ThenInclude(i => i.MealPlan).ThenInclude(m => m.Recipe)
            .Where(i => i.GroupId == groupId)
            .WhereCoversAny(kindIds)
            .ToListAsync();

        // Exact products choose first, a base ingredient can use any brand.
        var allocator = new FefoAllocator(stock, timeProvider: timeProvider);
        var suggestions = missing
            .OrderBy(i => i.Ingredient.BaseIngredientId is null)
            .ThenBy(i => i.Id)
            .SelectMany(i => allocator.Allocate(i.Id, stock.Where(s => s.Covers(i.IngredientId)).ToList(), i.MissingGrams()).Allocations)
            .ToDictionary(a => (a.MealPlanIngredientId, a.InventoryItemId), a => a.AllocatedQuantityInGrams);

        return mealPlan.MealPlanIngredients
            .Select(i => new AllocationProposalDto
            {
                MealPlanIngredientId = i.Id,
                IngredientName = HelperFunctions.GetLocalizedName(i.Ingredient.Names, lang),
                Brand = i.Ingredient.Brand,
                UnitName = HelperFunctions.GetLocalizedName(i.Unit.Names, lang),
                ConversionFactor = i.ConversionFactor,
                NeededGrams = (i.Quantity * i.ConversionFactor).RoundQuantity(),
                ReservedGrams = i.Allocations.Sum(a => a.AllocatedQuantityInGrams),
                MissingGrams = i.MissingGrams(),
                Sources = missing.Contains(i) ? BuildSources(i, stock, suggestions, lang) : []
            })
            .OrderBy(p => p.IngredientName)
            .ToList();
    }

    private static List<AllocationSourceDto> BuildSources(MealPlanIngredient ingredient, IEnumerable<InventoryItem> stock,
        IReadOnlyDictionary<(Guid MealPlanIngredientId, Guid InventoryItemId), decimal> suggestions, string lang)
    {
        var sources = new List<AllocationSourceDto>();

        foreach (var item in stock.Where(s => s.Ingredient.KindId() == ingredient.Ingredient.KindId()))
        {
            var freeGrams = item.FreeGrams();
            Add(item, AllocationSourceKind.Free, freeGrams, suggestions.GetValueOrDefault((ingredient.Id, item.Id)));
            Add(item, AllocationSourceKind.SetAside, item.UnreservedGrams() - freeGrams);

            foreach (var allocation in item.Allocations.Where(a => a.MealPlanIngredient.MealPlanId != ingredient.MealPlanId))
                Add(item, AllocationSourceKind.OtherMeal, allocation.AllocatedQuantityInGrams, allocation: allocation);
        }

        // Meals furthest away are offered first, same as when stock is reduced.
        return sources
            .OrderBy(s => s.Kind)
            .ThenBy(s => s.IsSubstitute)
            .ThenByDescending(s => s.Date)
            .ThenBy(s => s.ExpirationDate ?? DateTime.MaxValue)
            .ThenBy(s => s.InventoryItemId)
            .ToList();

        void Add(InventoryItem item, AllocationSourceKind kind, decimal grams, decimal suggestedGrams = 0, InventoryMealPlanAllocation? allocation = null)
        {
            if (grams <= 0) return;

            var meal = allocation?.MealPlanIngredient.MealPlan;
            sources.Add(new AllocationSourceDto
            {
                InventoryItemId = item.Id,
                Kind = kind,
                IngredientName = HelperFunctions.GetLocalizedName(item.Ingredient.Names, lang),
                Brand = item.Ingredient.Brand,
                ExpirationDate = item.ExpirationDate,
                IsSubstitute = !item.Covers(ingredient.IngredientId),
                AvailableGrams = grams,
                SuggestedGrams = suggestedGrams,
                AllocationId = allocation?.Id,
                RecipeName = meal is null ? null : HelperFunctions.GetLocalizedName(meal.Recipe.Titles, lang),
                Date = meal is null ? null : DateOnly.FromDateTime(meal.Date),
                MealType = meal?.MealType
            });
        }
    }

    public Task<GeneralResponse> ConfirmProposalAsync(Guid groupId, Guid mealPlanId, AllocationConfirmDto dto) =>
        db.ExecuteLockedAsync(groupLock, groupId, () => ConfirmProposalCoreAsync(groupId, mealPlanId, dto));

    private async Task<GeneralResponse> ConfirmProposalCoreAsync(Guid groupId, Guid mealPlanId, AllocationConfirmDto dto)
    {
        await stockAllocation.ReleasePastMealsAsync(groupId, mealPlanId);

        var mealPlan = await db.MealPlans
            .Include(m => m.MealPlanIngredients).ThenInclude(i => i.Ingredient)
            .Include(m => m.MealPlanIngredients).ThenInclude(i => i.Allocations)
            .FirstOrDefaultAsync(m => m.Id == mealPlanId && m.GroupId == groupId);
        if (mealPlan is null) return Failure(404, "Meal plan not found", ApiErrors.MealPlan.NotFound);
        if (mealPlan.IsCooked) return Failure(409, "Meal plan already marked as cooked", ApiErrors.MealPlan.AlreadyCooked);

        var itemIds = dto.Sources.Select(s => s.InventoryItemId).Distinct().ToList();
        var items = await db.InventoryItems
            .Include(i => i.Ingredient)
            .Include(i => i.Allocations).ThenInclude(a => a.MealPlanIngredient)
            .Where(i => i.GroupId == groupId && itemIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id);

        var affectedIngredientIds = new HashSet<Guid>();

        foreach (var source in dto.Sources)
        {
            var requestedGrams = source.Grams.RoundQuantity();
            if (requestedGrams <= 0) return Failure(400, "Invalid quantity", ApiErrors.Allocation.InvalidQuantity);

            var ingredient = mealPlan.MealPlanIngredients.FirstOrDefault(i => i.Id == source.MealPlanIngredientId);
            if (ingredient is null || !items.TryGetValue(source.InventoryItemId, out var item)) return StockChanged();
            if (item.Ingredient.KindId() != ingredient.Ingredient.KindId()) return Failure(400, "Stock is of a different kind", ApiErrors.Allocation.InvalidTarget);

            var allocation = source.Kind == AllocationSourceKind.OtherMeal
                ? item.Allocations.FirstOrDefault(a => a.Id == source.AllocationId && a.MealPlanIngredient.MealPlanId != mealPlanId)
                : null;
            var availableGrams = source.Kind switch
            {
                AllocationSourceKind.Free => item.FreeGrams(),
                AllocationSourceKind.SetAside => Math.Min(item.SetAsideGrams, item.UnreservedGrams()),
                _ => allocation?.AllocatedQuantityInGrams ?? 0
            };
            if (requestedGrams > availableGrams) return StockChanged();

            var grams = Math.Min(requestedGrams, ingredient.MissingGrams());
            if (grams <= 0) continue;

            if (source.Kind == AllocationSourceKind.SetAside) item.SetAsideGrams -= grams;
            if (allocation is not null)
            {
                affectedIngredientIds.Add(allocation.MealPlanIngredientId);
                SetGrams(allocation, allocation.AllocatedQuantityInGrams - grams);
            }

            Reserve(item, ingredient, grams);
        }

        await db.SaveChangesAsync();
        await stockAllocation.ShrinkShoppingItemsAsync(groupId, dto.Sources.Select(s => s.MealPlanIngredientId).ToHashSet());
        await stockAllocation.CoverFromOtherStockAsync(groupId, affectedIngredientIds);

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Stock reserved" };
    }

    private static GeneralResponse StockChanged() => Failure(409, "Stock changed in the meantime", ApiErrors.Allocation.StockChanged);

    private Task<InventoryMealPlanAllocation?> FindAllocationAsync(Guid groupId, Guid id) => db.InventoryMealPlanAllocations
        .Include(a => a.InventoryItem).ThenInclude(i => i.Ingredient)
        .Include(a => a.InventoryItem).ThenInclude(i => i.Allocations)
        .Include(a => a.MealPlanIngredient).ThenInclude(i => i.Allocations)
        .FirstOrDefaultAsync(a => a.Id == id && a.InventoryItem.GroupId == groupId);

    private IQueryable<MealPlanIngredient> UpcomingIngredients(Guid groupId)
    {
        var today = timeProvider.GetUtcNow().UtcDateTime.Date;
        return db.MealPlanIngredients.Where(i => i.MealPlan.GroupId == groupId && !i.MealPlan.IsCooked && i.MealPlan.Date >= today);
    }

    private void SetGrams(InventoryMealPlanAllocation allocation, decimal grams)
    {
        allocation.AllocatedQuantityInGrams = grams;
        if (grams <= 0) db.InventoryMealPlanAllocations.Remove(allocation);
    }

    private static void SetAside(InventoryItem item, decimal addedGrams) =>
        item.SetAsideGrams = Math.Min(item.SetAsideGrams + addedGrams, item.UnreservedGrams());

    private void Reserve(InventoryItem item, MealPlanIngredient ingredient, decimal grams)
    {
        if (grams <= 0) return;

        if (item.Allocations.FirstOrDefault(a => a.MealPlanIngredientId == ingredient.Id) is { } existing)
        {
            existing.AllocatedQuantityInGrams += grams;
            return;
        }

        db.InventoryMealPlanAllocations.Add(new InventoryMealPlanAllocation
        {
            Id = Guid.NewGuid(),
            InventoryItemId = item.Id,
            MealPlanIngredientId = ingredient.Id,
            AllocatedQuantityInGrams = grams,
            AllocatedAt = timeProvider.GetUtcNow().UtcDateTime
        });
    }

    private static GeneralResponse Failure(int statusCode, string message, string errorCode) =>
        new() { Successful = false, StatusCode = statusCode, Message = message, ErrorCode = errorCode };
}
