using Pinula.Shared.DTOs;
using System.Globalization;
using System.Text.Json;
using Pinula.API.Interface;
using Pinula.Shared.Constants;

namespace Pinula.API.Endpoints
{
    public static class CategoryEndpoints
    {
        public static void MapCategoryEndpoints(this IEndpointRouteBuilder app)
        {
            var group = app.MapGroup("/categories").RequireRateLimiting(RateLimitPolicies.General);

            group.MapGet("/getAll", async (IPublicUrlProvider urls, ICategoryBackendService categoryService) =>
            {
                var imageBaseUrl = urls.Images("categories");
                string languageCode = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;

                var categoriesTree = await categoryService.GetCategoriesTree(imageBaseUrl, languageCode);

                return Results.Ok(categoriesTree);
            });

            //---------------------------------------------------------------Get category
            group.MapGet("/get/{categoryId:guid}", async (IPublicUrlProvider urls, Guid categoryId, ICategoryBackendService categoryService) =>
            {
                var imageBaseUrl = urls.Images("categories");
                string languageCode = CultureInfo.CurrentCulture.TwoLetterISOLanguageName;

                var categoryDto = await categoryService.GetCategoryWithChildren(imageBaseUrl, languageCode, categoryId);

                return categoryDto is null
                    ? Results.Json(new GeneralResponse { StatusCode = 404, Message = "Category not found.", ErrorCode = ApiErrors.Category.NotFound }, statusCode: 404)
                    : Results.Ok(categoryDto);
            });

            //---------------------------------------------------------------Create category
            group.MapPost("/create", async (HttpRequest request, ICategoryBackendService categoryService) =>
            {
                var form = await request.ReadFormAsync();
                var dto = ReadCategoryData(form);
                if (dto == null)
                    return Results.Json(new GeneralResponse { StatusCode = 400, Message = "Invalid category data.", ErrorCode = ApiErrors.Category.InvalidData }, statusCode: 400);

                var file = form.Files.GetFile("image");
                var response = await categoryService.CreateCategory(dto, file);

                return response.StatusCode == 201
                    ? Results.Created($"/categories/get/{response.Id}", response)
                    : Results.Json(response, statusCode: response.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Delete category
            group.MapDelete("/delete/{id:guid}", async (Guid id, ICategoryBackendService categoryService) =>
            {
                var response = await categoryService.DeleteCategory(id);
                return Results.Json(response, statusCode: response.StatusCode);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);

            //---------------------------------------------------------------Get all categories admin (Flattened with Level)
            group.MapGet("/getAllAdmin", async (IPublicUrlProvider urls, ICategoryBackendService categoryService) =>
            {
                var imageBaseUrl = urls.Images("categories");

                var categories = await categoryService.GetAllAdminCategoriesFlattened(imageBaseUrl);
                return Results.Ok(categories);
            }).RequireAuthorization(AuthorizationPolicies.AdminOnly);
        }

        private static CategoryCreateDto? ReadCategoryData(IFormCollection form)
        {
            var dtoStr = form["categoryData"];
            if (string.IsNullOrEmpty(dtoStr)) return null;

            try
            {
                return JsonSerializer.Deserialize<CategoryCreateDto>(dtoStr!, new JsonSerializerOptions { PropertyNameCaseInsensitive = true });
            }
            catch (JsonException)
            {
                return null;
            }
        }
    }
}
