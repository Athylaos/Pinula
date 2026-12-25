using Pinula.Shared.DTOs.DataGenerator;

namespace Pinula.API.Interface;

public interface IRecipeImportService
{
    Task<DGRecipeImportResultDto> ImportAsync(Guid userId, List<DGRecipeImportDto> dtos);
    Task<DGRecipeRecalculationDto> RecalculateAllAsync();
}
