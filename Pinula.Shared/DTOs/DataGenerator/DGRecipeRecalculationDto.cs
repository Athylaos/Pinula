namespace Pinula.Shared.DTOs.DataGenerator;

public class DGRecipeRecalculationDto
{
    public int Recalculated { get; set; }
    public List<Guid> SkippedIds { get; set; } = new();
}
