using System.Text.Json;

using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.API.Projections;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;

namespace Pinula.API.Services;

public class BarcodeLookupService(PinulaDbContext db, IOpenFoodFactsClient openFoodFacts, ILogger<BarcodeLookupService> logger) : IBarcodeLookupService
{
    private const double MinNameSimilarity = 0.5;
    private const int SimilarProducts = 10;
    private const decimal MaxPackageGrams = 100_000;
    private static readonly string[] MeasuredUnits = ["g", "kg", "l", "package", "serving"];

    public async Task<BarcodeLookupResponse> LookupAsync(string barcode, Guid userId, string imageBaseUrl, string lang)
    {
        barcode = ValidationRules.NormalizeBarcode(barcode);
        if (!ValidationRules.IsBarcode(barcode)) return Failure(400, "Barcode is not valid.", ApiErrors.Ingredient.InvalidData);

        var existing = await IngredientsWithUnits().FirstOrDefaultAsync(i => i.Barcode == barcode);
        if (existing is not null)
        {
            return existing.IsDeleted || (!existing.IsApproved && existing.UserId != userId)
                ? Failure(409, "Barcode belongs to an unavailable ingredient.", ApiErrors.Ingredient.BarcodeExists)
                : new BarcodeLookupResponse { Successful = true, StatusCode = 200, Ingredient = ToPreview(existing, imageBaseUrl, lang) };
        }

        OffProduct? product;
        try
        {
            product = await openFoodFacts.GetProductAsync(barcode);
        }
        catch (Exception ex) when (ex is HttpRequestException or TaskCanceledException or JsonException)
        {
            logger.LogWarning(ex, "Open Food Facts lookup failed for barcode {Barcode}", barcode);
            return Failure(503, "Open Food Facts is not available.", ApiErrors.Ingredient.BarcodeLookupFailed);
        }

        if (product is null) return new BarcodeLookupResponse { Successful = true, StatusCode = 200 };

        var draft = OffProductMapper.ToDraft(product, barcode, lang);
        var baseIngredient = await FindBaseAsync(draft);
        draft.BaseIngredientId = baseIngredient?.Id;
        draft.ShoppingCategoryId = baseIngredient?.ShoppingCategoryId;
        await SetUnitsAsync(draft, product, baseIngredient);

        return new BarcodeLookupResponse
        {
            Successful = true,
            StatusCode = 200,
            Draft = draft,
            SuggestedBase = baseIngredient is null ? null : ToPreview(baseIngredient, imageBaseUrl, lang)
        };
    }

    private async Task<Ingredient?> FindBaseAsync(IngredientCreateDto draft)
    {
        var baseId = await db.OffCategoryMappings
            .Where(m => m.OffCategoryTag == draft.OffCategoryTag)
            .Select(m => (Guid?)m.BaseIngredientId)
            .FirstOrDefaultAsync() ?? await FindBaseBySimilarProductsAsync(draft);

        return baseId is null
            ? null
            : await IngredientsWithUnits().FirstOrDefaultAsync(i => i.Id == baseId && i.Type == IngredientType.Base && i.IsApproved && !i.IsDeleted);
    }

    private async Task<Guid?> FindBaseBySimilarProductsAsync(IngredientCreateDto draft)
    {
        var (nameLang, name) = draft.Names.FirstOrDefault();
        if (string.IsNullOrWhiteSpace(name)) return null;

        var similar = await db.Ingredients
            .Where(i => i.Type == IngredientType.Product && i.BaseIngredientId != null && !i.IsDeleted)
            .Select(i => new
            {
                BaseId = i.BaseIngredientId!.Value,
                Similarity = EF.Functions.TrigramsSimilarity(
                    PinulaDbContext.SearchNormalize(PinulaDbContext.Translation(i.Names, nameLang)) ?? "",
                    PinulaDbContext.SearchNormalize(name)!)
            })
            .Where(x => x.Similarity >= MinNameSimilarity)
            .OrderByDescending(x => x.Similarity)
            .Take(SimilarProducts)
            .ToListAsync();

        return similar.GroupBy(x => x.BaseId).MaxBy(g => g.Sum(x => x.Similarity))?.Key;
    }

    private async Task SetUnitsAsync(IngredientCreateDto draft, OffProduct product, Ingredient? baseIngredient)
    {
        var units = await db.Units.AsNoTracking().ToDictionaryAsync(u => u.Code, u => u.Id);
        var baseUnits = baseIngredient?.IngredientUnits.ToDictionary(u => u.Unit.Code, u => u.AmountInGrams) ?? [];
        var isLiquid = OffProductMapper.IsLiquid(product);
        var density = baseUnits.GetValueOrDefault("ml", 1);

        var grams = baseUnits.Where(u => !MeasuredUnits.Contains(u.Key) && (isLiquid || u.Key != "ml")).ToDictionary();
        if (isLiquid) grams["ml"] = density;
        AddMeasured("package", product.PackageQuantity, product.PackageUnit);
        AddMeasured("serving", product.ServingQuantity, product.ServingUnit);

        draft.DefaultUnitId = units.GetValueOrDefault(isLiquid ? "ml" : "g");
        draft.AdditionalUnits = grams
            .Where(u => units.ContainsKey(u.Key))
            .Select(u => new CreateIngredientUnitDto { UnitId = units[u.Key], ToDefaultUnit = u.Value })
            .ToList();

        void AddMeasured(string code, JsonElement quantity, string? unit)
        {
            if (OffProduct.ToDecimal(quantity) is { } amount and > 0 and < MaxPackageGrams)
                grams[code] = string.Equals(unit, "ml", StringComparison.OrdinalIgnoreCase) ? amount * density : amount;
        }
    }

    private IQueryable<Ingredient> IngredientsWithUnits() => db.Ingredients
        .AsNoTracking()
        .Include(i => i.DefaultUnit)
        .Include(i => i.IngredientUnits)
            .ThenInclude(iu => iu.Unit);

    private static IngredientPreviewDto ToPreview(Ingredient ingredient, string imageBaseUrl, string lang) =>
        IngredientProjections.ToPreviewDto(imageBaseUrl, lang).Compile()(ingredient);

    private static BarcodeLookupResponse Failure(int statusCode, string message, string errorCode) =>
        new() { Successful = false, StatusCode = statusCode, Message = message, ErrorCode = errorCode };
}
