namespace Pinula.Shared.DTOs;

public class InventoryItemDisplayDto
{
    public Guid Id { get; set; }
    public IngredientPreviewDto Ingredient { get; set; } = new();
    public UnitPreviewDto Unit { get; set; } = new();

    public decimal Quantity { get; set; }
    public decimal QuantityInGrams { get; set; }
    public ShoppingCategoryDisplayDto ShoppingCategory { get; set; } = new();
    public IngredientPreviewDto? BaseIngredient { get; set; }

    public DateTime? ExpirationDate { get; set; }
    public decimal AllocatedQuantityInGrams { get; set; } = 0;
    public decimal SetAsideGrams { get; set; }
    public List<AllocationDisplayDto> Allocations { get; set; } = [];
}
