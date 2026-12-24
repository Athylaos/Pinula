using Pinula.Shared.Enums;

namespace Pinula.Shared.DTOs;

public class WaitingMealDto
{
    public Guid MealPlanIngredientId { get; set; }
    public Guid MealPlanId { get; set; }
    public string RecipeName { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public MealType MealType { get; set; }

    public string IngredientName { get; set; } = string.Empty;
    public string? Brand { get; set; }

    public decimal MissingGrams { get; set; }
    public bool IsOnShoppingList { get; set; }
}
