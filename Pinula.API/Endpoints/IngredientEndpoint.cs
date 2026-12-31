using Pinula.Shared.DTOs;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;
using Pinula.API.Interface;
using Pinula.Shared.Constants;

namespace Pinula.API.Endpoints
{
    public static class IngredientEndpoint
    {
        public static void MapIngredientEndpoints(this IEndpointRouteBuilder app)
        {
            var group = app.MapGroup("/ingredients").RequireRateLimiting(RateLimitPolicies.General);

            //---------------------------------------------------------------Get filtered previews
            group.MapGet("/getFilteredPreviews", async ([AsParameters] IngredientFilterParameters filter, ClaimsPrincipal user, IIngredientBackendService ingredientService, IPublicUrlProvider urls) =>
            {
                Guid? currentUserId = user.Identity?.IsAuthenticated == true ? user.GetUserId() : null;
                string languageCode = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
                filter.Amount = (filter.Amount > 0) ? filter.Amount : 20;
                filter.Amount = (filter.Amount < 25) ? filter.Amount : 25;
                var imageBaseUrl = urls.Images("ingredients");

                var result = await ingredientService.GetFilteredPreviews(filter, currentUserId, imageBaseUrl, languageCode);

                return Results.Ok(result);
            });

            //---------------------------------------------------------------Find ingredient by barcode
            group.MapGet("/barcode/{barcode}", async (string barcode, ClaimsPrincipal user, IBarcodeLookupService barcodeService, IPublicUrlProvider urls) =>
            {
                string languageCode = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;

                var result = await barcodeService.LookupAsync(barcode, user.GetUserId(), urls.Images("ingredients"), languageCode);

                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization().RequireRateLimiting(RateLimitPolicies.BarcodeLookup);

            //---------------------------------------------------------------Create ingredient
            group.MapPost("/create", async (HttpRequest request, ClaimsPrincipal user, IIngredientBackendService ingredientService, IWebHostEnvironment env) =>
            {
                string languageCode = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
                var userId = user.GetUserId();

                var form = await request.ReadFormAsync();
                var dto = ReadIngredientData(form);
                if (dto == null) return InvalidIngredientDataResult();

                var file = form.Files.GetFile("image");

                var result = await ingredientService.Create(dto, file, env, languageCode, userId);

                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization();

            //---------------------------------------------------------------Get filtered previews
            group.MapGet("/getAdminPreviews", async (int amount, int skip, IPublicUrlProvider urls, IIngredientBackendService ingredientService) =>
            {
                var imageBaseUrl = urls.Images("ingredients");

                var list = await ingredientService.AdminGetPreviews(amount, skip, imageBaseUrl);

                return Results.Ok(list);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Get ingredient detail admin
            group.MapGet("/getAdmin/{ingredientId:guid}", async (Guid ingredientId, IPublicUrlProvider urls, IIngredientBackendService ingredientService) =>
            {
                string languageCode = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
                var baseUrl = urls.MediaBaseUrl;

                var dto = await ingredientService.AdminGetDetails(ingredientId, baseUrl, languageCode);
                if (dto is null) return Results.Json(new GeneralResponse { StatusCode = 404, Message = "Ingredient not found.", ErrorCode = ApiErrors.Ingredient.NotFound }, statusCode: 404);

                return Results.Ok(dto);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Delete ingredient admin
            group.MapDelete("/deleteAdmin/{ingredientId:guid}", async (Guid ingredientId, IIngredientBackendService ingredientService) =>
            {
                var result = await ingredientService.AdminDelete(ingredientId);

                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Update ingredient admin
            group.MapPut("/updateAdmin", async (HttpRequest request, ClaimsPrincipal user, IIngredientBackendService ingredientService, IWebHostEnvironment env) =>
            {
                string languageCode = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
                var userId = user.GetUserId();

                var form = await request.ReadFormAsync();
                var dto = ReadIngredientData(form);
                if (dto == null) return InvalidIngredientDataResult();

                var file = form.Files.GetFile("image");

                var result = await ingredientService.AdminUpdate(dto, file, env, languageCode, userId);

                return Results.Json(result, statusCode: result.StatusCode);

            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Get base ingredients for photo review
            group.MapGet("/admin/basePhotos", async (IIngredientBackendService ingredientService) =>
                Results.Ok(await ingredientService.AdminGetBasePhotos())).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Set ingredient photo
            group.MapPost("/admin/photo/{ingredientId:guid}", async (Guid ingredientId, HttpRequest request, IIngredientBackendService ingredientService) =>
            {
                var form = await request.ReadFormAsync();

                var result = await ingredientService.AdminSetPhoto(ingredientId, form.Files.GetFile("image"));
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Toggle ingredient approval
            group.MapPost("/admin/toggleApproval/{ingredientId:guid}", async (Guid ingredientId, IIngredientBackendService ingredientService) =>
            {
                var result = await ingredientService.AdminToggleApproval(ingredientId);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Toggle ingredient checked
            group.MapPost("/admin/toggleChecked/{ingredientId:guid}", async (Guid ingredientId, IIngredientBackendService ingredientService) =>
            {
                var result = await ingredientService.AdminToggleChecked(ingredientId);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Get shopping categories
            group.MapGet("/shoppingCategories/getAll", async (IPublicUrlProvider urls, IIngredientBackendService ingredientService) =>
            {
                string languageCode = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
                string baseUrl = urls.MediaBaseUrl;

                var categories = await ingredientService.GetShoppingCategories(baseUrl, languageCode);

                return Results.Ok(categories);
            });
        }

        private static IngredientCreateDto? ReadIngredientData(IFormCollection form)
        {
            var dtoStr = form["ingredientData"];
            if (string.IsNullOrEmpty(dtoStr)) return null;

            try
            {
                return JsonSerializer.Deserialize<IngredientCreateDto>(dtoStr!, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static IResult InvalidIngredientDataResult() =>
            Results.Json(new GeneralResponse { StatusCode = 400, Message = "Invalid ingredient data.", ErrorCode = ApiErrors.Ingredient.InvalidData }, statusCode: 400);
    }
}
