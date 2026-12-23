using System.Text.RegularExpressions;

using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;

namespace Pinula.API.Services;

public static partial class OffProductMapper
{
    private const decimal MaxCalories = 950;
    private const decimal MaxGrams = 100;
    private const decimal KilojoulesPerCalorie = 4.184m;
    private const decimal SaltPerSodium = 2.5m;

    public static IngredientCreateDto ToDraft(OffProduct product, string barcode, string lang)
    {
        var allergens = (product.Allergens ?? []).Select(StripLanguage).Where(Allergens.All.Contains).Distinct().ToList();
        var nutriScore = product.NutriScore?.ToLowerInvariant();
        var nova = OffProduct.ToDecimal(product.Nova);

        return new IngredientCreateDto
        {
            Type = IngredientType.Product,
            Barcode = barcode,
            Names = GetNames(product, lang),
            Brand = product.Brands?.Split(',')[0].Trim() is { Length: > 0 } brand ? brand : null,
            ImageUrl = product.ImageUrl?.StartsWith(ImageConstants.OpenFoodFactsBaseUrl, StringComparison.Ordinal) == true ? product.ImageUrl : null,
            OffCategoryTag = product.Categories?.LastOrDefault(tag => tag.StartsWith("en:", StringComparison.OrdinalIgnoreCase))?.ToLowerInvariant(),

            Calories = InRange(product.Nutrient("energy-kcal") ?? product.Nutrient("energy") / KilojoulesPerCalorie, MaxCalories),
            Proteins = InRange(product.Nutrient("proteins"), MaxGrams),
            Fats = InRange(product.Nutrient("fat"), MaxGrams),
            SaturatedFats = InRange(product.Nutrient("saturated-fat"), MaxGrams),
            Carbohydrates = InRange(product.Nutrient("carbohydrates"), MaxGrams),
            Sugars = InRange(product.Nutrient("sugars"), MaxGrams),
            Fiber = InRange(product.Nutrient("fiber"), MaxGrams),
            Salt = InRange(product.Nutrient("salt") ?? product.Nutrient("sodium") * SaltPerSodium, MaxGrams),

            Allergens = allergens,
            IsVegan = GetFlag(product.Analysis, "en:vegan", "en:non-vegan"),
            IsVegetarian = GetFlag(product.Analysis, "en:vegetarian", "en:non-vegetarian"),
            IsGlutenFree = GetFreeFrom(product.Labels, "gluten", allergens.Contains("gluten")),
            IsLactoseFree = GetFreeFrom(product.Labels, "lactose", allergens.Contains("milk")),

            NutriScore = nutriScore is "a" or "b" or "c" or "d" or "e" ? nutriScore : null,
            NovaClassification = nova is 1 or 2 or 3 or 4 ? (int)nova : null
        };
    }

    public static bool IsLiquid(OffProduct product) =>
        string.Equals(product.PackageUnit, "ml", StringComparison.OrdinalIgnoreCase) || LiquidQuantity().IsMatch(product.Quantity ?? string.Empty);

    private static Dictionary<string, string> GetNames(OffProduct product, string lang)
    {
        var names = new Dictionary<string, string>();
        foreach (var (code, name) in new[] { ("cs", product.NameCs), ("en", product.NameEn) })
        {
            var localized = string.IsNullOrWhiteSpace(name) && product.Language == code ? product.Name : name;
            if (!string.IsNullOrWhiteSpace(localized)) names[code] = localized.Trim();
        }

        if (names.Count == 0 && !string.IsNullOrWhiteSpace(product.Name)) names[lang] = product.Name.Trim();
        return names;
    }

    private static decimal InRange(decimal? value, decimal max) =>
        value >= 0 && value <= max ? Math.Round(value.Value, 3) : 0;

    private static bool? GetFlag(List<string>? tags, string positive, string negative) =>
        tags?.Contains(positive) == true ? true : tags?.Contains(negative) == true ? false : null;

    private static bool? GetFreeFrom(List<string>? labels, string substance, bool contains) =>
        labels?.Any(l => l == $"en:no-{substance}" || l == $"en:{substance}-free") == true ? true : contains ? false : null;

    private static string StripLanguage(string tag) => tag[(tag.IndexOf(':') + 1)..];

    [GeneratedRegex(@"\d\s*(ml|cl|dl|l)\b", RegexOptions.IgnoreCase)]
    private static partial Regex LiquidQuantity();
}
