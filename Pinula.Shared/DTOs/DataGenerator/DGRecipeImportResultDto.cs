namespace Pinula.Shared.DTOs.DataGenerator;

public class DGRecipeImportResultDto
{
    public int Created { get; set; }
    public int AlreadyImported { get; set; }
    public List<RecipeErrorDto> Rejected { get; set; } = new();

    public class RecipeErrorDto
    {
        public Guid Id { get; set; }
        public string? Title { get; set; }
        public List<string> Errors { get; set; } = new();
    }
}
