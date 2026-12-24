using System.Globalization;

using Pinula.Shared.DTOs;

namespace Pinula.WASM.Services;

public static class InventoryExtensions
{
    public static Guid KindId(this InventoryItemDisplayDto item) => item.Ingredient.BaseIngredientId ?? item.Ingredient.Id;

    public static decimal UnreservedGrams(this InventoryItemDisplayDto item) => Math.Max(item.QuantityInGrams - item.AllocatedQuantityInGrams, 0);

    public static decimal FreeGrams(this InventoryItemDisplayDto item) => Math.Max(item.UnreservedGrams() - item.SetAsideGrams, 0);

    public static decimal GramsPerUnit(this InventoryItemDisplayDto item) =>
        item is { Quantity: > 0, QuantityInGrams: > 0 } ? item.QuantityInGrams / item.Quantity : 1;

    public static string FormatGrams(this InventoryItemDisplayDto item, decimal grams)
    {
        var quantity = grams / item.GramsPerUnit();
        return $"{quantity.ToString(quantity >= 10 ? "0" : "0.##")} {item.Unit.Name}";
    }

    public static string FormatMealDate(this DateOnly date) =>
        date.ToString(CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "cs" ? "ddd d. M." : "ddd d MMM", CultureInfo.CurrentUICulture);
}
