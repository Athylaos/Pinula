namespace Pinula.Shared.DTOs
{
    public class AdminIngredientPhotoDto
    {
        public Guid Id { get; set; }
        public Dictionary<string, string> Names { get; set; } = new();
        public string ShoppingCategory { get; set; } = string.Empty;
        public int RecipeCount { get; set; }
        public int Popularity { get; set; }
        public bool HasNewPhoto { get; set; }
    }
}
