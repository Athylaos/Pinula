using Microsoft.Extensions.Logging;

using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

using System;
using System.Collections.Generic;
using System.Net.Http.Json;
using System.Text;

namespace Pinula.Shared.Services
{
    public class MealPlanApiClient : IMealPlanApiClient
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<MealPlanApiClient> _logger;
        private const string BaseUrl = "mealplan";

        public MealPlanApiClient(HttpClient httpClient, ILogger<MealPlanApiClient> logger)
        {
            _logger = logger;
            _httpClient = httpClient;
        }

        public async Task<MealPlanPreviewDto?> GetMealPlanAsync(Guid id)
        {
            try
            {
                var response = await _httpClient.GetFromJsonAsync<MealPlanPreviewDto>($"{BaseUrl}/get/{id}");
                return response ?? new();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error while getting meal plan: {ex.Message}");
                return null;
            }
        }

        public Task<GeneralResponse> AddRecipeToPlanAsync(MealPlanCreateDto dto) =>
            ApiRequest.SendAsync(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/add", dto), _logger, "adding recipe to plan");

        public async Task<List<MealPlanPreviewDto>?> GetMyGroupMealPlansAsync(DateTime fromDate, DateTime toDate)
        {
            try
            {
                var response = await _httpClient.GetFromJsonAsync<List<MealPlanPreviewDto>>($"{BaseUrl}/get?fromDate={fromDate:yyyy-MM-dd}&toDate={toDate:yyyy-MM-dd}");
                return response ?? new();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error while getting meal plans: {ex.Message}");
                return null;
            }

        }

        public Task<GeneralResponse> RemoveRecipeFromPlanAsync(Guid mealPlanId) =>
            ApiRequest.SendAsync(() => _httpClient.DeleteAsync($"{BaseUrl}/delete/{mealPlanId}"), _logger, "deleting meal plan");

        public Task<GeneralResponse> MarkAsCookedAsync(Guid id) =>
            ApiRequest.SendAsync(() => _httpClient.PostAsync($"{BaseUrl}/markAsCooked/{id}", null), _logger, "marking meal plan as cooked");

        public async Task<List<AllocationProposalDto>?> GetAllocationProposalAsync(Guid id)
        {
            try
            {
                var response = await _httpClient.GetFromJsonAsync<List<AllocationProposalDto>>($"{BaseUrl}/{id}/allocationProposal");
                return response ?? new();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error while getting allocation proposal: {ex.Message}");
                return null;
            }
        }

        public Task<GeneralResponse> ConfirmAllocationsAsync(Guid id, AllocationConfirmDto dto) =>
            ApiRequest.SendAsync(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/{id}/allocations", dto), _logger, "reserving stock for meal");

        public Task<GeneralResponse> CreateGroupAsync(GroupCreateDto dto) =>
            ApiRequest.SendAsync(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/group/create", dto), _logger, "creating group");

        public async Task<GeneralResponse> JoinGroupAsync(string code)
        {
            if (string.IsNullOrWhiteSpace(code))
                return new GeneralResponse { StatusCode = 400, ErrorCode = ApiErrors.Validation.RequiredFields };

            return await ApiRequest.SendAsync(() => _httpClient.PostAsync($"{BaseUrl}/group/join/{Uri.EscapeDataString(code.Trim())}", null), _logger, "joining group");
        }

        public async Task<GeneralResponse> RenameGroupAsync(string name)
        {
            if (string.IsNullOrWhiteSpace(name))
                return new GeneralResponse { StatusCode = 400, ErrorCode = ApiErrors.Validation.RequiredFields };

            return await ApiRequest.SendAsync(() => _httpClient.PostAsync($"{BaseUrl}/group/rename/{Uri.EscapeDataString(name.Trim())}", null), _logger, "renaming group");
        }

        public async Task<GroupDetailDto?> GetMyGroupAsync()
        {
            try
            {
                var response = await _httpClient.GetAsync($"{BaseUrl}/group/my");

                if (response.IsSuccessStatusCode) return await response.Content.ReadFromJsonAsync<GroupDetailDto>();

                var error = await response.Content.ReadAsStringAsync();
                _logger.LogInformation($"User group status: {response.StatusCode} error: {error}");
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error while getting user group: {ex.Message}");
                return null;
            }
        }

        public Task<GeneralResponse> LeaveGroupAsync() =>
            ApiRequest.SendAsync(() => _httpClient.PostAsync($"{BaseUrl}/group/leave", null), _logger, "leaving group");

        public async Task<List<UserDisplayDto>> GetMembersAsync()
        {
            try
            {
                var response = await _httpClient.GetFromJsonAsync<List<UserDisplayDto>>($"{BaseUrl}/group/members");

                return response ?? new();
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error while getting group members: {ex.Message}");
                return new();
            }
        }

        public Task<GeneralResponse> UpdateMealPlanAsync(MealPlanUpdateDto dto) =>
            ApiRequest.SendAsync(() => _httpClient.PutAsJsonAsync($"{BaseUrl}/update/{dto.Id}", dto), _logger, "updating meal plan");
    }
}
