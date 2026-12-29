using Microsoft.EntityFrameworkCore;

using Pinula.API;
using Pinula.API.Context;
using Pinula.API.Extensions;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;

public class RecipeBackendService : IRecipeBackendService
{
    private readonly PinulaDbContext _db;
    private readonly ITranslationService _translationService;
    private readonly IImageProcessingService _imageService;
    private readonly ILogger<RecipeBackendService> _logger;
    private readonly TimeProvider _timeProvider;

    public RecipeBackendService(PinulaDbContext db, ITranslationService translationService, IImageProcessingService imageProcessingService, ILogger<RecipeBackendService> logger, TimeProvider timeProvider)
    {
        _db = db;
        _translationService = translationService;
        _imageService = imageProcessingService;
        _logger = logger;
        _timeProvider = timeProvider;
    }

    public async Task<List<RecipePreviewDto>> GetFilteredPreviewsAsync(RecipeFilterParameters filter, Guid? currentUserId, string baseUrl, string lang)
    {
        var imageBaseUrl = $"{baseUrl}/images/recipes/";
        var defaultImage = ImageConstants.DefaultRecipe;

        var userDb = currentUserId.HasValue
            ? await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == currentUserId)
            : null;

        var query = _db.Recipes.AsNoTracking().AsQueryable();

        if (userDb is not null && userDb.Role == Roles.Admin && filter.IncludeUnapproved)
        {
            //Admin
        }
        else
        {
            query = query.Where(r => r.IsApproved && !r.IsDeleted);
        }

        if (!string.IsNullOrWhiteSpace(filter.SearchTerm))
        {
            var term = filter.SearchTerm.Trim().ToLower();
            query = query.Where(r =>
                (r.Titles[lang] != null && r.Titles[lang].ToLower().Contains(term)) ||
                (r.Titles["en"] != null && r.Titles["en"].ToLower().Contains(term)));
        }

        if (filter.CategoryId.HasValue)
            query = query.Where(r => r.Categories.Any(c => c.Id == filter.CategoryId));

        if (filter.MaxCookingTime.HasValue)
            query = query.Where(r => r.CookingTime <= filter.MaxCookingTime);

        if (filter.MinRating.HasValue)
            query = query.Where(r => r.Rating >= filter.MinRating);

        if (filter.MaxDifficulty.HasValue)
            query = query.Where(r => r.Difficulty <= filter.MaxDifficulty);

        if (filter.MaxCalories.HasValue)
            query = query.Where(r => r.Calories <= filter.MaxCalories);

        if (filter.OnlyFavorites && currentUserId.HasValue)
            query = query.Where(r => r.RecipeUsers.Any(ru => ru.UserId == currentUserId && ru.IsFavorite));

        if (filter.OnlyMine && currentUserId.HasValue)
            query = query.Where(r => r.UserId == currentUserId);

        query = filter.Sort switch
        {
            SortBy.Rating => filter.SortDescending ? query.OrderByDescending(r => r.Rating) : query.OrderBy(r => r.Rating),
            SortBy.CookingTime => filter.SortDescending ? query.OrderByDescending(r => r.CookingTime) : query.OrderBy(r => r.CookingTime),
            SortBy.Calories => filter.SortDescending ? query.OrderByDescending(r => r.Calories) : query.OrderBy(r => r.Calories),
            SortBy.Oldest => query.OrderBy(r => r.RecipeCreated),
            _ => query.OrderByDescending(r => r.RecipeCreated)
        };

        return await query
            .Skip(filter.Skip)
            .Take(filter.Amount)
            .Select(r => new RecipePreviewDto
            {
                Id = r.Id,
                Title = r.Titles.GetValueOrDefault(lang) ?? r.Titles.GetValueOrDefault("en") ?? "Title",
                PhotoUrl = $"{imageBaseUrl}{(string.IsNullOrWhiteSpace(r.PhotoUrl) ? defaultImage : r.PhotoUrl)}",
                CookingTime = r.CookingTime,
                Difficulty = (DifficultyLevel)r.Difficulty,
                Rating = r.Rating,
                UserName = r.User.Name,
                Calories = r.Calories,
                ServingsAmount = r.ServingsAmount,
                IsFavorite = currentUserId != null && r.RecipeUsers.Any(ru => ru.UserId == currentUserId && ru.IsFavorite),
                IsApproved = r.IsApproved,
                IsDeleted = r.IsDeleted,
                MacrosLabel = GetMacrosLabel(r.Calories, r.Proteins, r.Fats, r.Carbohydrates),
                Checked = r.Checked,
            }).ToListAsync();
    }

    public async Task<RecipeDetailsDto?> GetRecipeDetailsAsync(Guid recipeId, Guid? currentUserId, string baseUrl, string lang)
    {
        var userDb = currentUserId.HasValue && currentUserId != Guid.Empty
            ? await _db.Users.AsNoTracking().FirstOrDefaultAsync(u => u.Id == currentUserId)
            : null;

        if (!await CanViewRecipeAsync(recipeId, userDb)) return null;

        var recipeDb = await _db.Recipes.AsNoTrackingWithIdentityResolution()
            .Include(r => r.User)
            .Include(r => r.ServingUnit)
            .Include(r => r.RecipeIngredients).ThenInclude(ri => ri.Ingredient)
            .Include(r => r.RecipeIngredients).ThenInclude(ri => ri.Unit)
            .Include(r => r.RecipeSteps)
            .Include(r => r.Categories)
            .FirstOrDefaultAsync(r => r.Id == recipeId);

        if (recipeDb == null) return null;

        var recipe = recipeDb.AdaptWithLangAndBaseUrl<RecipeDetailsDto>(baseUrl, lang);

        var allComments = await _db.Comments.AsNoTracking()
            .Where(c => c.RecipeId == recipeId)
            .Select(c => new CommentDisplayDto
            {
                Id = c.Id,
                Text = c.Text ?? string.Empty,
                Rating = c.Rating,
                CreatedAt = c.CreatedAt ?? DateTime.UtcNow,
                UserId = c.User.Id,
                UserName = c.User.Name,
                UserSurname = c.User.Surname,
                IsApproved = c.IsApproved,
                IsEdited = c.IsEdited,
                IsDeleted = c.IsDeleted,
                EditedAt = c.EditedAt,
                ParentCommentId = c.ParentCommentId,
                Replies = new List<CommentDisplayDto>()
            }).OrderByDescending(c => c.CreatedAt).ToListAsync();

        var commentLookup = allComments.ToDictionary(c => c.Id);
        var rootComments = new List<CommentDisplayDto>();

        foreach (var comment in allComments)
        {
            if (comment.ParentCommentId.HasValue && commentLookup.ContainsKey(comment.ParentCommentId.Value))
            {
                commentLookup[comment.ParentCommentId.Value].Replies.Add(comment);
            }
            else
            {
                rootComments.Add(comment);
            }
        }
        recipe.Comments = rootComments;

        if (userDb is null) return recipe;

        recipe.UserAlreadyRated = allComments.Any(c => c.UserId == currentUserId && c.Rating != null && c.IsApproved);
        recipe.IsFavorite = await _db.RecipeUsers.AnyAsync(ru => ru.UserId == currentUserId && ru.IsFavorite && ru.RecipeId == recipeId);

        if (userDb.GroupId is null) return recipe;

        var ingredientIds = recipe.RecipeIngredients.Select(ri => ri.IngredientId).Distinct().ToList();
        var inventoryItemsDb = await _db.InventoryItems
            .AsNoTracking()
            .Include(i => i.Ingredient)
            .IncludeCurrentAllocations(_timeProvider.GetUtcToday())
            .Where(i => i.GroupId == userDb.GroupId)
            .WhereCoversAny(ingredientIds)
            .ToListAsync();

        recipe.RecipeIngredients.FillQuantityInInventory(inventoryItemsDb);

        return recipe;
    }

    private Task<bool> CanViewRecipeAsync(Guid recipeId, User? user)
    {
        if (user?.Role == Roles.Admin) return _db.Recipes.AnyAsync(r => r.Id == recipeId);

        var userId = user?.Id;
        var groupId = user?.GroupId;

        return _db.Recipes.AnyAsync(r => r.Id == recipeId && (
            (r.IsApproved && !r.IsDeleted) ||
            (userId != null && r.UserId == userId && !r.IsDeleted) ||
            (groupId != null && r.MealPlans.Any(mp => mp.GroupId == groupId))));
    }

    public async Task<GeneralResponse> CreateRecipeAsync(Guid userId, RecipeCreateDto dto, IFormFile? imageFile, string lang)
    {
        var dbUser = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (dbUser is null) return new GeneralResponse { Successful = false, StatusCode = 404, Message = "User not found.", ErrorCode = ApiErrors.Http.NotFound };
        if (!dbUser.CanCreateRecipes) return new GeneralResponse { Successful = false, StatusCode = 403, Message = "User is not allowed to create recipes.", ErrorCode = ApiErrors.Recipe.CreationNotAllowed };
        if (!IsValidRecipe(dto)) return InvalidRecipeDataResponse();
        if (!await AreIngredientsAvailableAsync(dto, null)) return IngredientNotFoundResponse();
        var conversionFactors = await GetConversionFactorsAsync(dto);
        if (conversionFactors is null) return UnitNotFoundResponse();

        string finalPhotoUrl = ImageConstants.DefaultRecipe;
        Guid newRecipeGuid = Guid.NewGuid();

        if (imageFile is { Length: > 0 })
        {
            var processedImage = await ProcessAndSaveImageAsync(imageFile, newRecipeGuid);
            if (!processedImage.IsSuccess) return ImageErrorResponse(processedImage.StatusCode, processedImage.Error);
            finalPhotoUrl = processedImage.FileName;
        }

        var ingredientIds = dto.RecipeIngredients.Select(x => x.Ingredient.Id).ToList();
        var dbIngredients = await _db.Ingredients.Where(x => ingredientIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id);
        var dbCategories = await _db.Categories.ToDictionaryAsync(x => x.Id);

        string targetLang = lang == "en" ? "cs" : "en";
        var titleTranslated = await _translationService.TranslateTextAsync(dto.Title, targetLang) ?? dto.Title;
        var titles = new Dictionary<string, string> { { lang, dto.Title }, { targetLang, titleTranslated } };

        var newRecipe = new Recipe
        {
            Id = newRecipeGuid,
            UserId = userId,
            OriginalLanguage = lang,
            Titles = titles,
            PhotoUrl = finalPhotoUrl,
            CookingTime = dto.CookingTime,
            ServingsAmount = dto.ServingsAmount,
            ServingUnitId = dto.ServingUnit,
            Difficulty = dto.Difficulty,
            RecipeCreated = DateTime.UtcNow,
            Rating = 0,
            UsersRated = 0
        };

        var newIngredients = CreateRecipeIngredients(newRecipe.Id, dto, conversionFactors);
        foreach (var recipeIngredient in newIngredients) newRecipe.RecipeIngredients.Add(recipeIngredient);

        RecipeCalculator.ApplyIngredients(newRecipe, newIngredients, dbIngredients);
        RecipeCalculator.ApplyCategories(newRecipe, dto.CategoriesIds, dbCategories);

        foreach (var step in dto.RecipeSteps)
        {
            var descriptionTranslated = await _translationService.TranslateTextAsync(step.Description, targetLang) ?? step.Description;
            newRecipe.RecipeSteps.Add(new RecipeStep
            {
                Id = Guid.NewGuid(),
                RecipeId = newRecipe.Id,
                Descriptions = new Dictionary<string, string> { { lang, step.Description }, { targetLang, descriptionTranslated } },
                StepNumber = step.StepNumber
            });
        }

        _db.Recipes.Add(newRecipe);
        await _db.SaveChangesAsync();

        return new GeneralResponse { Successful = true, StatusCode = 201, Id = newRecipe.Id, Message = "Recipe created" };
    }

    public async Task<GeneralResponse> UpdateRecipeAsync(Guid id, Guid userId, RecipeCreateDto dto, IFormFile? imageFile, string lang)
    {
        var existingRecipe = await _db.Recipes.Include(r => r.Categories).FirstOrDefaultAsync(r => r.Id == id && !r.IsDeleted);
        if (existingRecipe is null) return RecipeNotFoundResponse<GeneralResponse>();

        var isAdmin = await _db.Users.AnyAsync(u => u.Id == userId && u.Role == Roles.Admin);
        if (existingRecipe.UserId != userId && !isAdmin) return new GeneralResponse { Successful = false, StatusCode = 403, Message = "Only the author can edit the recipe.", ErrorCode = ApiErrors.Recipe.NotOwner };
        if (!IsValidRecipe(dto)) return InvalidRecipeDataResponse();
        if (!await AreIngredientsAvailableAsync(dto, id)) return IngredientNotFoundResponse();
        var conversionFactors = await GetConversionFactorsAsync(dto);
        if (conversionFactors is null) return UnitNotFoundResponse();

        var oldPhoto = existingRecipe.PhotoUrl;
        string? newPhoto = null;

        if (imageFile is { Length: > 0 })
        {
            var processedImage = await ProcessAndSaveImageAsync(imageFile, existingRecipe.Id);
            if (!processedImage.IsSuccess) return ImageErrorResponse(processedImage.StatusCode, processedImage.Error);
            newPhoto = processedImage.FileName;
        }

        try
        {
            var oldSteps = await _db.RecipeSteps.AsNoTracking().Where(rs => rs.RecipeId == id).ToListAsync();
            var newSteps = new List<RecipeStep>();
            foreach (var step in dto.RecipeSteps)
            {
                var oldStep = oldSteps.Find(s => s.Id == step.Id) ?? oldSteps.Find(s => s.Descriptions.GetValueOrDefault(lang) == step.Description);
                newSteps.Add(new RecipeStep
                {
                    Id = Guid.NewGuid(),
                    RecipeId = id,
                    StepNumber = step.StepNumber,
                    Descriptions = await UpdateTranslationsAsync(oldStep?.Descriptions, step.Description, lang, isAdmin)
                });
            }

            existingRecipe.Titles = await UpdateTranslationsAsync(existingRecipe.Titles, dto.Title, lang, isAdmin);
            existingRecipe.PhotoUrl = newPhoto ?? oldPhoto;
            existingRecipe.CookingTime = dto.CookingTime;
            existingRecipe.ServingsAmount = dto.ServingsAmount;
            existingRecipe.ServingUnitId = dto.ServingUnit;
            existingRecipe.Difficulty = dto.Difficulty;

            var ingredientIds = dto.RecipeIngredients.Select(x => x.Ingredient.Id).ToList();
            var dbIngredients = await _db.Ingredients.Where(x => ingredientIds.Contains(x.Id)).ToDictionaryAsync(x => x.Id);
            var dbCategories = await _db.Categories.ToDictionaryAsync(x => x.Id);
            var newIngredients = CreateRecipeIngredients(id, dto, conversionFactors);

            RecipeCalculator.ApplyIngredients(existingRecipe, newIngredients, dbIngredients);
            RecipeCalculator.ApplyCategories(existingRecipe, dto.CategoriesIds, dbCategories);

            await using var transaction = await _db.Database.BeginTransactionAsync();

            await _db.RecipeIngredients.Where(ri => ri.RecipeId == id).ExecuteDeleteAsync();
            await _db.RecipeSteps.Where(rs => rs.RecipeId == id).ExecuteDeleteAsync();
            _db.RecipeIngredients.AddRange(newIngredients);
            _db.RecipeSteps.AddRange(newSteps);
            await _db.SaveChangesAsync();

            await transaction.CommitAsync();
        }
        catch (Exception ex)
        {
            _logger.LogError(ex, "Error occurred while updating recipe {RecipeId}", id);
            _imageService.DeleteImage("recipes", newPhoto);
            return new GeneralResponse { Successful = false, StatusCode = 500, Message = "An error occurred while updating the recipe.", ErrorCode = ApiErrors.Http.Server };
        }

        if (newPhoto is not null) _imageService.DeleteImage("recipes", oldPhoto, ImageConstants.DefaultRecipe);

        return new GeneralResponse { Successful = true, StatusCode = 200, Id = id, Message = "Recipe updated successfully" };
    }

    public async Task<GeneralResponse> DeleteRecipeAsync(Guid id, Guid userId)
    {
        var recipe = await _db.Recipes.FirstOrDefaultAsync(r => r.Id == id && !r.IsDeleted);
        if (recipe is null) return RecipeNotFoundResponse<GeneralResponse>();
        if (recipe.UserId != userId) return new GeneralResponse { Successful = false, StatusCode = 403, Message = "Only the author can delete the recipe.", ErrorCode = ApiErrors.Recipe.NotOwner };

        recipe.IsDeleted = true;
        await _db.SaveChangesAsync();

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Recipe deleted" };
    }

    public async Task<ToggleFavoriteResponse> ToggleFavoriteAsync(Guid recipeId, Guid userId)
    {
        var favorite = await _db.RecipeUsers.FirstOrDefaultAsync(ru => ru.RecipeId == recipeId && ru.UserId == userId);

        if (favorite is not { IsFavorite: true })
        {
            var canBeFavorited = await _db.Recipes.AnyAsync(r => r.Id == recipeId && r.IsApproved && !r.IsDeleted);
            if (!canBeFavorited) return RecipeNotFoundResponse<ToggleFavoriteResponse>();
        }

        if (favorite == null)
        {
            _db.RecipeUsers.Add(new RecipeUser { RecipeId = recipeId, UserId = userId, IsFavorite = true });
            await _db.SaveChangesAsync();
            return new ToggleFavoriteResponse { Successful = true, StatusCode = 200, IsFavorite = true };
        }

        favorite.IsFavorite = !favorite.IsFavorite;
        await _db.SaveChangesAsync();
        return new ToggleFavoriteResponse { Successful = true, StatusCode = 200, IsFavorite = favorite.IsFavorite };
    }

    public async Task<CommentPostResponse> PostCommentAsync(Guid userId, CommentCreateDto dto, string lang)
    {
        var dbUser = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (dbUser is null) return new CommentPostResponse { Successful = false, StatusCode = 404, Message = "User not found.", ErrorCode = ApiErrors.Http.NotFound };
        if (!dbUser.CanComment) return CommentNotAllowedResponse<CommentPostResponse>();

        if (!await CanViewRecipeAsync(dto.RecipeId, dbUser)) return RecipeNotFoundResponse<CommentPostResponse>();

        if (dto.ParentCommentId.HasValue)
        {
            if (!await _db.Comments.AnyAsync(c => c.Id == dto.ParentCommentId && c.RecipeId == dto.RecipeId))
                return new CommentPostResponse { Successful = false, StatusCode = 404, Message = "Parent comment not found.", ErrorCode = ApiErrors.Comment.ParentNotFound };
            dto.Rating = null;
        }

        if (dto.Rating.HasValue)
        {
            var alreadyRated = await _db.Comments.AnyAsync(c => c.RecipeId == dto.RecipeId && c.UserId == userId && c.Rating != null && c.IsApproved);
            if (alreadyRated) return new CommentPostResponse { Successful = false, StatusCode = 409, Message = "You have already rated this recipe.", ErrorCode = ApiErrors.Comment.AlreadyRated };
        }

        var commentDb = new Comment
        {
            Id = Guid.NewGuid(),
            RecipeId = dto.RecipeId,
            UserId = userId,
            CreatedAt = DateTime.UtcNow,
            LanguageCode = lang,
            Text = dto.Text,
            Rating = dto.Rating,
            ParentCommentId = dto.ParentCommentId,
        };

        _db.Comments.Add(commentDb);
        await _db.SaveChangesAsync();

        decimal newAvg = 0;
        int newCount = 0;

        var stats = await _db.Comments
            .Where(c => c.RecipeId == dto.RecipeId && c.Rating.HasValue && c.IsApproved)
            .GroupBy(c => c.RecipeId)
            .Select(g => new { Avg = g.Average(c => (decimal?)c.Rating) ?? 0, Count = g.Count() })
            .FirstOrDefaultAsync();

        if (stats != null)
        {
            var recipe = await _db.Recipes.FindAsync(dto.RecipeId);
            if (recipe != null)
            {
                recipe.Rating = stats.Avg;
                recipe.UsersRated = stats.Count;
                newAvg = stats.Avg;
                newCount = stats.Count;
                await _db.SaveChangesAsync();
            }
        }

        return new CommentPostResponse
        {
            Successful = true,
            StatusCode = 201,
            NewAverageRating = newAvg,
            NewUsersRatedCount = newCount,
            NewComment = new CommentDisplayDto
            {
                Id = commentDb.Id,
                Text = commentDb.Text ?? "",
                Rating = commentDb.Rating,
                CreatedAt = commentDb.CreatedAt ?? DateTime.UtcNow,
                UserName = dbUser.Name,
                UserSurname = dbUser.Surname ?? "",
                ParentCommentId = commentDb.ParentCommentId,
                Replies = new List<CommentDisplayDto>(),
                IsApproved = true,
                UserId = userId,
            }
        };
    }

    public async Task<CommentDeleteResponse> DeleteCommentAsync(Guid commentId, Guid userId)
    {
        var comment = await _db.Comments.FirstOrDefaultAsync(c => c.Id == commentId && !c.IsDeleted);
        if (comment == null) return CommentNotFoundResponse<CommentDeleteResponse>();
        if (comment.UserId != userId) return CommentNotOwnerResponse<CommentDeleteResponse>();

        comment.IsDeleted = true;
        comment.Rating = null;
        await _db.SaveChangesAsync();

        return await RecalculateRecipeRating(comment.RecipeId, userId);
    }

    public async Task<CommentDeleteResponse> UpdateCommentAsync(Guid commentId, Guid userId, CommentCreateDto dto)
    {
        var dbUser = await _db.Users.FirstOrDefaultAsync(u => u.Id == userId);
        if (dbUser is null || !dbUser.CanComment) return CommentNotAllowedResponse<CommentDeleteResponse>();

        var commentDb = await _db.Comments.FirstOrDefaultAsync(c => c.Id == commentId && !c.IsDeleted);
        if (commentDb is null) return CommentNotFoundResponse<CommentDeleteResponse>();
        if (commentDb.UserId != userId) return CommentNotOwnerResponse<CommentDeleteResponse>();
        if (!commentDb.IsApproved) return CommentNotAllowedResponse<CommentDeleteResponse>();

        bool isRatingChanged = commentDb.Rating != dto.Rating;

        commentDb.IsEdited = true;
        commentDb.EditedAt = DateTime.UtcNow;
        commentDb.Text = dto.Text;
        commentDb.Rating = dto.Rating;
        await _db.SaveChangesAsync();

        if (isRatingChanged)
        {
            return await RecalculateRecipeRating(commentDb.RecipeId, userId);
        }

        var recipe = await _db.Recipes.FirstOrDefaultAsync(r => r.Id == commentDb.RecipeId);
        return new CommentDeleteResponse
        {
            Successful = true,
            StatusCode = 200,
            UserAlreadyRated = await _db.Comments.AnyAsync(c => c.RecipeId == commentDb.RecipeId && c.UserId == userId && c.IsApproved && c.Rating.HasValue),
            NewAverageRating = recipe?.Rating ?? 0,
            NewUsersRatedCount = recipe?.UsersRated ?? 0
        };
    }

    public async Task<GeneralResponse> AdminPublishRecipeAsync(Guid recipeId, IFormFile? imageFile)
    {
        var recipe = await _db.Recipes.FirstOrDefaultAsync(r => r.Id == recipeId && !r.IsDeleted);
        if (recipe is null) return RecipeNotFoundResponse<GeneralResponse>();

        var processedImage = await ProcessAndSaveImageAsync(imageFile, recipe.Id);
        if (!processedImage.IsSuccess) return ImageErrorResponse(processedImage.StatusCode, processedImage.Error);

        var oldPhoto = recipe.PhotoUrl;
        recipe.PhotoUrl = processedImage.FileName;
        recipe.IsApproved = true;
        recipe.Checked = true;
        await _db.SaveChangesAsync();

        _imageService.DeleteImage("recipes", oldPhoto, ImageConstants.DefaultRecipe);

        return new GeneralResponse { Successful = true, StatusCode = 200, Id = recipe.Id, Message = "Recipe published" };
    }

    public async Task<ToggleBoolResponse> AdminToggleApprovalAsync(Guid recipeId)
    {
        var recipe = await _db.Recipes.FirstOrDefaultAsync(r => r.Id == recipeId);
        if (recipe is null) return RecipeNotFoundResponse<ToggleBoolResponse>();

        recipe.IsApproved = !recipe.IsApproved;
        await _db.SaveChangesAsync();
        return new ToggleBoolResponse { Successful = true, StatusCode = 200, State = recipe.IsApproved };
    }

    public async Task<ToggleBoolResponse> AdminToggleCheckedAsync(Guid recipeId)
    {
        var recipe = await _db.Recipes.FirstOrDefaultAsync(r => r.Id == recipeId);
        if (recipe is null) return RecipeNotFoundResponse<ToggleBoolResponse>();

        recipe.Checked = !recipe.Checked;
        await _db.SaveChangesAsync();
        return new ToggleBoolResponse { Successful = true, StatusCode = 200, State = recipe.Checked };
    }

    public async Task<List<AdminCommentDto>> AdminGetAllCommentsAsync(string lang)
    {
        return await _db.Comments.AsNoTracking()
            .Include(c => c.Recipe)
            .Include(c => c.User)
            .OrderByDescending(c => c.CreatedAt)
            .Select(c => new AdminCommentDto
            {
                Id = c.Id,
                Text = c.Text ?? string.Empty,
                UserName = c.User.Name,
                UserSurname = c.User.Surname,
                CreatedAt = c.CreatedAt ?? DateTime.UtcNow,
                IsApproved = c.IsApproved,
                RecipeId = c.RecipeId,
                RecipeName = c.Recipe.Titles.GetValueOrDefault(lang) ?? c.Recipe.Titles.GetValueOrDefault("en") ?? "recipe title"
            }).ToListAsync();
    }

    public async Task<GeneralResponse> AdminToggleCommentApprovalAsync(Guid commentId)
    {
        var comment = await _db.Comments.FirstOrDefaultAsync(c => c.Id == commentId);
        if (comment is null) return CommentNotFoundResponse<GeneralResponse>();

        comment.IsApproved = !comment.IsApproved;

        if (comment.IsApproved && comment.Rating.HasValue)
        {
            var hasAnotherActiveRating = await _db.Comments.AnyAsync(c => c.UserId == comment.UserId && c.RecipeId == comment.RecipeId && c.Id != commentId && c.Rating.HasValue && c.IsApproved);
            if (hasAnotherActiveRating) comment.Rating = null;
        }

        await _db.SaveChangesAsync();
        await RecalculateRecipeRating(comment.RecipeId, comment.UserId);

        return new GeneralResponse { Successful = true, StatusCode = 200, Message = "Status toggled" };
    }

    //Private

    private async Task<Dictionary<string, string>> UpdateTranslationsAsync(Dictionary<string, string>? current, string text, string lang, bool keepOtherLanguage)
    {
        if (current is not null && current.GetValueOrDefault(lang) == text) return current;

        string otherLang = lang == "en" ? "cs" : "en";
        var otherText = keepOtherLanguage ? current?.GetValueOrDefault(otherLang) : null;
        otherText ??= await _translationService.TranslateTextAsync(text, otherLang) ?? text;

        return new Dictionary<string, string> { [lang] = text, [otherLang] = otherText };
    }

    private static bool IsValidRecipe(RecipeCreateDto dto) =>
        !string.IsNullOrWhiteSpace(dto.Title)
        && dto.CookingTime > 0
        && dto.ServingsAmount > 0
        && dto.RecipeIngredients.Count > 0
        && dto.RecipeIngredients.All(i => i.Quantity > 0)
        && dto.RecipeIngredients.DistinctBy(i => i.Ingredient.Id).Count() == dto.RecipeIngredients.Count
        && dto.RecipeSteps.All(s => !string.IsNullOrWhiteSpace(s.Description));

    private async Task<bool> AreIngredientsAvailableAsync(RecipeCreateDto dto, Guid? recipeId)
    {
        var ingredientIds = dto.RecipeIngredients.Select(i => i.Ingredient.Id).Distinct().ToList();
        var availableCount = await _db.Ingredients.CountAsync(i => ingredientIds.Contains(i.Id)
            && (!i.IsDeleted || (recipeId != null && i.RecipeIngredients.Any(ri => ri.RecipeId == recipeId))));

        return availableCount == ingredientIds.Count;
    }

    private async Task<Dictionary<(Guid IngredientId, Guid UnitId), decimal>?> GetConversionFactorsAsync(RecipeCreateDto dto)
    {
        var conversionFactors = await _db.GetConversionFactorsAsync(dto.RecipeIngredients.Select(i => (i.Ingredient.Id, i.Unit.Id)).ToList());
        return dto.RecipeIngredients.All(i => conversionFactors.GetValueOrDefault((i.Ingredient.Id, i.Unit.Id)) > 0) ? conversionFactors : null;
    }

    private static List<RecipeIngredient> CreateRecipeIngredients(Guid recipeId, RecipeCreateDto dto, Dictionary<(Guid IngredientId, Guid UnitId), decimal> conversionFactors) =>
        dto.RecipeIngredients.Select(i => new RecipeIngredient
        {
            RecipeId = recipeId,
            IngredientId = i.Ingredient.Id,
            Quantity = i.Quantity,
            UnitId = i.Unit.Id,
            ConversionFactor = conversionFactors[(i.Ingredient.Id, i.Unit.Id)]
        }).ToList();

    private static GeneralResponse UnitNotFoundResponse() =>
        new() { Successful = false, StatusCode = 404, Message = "Some units are not defined for their ingredient.", ErrorCode = ApiErrors.Recipe.UnitNotFound };

    private static GeneralResponse IngredientNotFoundResponse() =>
        new() { Successful = false, StatusCode = 404, Message = "Some ingredients do not exist.", ErrorCode = ApiErrors.Recipe.IngredientNotFound };

    private static GeneralResponse InvalidRecipeDataResponse() =>
        new() { Successful = false, StatusCode = 400, Message = "Recipe data are invalid.", ErrorCode = ApiErrors.Recipe.InvalidData };

    private static GeneralResponse ImageErrorResponse(int statusCode, string message) =>
        new() { Successful = false, StatusCode = statusCode, Message = message, ErrorCode = HelperFunctions.ImageErrorCode(statusCode) };

    private static T RecipeNotFoundResponse<T>() where T : GeneralResponse, new() =>
        new() { Successful = false, StatusCode = 404, Message = "Recipe not found.", ErrorCode = ApiErrors.Recipe.NotFound };

    private static T CommentNotFoundResponse<T>() where T : GeneralResponse, new() =>
        new() { Successful = false, StatusCode = 404, Message = "Comment not found.", ErrorCode = ApiErrors.Comment.NotFound };

    private static T CommentNotOwnerResponse<T>() where T : GeneralResponse, new() =>
        new() { Successful = false, StatusCode = 403, Message = "Only the author can change the comment.", ErrorCode = ApiErrors.Comment.NotOwner };

    private static T CommentNotAllowedResponse<T>() where T : GeneralResponse, new() =>
        new() { Successful = false, StatusCode = 403, Message = "User is not allowed to comment.", ErrorCode = ApiErrors.Comment.NotAllowed };

    private async Task<CommentDeleteResponse> RecalculateRecipeRating(Guid recipeId, Guid userId)
    {
        var ratings = await _db.Comments.AsNoTracking().Where(c => c.RecipeId == recipeId && c.Rating.HasValue && c.IsApproved).Select(c => (decimal)c.Rating!).ToListAsync();
        decimal newAvg = ratings.Any() ? ratings.Average() : 0;
        int newCount = ratings.Count;

        var recipe = await _db.Recipes.FirstOrDefaultAsync(r => r.Id == recipeId);
        if (recipe != null)
        {
            recipe.Rating = newAvg;
            recipe.UsersRated = newCount;
            await _db.SaveChangesAsync();
        }

        return new CommentDeleteResponse
        {
            Successful = true,
            StatusCode = 200,
            UserAlreadyRated = await _db.Comments.AnyAsync(c => c.RecipeId == recipeId && c.UserId == userId && c.IsApproved && c.Rating.HasValue),
            NewAverageRating = newAvg,
            NewUsersRatedCount = newCount
        };
    }

    private async Task<(bool IsSuccess, int StatusCode, string FileName, string Error)> ProcessAndSaveImageAsync(IFormFile? imageFile, Guid? id)
    {
        var customName = id.HasValue ? $"{id}_{Guid.NewGuid()}" : null;

        var result = await _imageService.SaveImageAsync(
            imageFile: imageFile,
            subfolder: "recipes",
            targetWidth: 1200,
            targetHeight: 0,
            resizeType: ImageResizeType.Max,
            customFileNameWithoutExt: customName);

        return (result.Successful, result.StatusCode, result.FileName ?? string.Empty, result.ErrorMessage ?? string.Empty);
    }

    private static string GetMacrosLabel(decimal? Calories, decimal? Proteins, decimal? Fats, decimal? Carbohydrates)
    {
        if (!Calories.HasValue || !Proteins.HasValue || !Fats.HasValue || !Carbohydrates.HasValue) return "Unknown";

        var c = Calories.Value;
        var p = Proteins.Value;
        var f = Fats.Value;
        var cb = Carbohydrates.Value;

        if (c == 0) return "Light";
        if (c > 800 || (f > 30 && cb > 80)) return "Cheat Meal";
        if (p > 25 && f < 15) return "High Protein";
        if (cb < 20 && f > 10) return "Low Carb";
        if (cb > 60 && f < 10) return "Energy";
        return "Balanced";
    }
}
