using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;

namespace Pinula.WASM.Services;

public class MealPlanFormModel
{
    private readonly Dictionary<RecipeIngredientDisplayDto, decimal> _quantityPerServing = new();

    public DateOnly Date { get; set; } = DateOnly.FromDateTime(DateTime.Today);
    public MealType MealType { get; set; } = MealType.Lunch;
    public int Servings { get; private set; } = 1;
    public HashSet<Guid> UserIds { get; } = [];
    public List<RecipeIngredientDisplayDto> Ingredients { get; } = [];

    public void SetServings(int servings)
    {
        if (servings < 1) return;

        Servings = servings;
        foreach (var ingredient in Ingredients)
            ingredient.Quantity = HelperService.FormatSmart(_quantityPerServing[ingredient] * servings, ingredient.Unit.Code);
    }

    public void ToggleUser(Guid userId)
    {
        if (!UserIds.Remove(userId)) UserIds.Add(userId);
        SetServings(Math.Max(UserIds.Count, 1));
    }

    public void LoadIngredients(IEnumerable<RecipeIngredientPreviewDto> ingredients, int servings)
    {
        Ingredients.Clear();
        _quantityPerServing.Clear();

        foreach (var source in ingredients)
        {
            var ingredient = new RecipeIngredientDisplayDto
            {
                ConversionFactor = source.ConversionFactor,
                Unit = new() { Id = source.UnitId, Name = source.UnitName, Code = source.UnitCode },
                Ingredient = new() { Id = source.IngredientId, Name = source.IngredientName, Brand = source.Brand }
            };
            _quantityPerServing[ingredient] = source.Quantity / Math.Max(servings, 1);
            Ingredients.Add(ingredient);
        }

        SetServings(Servings);
    }

    public void SetQuantity(RecipeIngredientDisplayDto ingredient, decimal quantity)
    {
        ingredient.Quantity = Math.Max(quantity, 0);
        _quantityPerServing[ingredient] = ingredient.Quantity / Servings;
    }

    public void Add(RecipeIngredientDisplayDto ingredient)
    {
        Ingredients.Add(ingredient);
        SetQuantity(ingredient, ingredient.Quantity);
    }

    public void Remove(RecipeIngredientDisplayDto ingredient)
    {
        Ingredients.Remove(ingredient);
        _quantityPerServing.Remove(ingredient);
    }
}
