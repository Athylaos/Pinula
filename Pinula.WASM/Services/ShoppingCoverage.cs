using Pinula.Shared.DTOs;

namespace Pinula.WASM.Services;

public class ShoppingCoverage
{
    private readonly Dictionary<Guid, decimal> _missingGrams;
    private readonly List<(UnpackedItem Item, ShoppingItemDisplayDto ShoppingItem, decimal Grams)> _covered = [];

    public ShoppingCoverage(IReadOnlyCollection<ShoppingItemDisplayDto> shoppingItems, IEnumerable<UnpackedItem> unpackedItems)
    {
        _missingGrams = shoppingItems.ToDictionary(i => i.Id, i => i.QuantityInGrams);
        var items = unpackedItems.OrderBy(i => i.ExpirationDate is null).ThenBy(i => i.ExpirationDate).ToList();

        var meals = shoppingItems.Where(i => i.MealPlanDate.HasValue).OrderBy(i => i.MealPlanDate).ThenBy(i => i.Id).ToList();
        var freeGrams = items.ToDictionary(i => i, i => i.Grams);
        Cover(meals, items, freeGrams, isConfirmed: true);
        Cover(meals, items, freeGrams, isConfirmed: false);

        var others = shoppingItems.Where(i => i.MealPlanDate is null).OrderByDescending(i => i.IsPurchased).ThenBy(i => i.Id).ToList();
        var unusedGrams = items.ToDictionary(i => i, i => i.Grams);
        Cover(others, items, unusedGrams, isConfirmed: true);
        foreach (var item in items) unusedGrams[item] -= item.Grams - freeGrams[item];
        Cover(others, items, unusedGrams, isConfirmed: false);
    }

    public decimal MissingGrams(ShoppingItemDisplayDto shoppingItem) => _missingGrams[shoppingItem.Id];

    public List<(ShoppingItemDisplayDto ShoppingItem, decimal Grams)> CoveredBy(UnpackedItem item) =>
        _covered.Where(c => c.Item == item)
            .GroupBy(c => c.ShoppingItem)
            .Select(g => (g.Key, g.Sum(c => c.Grams)))
            .ToList();

    public static bool Matches(IngredientPreviewDto bought, ShoppingItemDisplayDto shoppingItem) =>
        shoppingItem.Ingredient.Id == bought.Id || shoppingItem.Ingredient.Id == bought.BaseIngredientId;

    private void Cover(List<ShoppingItemDisplayDto> shoppingItems, List<UnpackedItem> items, Dictionary<UnpackedItem, decimal> available, bool isConfirmed)
    {
        foreach (var shoppingItem in shoppingItems)
        {
            foreach (var item in items.Where(i => Matches(i.Ingredient, shoppingItem) && (!isConfirmed || i.ShoppingListItemId == shoppingItem.Id)))
            {
                var grams = Math.Min(available[item], _missingGrams[shoppingItem.Id]);
                if (grams <= 0) continue;

                available[item] -= grams;
                _missingGrams[shoppingItem.Id] -= grams;
                _covered.Add((item, shoppingItem, grams));
            }
        }
    }
}
