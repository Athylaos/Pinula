using System.Security.Claims;

using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;
using Pinula.API.Extensions;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;

namespace Pinula.API.Services;

public class InventoryBackendService : IInventoryBackendService
{
    private readonly PinulaDbContext _db;
    private readonly ILogger<InventoryBackendService> _logger;
    private readonly IGroupLock _groupLock;

    public InventoryBackendService(PinulaDbContext db, ILogger<InventoryBackendService> logger, IGroupLock groupLock)
    {
        _db = db;
        _logger = logger;
        _groupLock = groupLock;
    }

    public async Task<(IResult AuthResult, Guid GroupId)> ValidateAuthUserInGroup(ClaimsPrincipal user)
    {
        var (authResult, _, groupDb) = await HelperFunctions.AuthUserInGroup(user, _db);
        return (authResult, groupDb?.Id ?? Guid.Empty);
    }

    public async Task<List<InventoryItemDisplayDto>> GetAllInventoryItemsAsync(Guid groupId, string baseUrl, string lang)
    {
        var items = await _db.InventoryItems
            .Where(i => i.GroupId == groupId)
            .Include(i => i.Ingredient).ThenInclude(i => i.ShoppingCategory)
            .Include(i => i.Ingredient).ThenInclude(i => i.BaseIngredient)
            .Include(i => i.Ingredient).ThenInclude(i => i.IngredientUnits).ThenInclude(i => i.Unit)
            .Include(i => i.Unit)
            .Include(i => i.Allocations)
            .AsNoTracking()
            .ToListAsync();

        return items.AdaptWithLangAndBaseUrl<List<InventoryItemDisplayDto>>(baseUrl, lang);
    }

    public async Task<GeneralResponse> CreateInventoryItemAsync(Guid groupId, InventoryItemCreateDto dto)
    {
        if (!await _db.Ingredients.AnyAsync(i => i.Id == dto.IngredientId)) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Ingredient not found", ErrorCode = ApiErrors.Inventory.IngredientNotFound };

        if (!await _db.Units.AnyAsync(i => i.Id == dto.UnitId)) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Unit not found", ErrorCode = ApiErrors.Inventory.UnitNotFound };

        if (dto.QuantityInGrams <= 0 || dto.Quantity <= 0) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Quantity can't be 0", ErrorCode = ApiErrors.Inventory.InvalidQuantity };

        var newItem = new InventoryItem
        {
            Id = Guid.NewGuid(),
            GroupId = groupId,
            IngredientId = dto.IngredientId,
            UnitId = dto.UnitId,
            Quantity = dto.Quantity,
            QuantityInGrams = dto.QuantityInGrams,
            ExpirationDate = dto.ExpirationDate.HasValue ? DateTime.SpecifyKind(dto.ExpirationDate.Value, DateTimeKind.Utc) : null
        };

        _db.InventoryItems.Add(newItem);
        await _db.SaveChangesAsync();

        return new GeneralResponse { Successful = true, StatusCode = 201, Id = newItem.Id, Message = "Inventory item created successfully" };
    }

    public Task<GeneralResponse> UpdateInventoryItemAsync(Guid groupId, InventoryItemUpdateDto dto) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => UpdateInventoryItemCoreAsync(groupId, dto));

    private async Task<GeneralResponse> UpdateInventoryItemCoreAsync(Guid groupId, InventoryItemUpdateDto dto)
    {
        var item = await _db.InventoryItems.FirstOrDefaultAsync(i => i.Id == dto.Id && i.GroupId == groupId);
        if (item is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Inventory item not found", ErrorCode = ApiErrors.Inventory.NotFound };

        if (dto.Quantity <= 0) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Quantity can't be 0", ErrorCode = ApiErrors.Inventory.InvalidQuantity };

        if (dto.Quantity.HasValue)
        {
            var conversionFactor = item.QuantityInGrams / item.Quantity;
            item.Quantity = dto.Quantity.Value;
            item.QuantityInGrams = dto.Quantity.Value * conversionFactor;
        }

        if (dto.ExpirationDate.HasValue)
        {
            item.ExpirationDate = DateTime.SpecifyKind(dto.ExpirationDate.Value, DateTimeKind.Utc);
        }

        await _db.SaveChangesAsync();
        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Inventory item updated successfully" };
    }

    public Task<GeneralResponse> DeleteInventoryItemAsync(Guid groupId, Guid id) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => DeleteInventoryItemCoreAsync(groupId, id));

    private async Task<GeneralResponse> DeleteInventoryItemCoreAsync(Guid groupId, Guid id)
    {
        var item = await _db.InventoryItems.FirstOrDefaultAsync(i => i.Id == id && i.GroupId == groupId);
        if (item is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Inventory item not found", ErrorCode = ApiErrors.Inventory.NotFound };

        _db.InventoryItems.Remove(item);
        _db.InventoryMealPlanAllocations.RemoveRange(await _db.InventoryMealPlanAllocations.Where(a => a.InventoryItemId == item.Id).ToListAsync());

        await _db.SaveChangesAsync();
        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Inventory item deleted successfully" };
    }

    public async Task<List<ShoppingItemDisplayDto>> GetAllShoppingListItemsAsync(Guid groupId, string baseUrl, string lang)
    {
        var items = await _db.ShoppingListItems
            .Where(i => i.GroupId == groupId)
            .Include(i => i.Ingredient).ThenInclude(i => i.ShoppingCategory)
            .Include(i => i.Ingredient).ThenInclude(i => i.BaseIngredient)
            .Include(i => i.Unit)
            .Include(i => i.ShoppingCategory)
            .Include(i => i.MealPlanIngredient).ThenInclude(mpi => mpi.MealPlan).ThenInclude(mp => mp.Recipe)
            .AsNoTracking()
            .ToListAsync();

        return items.AdaptWithLangAndBaseUrl<List<ShoppingItemDisplayDto>>(baseUrl, lang);
    }

    public async Task<GeneralResponse> CreateShoppingListItemAsync(Guid groupId, ShoppingItemCreateDto dto)
    {
        var ingredient = await _db.Ingredients.AsNoTracking().FirstOrDefaultAsync(i => i.Id == dto.IngredientId);
        if (ingredient is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Ingredient not found", ErrorCode = ApiErrors.ShoppingList.IngredientNotFound };

        if (!await _db.Units.AnyAsync(i => i.Id == dto.UnitId)) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Unit not found", ErrorCode = ApiErrors.ShoppingList.UnitNotFound };

        if (dto.QuantityInGrams <= 0 || dto.Quantity <= 0) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Quantity can't be 0", ErrorCode = ApiErrors.ShoppingList.InvalidQuantity };

        var shoppingCategoryId = dto.ShoppingCategoryId ?? ingredient.ShoppingCategoryId;

        var newItem = new ShoppingListItem
        {
            Id = Guid.NewGuid(),
            GroupId = groupId,
            IngredientId = dto.IngredientId,
            UnitId = dto.UnitId,
            Quantity = dto.Quantity,
            QuantityInGrams = dto.QuantityInGrams,
            ShoppingCategoryId = shoppingCategoryId,
            IsPurchased = false
        };

        _db.ShoppingListItems.Add(newItem);
        await _db.SaveChangesAsync();

        return new GeneralResponse { Successful = true, StatusCode = 201, Id = newItem.Id, Message = "Shopping item created successfully" };
    }

    public Task<GeneralResponse> DeleteShoppingListItemAsync(Guid groupId, Guid id) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => DeleteShoppingListItemCoreAsync(groupId, id));

    private async Task<GeneralResponse> DeleteShoppingListItemCoreAsync(Guid groupId, Guid id)
    {
        var item = await _db.ShoppingListItems.FirstOrDefaultAsync(i => i.Id == id && i.GroupId == groupId);
        if (item is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Shopping list item not found", ErrorCode = ApiErrors.ShoppingList.NotFound };

        _db.ShoppingListItems.Remove(item);
        await _db.SaveChangesAsync();

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Shopping item deleted successfully" };
    }

    public Task<GeneralResponse> ToggleShoppingListItemPurchasedAsync(Guid groupId, Guid id) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => ToggleShoppingListItemPurchasedCoreAsync(groupId, id));

    private async Task<GeneralResponse> ToggleShoppingListItemPurchasedCoreAsync(Guid groupId, Guid id)
    {
        var item = await _db.ShoppingListItems.FirstOrDefaultAsync(i => i.Id == id && i.GroupId == groupId);
        if (item is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Shopping list item not found", ErrorCode = ApiErrors.ShoppingList.NotFound };

        item.IsPurchased = !item.IsPurchased;
        await _db.SaveChangesAsync();

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Shopping item status toggled successfully" };
    }

    public Task<GeneralResponse> ConvertShoppingItemsToPantryAsync(Guid groupId, List<InventoryItemCreateDto> inventoryItems) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => ConvertShoppingItemsToPantryCoreAsync(groupId, inventoryItems));

    private async Task<GeneralResponse> ConvertShoppingItemsToPantryCoreAsync(Guid groupId, List<InventoryItemCreateDto> inventoryItems)
    {
        var shoppingItemIds = inventoryItems
            .Where(i => i.ShoppingListItemId.HasValue)
            .Select(i => i.ShoppingListItemId!.Value)
            .ToList();

        var shoppingItemsDb = await _db.ShoppingListItems
            .Where(i => i.GroupId == groupId && shoppingItemIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id);

        foreach (var item in inventoryItems)
        {
            if (!item.ShoppingListItemId.HasValue || !shoppingItemsDb.TryGetValue(item.ShoppingListItemId.Value, out var itemDb))
            {
                continue;
            }

            var itemId = Guid.NewGuid();

            var newInventoryItem = new InventoryItem
            {
                Id = itemId,
                GroupId = groupId,
                IngredientId = item.IngredientId,
                UnitId = item.UnitId,
                ExpirationDate = item.ExpirationDate.HasValue ? DateTime.SpecifyKind(item.ExpirationDate.Value, DateTimeKind.Utc) : null,
                Quantity = item.Quantity,
                QuantityInGrams = item.QuantityInGrams,
            };

            _db.InventoryItems.Add(newInventoryItem);

            if (itemDb.MealPlanIngredientId.HasValue)
            {
                _db.InventoryMealPlanAllocations.Add(new InventoryMealPlanAllocation
                {
                    Id = Guid.NewGuid(),
                    InventoryItemId = itemId,
                    MealPlanIngredientId = itemDb.MealPlanIngredientId.Value,
                    AllocatedQuantityInGrams = item.QuantityInGrams
                });
            }

            _db.ShoppingListItems.Remove(itemDb);
        }

        await _db.SaveChangesAsync();
        return new GeneralResponse { Successful = true, StatusCode = 201, Message = "Items successfully moved to pantry" };
    }
}
