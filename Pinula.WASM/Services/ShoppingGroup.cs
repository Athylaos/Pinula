using Pinula.Shared.DTOs;

namespace Pinula.WASM.Services;

public class ShoppingGroup
{
    public ShoppingGroup(IEnumerable<ShoppingItemDisplayDto> items)
    {
        Items = items.OrderBy(i => i.MealPlanDate ?? DateTime.MaxValue).ThenBy(i => i.Ingredient.Name).ToList();
        Kind = Items[0].BaseIngredient ?? Items[0].Ingredient;
    }

    public IReadOnlyList<ShoppingItemDisplayDto> Items { get; }
    public IngredientPreviewDto Kind { get; }
    public Guid Id => Kind.Id;
    public ShoppingCategoryDisplayDto? Category => Items[0].ShoppingCategory;

    public IReadOnlyList<string> Meals => Items.Select(i => i.RecipeAllocationName).OfType<string>().Where(n => n.Length > 0).Distinct().ToList();

    public string Total => InventoryExtensions.FormatTotal(Items.Select(i => (i.Quantity, i.QuantityInGrams, i.Unit)).ToList(), Kind);

    public static List<ShoppingGroup> Create(IEnumerable<ShoppingItemDisplayDto> items) =>
        items.GroupBy(i => (i.BaseIngredient ?? i.Ingredient).Id)
            .Select(g => new ShoppingGroup(g))
            .OrderBy(g => g.Category?.Name)
            .ThenBy(g => g.Kind.Name)
            .ToList();
}
