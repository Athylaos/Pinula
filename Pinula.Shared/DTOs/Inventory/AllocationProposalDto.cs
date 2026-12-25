namespace Pinula.Shared.DTOs;

public class AllocationProposalDto
{
    public Guid MealPlanIngredientId { get; set; }
    public string IngredientName { get; set; } = string.Empty;
    public string? Brand { get; set; }
    public string UnitName { get; set; } = string.Empty;
    public decimal ConversionFactor { get; set; }

    public decimal NeededGrams { get; set; }
    public decimal ReservedGrams { get; set; }
    public decimal MissingGrams { get; set; }

    public List<AllocationSourceDto> Sources { get; set; } = [];
}
