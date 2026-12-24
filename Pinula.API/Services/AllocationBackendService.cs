using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;
using Pinula.API.Extensions;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;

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
