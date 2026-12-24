using Pinula.Shared.DTOs;

namespace Pinula.WASM.Services;

public class InventoryGroup
{
    public InventoryGroup(IEnumerable<InventoryItemDisplayDto> items)
    {
        Items = items.OrderBy(i => i.ExpirationDate ?? DateTime.MaxValue).ToList();
        Kind = Items[0].Ingredient.BaseIngredientId is null ? Items[0].Ingredient : Items[0].BaseIngredient ?? Items[0].Ingredient;
    }

    public IReadOnlyList<InventoryItemDisplayDto> Items { get; }
    public IngredientPreviewDto Kind { get; }
    public Guid Id => Items[0].KindId();
    public ShoppingCategoryDisplayDto? Category => Items[0].ShoppingCategory;
    public DateTime? NearestExpiration => Items[0].ExpirationDate;

    public decimal ReservedGrams => Items.Sum(i => i.AllocatedQuantityInGrams);
    public decimal SetAsideGrams => Items.Sum(i => i.SetAsideGrams);
    public decimal FreeGrams => Items.Sum(i => i.FreeGrams());

    public string Total => Format(i => i.QuantityInGrams);
    public string Free => Format(i => i.FreeGrams());

    public static List<InventoryGroup> Create(IEnumerable<InventoryItemDisplayDto> items) =>
        items.GroupBy(i => i.KindId())
            .Select(g => new InventoryGroup(g))
            .OrderBy(g => g.NearestExpiration ?? DateTime.MaxValue)
            .ThenBy(g => g.Kind.Name)
            .ToList();

    private string Format(Func<InventoryItemDisplayDto, decimal> grams)
    {
        var unit = Items[0].Unit;
        if (Items.All(i => i.Unit.Id == unit.Id))
            return InventoryExtensions.FormatQuantity(Items.Sum(i => grams(i) / i.GramsPerUnit()), unit.Name);

        var defaultUnit = Kind.DefaultUnit;
        return defaultUnit is { ConversionFactor: > 0 }
            ? InventoryExtensions.FormatQuantity(Items.Sum(grams) / defaultUnit.ConversionFactor, defaultUnit.Name)
            : InventoryExtensions.FormatQuantity(Items.Sum(grams), "g");
    }
}
