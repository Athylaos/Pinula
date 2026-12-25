using Pinula.Shared.Enums;

namespace Pinula.Shared.DTOs;

public class AllocationConfirmDto
{
    public List<ConfirmedSourceDto> Sources { get; set; } = [];
}

public class ConfirmedSourceDto
{
    public Guid MealPlanIngredientId { get; set; }
    public Guid InventoryItemId { get; set; }
    public AllocationSourceKind Kind { get; set; }
    public Guid? AllocationId { get; set; }
    public decimal Grams { get; set; }
}
