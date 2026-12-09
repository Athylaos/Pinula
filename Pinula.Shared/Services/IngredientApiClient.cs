using Microsoft.Extensions.Logging;

using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Pinula.Shared.Services
{
    public class IngredientApiClient : IIngredientApiClient
    {
        private readonly HttpClient _httpClient;
        private readonly OFFService _offService;
        private readonly ILogger<IngredientApiClient> _logger;
        private readonly IUnitApiClient _unitApiClient;
        private readonly ILocalStorage _localStorage;
        private const string BaseUrl = "ingredients";

        public IngredientApiClient(HttpClient httpClient, ILogger<IngredientApiClient> logger, OFFService offservice, IUnitApiClient unitApiClient, ILocalStorage localStorage)
        {
            _httpClient = httpClient;
            _logger = logger;
            _offService = offservice;
            _unitApiClient = unitApiClient;
            _localStorage = localStorage;
        }

        public async Task<GeneralResponse> CreateIngredientAsync(IngredientCreateDto? ingredientDto, string? barcode, Stream? photoStream, string? photoName, string? contentType)
        {
            if (!string.IsNullOrWhiteSpace(barcode) && ingredientDto == null)
            {
                var allLocalUnits = await _unitApiClient.GetAllUnitsAsync();
                var defaultUnit = allLocalUnits.FirstOrDefault(u => u.Code.ToLower() == "g") ?? allLocalUnits.FirstOrDefault();
                if (defaultUnit == null) return InvalidDataResponse();

                ingredientDto = await _offService.GetFullIngredientDetailsAsync(barcode, defaultUnit.Id);
            }

            if (ingredientDto == null) return InvalidDataResponse();

            using var content = CreateIngredientContent(ingredientDto, photoStream, photoName, contentType);
            return await ApiRequest.SendAsync(() => _httpClient.PostAsync($"{BaseUrl}/create", content), _logger, "creating ingredient");
        }

        public async Task<List<IngredientPreviewDto>> GetFilteredIngredientPreviewsAsync(IngredientFilterParameters filter)
        {
            string languageCode = await _localStorage.GetStringAsync("culture") ?? "en";
            if (filter.Amount <= 0) filter.Amount = 20;

            var queryParams = new List<string>();

            if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
                queryParams.Add($"searchTerm={Uri.EscapeDataString(filter.SearchTerm)}");

            if (!string.IsNullOrWhiteSpace(filter.Barcode))
                queryParams.Add($"barcode={Uri.EscapeDataString(filter.Barcode)}");

            if (filter.Amount > 0)
                queryParams.Add($"amount={filter.Amount}");

            var queryString = queryParams.Count > 0 ? "?" + string.Join("&", queryParams) : "";
            var localUrl = $"{BaseUrl}/getFilteredPreviews{queryString}";

            var finalResults = new List<IngredientPreviewDto>();

            try
            {
                var localResponse = await _httpClient.GetFromJsonAsync<List<IngredientPreviewDto>>(localUrl);
                if (localResponse != null)
                {
                    finalResults.AddRange(localResponse);
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"Error fetching local ingredients: {ex.Message}");
            }

            /*
            int remainingAmount = filter.Amount - finalResults.Count;

            if (remainingAmount > 0)
            {
                try
                {
                    var allLocalUnits = await _unitService.GetAllUnitsAsync();

                    var offFilter = new IngredientFilterParameters
                    {
                        SearchTerm = filter.SearchTerm,
                        Barcode = filter.Barcode,
                        Amount = remainingAmount
                    };

                  var offResults = await _offService.SearchPreviewsAsync(offFilter, allLocalUnits, languageCode);

                    finalResults.AddRange(offResults);
                }
                catch (Exception ex)
                {
                    _logger.LogError($"Error fetching OFF ingredients: {ex.Message}");
                }
            }
            */

            // Taking ingredients from Open food facts is now disabled, might be reimplemented in the future (mostly for barcode scanning)
            return finalResults.Take(filter.Amount).ToList();
        }

        public async Task<List<AdminIngredientPreviewDto>> AdminGetIngredients(int amount, int skip)
        {
            try
            {
                var url = $"{BaseUrl}/getAdminPreviews?amount={amount}&skip={skip}";
                var response = await _httpClient.GetFromJsonAsync<List<AdminIngredientPreviewDto>>(url);
                if (response is null) return new List<AdminIngredientPreviewDto>();
                return response.ToList();

            }
            catch (Exception ex)
            {
                _logger.LogError($"Error fetching ingredients: {ex.Message}");
                return new List<AdminIngredientPreviewDto>();
            }

        }

        public async Task<AdminIngredientDisplayDto?> AdminGetIngredientDetailsAsync(Guid id)
        {
            try
            {
                var url = $"{BaseUrl}/getAdmin/{id}";
                var response = await _httpClient.GetFromJsonAsync<AdminIngredientDisplayDto>(url);
                if (response is null) return null;
                return response;

            }
            catch (Exception ex)
            {
                _logger.LogError($"Error fetching ingredients: {ex.Message}");
                return null;
            }
        }

        public async Task<GeneralResponse> AdminUpdateIngredientAsync(IngredientCreateDto ingredient, Stream? photoStream, string? photoName, string? contentType)
        {
            using var content = CreateIngredientContent(ingredient, photoStream, photoName, contentType);
            return await ApiRequest.SendAsync(() => _httpClient.PutAsync($"{BaseUrl}/updateAdmin", content), _logger, "updating ingredient");
        }

        public Task<GeneralResponse> DeleteIngredientAsync(Guid id) =>
            ApiRequest.SendAsync(() => _httpClient.DeleteAsync($"{BaseUrl}/deleteAdmin/{id}"), _logger, "deleting ingredient");

        public Task<ToggleBoolResponse> AdminToggleIngredientApprovalAsync(Guid id) =>
            ApiRequest.SendAsync<ToggleBoolResponse>(() => _httpClient.PostAsync($"{BaseUrl}/admin/toggleApproval/{id}", null), _logger, "toggling ingredient approval");

        public Task<ToggleBoolResponse> AdminToggleIngredientCheckedAsync(Guid id) =>
            ApiRequest.SendAsync<ToggleBoolResponse>(() => _httpClient.PostAsync($"{BaseUrl}/admin/toggleChecked/{id}", null), _logger, "toggling ingredient checked state");

        public async Task<List<ShoppingCategoryDisplayDto>> GetAllShoppingCategories()
        {
            try
            {
                var url = $"{BaseUrl}/shoppingCategories/getAll";
                var response = await _httpClient.GetFromJsonAsync<List<ShoppingCategoryDisplayDto>>(url);
                if (response is null) return new();
                return response;

            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error fetching categories");
                return new();
            }
        }

        private static GeneralResponse InvalidDataResponse() =>
            new() { StatusCode = 400, ErrorCode = ApiErrors.Ingredient.InvalidData };

        private static MultipartFormDataContent CreateIngredientContent(IngredientCreateDto ingredientDto, Stream? photoStream, string? photoName, string? contentType)
        {
            var content = new MultipartFormDataContent();
            content.Add(new StringContent(JsonSerializer.Serialize(ingredientDto), Encoding.UTF8, "application/json"), "ingredientData");

            if (photoStream is not null && !string.IsNullOrEmpty(photoName) && !string.IsNullOrEmpty(contentType))
            {
                var fileContent = new StreamContent(photoStream);
                fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                content.Add(fileContent, "image", photoName);
            }

            return content;
        }
    }
}
