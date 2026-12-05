using Pinula.Shared.DTOs;

namespace Pinula.API.Interface;

public interface ICategoryBackendService
{
    Task<List<CategoryDisplayDto>> GetCategoriesTree(string baseUrl, string lang);
    Task<CategoryDisplayDto?> GetCategoryWithChildren(string baseUrl, string lang, Guid id);
    Task<List<AdminCategoryDisplayDto>> GetAllAdminCategoriesFlattened(string baseUrl);

    Task<CreateCategoryResponse> CreateCategory(CategoryCreateDto createDto, IFormFile? imageFile);

    Task<GeneralResponse> DeleteCategory(Guid id);
}
