using Microsoft.Extensions.Logging;
using Pinula.Shared.Interface;
using Pinula.Shared.DTOs;
using Pinula.Shared.Constants;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;

namespace Pinula.Shared.Services
{
    public class UserApiClient : IUserApiClient
    {
        private readonly HttpClient _httpClient;
        private readonly ILocalStorage _tokenStorage;
        private readonly ILogger<UserApiClient> _logger;
        private const string BaseUrl = "users";

        public UserApiClient(HttpClient httpClient, ILocalStorage tokenStorage, ILogger<UserApiClient> logger)
        {
            _httpClient = httpClient;
            _tokenStorage = tokenStorage;
            _logger = logger;
        }

        public Task<GeneralResponse> ChangePasswordAsync(PasswordChangeDto passwordDto) =>
            ApiRequest.SendAsync(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/changePassword", passwordDto), _logger, "changing password");

        public async Task<UserDisplayDto?> GetCurrentUserAsync()
        {
            try
            {
                var response = await _httpClient.GetAsync($"{BaseUrl}/getMe");
                if (response.StatusCode == HttpStatusCode.Unauthorized) return null;
                if (response.IsSuccessStatusCode) return await response.Content.ReadFromJsonAsync<UserDisplayDto>();
                return null;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting current user");
                return null;
            }
        }

        public async Task<UserDisplayDto?> GetUserByIdAsync(Guid userId)
        {
            try
            {
                var response = await _httpClient.GetAsync($"{BaseUrl}/getUserDisplay/{userId}");
                if (response.StatusCode == HttpStatusCode.NotFound) return null;
                response.EnsureSuccessStatusCode();
                return await response.Content.ReadFromJsonAsync<UserDisplayDto>();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error getting user by id");
                return null;
            }
        }

        public async Task<bool> IsUserLoggedInAsync()
        {
            if (string.IsNullOrEmpty(await _tokenStorage.GetTokenAsync())) return false;
            try
            {
                var result = await _httpClient.GetAsync($"{BaseUrl}/verifyToken");
                return result.IsSuccessStatusCode;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error verifying auth token");
                return false;
            }
        }

        public async Task<LoginResponse> LoginAsync(UserLoginDto loginDto)
        {
            var result = await ApiRequest.SendAsync<LoginResponse>(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/login", loginDto), _logger, "logging in");

            if (result.Successful)
                await _tokenStorage.SaveTokenAsync(result.Token);

            return result;
        }

        public Task Logout() => _tokenStorage.RemoveTokenAsync();

        public async Task<GeneralResponse> RegisterAsync(UserRegistrationDto userDto)
        {
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            return await ApiRequest.SendAsync(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/register", userDto, cts.Token), _logger, "registering user");
        }

        public async Task<GeneralResponse> UpdateUserAsync(UserUpdateDto? userUpdateDto, Stream? photoStream, string? photoName, string? contentType)
        {
            if (userUpdateDto is null)
                return new GeneralResponse { StatusCode = 400, ErrorCode = ApiErrors.Http.BadRequest };

            using var content = new MultipartFormDataContent();
            content.Add(new StringContent(JsonSerializer.Serialize(userUpdateDto), Encoding.UTF8, "application/json"), "userData");

            if (photoStream is not null && !string.IsNullOrEmpty(photoName) && !string.IsNullOrEmpty(contentType))
            {
                var fileContent = new StreamContent(photoStream);
                fileContent.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(contentType);
                content.Add(fileContent, "image", photoName);
            }

            return await ApiRequest.SendAsync(() => _httpClient.PutAsync($"{BaseUrl}/update", content), _logger, "updating user");
        }

        public async Task<List<AdminUserDisplayDto>> AdminGetAllUsersAsync()
        {
            try
            {
                var response = await _httpClient.GetFromJsonAsync<List<AdminUserDisplayDto>>($"{BaseUrl}/admin/all");
                return response ?? new List<AdminUserDisplayDto>();
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "Error while getting users");
                return new List<AdminUserDisplayDto>();
            }
        }

        public Task<GeneralResponse> AdminChangePasswordAsync(Guid userId, string newPassword) =>
            ApiRequest.SendAsync(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/admin/changePassword", new AdminPasswordChangeDto { UserId = userId, NewPassword = newPassword }), _logger, "changing user password as admin");

        public Task<ToggleBoolResponse> AdminToggleCommentPermissionAsync(Guid userId) =>
            ApiRequest.SendAsync<ToggleBoolResponse>(() => _httpClient.PostAsync($"{BaseUrl}/admin/toggleCommentPermission/{userId}", null), _logger, "toggling comment permission");

        public Task<ToggleBoolResponse> AdminToggleRecipePermissionAsync(Guid userId) =>
            ApiRequest.SendAsync<ToggleBoolResponse>(() => _httpClient.PostAsync($"{BaseUrl}/admin/toggleRecipePermission/{userId}", null), _logger, "toggling recipe permission");

        public Task<GeneralResponse> SendCodeRequest(VerificationCodeRequestDto requestDto) =>
            ApiRequest.SendAsync(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/sendVerificationCode", requestDto), _logger, "sending verification code");

        public Task<VerificationCodeResponseDto> VerifyCodeRequest(VerificationCodeVerifyDto verifyDto) =>
            ApiRequest.SendAsync<VerificationCodeResponseDto>(() => _httpClient.PostAsJsonAsync($"{BaseUrl}/verifyCode", verifyDto), _logger, "verifying code");

        public async Task<bool> IsEmailAvailable(string email)
        {
            if (string.IsNullOrWhiteSpace(email)) return false;
            try
            {
                var encodedEmail = Uri.EscapeDataString(email.Trim().ToLower());
                var response = await _httpClient.GetAsync($"{BaseUrl}/checkEmail?email={encodedEmail}");
                return response.StatusCode == HttpStatusCode.OK;
            }
            catch (Exception ex)
            {
                _logger.LogError(ex, "IsEmailRegistered Error");
                return false;
            }
        }
    }
}
