using Microsoft.Extensions.Logging;

using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Interface;

using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Pinula.Shared.Services
{
    public class CategoryApiClient : ICategoryApiClient
    {

        private readonly HttpClient _httpClient;
        private readonly ILogger<CategoryApiClient> _logger;
        private const string BaseUrl = "categories";

        public CategoryApiClient(HttpClient httpClient, ILogger<CategoryApiClient> logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public async Task<List<CategoryDisplayDto>> GetAllCategoriesAsync()
        {
            try
            {
                var response = await _httpClient.GetAsync($"{BaseUrl}/getAll");
                if (response.IsSuccessStatusCode)
                {
                    return await response.Content.ReadFromJsonAsync<List<CategoryDisplayDto>>() ?? new();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"error while loading categories: {ex.Message}");
            }
            return new List<CategoryDisplayDto>();
        }

        public async Task<CategoryDisplayDto?> GetCategoryByIdAsync(Guid id)
        {
            try
            {
                var response = await _httpClient.GetAsync($"{BaseUrl}/get/{id}");
                if (response.IsSuccessStatusCode)
                {
                    return await response.Content.ReadFromJsonAsync<CategoryDisplayDto>();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"error while loading categories: {ex.Message}");
            }
            return null;
        }

        public async Task<GeneralResponse> CreateCategoryAsync(CategoryCreateDto dto, Stream? photoStream, string? photoName, string? contentType)
        {
            if (string.IsNullOrWhiteSpace(dto.Names.GetValueOrDefault("en")) || string.IsNullOrWhiteSpace(dto.Names.GetValueOrDefault("cs")))
                return new GeneralResponse { StatusCode = 400, ErrorCode = ApiErrors.Category.InvalidData };

            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(JsonSerializer.Serialize(dto), Encoding.UTF8, "application/json"), "categoryData");

            if (photoStream is not null && !string.IsNullOrEmpty(photoName) && !string.IsNullOrEmpty(contentType))
            {
                var fileContent = new StreamContent(photoStream);
                fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                content.Add(fileContent, "image", photoName);
            }

            return await ApiRequest.SendAsync(() => _httpClient.PostAsync($"{BaseUrl}/create", content), _logger, "creating category");
        }

        public Task<GeneralResponse> DeleteCategoryAsync(Guid id) =>
            ApiRequest.SendAsync(() => _httpClient.DeleteAsync($"{BaseUrl}/delete/{id}"), _logger, "deleting category");

        public async Task<List<AdminCategoryDisplayDto>> GetAllCategoriesAdminAsync()
        {
            try
            {
                var response = await _httpClient.GetAsync($"{BaseUrl}/getAllAdmin");
                if (response.IsSuccessStatusCode)
                {
                    return await response.Content.ReadFromJsonAsync<List<AdminCategoryDisplayDto>>() ?? new();
                }
            }
            catch (Exception ex)
            {
                _logger.LogError($"error while loading categories: {ex.Message}");
            }
            return new List<AdminCategoryDisplayDto>();
        }
    }
}
