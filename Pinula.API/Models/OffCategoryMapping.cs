namespace Pinula.API.Models;

public class OffCategoryMapping
{
    public string OffCategoryTag { get; set; } = string.Empty;
    public Guid BaseIngredientId { get; set; }
    public bool IsManual { get; set; }
    public DateTime UpdatedAt { get; set; }

    public virtual Ingredient BaseIngredient { get; set; } = null!;
}
