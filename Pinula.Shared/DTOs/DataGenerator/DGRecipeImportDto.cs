namespace Pinula.Shared.DTOs.DataGenerator;

public class DGRecipeImportDto
{
    public Guid Id { get; set; }
    public Dictionary<string, string> Titles { get; set; } = new();
    public short CookingTime { get; set; }
    public short ServingsAmount { get; set; }
    public Guid ServingUnitId { get; set; }
    public short Difficulty { get; set; }

    public List<Guid> CategoryIds { get; set; } = new();
    public List<IngredientDto> Ingredients { get; set; } = new();
    public List<Dictionary<string, string>> Steps { get; set; } = new();

    public class IngredientDto
    {
        public Guid IngredientId { get; set; }
        public Guid UnitId { get; set; }
        public decimal Quantity { get; set; }
    }
}
