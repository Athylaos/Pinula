using Pinula.Shared.DTOs;

namespace Pinula.WASM.Services;

public class StockSelection
{
    private const decimal MinGrams = 0.001m;

    private readonly Dictionary<AllocationSourceDto, decimal> _grams;

    public StockSelection(IReadOnlyList<AllocationProposalDto> proposal)
    {
        Ingredients = proposal.Where(p => p.MissingGrams > 0 && p.Sources.Count > 0).ToList();
        _grams = Ingredients.SelectMany(p => p.Sources).ToDictionary(s => s, s => s.SuggestedGrams);
    }

    public IReadOnlyList<AllocationProposalDto> Ingredients { get; }

    public bool IsEmpty => _grams.Values.All(g => g <= 0);

    public decimal Grams(AllocationSourceDto source) => _grams[source];

    public decimal RemainingGrams(AllocationProposalDto ingredient) => ingredient.MissingGrams - ingredient.Sources.Sum(Grams);

    public decimal AvailableGrams(AllocationSourceDto source) =>
        source.AvailableGrams - _grams.Where(g => g.Key != source && IsSameStock(g.Key, source)).Sum(g => g.Value);

    public void Pick(AllocationProposalDto ingredient, AllocationSourceDto source)
    {
        var remaining = RemainingGrams(ingredient);
        SetGrams(ingredient, source, remaining > 0 ? remaining : ingredient.MissingGrams);
    }

    public void SetGrams(AllocationProposalDto ingredient, AllocationSourceDto source, decimal grams)
    {
        var limit = Math.Max(Math.Min(AvailableGrams(source), ingredient.MissingGrams), 0);
        var picked = decimal.Round(Math.Clamp(grams, 0, limit), 3);
        _grams[source] = picked < MinGrams ? 0 : picked;

        foreach (var other in ingredient.Sources.Where(s => s != source).Reverse())
        {
            var excess = -RemainingGrams(ingredient);
            if (excess <= 0) break;
            _grams[other] = Math.Max(_grams[other] - excess, 0);
        }
    }

    public IEnumerable<string> RobbedMeals => _grams
        .Where(g => g.Value > 0 && g.Key.RecipeName is not null)
        .Select(g => g.Key.RecipeName!)
        .Distinct();

    public AllocationConfirmDto ToDto() => new()
    {
        Sources = Ingredients
            .SelectMany(p => p.Sources.Where(s => _grams[s] > 0).Select(s => new ConfirmedSourceDto
            {
                MealPlanIngredientId = p.MealPlanIngredientId,
                InventoryItemId = s.InventoryItemId,
                Kind = s.Kind,
                AllocationId = s.AllocationId,
                Grams = _grams[s]
            }))
            .ToList()
    };

    private static bool IsSameStock(AllocationSourceDto a, AllocationSourceDto b) =>
        a.InventoryItemId == b.InventoryItemId && a.Kind == b.Kind && a.AllocationId == b.AllocationId;
}
