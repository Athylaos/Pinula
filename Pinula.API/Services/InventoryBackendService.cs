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
    private const decimal MaxUnitRoundingGrams = 1;

    private readonly PinulaDbContext _db;
    private readonly ILogger<InventoryBackendService> _logger;
    private readonly IGroupLock _groupLock;
    private readonly IStockAllocationService _stockAllocation;

    public InventoryBackendService(PinulaDbContext db, ILogger<InventoryBackendService> logger, IGroupLock groupLock, IStockAllocationService stockAllocation)
    {
        _db = db;
        _logger = logger;
        _groupLock = groupLock;
        _stockAllocation = stockAllocation;
    }

    public async Task<(IResult AuthResult, Guid GroupId)> ValidateAuthUserInGroup(ClaimsPrincipal user)
    {
        var (authResult, _, groupDb) = await HelperFunctions.AuthUserInGroup(user, _db);
        return (authResult, groupDb?.Id ?? Guid.Empty);
    }

    public async Task<List<InventoryItemDisplayDto>> GetAllInventoryItemsAsync(Guid groupId, string baseUrl, string lang)
    {
        await ReleasePastReservationsAsync(groupId);

        var items = await _db.InventoryItems
            .Where(i => i.GroupId == groupId)
            .Include(i => i.Ingredient).ThenInclude(i => i.ShoppingCategory)
            .Include(i => i.Ingredient).ThenInclude(i => i.DefaultUnit)
            .Include(i => i.Ingredient).ThenInclude(i => i.BaseIngredient!).ThenInclude(b => b.ShoppingCategory)
            .Include(i => i.Ingredient).ThenInclude(i => i.BaseIngredient!).ThenInclude(b => b.DefaultUnit)
            .Include(i => i.Ingredient).ThenInclude(i => i.BaseIngredient!).ThenInclude(b => b.IngredientUnits.Where(u => u.UnitId == u.Ingredient.DefaultUnitId)).ThenInclude(u => u.Unit)
            .Include(i => i.Ingredient).ThenInclude(i => i.IngredientUnits).ThenInclude(i => i.Unit)
            .Include(i => i.Unit)
            .Include(i => i.Allocations).ThenInclude(a => a.MealPlanIngredient).ThenInclude(i => i.MealPlan).ThenInclude(m => m.Recipe)
            .AsNoTracking()
            .ToListAsync();

        return items.AdaptWithLangAndBaseUrl<List<InventoryItemDisplayDto>>(baseUrl, lang);
    }

    private async Task ReleasePastReservationsAsync(Guid groupId)
    {
        if (!await _stockAllocation.HasPastReservationsAsync(groupId)) return;

        await _db.ExecuteLockedAsync(_groupLock, groupId, async () =>
        {
            await _stockAllocation.ReleasePastReservationsAsync(groupId);
            return true;
        });
    }

    public Task<GeneralResponse> CreateInventoryItemAsync(Guid groupId, InventoryItemCreateDto dto) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => CreateInventoryItemCoreAsync(groupId, dto));

    private async Task<GeneralResponse> CreateInventoryItemCoreAsync(Guid groupId, InventoryItemCreateDto dto)
    {
        var (newItems, error) = await BuildInventoryItemsAsync(groupId, [dto], allowDeletedIngredients: false);
        if (error is not null) return error;

        var newItem = newItems.Single();
        _db.InventoryItems.Add(newItem);
        await _db.SaveChangesAsync();
        await _stockAllocation.CoverShortfallsAsync(groupId, [newItem.Id]);

        return new GeneralResponse { Successful = true, StatusCode = 201, Id = newItem.Id, Message = "Inventory item created successfully" };
    }

    private async Task<(List<InventoryItem> Items, GeneralResponse? Error)> BuildInventoryItemsAsync(Guid groupId, IReadOnlyCollection<InventoryItemCreateDto> dtos, bool allowDeletedIngredients)
    {
        var ingredientIds = dtos.Select(d => d.IngredientId).Distinct().ToList();
        var existingIngredientsCount = await _db.Ingredients.CountAsync(i => ingredientIds.Contains(i.Id) && (allowDeletedIngredients || !i.IsDeleted));
        if (existingIngredientsCount != ingredientIds.Count) return ([], new GeneralResponse { Successful = false, StatusCode = 404, Message = "Ingredient not found", ErrorCode = ApiErrors.Inventory.IngredientNotFound });

        var conversionFactors = await _db.GetConversionFactorsAsync(dtos.Select(d => (d.IngredientId, d.UnitId)).ToList());
        var items = new List<InventoryItem>();

        foreach (var dto in dtos)
        {
            var conversionFactor = conversionFactors.GetValueOrDefault((dto.IngredientId, dto.UnitId));
            if (conversionFactor <= 0) return ([], new GeneralResponse { Successful = false, StatusCode = 404, Message = "Unit not found for ingredient", ErrorCode = ApiErrors.Inventory.UnitNotFound });

            var quantity = dto.Quantity.RoundQuantity();
            var quantityInGrams = (dto.Quantity * conversionFactor).RoundQuantity();
            if (quantity <= 0 || quantityInGrams <= 0) return ([], new GeneralResponse { Successful = false, StatusCode = 400, Message = "Quantity must be greater than 0", ErrorCode = ApiErrors.Inventory.InvalidQuantity });

            items.Add(new InventoryItem
            {
                Id = Guid.NewGuid(),
                GroupId = groupId,
                IngredientId = dto.IngredientId,
                UnitId = dto.UnitId,
                Quantity = quantity,
                QuantityInGrams = quantityInGrams,
                ExpirationDate = dto.ExpirationDate.HasValue ? DateTime.SpecifyKind(dto.ExpirationDate.Value, DateTimeKind.Utc) : null
            });
        }

        return (items, null);
    }

    public Task<GeneralResponse> UpdateInventoryItemAsync(Guid groupId, InventoryItemUpdateDto dto) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => UpdateInventoryItemCoreAsync(groupId, dto));

    private async Task<GeneralResponse> UpdateInventoryItemCoreAsync(Guid groupId, InventoryItemUpdateDto dto)
    {
        if (dto.SetAsideGrams < 0) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Quantity cannot be negative", ErrorCode = ApiErrors.Inventory.InvalidQuantity };

        var item = await _db.InventoryItems.Include(i => i.Allocations).FirstOrDefaultAsync(i => i.Id == dto.Id && i.GroupId == groupId);
        if (item is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Inventory item not found", ErrorCode = ApiErrors.Inventory.NotFound };

        var originalGrams = item.QuantityInGrams;
        var originalSetAsideGrams = item.SetAsideGrams;

        var unitId = dto.UnitId ?? item.UnitId;
        var isUnitChanged = unitId != item.UnitId;

        if (dto.Quantity.HasValue)
        {
            var quantity = dto.Quantity.Value.RoundQuantity();
            if (quantity <= 0) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Quantity must be greater than 0", ErrorCode = ApiErrors.Inventory.InvalidQuantity };

            if (quantity != item.Quantity || isUnitChanged)
            {
                var conversionFactors = await _db.GetConversionFactorsAsync([(item.IngredientId, unitId)]);
                var conversionFactor = conversionFactors.GetValueOrDefault((item.IngredientId, unitId));

                if (conversionFactor <= 0 && !isUnitChanged && item.Quantity > 0) conversionFactor = item.QuantityInGrams / item.Quantity;
                if (conversionFactor <= 0) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Unit not found for ingredient", ErrorCode = ApiErrors.Inventory.UnitNotFound };

                var quantityInGrams = (dto.Quantity.Value * conversionFactor).RoundQuantity();
                if (quantityInGrams <= 0) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Quantity must be greater than 0", ErrorCode = ApiErrors.Inventory.InvalidQuantity };

                var isRoundingOnly = isUnitChanged && Math.Abs(quantityInGrams - item.QuantityInGrams) < MaxUnitRoundingGrams;

                item.UnitId = unitId;
                item.Quantity = quantity;
                if (!isRoundingOnly) item.QuantityInGrams = quantityInGrams;
            }
        }

        if (dto.ClearExpirationDate)
        {
            item.ExpirationDate = null;
        }
        else if (dto.ExpirationDate.HasValue)
        {
            item.ExpirationDate = DateTime.SpecifyKind(dto.ExpirationDate.Value, DateTimeKind.Utc);
        }

        if (item.QuantityInGrams < originalGrams)
            item.SetAsideGrams = Math.Max(item.SetAsideGrams - (originalGrams - item.QuantityInGrams), 0);

        if (item.QuantityInGrams != originalGrams) await _stockAllocation.ReleaseExcessAsync(groupId, item, item.QuantityInGrams - item.SetAsideGrams);

        await _db.SaveChangesAsync();

        if (dto.SetAsideGrams.HasValue)
        {
            item.SetAsideGrams = Math.Min(dto.SetAsideGrams.Value.RoundQuantity(), item.UnreservedGrams());
            await _db.SaveChangesAsync();
        }

        if (item.QuantityInGrams > originalGrams || dto.SetAsideGrams < originalSetAsideGrams) await _stockAllocation.CoverShortfallsAsync(groupId, [item.Id]);

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Inventory item updated successfully" };
    }

    public Task<GeneralResponse> DeleteInventoryItemAsync(Guid groupId, Guid id) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => DeleteInventoryItemCoreAsync(groupId, id));

    private async Task<GeneralResponse> DeleteInventoryItemCoreAsync(Guid groupId, Guid id)
    {
        var item = await _db.InventoryItems.FirstOrDefaultAsync(i => i.Id == id && i.GroupId == groupId);
        if (item is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Inventory item not found", ErrorCode = ApiErrors.Inventory.NotFound };

        await _stockAllocation.ReleaseExcessAsync(groupId, item, 0);
        _db.InventoryItems.Remove(item);

        await _db.SaveChangesAsync();
        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Inventory item deleted successfully" };
    }

    public async Task<List<ShoppingItemDisplayDto>> GetAllShoppingListItemsAsync(Guid groupId, string baseUrl, string lang)
    {
        await ReleasePastReservationsAsync(groupId);

        var items = await _db.ShoppingListItems
            .Where(i => i.GroupId == groupId)
            .Include(i => i.Ingredient).ThenInclude(i => i.ShoppingCategory)
            .Include(i => i.Ingredient).ThenInclude(i => i.DefaultUnit)
            .Include(i => i.Ingredient).ThenInclude(i => i.IngredientUnits.Where(u => u.UnitId == u.Ingredient.DefaultUnitId)).ThenInclude(u => u.Unit)
            .Include(i => i.Ingredient).ThenInclude(i => i.BaseIngredient!).ThenInclude(b => b.ShoppingCategory)
            .Include(i => i.Ingredient).ThenInclude(i => i.BaseIngredient!).ThenInclude(b => b.DefaultUnit)
            .Include(i => i.Ingredient).ThenInclude(i => i.BaseIngredient!).ThenInclude(b => b.IngredientUnits.Where(u => u.UnitId == u.Ingredient.DefaultUnitId)).ThenInclude(u => u.Unit)
            .Include(i => i.Unit)
            .Include(i => i.ShoppingCategory)
            .Include(i => i.MealPlanIngredient).ThenInclude(mpi => mpi.MealPlan).ThenInclude(mp => mp.Recipe)
            .AsNoTracking()
            .ToListAsync();

        return items.AdaptWithLangAndBaseUrl<List<ShoppingItemDisplayDto>>(baseUrl, lang);
    }

    public async Task<GeneralResponse> CreateShoppingListItemAsync(Guid groupId, ShoppingItemCreateDto dto)
    {
        var ingredient = await _db.Ingredients.AsNoTracking().FirstOrDefaultAsync(i => i.Id == dto.IngredientId && !i.IsDeleted);
        if (ingredient is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Ingredient not found", ErrorCode = ApiErrors.ShoppingList.IngredientNotFound };

        var conversionFactors = await _db.GetConversionFactorsAsync([(dto.IngredientId, dto.UnitId)]);
        var conversionFactor = conversionFactors.GetValueOrDefault((dto.IngredientId, dto.UnitId));
        if (conversionFactor <= 0) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Unit not found for ingredient", ErrorCode = ApiErrors.ShoppingList.UnitNotFound };

        var quantity = dto.Quantity.RoundQuantity();
        var quantityInGrams = (dto.Quantity * conversionFactor).RoundQuantity();
        if (quantity <= 0 || quantityInGrams <= 0) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Quantity must be greater than 0", ErrorCode = ApiErrors.ShoppingList.InvalidQuantity };

        var shoppingCategoryId = dto.ShoppingCategoryId ?? ingredient.ShoppingCategoryId;

        var newItem = new ShoppingListItem
        {
            Id = Guid.NewGuid(),
            GroupId = groupId,
            IngredientId = dto.IngredientId,
            UnitId = dto.UnitId,
            Quantity = quantity,
            QuantityInGrams = quantityInGrams,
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

    public Task<GeneralResponse> SetShoppingListItemsPurchasedAsync(Guid groupId, ShoppingItemsPurchasedDto dto) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => SetShoppingListItemsPurchasedCoreAsync(groupId, dto));

    private async Task<GeneralResponse> SetShoppingListItemsPurchasedCoreAsync(Guid groupId, ShoppingItemsPurchasedDto dto)
    {
        var items = await _db.ShoppingListItems.Where(i => i.GroupId == groupId && dto.Ids.Contains(i.Id)).ToListAsync();
        if (items.Count == 0) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Shopping list item not found", ErrorCode = ApiErrors.ShoppingList.NotFound };

        foreach (var item in items) item.IsPurchased = dto.IsPurchased;
        await _db.SaveChangesAsync();

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Shopping items updated successfully" };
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

        var itemsToMove = inventoryItems
            .Where(i => i.ShoppingListItemId.HasValue && shoppingItemsDb.ContainsKey(i.ShoppingListItemId.Value))
            .ToList();

        var (newItems, error) = await BuildInventoryItemsAsync(groupId, itemsToMove, allowDeletedIngredients: true);
        if (error is not null) return error;

        var movedStock = new List<MovedStock>();

        foreach (var (dto, newItem) in itemsToMove.Zip(newItems))
        {
            var shoppingItem = shoppingItemsDb[dto.ShoppingListItemId!.Value];

            _db.InventoryItems.Add(newItem);

            if (shoppingItem.MealPlanIngredientId.HasValue) movedStock.Add(new MovedStock(newItem, shoppingItem.MealPlanIngredientId.Value));

            _db.ShoppingListItems.Remove(shoppingItem);
        }

        await _stockAllocation.AllocateMovedStockAsync(movedStock);
        await _db.SaveChangesAsync();
        await _stockAllocation.CoverShortfallsAsync(groupId, newItems.Select(i => i.Id).ToList());

        return new GeneralResponse { Successful = true, StatusCode = 201, Message = "Items successfully moved to pantry" };
    }
}
