namespace Pinula.Shared.DTOs;

public class BarcodeLookupResponse : GeneralResponse
{
    public IngredientPreviewDto? Ingredient { get; set; }
    public IngredientCreateDto? Draft { get; set; }
    public IngredientPreviewDto? SuggestedBase { get; set; }
}
