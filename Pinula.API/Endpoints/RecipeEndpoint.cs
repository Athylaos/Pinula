using Pinula.Shared.DTOs;
using Pinula.API.Interface;
using System.Globalization;
using System.Security.Claims;
using System.Text.Json;

using Pinula.Shared.Constants;

namespace Pinula.API.Endpoints
{
    public static class RecipeEndpoint
    {

        public static void MapRecipeEndpoints(this IEndpointRouteBuilder app)
        {
            var group = app.MapGroup("/recipes").RequireRateLimiting(RateLimitPolicies.General);

            //---------------------------------------------------------------Get previews filtered
            group.MapGet("/getPreviews/filtered", async (IPublicUrlProvider urls, [AsParameters] RecipeFilterParameters filter, ClaimsPrincipal user, IRecipeBackendService service) =>
            {
                string lang = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
                string baseUrl = urls.MediaBaseUrl;
                Guid? currentUserId = user.Identity?.IsAuthenticated == true ? user.GetUserId() : null;

                var results = await service.GetFilteredPreviewsAsync(filter, currentUserId, baseUrl, lang);
                return Results.Ok(results);
            });

            //---------------------------------------------------------------Toggle favorite recipe
            group.MapPost("/toggleFavorite/{recipeId:guid}", async (Guid recipeId, ClaimsPrincipal user, IRecipeBackendService service) =>
            {
                var result = await service.ToggleFavoriteAsync(recipeId, user.GetUserId());
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization();

            //---------------------------------------------------------------Get recipe details
            group.MapGet("/getRecipeDetails/{recipeId:guid}", async (IPublicUrlProvider urls, Guid recipeId, ClaimsPrincipal user, IRecipeBackendService service) =>
            {
                string lang = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
                string baseUrl = urls.MediaBaseUrl;
                Guid? currentUserId = user.Identity?.IsAuthenticated == true ? user.GetUserId() : null;

                var recipe = await service.GetRecipeDetailsAsync(recipeId, currentUserId, baseUrl, lang);
                return recipe != null
                    ? Results.Ok(recipe)
                    : Results.Json(new GeneralResponse { StatusCode = 404, Message = "Recipe not found.", ErrorCode = ApiErrors.Recipe.NotFound }, statusCode: 404);
            });

            //---------------------------------------------------------------Create recipe
            group.MapPost("/create", async (HttpRequest request, ClaimsPrincipal user, IRecipeBackendService service) =>
            {
                string lang = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;

                var form = await request.ReadFormAsync();
                var dto = ReadRecipeData(form);
                if (dto == null) return InvalidRecipeDataResult();

                var file = form.Files.GetFile("image");

                var result = await service.CreateRecipeAsync(user.GetUserId(), dto, file, lang);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization();

            //---------------------------------------------------------------Update recipe
            group.MapPut("/update/{id:guid}", async (Guid id, HttpRequest request, ClaimsPrincipal user, IRecipeBackendService service) =>
            {
                string lang = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;

                var form = await request.ReadFormAsync();
                var dto = ReadRecipeData(form);
                if (dto == null) return InvalidRecipeDataResult();

                var file = form.Files.GetFile("image");

                var result = await service.UpdateRecipeAsync(id, user.GetUserId(), dto, file, lang);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization();

            //---------------------------------------------------------------Delete recipe
            group.MapDelete("/delete/{recipeId:guid}", async (Guid recipeId, ClaimsPrincipal user, IRecipeBackendService service) =>
            {
                var result = await service.DeleteRecipeAsync(recipeId, user.GetUserId());
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization();

            //---------------------------------------------------------------Post comment
            group.MapPost("/postComment", async (CommentCreateDto dto, ClaimsPrincipal user, IRecipeBackendService service) =>
            {
                string lang = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
                var result = await service.PostCommentAsync(user.GetUserId(), dto, lang);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization();

            //---------------------------------------------------------------Delete comment
            group.MapDelete("/deleteComment/{commentId:guid}", async (Guid commentId, ClaimsPrincipal user, IRecipeBackendService service) =>
            {
                var result = await service.DeleteCommentAsync(commentId, user.GetUserId());
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization();

            //---------------------------------------------------------------Update comment
            group.MapPut("/updateComment/{commentId:guid}", async (Guid commentId, CommentCreateDto dto, ClaimsPrincipal user, IRecipeBackendService service) =>
            {
                var result = await service.UpdateCommentAsync(commentId, user.GetUserId(), dto);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization();

            //---------------------------------------------------------------Publish recipe with photo
            group.MapPost("/admin/publish/{recipeId:guid}", async (Guid recipeId, HttpRequest request, IRecipeBackendService service) =>
            {
                var form = await request.ReadFormAsync();

                var result = await service.AdminPublishRecipeAsync(recipeId, form.Files.GetFile("image"));
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Toggle recipe approval
            group.MapPost("/admin/toggleApproval/{recipeId:guid}", async (Guid recipeId, IRecipeBackendService service) =>
            {
                var result = await service.AdminToggleApprovalAsync(recipeId);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Toggle recipe checked
            group.MapPost("/admin/toggleChecked/{recipeId:guid}", async (Guid recipeId, IRecipeBackendService service) =>
            {
                var result = await service.AdminToggleCheckedAsync(recipeId);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Get all comments
            group.MapGet("/admin/allComments", async (IRecipeBackendService service) =>
            {
                string lang = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;
                var comments = await service.AdminGetAllCommentsAsync(lang);
                return Results.Ok(comments);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Toggle commentDto approval
            group.MapPost("/admin/toggleCommentApproval/{commentId:guid}", async (Guid commentId, IRecipeBackendService service) =>
            {
                var result = await service.AdminToggleCommentApprovalAsync(commentId);
                return Results.Json(result, statusCode: result.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

        }

        private static RecipeCreateDto? ReadRecipeData(IFormCollection form)
        {
            var dtoStr = form["recipeData"];
            if (string.IsNullOrEmpty(dtoStr)) return null;

            try
            {
                return JsonSerializer.Deserialize<RecipeCreateDto>(dtoStr!, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch (JsonException)
            {
                return null;
            }
        }

        private static IResult InvalidRecipeDataResult() =>
            Results.Json(new GeneralResponse { StatusCode = 400, Message = "Invalid recipe data.", ErrorCode = ApiErrors.Recipe.InvalidData }, statusCode: 400);

        public static string GetMacrosLabel(decimal? Calories, decimal? Proteins, decimal? Fats, decimal? Carbohydrates)
        {
            if (!Calories.HasValue || !Proteins.HasValue || !Fats.HasValue || !Carbohydrates.HasValue)
            {
                return "Unknown";
            }

            var calories = Calories.Value;
            var proteins = Proteins.Value;
            var fats = Fats.Value;
            var carbs = Carbohydrates.Value;

            if (calories == 0) return "Light";

            if (calories > 800 || (fats > 30 && carbs > 80))
            {
                return "Cheat Meal";
            }
            if (proteins > 25 && fats < 15)
            {
                return "High Protein";
            }

            if (carbs < 20 && fats > 10)
            {
                return "Low Carb";
            }

            if (carbs > 60 && fats < 10)
            {
                return "Energy";
            }

            return "Balanced";
        }
    }
}
