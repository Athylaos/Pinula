namespace Pinula.Shared.DTOs
{
    public class IngredientFilterParameters
    {
        public Guid? Id { get; set; }
        public string? SearchTerm { get; set; }
        public string? Barcode { get; set; }
        public int Amount { get; set; }
    }
}
