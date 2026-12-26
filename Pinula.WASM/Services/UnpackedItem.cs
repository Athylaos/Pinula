using System.Text.Json.Serialization;

using Pinula.Shared.DTOs;

namespace Pinula.WASM.Services;

public class UnpackedItem
{
    public IngredientPreviewDto Ingredient { get; set; } = new();
    public Guid UnitId { get; set; }
    public decimal? Quantity { get; set; }
    public DateOnly? ExpirationDate { get; set; }
    public Guid? ShoppingListItemId { get; set; }

    [JsonIgnore] public UnitPreviewDto? Unit => Ingredient.IngredientUnits.FirstOrDefault(u => u.Id == UnitId);
    [JsonIgnore] public decimal Grams => (Quantity ?? 0) * (Unit?.ConversionFactor ?? 0);

    public UnpackedItem Copy() => (UnpackedItem)MemberwiseClone();

    public bool IsSameStock(UnpackedItem other) =>
        Ingredient.Id == other.Ingredient.Id && UnitId == other.UnitId && ExpirationDate == other.ExpirationDate && ShoppingListItemId == other.ShoppingListItemId;

    public string FormatGrams(decimal grams)
    {
        var milliliter = Ingredient.DefaultUnit.Code is "ml" or "l" ? Ingredient.IngredientUnits.FirstOrDefault(u => u.Code == "ml" && u.ConversionFactor > 0) : null;
        var amount = milliliter is null ? grams : grams / milliliter.ConversionFactor;
        var (small, large) = milliliter is null ? ("g", "kg") : ("ml", "l");
        return amount >= 1000 ? $"{amount / 1000:0.##} {large}" : $"{amount:0.#} {small}";
    }

    public static UnpackedItem FromScan(IngredientPreviewDto ingredient, IReadOnlyCollection<ShoppingItemDisplayDto> wanted)
    {
        var units = ingredient.IngredientUnits;
        var package = units.FirstOrDefault(u => u.Code == "package");
        if (package is not null) return new UnpackedItem { Ingredient = ingredient, UnitId = package.Id, Quantity = 1 };

        var unit = units.FirstOrDefault(u => wanted.FirstOrDefault()?.Unit.Id == u.Id) ?? units.FirstOrDefault(u => u.Id == ingredient.DefaultUnit.Id) ?? units.FirstOrDefault();
        var grams = wanted.Sum(i => i.QuantityInGrams);
        return new UnpackedItem
        {
            Ingredient = ingredient,
            UnitId = unit?.Id ?? Guid.Empty,
            Quantity = grams > 0 && unit is { ConversionFactor: > 0 } ? decimal.Round(grams / unit.ConversionFactor, 2) / 1.00m : null
        };
    }

    public static UnpackedItem FromList(ShoppingItemDisplayDto item, decimal grams)
    {
        var gramsPerUnit = item.QuantityInGrams / item.Quantity;
        var unit = new UnitPreviewDto { Id = item.Unit.Id, Name = item.Unit.Name, Code = item.Unit.Code, ConversionFactor = gramsPerUnit };
        item.Ingredient.IngredientUnits = [unit, .. item.Ingredient.IngredientUnits.Where(u => u.Id != unit.Id)];

        return new UnpackedItem
        {
            Ingredient = item.Ingredient,
            UnitId = unit.Id,
            Quantity = decimal.Round(grams / gramsPerUnit, 2) / 1.00m,
            ShoppingListItemId = item.Id
        };
    }
}
