using Microsoft.Extensions.Logging;
using Pinula.Shared.Interface;
using Pinula.Shared.DTOs;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Pinula.Shared.Services
{
    public class RecipeApiClient : IRecipeApiClient
    {
        private readonly HttpClient _httpClient;
        private readonly ILogger<RecipeApiClient> _logger;
        private const string BaseUrl = "recipes";

        public RecipeApiClient(HttpClient httpClient, ILogger<RecipeApiClient> logger)
        {
            _httpClient = httpClient;
            _logger = logger;
        }

        public async Task<List<RecipePreviewDto>> GetFilteredRecipePreviewsAsync(RecipeFilterParameters filter, CancellationToken? ct = null)
        {
            try
            {
                var url = $"{BaseUrl}/getPreviews/filtered?" +
                          $"amount={filter.Amount}" +
                          $"&skip={filter.Skip}" +
                          $"&onlyFavorites={filter.OnlyFavorites.ToString().ToLower()}" +
                          $"&onlyMine={filter.OnlyMine.ToString().ToLower()}" +
                          $"&sort={(int)filter.Sort}" +
                          $"&sortDescending={filter.SortDescending.ToString().ToLower()}" +
                          $"&includeUnapproved={filter.IncludeUnapproved.ToString().ToLower()}" +
                          $"&includeAdminData={filter.IncludeAdminData.ToString().ToLower()}";

                if (!string.IsNullOrEmpty(filter.SearchTerm)) url += $"&searchTerm={Uri.EscapeDataString(filter.SearchTerm)}";
                if (filter.CategoryId.HasValue) url += $"&categoryId={filter.CategoryId}";
                if (filter.MinRating.HasValue) url += $"&minRating={filter.MinRating}";
                if (filter.MaxCookingTime.HasValue) url += $"&maxCookingTime={filter.MaxCookingTime}";
                if (filter.MaxDifficulty.HasValue) url += $"&maxDifficulty={filter.MaxDifficulty}";
                if (filter.MaxCalories.HasValue) url += $"&maxCalories={filter.MaxCalories}";

                var response = await _httpClient.GetFromJsonAsync<List<RecipePreviewDto>>(url, ct ?? CancellationToken.None);
                return response ?? new List<RecipePreviewDto>();
            }
            catch (OperationCanceledException)
            {
                _logger.LogWarning("GetFilteredRecipePreviewsAsync was cancelled by user.");
                return new List<RecipePreviewDto>();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while fetching filtered recipe previews.");
                return new List<RecipePreviewDto>();
            }
        }

        public async Task<RecipeDetailsDto?> GetRecipeDetailsAsync(Guid recipeId)
        {
            try
            {
                return await _httpClient.GetFromJsonAsync<RecipeDetailsDto>($"{BaseUrl}/getRecipeDetails/{recipeId}");
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while loading recipe details for {RecipeId}", recipeId);
                return null;
            }
        }

        public async Task<GeneralResponse> SaveRecipeAsync(RecipeCreateDto createDto, Stream? photoStream, string? photoName, string? contentType)
        {
            using var content = CreateRecipeContent(createDto, photoStream, photoName, contentType);
            return await ApiRequest.SendAsync(() => _httpClient.PostAsync($"{BaseUrl}/create", content), _logger, "creating recipe");
        }

        public async Task<GeneralResponse> UpdateRecipeAsync(RecipeCreateDto createDto, Guid recipeId, Stream? photoStream, string? photoName, string? contentType)
        {
            using var content = CreateRecipeContent(createDto, photoStream, photoName, contentType);
            return await ApiRequest.SendAsync(() => _httpClient.PutAsync($"{BaseUrl}/update/{recipeId}", content), _logger, "updating recipe");
        }

        public Task<GeneralResponse> DeleteRecipeAsync(Guid id) =>
            ApiRequest.SendAsync(() => _httpClient.DeleteAsync($"{BaseUrl}/delete/{id}"), _logger, "deleting recipe");

        public Task<ToggleFavoriteResponse> ChangeFavoriteAsync(Guid recipeId) =>
            ApiRequest.SendAsync<ToggleFavoriteResponse>(() => _httpClient.PostAsync($"{BaseUrl}/toggleFavorite/{recipeId}", null), _logger, "toggling favorite recipe");

        public Task<CommentPostResponse> PostCommentAsync(CommentCreateDto comment) =>
            ApiRequest.SendAsync<CommentPostResponse>(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/postComment", comment), _logger, "posting comment");

        public Task<CommentDeleteResponse> UpdateCommentAsync(CommentCreateDto comment) =>
            ApiRequest.SendAsync<CommentDeleteResponse>(() => _httpClient.PutAsJsonAsync($"{BaseUrl}/updateComment/{comment.Id}", comment), _logger, "updating comment");

        public Task<CommentDeleteResponse> DeleteCommentAsync(Guid commentId) =>
            ApiRequest.SendAsync<CommentDeleteResponse>(() => _httpClient.DeleteAsync($"{BaseUrl}/deleteComment/{commentId}"), _logger, "deleting comment");

        public async Task<List<AdminCommentDto>> GetAdminCommentsAsync()
        {
            try
            {
                var comments = await _httpClient.GetFromJsonAsync<List<AdminCommentDto>>($"{BaseUrl}/admin/allComments");
                return comments ?? new List<AdminCommentDto>();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while fetching admin comments");
                return new List<AdminCommentDto>();
            }
        }

        public async Task<GeneralResponse> AdminPublishRecipeAsync(Guid recipeId, Stream photoStream, string photoName, string contentType)
        {
            using var content = new MultipartFormDataContent { { CreatePhotoContent(photoStream, contentType), "image", photoName } };
            return await ApiRequest.SendAsync(() => _httpClient.PostAsync($"{BaseUrl}/admin/publish/{recipeId}", content), _logger, "publishing recipe");
        }

        public Task<ToggleBoolResponse> AdminToggleRecipeApprovalAsync(Guid recipeId) =>
            ApiRequest.SendAsync<ToggleBoolResponse>(() => _httpClient.PostAsync($"{BaseUrl}/admin/toggleApproval/{recipeId}", null), _logger, "toggling recipe approval");

        public Task<ToggleBoolResponse> AdminToggleRecipeCheckedAsync(Guid recipeId) =>
            ApiRequest.SendAsync<ToggleBoolResponse>(() => _httpClient.PostAsync($"{BaseUrl}/admin/toggleChecked/{recipeId}", null), _logger, "toggling recipe checked state");

        public Task<GeneralResponse> AdminToggleCommentApprovalAsync(Guid commentId) =>
            ApiRequest.SendAsync(() => _httpClient.PostAsync($"{BaseUrl}/admin/toggleCommentApproval/{commentId}", null), _logger, "toggling comment approval");

        private static MultipartFormDataContent CreateRecipeContent(RecipeCreateDto createDto, Stream? photoStream, string? photoName, string? contentType)
        {
            var content = new MultipartFormDataContent();
            content.Add(new StringContent(JsonSerializer.Serialize(createDto), Encoding.UTF8, "application/json"), "recipeData");

            if (photoStream is not null && photoName is not null && contentType is not null)
            {
                content.Add(CreatePhotoContent(photoStream, contentType), "image", photoName);
            }

            return content;
        }

        private static StreamContent CreatePhotoContent(Stream photoStream, string contentType)
        {
            var content = new StreamContent(photoStream);
            content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
            return content;
        }
    }
}
