using Pinula.Shared.Enums;

namespace Pinula.Shared.DTOs;

public class AllocationDisplayDto
{
    public Guid Id { get; set; }
    public Guid MealPlanIngredientId { get; set; }
    public Guid MealPlanId { get; set; }
    public string RecipeName { get; set; } = string.Empty;
    public DateOnly Date { get; set; }
    public MealType MealType { get; set; }
    public decimal Grams { get; set; }
}
