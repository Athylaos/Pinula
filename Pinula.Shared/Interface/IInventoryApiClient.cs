using Pinula.Shared.DTOs;

namespace Pinula.Shared.Interface;

public interface IInventoryApiClient
{
    public Task<List<InventoryItemDisplayDto>> GetAllInventoryItemsAsync();
    public Task<GeneralResponse> CreateInventoryItemAsync(InventoryItemCreateDto dto);
    public Task<GeneralResponse> UpdateInventoryItemAsync(InventoryItemUpdateDto dto);
    public Task<GeneralResponse> DeleteInventoryItemAsync(Guid id);

    public Task<List<WaitingMealDto>> GetWaitingMealsAsync(Guid inventoryItemId);
    public Task<GeneralResponse> ReduceAllocationAsync(Guid id, AllocationUpdateDto dto);
    public Task<GeneralResponse> MoveAllocationAsync(Guid id, AllocationMoveDto dto);

    public Task<List<ShoppingItemDisplayDto>> GetAllShoppingItemsAsync();
    public Task<GeneralResponse> CreateShoppingItemAsync(ShoppingItemCreateDto dto);
    public Task<GeneralResponse> DeleteShoppingItemAsync(Guid id);
    public Task<GeneralResponse> SetShoppingItemsPurchasedAsync(ShoppingItemsPurchasedDto dto);

    public Task<GeneralResponse> AddShoppingListItemToPantry(List<InventoryItemCreateDto> dtos);
}
