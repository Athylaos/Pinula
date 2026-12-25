using System.Globalization;

using Pinula.Shared.DTOs;

namespace Pinula.WASM.Services;

public static class InventoryExtensions
{
    private const int SoonDays = 3;

    public static Guid KindId(this InventoryItemDisplayDto item) => item.Ingredient.BaseIngredientId ?? item.Ingredient.Id;

    public static decimal UnreservedGrams(this InventoryItemDisplayDto item) => Math.Max(item.QuantityInGrams - item.AllocatedQuantityInGrams, 0);

    public static decimal FreeGrams(this InventoryItemDisplayDto item) => Math.Max(item.UnreservedGrams() - item.SetAsideGrams, 0);

    public static decimal GramsPerUnit(this InventoryItemDisplayDto item) =>
        item is { Quantity: > 0, QuantityInGrams: > 0 } ? item.QuantityInGrams / item.Quantity : 1;

    public static string FormatGrams(this InventoryItemDisplayDto item, decimal grams) =>
        FormatQuantity(grams / item.GramsPerUnit(), item.Unit.Name);

    public static string FormatQuantity(decimal quantity, string unitName) =>
        $"{quantity.ToString(quantity >= 10 ? "0" : "0.##")} {unitName}";

    public static string FormatTotal(IReadOnlyCollection<(decimal Quantity, decimal Grams, UnitPreviewDto Unit)> amounts, IngredientPreviewDto kind)
    {
        var unit = amounts.First().Unit;
        if (amounts.All(a => a.Unit.Id == unit.Id)) return FormatQuantity(amounts.Sum(a => a.Quantity), unit.Name);

        var grams = amounts.Sum(a => a.Grams);
        return kind.DefaultUnit is { ConversionFactor: > 0 } defaultUnit
            ? FormatQuantity(grams / defaultUnit.ConversionFactor, defaultUnit.Name)
            : FormatQuantity(grams, "g");
    }

    public static bool IsExpired(this DateTime expiration) => expiration.Date < DateTime.Today;

    public static bool ExpiresSoon(this DateTime expiration) =>
        !expiration.IsExpired() && expiration.Date <= DateTime.Today.AddDays(SoonDays);

    public static string FormatMealDate(this DateOnly date) =>
        date.ToString(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "cs" ? "ddd d. M." : "ddd d MMM", CultureInfo.CurrentUICulture);
}
