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
    private readonly TimeProvider _timeProvider;
    private readonly IGroupLock _groupLock;

    public InventoryBackendService(PinulaDbContext db, ILogger<InventoryBackendService> logger, TimeProvider timeProvider, IGroupLock groupLock)
    {
        _db = db;
        _logger = logger;
        _timeProvider = timeProvider;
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

    public Task<GeneralResponse> CreateInventoryItemAsync(Guid groupId, InventoryItemCreateDto dto) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => CreateInventoryItemCoreAsync(groupId, dto));

    private async Task<GeneralResponse> CreateInventoryItemCoreAsync(Guid groupId, InventoryItemCreateDto dto)
    {
        var (newItems, error) = await BuildInventoryItemsAsync(groupId, [dto]);
        if (error is not null) return error;

        var newItem = newItems.Single();
        _db.InventoryItems.Add(newItem);
        await _db.SaveChangesAsync();
        await CoverShortfallsAsync(groupId, newItems);

        return new GeneralResponse { Successful = true, StatusCode = 201, Id = newItem.Id, Message = "Inventory item created successfully" };
    }

    private async Task<(List<InventoryItem> Items, GeneralResponse? Error)> BuildInventoryItemsAsync(Guid groupId, IReadOnlyCollection<InventoryItemCreateDto> dtos)
    {
        var ingredientIds = dtos.Select(d => d.IngredientId).Distinct().ToList();
        var existingIngredientsCount = await _db.Ingredients.CountAsync(i => ingredientIds.Contains(i.Id));
        if (existingIngredientsCount != ingredientIds.Count) return ([], new GeneralResponse { Successful = false, StatusCode = 404, Message = "Ingredient not found", ErrorCode = ApiErrors.Inventory.IngredientNotFound });

        var conversionFactors = await _db.GetConversionFactorsAsync(dtos.Select(d => (d.IngredientId, d.UnitId)).ToList());
        var items = new List<InventoryItem>();

        foreach (var dto in dtos)
        {
            var conversionFactor = conversionFactors.GetValueOrDefault((dto.IngredientId, dto.UnitId));
            if (conversionFactor <= 0) return ([], new GeneralResponse { Successful = false, StatusCode = 404, Message = "Unit not found for ingredient", ErrorCode = ApiErrors.Inventory.UnitNotFound });

            var quantity = RoundQuantity(dto.Quantity);
            var quantityInGrams = RoundQuantity(dto.Quantity * conversionFactor);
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

    private async Task CoverShortfallsAsync(Guid groupId, IReadOnlyCollection<InventoryItem> items)
    {
        if (items.Count == 0) return;

        var stockIngredientIds = items.Select(i => i.IngredientId).Distinct().ToList();
        var baseIngredientIds = await _db.Ingredients
            .Where(i => stockIngredientIds.Contains(i.Id))
            .ToDictionaryAsync(i => i.Id, i => i.BaseIngredientId);

        var coveredIngredientIds = stockIngredientIds
            .Concat(baseIngredientIds.Values.OfType<Guid>())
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

        var allocator = new FefoAllocator(items, timeProvider: _timeProvider);

        foreach (var shoppingItem in shoppingItems)
        {
            var candidates = items
                .Where(i => i.IngredientId == shoppingItem.IngredientId || baseIngredientIds[i.IngredientId] == shoppingItem.IngredientId)
                .ToList();

            var outcome = allocator.Allocate(shoppingItem.MealPlanIngredientId!.Value, candidates, shoppingItem.QuantityInGrams);
            if (outcome.Allocations.Count == 0) continue;

            _db.InventoryMealPlanAllocations.AddRange(outcome.Allocations);

            var remainingQuantity = RoundQuantity(shoppingItem.Quantity * outcome.ShortfallGrams / shoppingItem.QuantityInGrams);
            var remainingGrams = RoundQuantity(outcome.ShortfallGrams);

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

    private static decimal RoundQuantity(decimal quantity) => Math.Round(quantity, 3, MidpointRounding.AwayFromZero);

    public Task<GeneralResponse> UpdateInventoryItemAsync(Guid groupId, InventoryItemUpdateDto dto) =>
        _db.ExecuteLockedAsync(_groupLock, groupId, () => UpdateInventoryItemCoreAsync(groupId, dto));

    private async Task<GeneralResponse> UpdateInventoryItemCoreAsync(Guid groupId, InventoryItemUpdateDto dto)
    {
        var item = await _db.InventoryItems.Include(i => i.Allocations).FirstOrDefaultAsync(i => i.Id == dto.Id && i.GroupId == groupId);
        if (item is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Inventory item not found", ErrorCode = ApiErrors.Inventory.NotFound };

        var originalGrams = item.QuantityInGrams;

        if (dto.Quantity.HasValue)
        {
            var quantity = RoundQuantity(dto.Quantity.Value);
            if (quantity <= 0) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Quantity must be greater than 0", ErrorCode = ApiErrors.Inventory.InvalidQuantity };

            if (quantity != item.Quantity)
            {
                var conversionFactors = await _db.GetConversionFactorsAsync([(item.IngredientId, item.UnitId)]);
                var conversionFactor = conversionFactors.GetValueOrDefault((item.IngredientId, item.UnitId));

                if (conversionFactor <= 0 && item.Quantity > 0) conversionFactor = item.QuantityInGrams / item.Quantity;
                if (conversionFactor <= 0) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Unit not found for ingredient", ErrorCode = ApiErrors.Inventory.UnitNotFound };

                var quantityInGrams = RoundQuantity(dto.Quantity.Value * conversionFactor);
                if (quantityInGrams <= 0) return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Quantity must be greater than 0", ErrorCode = ApiErrors.Inventory.InvalidQuantity };

                item.Quantity = quantity;
                item.QuantityInGrams = quantityInGrams;
            }
        }

        if (dto.ExpirationDate.HasValue)
        {
            item.ExpirationDate = DateTime.SpecifyKind(dto.ExpirationDate.Value, DateTimeKind.Utc);
        }

        await _db.SaveChangesAsync();
        if (item.QuantityInGrams > originalGrams) await CoverShortfallsAsync(groupId, [item]);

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

        var conversionFactors = await _db.GetConversionFactorsAsync([(dto.IngredientId, dto.UnitId)]);
        var conversionFactor = conversionFactors.GetValueOrDefault((dto.IngredientId, dto.UnitId));
        if (conversionFactor <= 0) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Unit not found for ingredient", ErrorCode = ApiErrors.ShoppingList.UnitNotFound };

        var quantity = RoundQuantity(dto.Quantity);
        var quantityInGrams = RoundQuantity(dto.Quantity * conversionFactor);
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

        var itemsToMove = inventoryItems
            .Where(i => i.ShoppingListItemId.HasValue && shoppingItemsDb.ContainsKey(i.ShoppingListItemId.Value))
            .ToList();

        var (newItems, error) = await BuildInventoryItemsAsync(groupId, itemsToMove);
        if (error is not null) return error;

        foreach (var (dto, newItem) in itemsToMove.Zip(newItems))
        {
            var shoppingItem = shoppingItemsDb[dto.ShoppingListItemId!.Value];

            _db.InventoryItems.Add(newItem);

            if (shoppingItem.MealPlanIngredientId.HasValue)
            {
                _db.InventoryMealPlanAllocations.Add(new InventoryMealPlanAllocation
                {
                    Id = Guid.NewGuid(),
                    InventoryItemId = newItem.Id,
                    MealPlanIngredientId = shoppingItem.MealPlanIngredientId.Value,
                    AllocatedQuantityInGrams = newItem.QuantityInGrams
                });
            }

            _db.ShoppingListItems.Remove(shoppingItem);
        }

        await _db.SaveChangesAsync();
        await CoverShortfallsAsync(groupId, newItems);

        return new GeneralResponse { Successful = true, StatusCode = 201, Message = "Items successfully moved to pantry" };
    }
}
