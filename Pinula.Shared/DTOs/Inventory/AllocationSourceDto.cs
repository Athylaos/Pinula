using Pinula.Shared.Enums;

namespace Pinula.Shared.DTOs;

public class AllocationSourceDto
{
    public Guid InventoryItemId { get; set; }
    public AllocationSourceKind Kind { get; set; }
    public string IngredientName { get; set; } = string.Empty;
    public string? Brand { get; set; }
    public DateTime? ExpirationDate { get; set; }

    // Recipe asks for a different product of the same kind.
    public bool IsSubstitute { get; set; }

    public decimal AvailableGrams { get; set; }
    public decimal SuggestedGrams { get; set; }

    // Filled only for stock reserved for another meal.
    public Guid? AllocationId { get; set; }
    public string? RecipeName { get; set; }
    public DateOnly? Date { get; set; }
    public MealType? MealType { get; set; }
}
