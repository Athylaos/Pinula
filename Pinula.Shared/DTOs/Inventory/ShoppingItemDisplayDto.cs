namespace Pinula.Shared.DTOs;

public class ShoppingItemDisplayDto
{
    public Guid Id { get; set; }
    public IngredientPreviewDto Ingredient { get; set; } = new();
    public UnitPreviewDto Unit { get; set; } = new();

    public decimal Quantity { get; set; }
    public decimal QuantityInGrams { get; set; }
    public ShoppingCategoryDisplayDto ShoppingCategory { get; set; } = new();
    public IngredientPreviewDto? BaseIngredient { get; set; }

    public string? RecipeAllocationName { get; set; }
    public DateTime? MealPlanDate { get; set; }

    public bool IsPurchased { get; set; } = false;
}
