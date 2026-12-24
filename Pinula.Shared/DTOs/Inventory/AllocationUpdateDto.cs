namespace Pinula.Shared.DTOs;

public class AllocationUpdateDto
{
    public decimal Grams { get; set; }

    public Guid? GiveToMealPlanIngredientId { get; set; }
}
