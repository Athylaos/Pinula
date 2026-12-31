using System.Diagnostics;

using Microsoft.EntityFrameworkCore;

using Pinula.API.Context;
using Pinula.API.Endpoints;
using Pinula.API.Extensions;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.API.Projections;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;

namespace Pinula.API.Services;

public class IngredientBackendService : IIngredientBackendService
{
    private const int MaxBaseResults = 10;
    private const int MaxBrandLength = 200;

    private readonly PinulaDbContext _db;
    private readonly ITranslationService _translationService;
    private readonly IImageProcessingService _imageService;
    private readonly ILogger<IngredientBackendService> _logger;

    public IngredientBackendService(PinulaDbContext db, ITranslationService translationService, IImageProcessingService imageProcessingService, ILogger<IngredientBackendService> logger)
    {
        _db = db;
        _translationService = translationService;
        _imageService = imageProcessingService;
        _logger = logger;
    }

    public async Task<List<IngredientPreviewDto>> GetFilteredPreviews(IngredientFilterParameters filter, Guid? currentUserId, string baseUrl, string lang)
    {
        var query = _db.Ingredients.AsNoTracking().Where(i => !i.IsDeleted && (i.IsApproved || i.UserId == currentUserId));

        List<Guid> ids;
        if (filter.Id is not null)
        {
            ids = await query.Where(i => i.Id == filter.Id).Select(i => i.Id).ToListAsync();
        }
        else if (!string.IsNullOrWhiteSpace(filter.Barcode))
        {
            ids = await query.Where(i => i.Barcode == filter.Barcode).Select(i => i.Id).Take(filter.Amount).ToListAsync();
        }
        else
        {
            var words = IngredientSearch.ParseWords(filter.SearchTerm, lang);
            var matches = query.WhereMatches(words, lang);
            ids = await matches.Where(i => i.Type == IngredientType.Base)
                .OrderByRelevance(words, lang)
                .Take(Math.Min(MaxBaseResults, filter.Amount))
                .ToListAsync();
            ids.AddRange(await matches.Where(i => i.Type == IngredientType.Product)
                .OrderByRelevance(words, lang)
                .Take(filter.Amount - ids.Count)
                .ToListAsync());
        }

        var ingredients = await _db.Ingredients
            .AsNoTracking()
            .Include(i => i.DefaultUnit)
            .Include(i => i.IngredientUnits)
                .ThenInclude(iu => iu.Unit)
            .Where(i => ids.Contains(i.Id))
            .ToListAsync();

        return ingredients
            .OrderBy(i => ids.IndexOf(i.Id))
            .Select(IngredientProjections.ToPreviewDto(baseUrl, lang).Compile())
            .ToList();
    }

    public async Task<GeneralResponse> Create(IngredientCreateDto createDto, IFormFile? imageFile, IWebHostEnvironment webHostEnvironment, string lang, Guid userId)
    {
        var mainName = createDto.Names.GetValueOrDefault(lang);
        if (string.IsNullOrWhiteSpace(mainName)) return InvalidDataResponse("Missing ingredient name.");

        if (!ValidationRules.IsNutritionPlausible(createDto)) return InvalidDataResponse("Nutrition values are not plausible.");

        var (gramsByUnit, unitsError) = await BuildUnitConversionsAsync(createDto.DefaultUnitId, createDto.AdditionalUnits);
        if (unitsError is not null)
            return new GeneralResponse { Successful = false, StatusCode = 400, Message = "Invalid unit conversions", ErrorCode = unitsError };

        var newId = Guid.NewGuid();
        if (await ValidateDetailsAsync(createDto, new Ingredient { Id = newId }) is { } error) return error;

        var csName = createDto.Names.GetValueOrDefault("cs");
        var enName = createDto.Names.GetValueOrDefault("en");

        if (string.IsNullOrWhiteSpace(csName) && !string.IsNullOrWhiteSpace(enName))
        {
            var translated = await _translationService.TranslateTextAsync(enName, "cs");
            createDto.Names["cs"] = translated ?? enName;
        }
        else if (string.IsNullOrWhiteSpace(enName) && !string.IsNullOrWhiteSpace(csName))
        {
            var translated = await _translationService.TranslateTextAsync(csName, "en");
            createDto.Names["en"] = translated ?? csName;
        }

        if (string.IsNullOrWhiteSpace(createDto.Names.GetValueOrDefault("cs")) &&
            string.IsNullOrWhiteSpace(createDto.Names.GetValueOrDefault("en")))
        {
            return ServerErrorResponse("Unable to process ingredient names data");
        }

        var finalPhotoUrl = createDto.ImageUrl?.StartsWith(ImageConstants.OpenFoodFactsBaseUrl, StringComparison.Ordinal) == true
            ? createDto.ImageUrl
            : ImageConstants.DefaultIngredient;

        if (imageFile is { Length: > 0 })
        {
            var uploadResult = await _imageService.SaveImageAsync(
                imageFile: imageFile,
                subfolder: "ingredients",
                targetWidth: 1200,
                targetHeight: 0,
                resizeType: ImageResizeType.Max,
                customFileNameWithoutExt: $"{newId}_{Guid.NewGuid()}");

            if (!uploadResult.Successful) return ImageErrorResponse(uploadResult);

            finalPhotoUrl = uploadResult.FileName!;
        }

        try
        {
            var scId = await ResolveShoppingCategoryIdAsync(createDto.ShoppingCategoryId);
            if (scId is null) return ServerErrorResponse("No shopping categories available in database.");

            var ingredient = new Ingredient
            {
                Id = newId,
                UserId = userId,
                Names = createDto.Names,
                Type = createDto.Type,
                Brand = createDto.Brand,
                Allergens = createDto.Allergens,
                Barcode = createDto.Barcode,
                ImageUrl = finalPhotoUrl,
                ShoppingCategoryId = scId.Value,
                IsApproved = true,
                DefaultUnitId = createDto.DefaultUnitId,
                IngredientCreated = DateTime.UtcNow,
                BaseIngredientId = createDto.BaseIngredientId,
                OffCategoryTag = createDto.OffCategoryTag,
                EdibleRatio = createDto.EdibleRatio,

                Calories = createDto.Calories,
                Proteins = createDto.Proteins,
                Fats = createDto.Fats,
                SaturatedFats = createDto.SaturatedFats,
                Carbohydrates = createDto.Carbohydrates,
                Sugars = createDto.Sugars,
                Fiber = createDto.Fiber,
                Salt = createDto.Salt,

                NutriScore = createDto.NutriScore,
                NovaClassification = createDto.NovaClassification,
                IsVegan = createDto.IsVegan,
                IsVegetarian = createDto.IsVegetarian,
                IsGlutenFree = createDto.IsGlutenFree,
                IsLactoseFree = createDto.IsLactoseFree
            };

            ApplyUnitConversions(ingredient, gramsByUnit);

            _db.Ingredients.Add(ingredient);
            await _db.SaveChangesAsync();

            return new GeneralResponse { Successful = true, StatusCode = 201, Message = "Ingredient successfully created", Id = ingredient.Id };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An error occurred while saving ingredient with ID {IngredientId}", newId);
            return ServerErrorResponse("An error occurred while saving the ingredient.");
        }
    }

    private async Task<(Dictionary<Guid, decimal> GramsByUnit, string? ErrorCode)> BuildUnitConversionsAsync(Guid defaultUnitId, List<CreateIngredientUnitDto>? additionalUnits)
    {
        additionalUnits ??= [];
        if (additionalUnits.Any(u => RoundConversion(u.ToDefaultUnit) <= 0) || additionalUnits.DistinctBy(u => u.UnitId).Count() != additionalUnits.Count)
            return ([], ApiErrors.Ingredient.InvalidUnitConversion);

        var gramsByUnit = additionalUnits.ToDictionary(u => u.UnitId, u => RoundConversion(u.ToDefaultUnit));

        var systemUnits = await _db.Units
            .AsNoTracking()
            .Where(u => u.Code == "g" || u.Code == "kg" || u.Code == "ml" || u.Code == "l")
            .ToDictionaryAsync(u => u.Code, u => u.Id);

        if (systemUnits.TryGetValue("g", out var gId)) gramsByUnit[gId] = 1;
        if (systemUnits.TryGetValue("kg", out var kgId)) gramsByUnit[kgId] = 1000;

        if (systemUnits.TryGetValue("ml", out var mlId) && systemUnits.TryGetValue("l", out var lId))
        {
            if (gramsByUnit.TryGetValue(mlId, out var mlGrams)) gramsByUnit.TryAdd(lId, mlGrams * 1000);
            else if (gramsByUnit.TryGetValue(lId, out var lGrams)) gramsByUnit[mlId] = RoundConversion(lGrams / 1000);
        }

        if (gramsByUnit.Values.Any(grams => grams <= 0)) return ([], ApiErrors.Ingredient.InvalidUnitConversion);
        if (!gramsByUnit.ContainsKey(defaultUnitId)) return ([], ApiErrors.Ingredient.DefaultUnitConversionMissing);

        return (gramsByUnit, null);
    }

    private static decimal RoundConversion(decimal grams) => Math.Round(grams, 6, MidpointRounding.AwayFromZero);

    private static void ApplyUnitConversions(Ingredient ingredient, Dictionary<Guid, decimal> gramsByUnit)
    {
        foreach (var removedUnit in ingredient.IngredientUnits.Where(iu => !gramsByUnit.ContainsKey(iu.UnitId)).ToList())
        {
            ingredient.IngredientUnits.Remove(removedUnit);
        }

        foreach (var (unitId, grams) in gramsByUnit)
        {
            var existingUnit = ingredient.IngredientUnits.FirstOrDefault(iu => iu.UnitId == unitId);
            if (existingUnit is not null) existingUnit.AmountInGrams = grams;
            else ingredient.IngredientUnits.Add(new IngredientUnit { IngredientId = ingredient.Id, UnitId = unitId, AmountInGrams = grams });
        }
    }

    public async Task<List<AdminIngredientPreviewDto>> AdminGetPreviews(int amount, int skip, string baseUrl)
    {
        var list = await _db.Ingredients.AsNoTracking().Skip(skip).Take(amount).Select(i => new AdminIngredientPreviewDto
        {
            Id = i.Id,
            IsDeleted = i.IsDeleted,
            IsApproved = i.IsApproved,
            IngredientCreated = i.IngredientCreated,
            Checked = i.Checked,
            Names = i.Names,
            ImageUrl = HelperFunctions.GetIngredientImageUrl(baseUrl, i.ImageUrl),
        }).ToListAsync();

        return list;
    }

    public async Task<AdminIngredientDisplayDto?> AdminGetDetails(Guid id, string baseUrl, string lang)
    {
        var ingredientDb = await _db.Ingredients
            .AsNoTrackingWithIdentityResolution()
            .Include(i => i.DefaultUnit)
            .Include(i => i.ShoppingCategory)
            .Include(i => i.BaseIngredient)
            .Include(i => i.Creator)
            .Include(i => i.IngredientUnits)
            .ThenInclude(iu => iu.Unit)
            .FirstOrDefaultAsync(i => i.Id == id);

        if (ingredientDb is null) return null;
        return ingredientDb.AdaptWithLangAndBaseUrl<AdminIngredientDisplayDto>(baseUrl, lang);
    }

    public async Task<GeneralResponse> AdminDelete(Guid id)
    {
        var ingredient = await _db.Ingredients.FirstOrDefaultAsync(i => i.Id == id);
        if (ingredient is null) return NotFoundResponse<GeneralResponse>();

        if (await IsUsedAnywhereAsync(id))
        {
            ingredient.IsDeleted = true;
            await _db.SaveChangesAsync();
            return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Ingredient is in use, soft deleted." };
        }

        _db.Remove(ingredient);
        await _db.SaveChangesAsync();
        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Ingredient permanently deleted." };
    }

    public async Task<GeneralResponse> AdminUpdate(IngredientCreateDto dto, IFormFile? imageFile, IWebHostEnvironment webHostEnvironment, string lang, Guid userId)
    {
        var ingredient = await _db.Ingredients
            .Include(i => i.IngredientUnits)
            .FirstOrDefaultAsync(i => i.Id == dto.Id);

        if (ingredient == null) return NotFoundResponse<GeneralResponse>();

        var (gramsByUnit, unitsError) = await BuildUnitConversionsAsync(dto.DefaultUnitId, dto.AdditionalUnits);
        if (unitsError is not null)
        {
            return new GeneralResponse
            {
                Successful = false,
                StatusCode = 400,
                Message = "Invalid unit conversions",
                ErrorCode = unitsError
            };
        }

        if (await ValidateDetailsAsync(dto, ingredient) is { } error) return error;

        var removedUnitIds = ingredient.IngredientUnits.Select(iu => iu.UnitId).Where(unitId => !gramsByUnit.ContainsKey(unitId)).ToList();
        if (await IsAnyUnitInUseAsync(ingredient.Id, removedUnitIds))
            return new GeneralResponse { Successful = false, StatusCode = 409, Message = "A removed unit is still in use.", ErrorCode = ApiErrors.Ingredient.InUse };

        var uploadFolder = Path.Combine(webHostEnvironment.WebRootPath, "images", "ingredients");
        var finalPhotoUrl = ingredient.ImageUrl;

        if (imageFile is { Length: > 0 })
        {
            var uploadResult = await _imageService.SaveImageAsync(
                imageFile: imageFile,
                subfolder: "ingredients",
                targetWidth: 1200,
                targetHeight: 0,
                resizeType: ImageResizeType.Max,
                customFileNameWithoutExt: $"{ingredient.Id}_{Guid.NewGuid()}",
                oldFileName: ingredient.ImageUrl,
                defaultFileName: ImageConstants.DefaultIngredient);

            if (!uploadResult.Successful) return ImageErrorResponse(uploadResult);

            finalPhotoUrl = uploadResult.FileName!;
        }

        try
        {
            var shoppingCategoryId = await ResolveShoppingCategoryIdAsync(dto.ShoppingCategoryId);
            if (shoppingCategoryId is null) return ServerErrorResponse("No shopping categories available in database.");

            ingredient.Names = dto.Names;
            ingredient.Type = dto.Type;
            ingredient.Brand = dto.Brand;
            ingredient.Allergens = dto.Allergens;
            ingredient.Barcode = dto.Barcode;
            ingredient.ImageUrl = finalPhotoUrl;
            ingredient.ShoppingCategoryId = shoppingCategoryId.Value;
            ingredient.DefaultUnitId = dto.DefaultUnitId;
            ingredient.OffCategoryTag = dto.OffCategoryTag;
            ingredient.BaseIngredientId = dto.BaseIngredientId;

            ingredient.Calories = dto.Calories;
            ingredient.Proteins = dto.Proteins;
            ingredient.Fats = dto.Fats;
            ingredient.SaturatedFats = dto.SaturatedFats;
            ingredient.Carbohydrates = dto.Carbohydrates;
            ingredient.Sugars = dto.Sugars;
            ingredient.Fiber = dto.Fiber;
            ingredient.Salt = dto.Salt;

            ingredient.NutriScore = dto.NutriScore;
            ingredient.NovaClassification = dto.NovaClassification;
            ingredient.IsVegan = dto.IsVegan;
            ingredient.IsVegetarian = dto.IsVegetarian;
            ingredient.IsGlutenFree = dto.IsGlutenFree;
            ingredient.IsLactoseFree = dto.IsLactoseFree;

            ApplyUnitConversions(ingredient, gramsByUnit);

            await _db.SaveChangesAsync();

            return new GeneralResponse
            {
                Successful = true,
                StatusCode = 200,
                Message = "Ingredient updated successfully"
            };
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "An error occurred while updating ingredient ID {IngredientId}", dto.Id);
            return ServerErrorResponse("An error occurred while updating the ingredient.");
        }
    }

    public async Task<List<AdminIngredientPhotoDto>> AdminGetBasePhotos()
    {
        var ingredients = await _db.Ingredients
            .AsNoTracking()
            .Where(i => i.Type == IngredientType.Base && !i.IsDeleted)
            .Select(i => new
            {
                i.Id,
                i.Names,
                Category = i.ShoppingCategory.Code,
                RecipeCount = i.RecipeIngredients.Count(ri => !ri.Recipe.IsDeleted),
                i.Popularity,
                i.ImageUrl
            })
            .ToListAsync();

        return ingredients.Select(i => new AdminIngredientPhotoDto
        {
            Id = i.Id,
            Names = i.Names,
            ShoppingCategory = i.Category,
            RecipeCount = i.RecipeCount,
            Popularity = i.Popularity,
            // photos from the old script are named only by the ID
            HasNewPhoto = i.ImageUrl?.StartsWith($"{i.Id}_", StringComparison.OrdinalIgnoreCase) == true
        }).ToList();
    }

    public async Task<GeneralResponse> AdminSetPhoto(Guid id, IFormFile? imageFile)
    {
        var ingredient = await _db.Ingredients.FirstOrDefaultAsync(i => i.Id == id && !i.IsDeleted);
        if (ingredient is null) return NotFoundResponse<GeneralResponse>();

        var uploadResult = await _imageService.SaveImageAsync(
            imageFile: imageFile,
            subfolder: "ingredients",
            targetWidth: 1200,
            targetHeight: 0,
            resizeType: ImageResizeType.Max,
            customFileNameWithoutExt: $"{id}_{Guid.NewGuid()}");
        if (!uploadResult.Successful) return ImageErrorResponse(uploadResult);

        var oldPhoto = ingredient.ImageUrl;
        ingredient.ImageUrl = uploadResult.FileName;
        await _db.SaveChangesAsync();

        _imageService.DeleteImage("ingredients", oldPhoto, ImageConstants.DefaultIngredient);

        return new GeneralResponse { Successful = true, StatusCode = 200, Id = id, Message = "Photo saved" };
    }

    public async Task<ToggleBoolResponse> AdminToggleApproval(Guid id)
    {
        var ingredient = await _db.Ingredients.FirstOrDefaultAsync(i => i.Id == id);
        if (ingredient is null) return NotFoundResponse<ToggleBoolResponse>();

        ingredient.IsApproved = !ingredient.IsApproved;
        await _db.SaveChangesAsync();

        return new ToggleBoolResponse { Successful = true, StatusCode = 200, State = ingredient.IsApproved };
    }

    public async Task<ToggleBoolResponse> AdminToggleChecked(Guid id)
    {
        var ingredient = await _db.Ingredients.FirstOrDefaultAsync(i => i.Id == id);
        if (ingredient is null) return NotFoundResponse<ToggleBoolResponse>();

        ingredient.Checked = !ingredient.Checked;
        await _db.SaveChangesAsync();

        return new ToggleBoolResponse { Successful = true, StatusCode = 200, State = ingredient.Checked };
    }

    public async Task<List<ShoppingCategoryDisplayDto>> GetShoppingCategories(string baseUrl, string lang)
    {
        var categoriesRaw = await _db.ShoppingCategories
            .AsNoTracking()
            .ToListAsync();

        return categoriesRaw.AdaptWithLangAndBaseUrl<List<ShoppingCategoryDisplayDto>>(baseUrl, lang);
    }

    private async Task<Guid?> ResolveShoppingCategoryIdAsync(Guid? requestedId)
    {
        if (requestedId.HasValue && await _db.ShoppingCategories.AnyAsync(sc => sc.Id == requestedId.Value)) return requestedId.Value;

        var category = await _db.ShoppingCategories.AsNoTracking().FirstOrDefaultAsync(t => t.Code == "UNCATEGORIZED")
                       ?? await _db.ShoppingCategories.AsNoTracking().FirstOrDefaultAsync();
        return category?.Id;
    }

    private async Task<GeneralResponse?> ValidateDetailsAsync(IngredientCreateDto dto, Ingredient current)
    {
        dto.Brand = string.IsNullOrWhiteSpace(dto.Brand) ? null : dto.Brand.Trim();
        dto.Barcode = string.IsNullOrWhiteSpace(dto.Barcode) ? null : ValidationRules.NormalizeBarcode(dto.Barcode);
        dto.Allergens = dto.Allergens.Distinct().ToList();

        if (dto.Brand?.Length > MaxBrandLength) return InvalidDataResponse("Brand is too long.");
        if (!Enum.IsDefined(dto.Type)) return InvalidDataResponse("Ingredient type is not valid.");
        if (dto.Allergens.Except(Allergens.All).Any()) return InvalidDataResponse("Unknown allergen.");
        if (!await IsValidBaseIngredientAsync(dto, current)) return InvalidDataResponse("Base ingredient is not valid.");

        if (dto.Barcode is null || dto.Barcode == current.Barcode) return null;
        if (!ValidationRules.IsBarcode(dto.Barcode)) return InvalidDataResponse("Barcode is not valid.");

        return await _db.Ingredients.AnyAsync(i => i.Barcode == dto.Barcode && i.Id != current.Id)
            ? new GeneralResponse { Successful = false, StatusCode = 409, Message = "Barcode already exists.", ErrorCode = ApiErrors.Ingredient.BarcodeExists }
            : null;
    }

    private async Task<bool> IsValidBaseIngredientAsync(IngredientCreateDto dto, Ingredient current)
    {
        if (dto.Type == IngredientType.Base) return dto.BaseIngredientId is null;
        if (await _db.Ingredients.AnyAsync(i => i.BaseIngredientId == current.Id)) return false;
        if (dto.BaseIngredientId is null || dto.BaseIngredientId == current.BaseIngredientId) return true;

        return await _db.Ingredients.AnyAsync(i => i.Id == dto.BaseIngredientId && i.Type == IngredientType.Base && !i.IsDeleted);
    }

    private async Task<bool> IsAnyUnitInUseAsync(Guid ingredientId, List<Guid> unitIds)
    {
        if (unitIds.Count == 0) return false;

        return await _db.RecipeIngredients.AnyAsync(ri => ri.IngredientId == ingredientId && unitIds.Contains(ri.UnitId) && !ri.Recipe.IsDeleted)
               || await _db.MealPlanIngredients.AnyAsync(mpi => mpi.IngredientId == ingredientId && unitIds.Contains(mpi.UnitId) && !mpi.MealPlan.IsCooked)
               || await _db.InventoryItems.AnyAsync(ii => ii.IngredientId == ingredientId && unitIds.Contains(ii.UnitId))
               || await _db.ShoppingListItems.AnyAsync(si => si.IngredientId == ingredientId && unitIds.Contains(si.UnitId) && !si.IsPurchased);
    }

    private async Task<bool> IsUsedAnywhereAsync(Guid ingredientId) =>
        await _db.RecipeIngredients.AnyAsync(ri => ri.IngredientId == ingredientId)
        || await _db.MealPlanIngredients.AnyAsync(mpi => mpi.IngredientId == ingredientId)
        || await _db.InventoryItems.AnyAsync(ii => ii.IngredientId == ingredientId)
        || await _db.ShoppingListItems.AnyAsync(si => si.IngredientId == ingredientId)
        || await _db.Ingredients.AnyAsync(i => i.BaseIngredientId == ingredientId);

    private static T NotFoundResponse<T>() where T : GeneralResponse, new() =>
        new() { Successful = false, StatusCode = 404, Message = "Ingredient not found.", ErrorCode = ApiErrors.Ingredient.NotFound };

    private static GeneralResponse InvalidDataResponse(string message) =>
        new() { Successful = false, StatusCode = 400, Message = message, ErrorCode = ApiErrors.Ingredient.InvalidData };

    private static GeneralResponse ServerErrorResponse(string message) =>
        new() { Successful = false, StatusCode = 500, Message = message, ErrorCode = ApiErrors.Http.Server };

    private static GeneralResponse ImageErrorResponse(ImageProcessResult uploadResult) =>
        new() { Successful = false, StatusCode = uploadResult.StatusCode, Message = uploadResult.ErrorMessage ?? string.Empty, ErrorCode = HelperFunctions.ImageErrorCode(uploadResult.StatusCode) };
}
