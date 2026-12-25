using System.Security.Claims;

using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs.DataGenerator;

namespace Pinula.API.Endpoints;

public static class ScriptEndpoint
{
    public static void MapScriptEndpoints(this IEndpointRouteBuilder app)
    {
        var group = app.MapGroup("/script");

        group.MapPut("/batch-update-ingredients-ai", async (List<DGIngredientUpdateDto> dtos, PinulaDbContext db) =>
        {
            if (dtos == null || !dtos.Any())
            {
                return Results.BadRequest("No data provided.");
            }

            var ingredientIds = dtos.Select(d => d.Id).ToList();

            var ingredients = await db.Ingredients
                .Include(i => i.IngredientUnits)
                .Where(i => ingredientIds.Contains(i.Id))
                .ToDictionaryAsync(i => i.Id);

            var gUnit = await db.Units.FirstOrDefaultAsync(u => u.Code == "g") ?? await db.Units.FirstOrDefaultAsync() ?? new();

            int updatedCount = 0;

            foreach (var dto in dtos)
            {
                if (!ingredients.TryGetValue(dto.Id, out var ingredient))
                {
                    continue;
                }

                if (dto.DefaultUnitId != Guid.Empty)
                    ingredient.DefaultUnitId = dto.DefaultUnitId;

                if (dto.ShoppingCategoryId != Guid.Empty)
                    ingredient.ShoppingCategoryId = dto.ShoppingCategoryId;

                ingredient.IsVegan = dto.IsVegan;
                ingredient.IsVegetarian = dto.IsVegetarian;
                ingredient.IsGlutenFree = dto.IsGlutenFree;
                ingredient.IsLactoseFree = dto.IsLactoseFree;

                if (!string.IsNullOrWhiteSpace(dto.ImageUrl))
                    ingredient.ImageUrl = dto.ImageUrl;

                ingredient.NutriScore = dto.NutriScore;
                ingredient.NovaClassification = dto.NovaClassification;

                db.IngredientUnits.RemoveRange(ingredient.IngredientUnits);

                if (dto.AdditionalUnits != null && dto.AdditionalUnits.Any())
                {
                    foreach (var unitDto in dto.AdditionalUnits)
                    {
                        ingredient.IngredientUnits.Add(new IngredientUnit
                        {
                            IngredientId = ingredient.Id,
                            UnitId = unitDto.UnitId,
                            AmountInGrams = unitDto.AmountInGrams
                        });
                    }
                }

                if (!ingredient.IngredientUnits.Any(i => i.UnitId == gUnit.Id))
                {
                    ingredient.IngredientUnits.Add(new IngredientUnit
                    {
                        IngredientId = ingredient.Id,
                        UnitId = gUnit.Id,
                        AmountInGrams = 1
                    });
                }

                updatedCount++;
            }

            await db.SaveChangesAsync();

            return Results.Ok(new { Message = $"Successfully updated {updatedCount} ingredients." });

        }).RequireAuthorization(AuthorizationPolicies.AdminOnly);


        group.MapPost("/upload-ingredient-image", async ([FromForm] Guid ingredientId, IFormFile image, PinulaDbContext db, IImageProcessingService imageService) =>
        {
            if (image == null || image.Length == 0)
                return Results.BadRequest("No image file provided.");

            var ingredient = await db.Ingredients.FirstOrDefaultAsync(i => i.Id == ingredientId);
            if (ingredient == null)
                return Results.NotFound($"Ingredient with ID {ingredientId} not found.");

            var uploadResult = await imageService.SaveImageAsync(
                imageFile: image,
                subfolder: "ingredients",
                targetWidth: 400,
                targetHeight: 400,
                resizeType: ImageResizeType.Max,
                customFileNameWithoutExt: ingredientId.ToString(),
                quality: 80);

            if (!uploadResult.Successful)
            {
                return uploadResult.StatusCode == 400
                    ? Results.BadRequest(uploadResult.ErrorMessage)
                    : Results.Problem(uploadResult.ErrorMessage);
            }

            ingredient.ImageUrl = uploadResult.FileName!;
            await db.SaveChangesAsync();

            return Results.Ok(new { Message = "Image uploaded successfully", ImageUrl = uploadResult.FileName });

        }).RequireAuthorization(AuthorizationPolicies.AdminOnly).DisableAntiforgery();

        group.MapPost("/fix-ingredient-image-urls", async (PinulaDbContext db, IWebHostEnvironment env) =>
        {
            var uploadFolder = Path.Combine(env.WebRootPath, "images", "ingredients");
            if (!Directory.Exists(uploadFolder))
                return Results.NotFound("Folder wwwroot/images/ingredients does not exist.");

            var imageFiles = Directory.GetFiles(uploadFolder, "*.webp");
            int updatedCount = 0;

            foreach (var filePath in imageFiles)
            {
                var fileName = Path.GetFileName(filePath);
                var idStr = Path.GetFileNameWithoutExtension(fileName);

                if (Guid.TryParse(idStr, out var ingredientId))
                {
                    var ingredient = await db.Ingredients.FirstOrDefaultAsync(i => i.Id == ingredientId);

                    if (ingredient != null && (string.IsNullOrEmpty(ingredient.ImageUrl) || ingredient.ImageUrl.Contains("default")))
                    {
                        ingredient.ImageUrl = fileName;
                        updatedCount++;
                    }
                }
            }

            await db.SaveChangesAsync();
            return Results.Ok(new { Message = $"Successfully fixed image URLs for {updatedCount} ingredients." });

        }).RequireAuthorization(AuthorizationPolicies.AdminOnly).DisableAntiforgery();


        group.MapPost("/import-recipes", async (List<DGRecipeImportDto> dtos, ClaimsPrincipal user, IRecipeImportService service) =>
            Results.Ok(await service.ImportAsync(user.GetUserId(), dtos)))
            .RequireAuthorization(AuthorizationPolicies.AdminOnly);


        group.MapPost("/recalculate-recipes", async (IRecipeImportService service) =>
            Results.Ok(await service.RecalculateAllAsync()))
            .RequireAuthorization(AuthorizationPolicies.AdminOnly);
    }

}
