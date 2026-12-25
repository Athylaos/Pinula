using System.Net.Http.Json;
using Pinula.Shared.Interface;
using Microsoft.Extensions.Logging;
using Pinula.Shared.DTOs;

namespace Pinula.Shared.Services;


public class InventoryApiClient : IInventoryApiClient
{
    private readonly HttpClient _httpClient;
    private readonly ILogger<InventoryApiClient> _logger;
    private const string BaseUrl = "inventory";

    public InventoryApiClient(HttpClient httpClient, ILogger<InventoryApiClient> logger)
    {
        _httpClient = httpClient;
        _logger = logger;
    }

    public async Task<List<InventoryItemDisplayDto>> GetAllInventoryItemsAsync()
    {
        try
        {
            var response = await _httpClient.GetAsync($"{BaseUrl}/getAll");

            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadFromJsonAsync<List<InventoryItemDisplayDto>>();
                return result ?? new();
            }

            var errorBody = await response.Content.ReadAsStringAsync();
            _logger.LogError("Failed to load inventory items. Status: {StatusCode}, Error: {Error}", response.StatusCode, errorBody);

            return new();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while loading inventory items");
            return new();
        }
    }

    public Task<GeneralResponse> CreateInventoryItemAsync(InventoryItemCreateDto dto) =>
        ApiRequest.SendAsync(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/create", dto), _logger, "creating inventory item");

    public Task<GeneralResponse> UpdateInventoryItemAsync(InventoryItemUpdateDto dto) =>
        ApiRequest.SendAsync(() => _httpClient.PutAsJsonAsync($"{BaseUrl}/update", dto), _logger, "updating inventory item");

    public Task<GeneralResponse> DeleteInventoryItemAsync(Guid id) =>
        ApiRequest.SendAsync(() => _httpClient.DeleteAsync($"{BaseUrl}/delete/{id}"), _logger, "deleting inventory item");

    public async Task<List<WaitingMealDto>> GetWaitingMealsAsync(Guid inventoryItemId)
    {
        try
        {
            return await _httpClient.GetFromJsonAsync<List<WaitingMealDto>>($"{BaseUrl}/{inventoryItemId}/waitingMeals") ?? [];
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Failed to load meals waiting for inventory item {InventoryItemId}", inventoryItemId);
            return [];
        }
    }

    public Task<GeneralResponse> ReduceAllocationAsync(Guid id, AllocationUpdateDto dto) =>
        ApiRequest.SendAsync(() => _httpClient.PutAsJsonAsync($"{BaseUrl}/allocations/{id}", dto), _logger, "reducing allocation");

    public Task<GeneralResponse> MoveAllocationAsync(Guid id, AllocationMoveDto dto) =>
        ApiRequest.SendAsync(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/allocations/{id}/move", dto), _logger, "moving allocation");

    public async Task<List<ShoppingItemDisplayDto>> GetAllShoppingItemsAsync()
    {
        try
        {
            var response = await _httpClient.GetAsync($"{BaseUrl}/shoppingListItems/getAll");

            if (response.IsSuccessStatusCode)
            {
                var result = await response.Content.ReadFromJsonAsync<List<ShoppingItemDisplayDto>>();
                return result ?? new();
            }

            var errorBody = await response.Content.ReadAsStringAsync();
            _logger.LogError("Failed to load shopping list items. Status: {StatusCode}, Error: {Error}", response.StatusCode, errorBody);

            return new();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Unexpected error while loading shopping list items");
            return new();
        }
    }

    public Task<GeneralResponse> CreateShoppingItemAsync(ShoppingItemCreateDto dto) =>
        ApiRequest.SendAsync(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/shoppingListItems/create", dto), _logger, "creating shopping list item");

    public Task<GeneralResponse> DeleteShoppingItemAsync(Guid id) =>
        ApiRequest.SendAsync(() => _httpClient.DeleteAsync($"{BaseUrl}/shoppingListItems/delete/{id}"), _logger, "deleting shopping list item");

    public Task<GeneralResponse> SetShoppingItemsPurchasedAsync(ShoppingItemsPurchasedDto dto) =>
        ApiRequest.SendAsync(() => _httpClient.PutAsJsonAsync($"{BaseUrl}/shoppingListItems/purchased", dto), _logger, "changing purchased status of shopping list items");

    public Task<GeneralResponse> AddShoppingListItemToPantry(List<InventoryItemCreateDto> dtos) =>
        ApiRequest.SendAsync(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/shoppingListItemsToPantry", dtos), _logger, "moving shopping list items to pantry");
}
