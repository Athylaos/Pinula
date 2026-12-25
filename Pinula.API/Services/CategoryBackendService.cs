using Microsoft.EntityFrameworkCore;
using Pinula.API.Context;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.API.Projections;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;

namespace Pinula.API.Services;

public class CategoryBackendService : ICategoryBackendService
{
    private const string ImageSubfolder = "categories";
    private const int MaxImageWidth = 800;

    private readonly PinulaDbContext _db;
    private readonly ILogger<CategoryBackendService> _logger;
    private readonly IImageProcessingService _imageService;

    public CategoryBackendService(PinulaDbContext db, ILogger<CategoryBackendService> logger, IImageProcessingService imageProcessingService)
    {
        _db = db;
        _logger = logger;
        _imageService = imageProcessingService;
    }

    public async Task<List<CategoryDisplayDto>> GetCategoriesTree(string baseUrl, string lang)
    {
        var allCategories = await _db.Categories
            .AsNoTracking()
            .Select(CategoryProjections.ToDisplayDto(baseUrl, lang))
            .ToListAsync();

        var categoriesByParent = allCategories
            .Where(c => c.ParentCategoryId != null)
            .ToLookup(c => c.ParentCategoryId!.Value);

        var rootCategories = allCategories
            .Where(c => c.ParentCategoryId == null)
            .OrderBy(c => c.SortOrder)
            .ToList();

        List<CategoryDisplayDto> GetChildren(Guid? parentId)
        {
            if (parentId.HasValue && !categoriesByParent.Contains(parentId.Value))
                return new List<CategoryDisplayDto>();

            var currentLevel = parentId.HasValue
                ? categoriesByParent[parentId.Value].OrderBy(c => c.SortOrder).ToList()
                : rootCategories;

            var result = new List<CategoryDisplayDto>();
            foreach (var cat in currentLevel)
            {
                cat.ChildCategories = GetChildren(cat.Id);
                result.Add(cat);
            }
            return result;
        }

        return GetChildren(null);
    }

    public async Task<CategoryDisplayDto?> GetCategoryWithChildren(string baseUrl, string lang, Guid id)
    {
        var categoryDb = await _db.Categories.AsNoTracking().Include(c => c.ChildCategories).FirstOrDefaultAsync(c => c.Id == id);

        if (categoryDb is null) return null;

        var categoryDto = new CategoryDisplayDto()
        {
            Id = categoryDb.Id,
            Code = categoryDb.Code,
            ParentCategoryId = categoryDb.ParentCategoryId,
            Name = GetLocalizedName(categoryDb.Names, lang, fallback: "Category"),
            PictureUrl = BuildPictureUrl(baseUrl, categoryDb.PictureUrl),
            SortOrder = categoryDb.SortOrder,
            ChildCategories = categoryDb.ChildCategories
                .OrderBy(sub => sub.SortOrder)
                .Select(sub => new CategoryDisplayDto
                {
                    Id = sub.Id,
                    Code = sub.Code,
                    ParentCategoryId = sub.ParentCategoryId,
                    Name = GetLocalizedName(sub.Names, lang, fallback: "Subcategory"),
                    PictureUrl = BuildPictureUrl(baseUrl, sub.PictureUrl),
                    SortOrder = sub.SortOrder,
                    ChildCategories = new List<CategoryDisplayDto>()
                }).ToList()
        };
        return categoryDto;
    }

    public async Task<GeneralResponse> CreateCategory(CategoryCreateDto createDto, IFormFile? imageFile)
    {
        var nameEn = createDto.Names?.GetValueOrDefault("en")?.Trim();
        var nameCs = createDto.Names?.GetValueOrDefault("cs")?.Trim();

        if (string.IsNullOrEmpty(nameEn) || string.IsNullOrEmpty(nameCs))
            return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Category names are mandatory.", ErrorCode = ApiErrors.Category.InvalidData };

        if (createDto.ParentCategory is { } parentId && !await _db.Categories.AnyAsync(c => c.Id == parentId))
            return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Parent category not found.", ErrorCode = ApiErrors.Category.ParentNotFound };

        var pictureFileName = ImageConstants.DefaultCategory;
        var imageUploaded = false;

        if (imageFile is { Length: > 0 })
        {
            var uploadResult = await _imageService.SaveImageAsync(
                imageFile: imageFile,
                subfolder: ImageSubfolder,
                targetWidth: MaxImageWidth,
                targetHeight: 0,
                resizeType: ImageResizeType.Max,
                quality: 100);

            if (!uploadResult.Successful)
                return new GeneralResponse { Successful = false, StatusCode = uploadResult.StatusCode, Message = uploadResult.ErrorMessage ?? string.Empty, ErrorCode = HelperFunctions.ImageErrorCode(uploadResult.StatusCode) };

            pictureFileName = uploadResult.FileName!;
            imageUploaded = true;
        }

        var newCategory = new Category
        {
            Id = Guid.NewGuid(),
            Names = new Dictionary<string, string> { ["en"] = nameEn, ["cs"] = nameCs },
            SortOrder = createDto.SortOrder,
            ParentCategoryId = createDto.ParentCategory,
            PictureUrl = pictureFileName
        };

        try
        {
            _db.Categories.Add(newCategory);
            await _db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            if (imageUploaded)
                _imageService.DeleteImage(ImageSubfolder, pictureFileName, ImageConstants.DefaultCategory);

            _logger.LogError(ex, "Failed to save category; uploaded image {FileName} was removed", pictureFileName);
            return ServerErrorResponse("An error occurred while creating the category.");
        }

        return new GeneralResponse { Successful = true, StatusCode = 201, Message = "Category created.", Id = newCategory.Id };
    }

    public async Task<GeneralResponse> DeleteCategory(Guid id)
    {
        var category = await _db.Categories.FirstOrDefaultAsync(c => c.Id == id);
        if (category is null)
            return new GeneralResponse { Successful = false, StatusCode = 404, Message = "Category not found.", ErrorCode = ApiErrors.Category.NotFound };

        if (await _db.Categories.AnyAsync(c => c.ParentCategoryId == id))
            return new GeneralResponse { Successful = false, StatusCode = 409, Message = "Category has subcategories.", ErrorCode = ApiErrors.Category.HasSubcategories };

        if (await _db.Categories.Where(c => c.Id == id).AnyAsync(c => c.Recipes.Any()))
            return new GeneralResponse { Successful = false, StatusCode = 409, Message = "Category is linked to recipes.", ErrorCode = ApiErrors.Category.InUse };

        var pictureFileName = category.PictureUrl;

        try
        {
            _db.Categories.Remove(category);
            await _db.SaveChangesAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred while deleting category {CategoryId}", id);
            return ServerErrorResponse("An error occurred while deleting the category.");
        }

        _imageService.DeleteImage(ImageSubfolder, pictureFileName, ImageConstants.DefaultCategory);

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Category deleted." };
    }

    public async Task<List<AdminCategoryDisplayDto>> GetAllAdminCategoriesFlattened(string baseUrl)
    {
        var allCategories = await _db.Categories
            .AsNoTracking()
            .ToListAsync();

        var categoriesByParent = allCategories
            .Where(c => c.ParentCategoryId != null && c.ParentCategoryId != Guid.Empty)
            .ToLookup(c => c.ParentCategoryId!.Value);

        var rootCategories = allCategories
            .Where(c => c.ParentCategoryId == null || c.ParentCategoryId == Guid.Empty)
            .OrderBy(c => c.SortOrder);

        var result = new List<AdminCategoryDisplayDto>();

        void Traverse(IEnumerable<Category> currentLevelItems, int level)
        {
            foreach (var cat in currentLevelItems)
            {
                result.Add(new AdminCategoryDisplayDto
                {
                    Id = cat.Id,
                    ParentCategoryId = cat.ParentCategoryId,
                    Names = cat.Names,
                    PictureUrl = BuildPictureUrl(baseUrl, cat.PictureUrl),
                    SortOrder = cat.SortOrder,
                    Level = level
                });

                if (categoriesByParent.Contains(cat.Id))
                {
                    Traverse(categoriesByParent[cat.Id].OrderBy(c => c.SortOrder), level + 1);
                }
            }
        }

        Traverse(rootCategories, 0);
        return result;
    }

    private static string GetLocalizedName(Dictionary<string, string> names, string lang, string fallback)
    {
        if (names.TryGetValue(lang, out var localized) && !string.IsNullOrWhiteSpace(localized))
            return localized;

        if (names.TryGetValue("en", out var english) && !string.IsNullOrWhiteSpace(english))
            return english;

        return fallback;
    }

    private static GeneralResponse ServerErrorResponse(string message) =>
        new() { Successful = false, StatusCode = 500, Message = message, ErrorCode = ApiErrors.Http.Server };

    private static string BuildPictureUrl(string baseUrl, string? pictureFileName) =>
        baseUrl + (string.IsNullOrWhiteSpace(pictureFileName) ? ImageConstants.DefaultCategory : pictureFileName);
}
