using Pinula.Shared.Enums;

namespace Pinula.Shared.DTOs
{
    public class IngredientCreateDto
    {
        public Guid Id { get; set; }

        public Dictionary<string, string> Names { get; set; } = new();
        public IngredientType Type { get; set; }
        public string? Brand { get; set; }
        public Guid DefaultUnitId { get; set; }
        public Guid? ShoppingCategoryId { get; set; }
        public Guid? BaseIngredientId { get; set; }
        public string? OffCategoryTag { get; set; }
        public decimal? EdibleRatio { get; set; }

        public decimal Calories { get; set; }
        public decimal Proteins { get; set; }
        public decimal Fats { get; set; }
        public decimal SaturatedFats { get; set; }
        public decimal Carbohydrates { get; set; }
        public decimal Sugars { get; set; }
        public decimal Fiber { get; set; }
        public decimal Salt { get; set; }

        public bool? IsVegan { get; set; }
        public bool? IsVegetarian { get; set; }
        public bool? IsGlutenFree { get; set; }
        public bool? IsLactoseFree { get; set; }

        public List<string> Allergens { get; set; } = new();

        public string? Barcode { get; set; }
        public string? ImageUrl { get; set; }

        public string? NutriScore { get; set; }
        public int? NovaClassification { get; set; }

        public List<CreateIngredientUnitDto> AdditionalUnits { get; set; } = new();

    }

    public class CreateIngredientUnitDto
    {
        public Guid UnitId { get; set; }
        public decimal ToDefaultUnit { get; set; }
    }
}
