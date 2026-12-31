using Pinula.Shared.DTOs;

namespace Pinula.API.Interface;

public interface IIngredientBackendService
{
    public Task<List<IngredientPreviewDto>> GetFilteredPreviews(IngredientFilterParameters filter, Guid? currentUserId, string baseUrl, string lang);
    public Task<GeneralResponse> Create(IngredientCreateDto createDto, IFormFile? imageFile, IWebHostEnvironment webHostEnvironment, string lang, Guid userId);


    public Task<List<AdminIngredientPreviewDto>> AdminGetPreviews(int amount, int skip, string baseUrl);
    public Task<AdminIngredientDisplayDto?> AdminGetDetails(Guid id, string baseUrl, string lang);
    public Task<GeneralResponse> AdminDelete(Guid id);
    public Task<GeneralResponse> AdminUpdate(IngredientCreateDto dto, IFormFile? imageFile, IWebHostEnvironment webHostEnvironment, string lang, Guid userId);

    public Task<List<AdminIngredientPhotoDto>> AdminGetBasePhotos();
    public Task<GeneralResponse> AdminSetPhoto(Guid id, IFormFile? imageFile);

    public Task<ToggleBoolResponse> AdminToggleApproval(Guid id);
    public Task<ToggleBoolResponse> AdminToggleChecked(Guid id);

    public Task<List<ShoppingCategoryDisplayDto>> GetShoppingCategories(string baseUrl, string lang);
}
