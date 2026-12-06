using Pinula.Shared.DTOs;
using System.Security.Claims;
using System.Text.Json;
using System.Globalization;
using Pinula.API.Interface;
using Pinula.Shared.Constants;

namespace Pinula.API.Endpoints
{
    public static class UserEndpoint
    {
        public static void MapUserEndpoints(this IEndpointRouteBuilder app)
        {
            var group = app.MapGroup("/users").RequireRateLimiting(RateLimitPolicies.General);

            //---------------------------------------------------------------Verify token
            group.MapGet("/verifyToken", async (ClaimsPrincipal user, IUserBackendService service) =>
            {
                var exists = await service.VerifyTokenAsync(user.GetUserId());
                return exists ? Results.Ok() : Results.NotFound();
            }).RequireAuthorization();

            //---------------------------------------------------------------Check email availability
            group.MapGet("/checkEmail", async (string email, IUserBackendService service) =>
            {
                var isAvailable = await service.CheckEmailAvailableAsync(email);
                return isAvailable ? Results.Ok() : Results.NotFound();
            }).RequireRateLimiting(RateLimitPolicies.EmailLookup);

            //---------------------------------------------------------------UserRegistration
            group.MapPost("/register", async (UserRegistrationDto dto, IUserBackendService service) =>
            {
                var result = await service.RegisterAsync(dto);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireRateLimiting(RateLimitPolicies.AuthStrict);

            //---------------------------------------------------------------UserLogin
            group.MapPost("/login", async (UserLoginDto dto, IUserBackendService service) =>
            {
                var result = await service.LoginAsync(dto);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireRateLimiting(RateLimitPolicies.AuthStrict);

            //---------------------------------------------------------------GetMe
            group.MapGet("/getMe", async (IPublicUrlProvider urls, ClaimsPrincipal user, IUserBackendService service) =>
            {
                string baseUrl = urls.MediaBaseUrl;
                var userData = await service.GetMeAsync(user.GetUserId(), baseUrl);
                return userData != null ? Results.Ok(userData) : Results.Json(new GeneralResponse { StatusCode = 404, ErrorCode = ApiErrors.Http.NotFound }, statusCode: 404);
            }).RequireAuthorization();

            //---------------------------------------------------------------GetUserDisplay
            group.MapGet("/getUserDisplay/{userId:guid}", async (IPublicUrlProvider urls, Guid userId, IUserBackendService service) =>
            {
                string baseUrl = urls.MediaBaseUrl;
                var userData = await service.GetUserDisplayAsync(userId, baseUrl);
                return userData != null ? Results.Ok(userData) : Results.Json(new GeneralResponse { StatusCode = 404, ErrorCode = ApiErrors.Http.NotFound }, statusCode: 404);
            });

            //---------------------------------------------------------------Update user
            group.MapPut("/update", async (HttpRequest request, ClaimsPrincipal user, IUserBackendService service) =>
            {
                var form = await request.ReadFormAsync();
                var dtoStr = form["userData"];
                var dto = string.IsNullOrEmpty(dtoStr) ? null : JsonSerializer.Deserialize<UserUpdateDto>(dtoStr!, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
                if (dto == null) return Results.Json(new GeneralResponse { StatusCode = 400, ErrorCode = ApiErrors.Http.BadRequest }, statusCode: 400);

                var file = form.Files.GetFile("image");
                var result = await service.UpdateUserAsync(user.GetUserId(), dto, file);
                return Results.Json(result, statusCode: result.StatusCode);
            }).DisableAntiforgery().RequireAuthorization();

            // --------------------------------------------------------------- Reset / Change password
            group.MapPost("/changePassword", async (PasswordChangeDto dto, IUserBackendService service) =>
            {
                var result = await service.ChangePasswordAsync(dto);
                return Results.Json(result, statusCode: result.StatusCode);
            }).AllowAnonymous().RequireRateLimiting(RateLimitPolicies.AuthStrict);

            //---------------------------------------------------------------Get all users
            group.MapGet("/admin/all", async (IUserBackendService service) =>
            {
                var users = await service.AdminGetAllUsersAsync();
                return Results.Ok(users);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Admin change password
            group.MapPost("/admin/changePassword", async (AdminPasswordChangeDto dto, IUserBackendService service) =>
            {
                var result = await service.AdminChangePasswordAsync(dto);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Admin change comment permission
            group.MapPost("/admin/toggleCommentPermission/{userId:guid}", async (Guid userId, IUserBackendService service) =>
            {
                var result = await service.AdminToggleCommentPermissionAsync(userId);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Admin change recipe creation permission
            group.MapPost("/admin/toggleRecipePermission/{userId:guid}", async (Guid userId, IUserBackendService service) =>
            {
                var result = await service.AdminToggleRecipePermissionAsync(userId);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);


            // --------------------------------------------------------------- Send verification code
            group.MapPost("/sendVerificationCode", async (VerificationCodeRequestDto dto, IUserBackendService service) =>
            {
                string lang = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;

                var result = await service.SendVerificationCodeAsync(dto, lang);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireRateLimiting(RateLimitPolicies.VerificationSend);

            // --------------------------------------------------------------- Verify code
            group.MapPost("/verifyCode", async (VerificationCodeVerifyDto dto, IUserBackendService service) =>
            {
                var result = await service.VerifyCodeAsync(dto);
                return Results.Json(result, statusCode: result.StatusCode);
            });
        }
    }
}
