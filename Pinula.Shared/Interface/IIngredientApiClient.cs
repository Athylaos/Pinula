using Pinula.Shared.DTOs;

namespace Pinula.Shared.Interface
{
    public interface IIngredientApiClient
    {
        public Task<GeneralResponse> CreateIngredientAsync(IngredientCreateDto? ingredientDto, Stream? photoStream, string? photoName, string? contentType);
        public Task<BarcodeLookupResponse> LookupBarcodeAsync(string barcode);
        public Task<List<IngredientPreviewDto>> GetFilteredIngredientPreviewsAsync(IngredientFilterParameters filter);

        public Task<List<AdminIngredientPreviewDto>> AdminGetIngredients(int amount, int skip);
        public Task<AdminIngredientDisplayDto?> AdminGetIngredientDetailsAsync(Guid id);
        public Task<GeneralResponse> AdminUpdateIngredientAsync(IngredientCreateDto ingredient, Stream? photoStream, string? photoName, string? contentType);
        public Task<GeneralResponse> DeleteIngredientAsync(Guid id);
        public Task<List<AdminIngredientPhotoDto>> AdminGetBasePhotosAsync();
        public Task<GeneralResponse> AdminSetIngredientPhotoAsync(Guid id, Stream photoStream, string photoName, string contentType);
        public Task<ToggleBoolResponse> AdminToggleIngredientApprovalAsync(Guid id);
        public Task<ToggleBoolResponse> AdminToggleIngredientCheckedAsync(Guid id);

        public Task<List<ShoppingCategoryDisplayDto>> GetAllShoppingCategories();

    }
}
