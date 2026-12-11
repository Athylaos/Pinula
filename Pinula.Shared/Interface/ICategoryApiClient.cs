using Pinula.Shared.DTOs;

namespace Pinula.Shared.Interface
{
    public interface ICategoryApiClient
    {
        public Task<List<CategoryDisplayDto>> GetAllCategoriesAsync();

        public Task<CategoryDisplayDto?> GetCategoryByIdAsync(Guid id);

        public Task<GeneralResponse> CreateCategoryAsync(CategoryCreateDto dto, Stream? photoStream, string? photoName, string? contentType);

        public Task<GeneralResponse> DeleteCategoryAsync(Guid categoryId);

        public Task<List<AdminCategoryDisplayDto>> GetAllCategoriesAdminAsync();
    }
}
