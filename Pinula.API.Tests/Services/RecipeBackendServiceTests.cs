using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.EntityFrameworkCore;
using Moq;
using Pinula.API.Context;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.API.Tests.TestHelpers;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;
using SkiaSharp;

namespace Pinula.API.Tests.Services;

public class RecipeBackendServiceTests : IDisposable
{
    private readonly PinulaDbContext _db;
    private readonly SqliteConnection _connection;
    private readonly Guid _groupId = Guid.NewGuid();
    private readonly Guid _otherGroupId = Guid.NewGuid();
    private readonly Guid _authorId = Guid.NewGuid();
    private readonly Guid _viewerId = Guid.NewGuid();
    private readonly Guid _adminId = Guid.NewGuid();
    private readonly Guid _pieceId = Guid.NewGuid();

    public RecipeBackendServiceTests()
    {
        (_db, _connection) = TestDbContextFactory.CreateInMemoryDbContext();

        _db.Groups.AddRange(
            new Group { Id = _groupId, Name = "Home", InviteCode = "AAAA-BBBB-CCCC" },
            new Group { Id = _otherGroupId, Name = "Other", InviteCode = "DDDD-EEEE-FFFF" });
        _db.Users.AddRange(
            NewUser(_authorId, "author@example.com", "user", _otherGroupId),
            NewUser(_viewerId, "viewer@example.com", "user", _groupId),
            NewUser(_adminId, "admin@example.com", Roles.Admin, null));
        _db.Units.Add(new Unit { Id = _pieceId, Code = "pc" });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private static User NewUser(Guid id, string email, string role, Guid? groupId) => new()
    {
        Id = id, Email = email, Name = "Test", Surname = "User", Role = role, PasswordHash = "hash", GroupId = groupId
    };

    private RecipeBackendService CreateService(ITranslationService? translation = null) =>
        new(_db, translation ?? Mock.Of<ITranslationService>(), Mock.Of<IImageProcessingService>(), NullLogger<RecipeBackendService>.Instance, TimeProvider.System);

    private Guid AddRecipe(bool isApproved, bool isDeleted)
    {
        var id = Guid.NewGuid();
        _db.Recipes.Add(new Recipe { Id = id, UserId = _authorId, PhotoUrl = "r.png", ServingUnitId = _pieceId, IsApproved = isApproved, IsDeleted = isDeleted });
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
        return id;
    }

    private void AddMealPlan(Guid recipeId, Guid groupId)
    {
        _db.MealPlans.Add(new MealPlan { Id = Guid.NewGuid(), RecipeId = recipeId, GroupId = groupId, Date = DateTime.UtcNow, MealType = MealType.Lunch, Servings = 1 });
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
    }

    private Task<RecipeDetailsDto?> GetAsync(Guid recipeId, Guid? userId) =>
        CreateService().GetRecipeDetailsAsync(recipeId, userId, "http://localhost", "en");

    [Fact]
    public async Task GetDetails_NonExistingRecipe_ReturnsNull()
    {
        (await GetAsync(Guid.NewGuid(), _viewerId)).Should().BeNull();
    }

    [Fact]
    public async Task GetDetails_ApprovedRecipe_IsVisibleToAnonymous()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);

        (await GetAsync(recipeId, null)).Should().NotBeNull();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task GetDetails_UnavailableRecipe_IsHiddenFromOtherUsersAndAnonymous(bool isApproved, bool isDeleted)
    {
        var recipeId = AddRecipe(isApproved, isDeleted);

        (await GetAsync(recipeId, null)).Should().BeNull();
        (await GetAsync(recipeId, _viewerId)).Should().BeNull();
    }

    [Fact]
    public async Task GetDetails_UnapprovedRecipe_IsVisibleToAuthor()
    {
        var recipeId = AddRecipe(isApproved: false, isDeleted: false);

        (await GetAsync(recipeId, _authorId)).Should().NotBeNull();
    }

    [Fact]
    public async Task GetDetails_DeletedRecipe_IsHiddenFromAuthor()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: true);

        (await GetAsync(recipeId, _authorId)).Should().BeNull();
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    public async Task GetDetails_UnavailableRecipe_IsVisibleToAdmin(bool isApproved, bool isDeleted)
    {
        var recipeId = AddRecipe(isApproved, isDeleted);

        (await GetAsync(recipeId, _adminId)).Should().NotBeNull();
    }

    [Fact]
    public async Task GetDetails_DeletedRecipeInGroupMealPlan_IsVisibleToGroupMember()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: true);
        AddMealPlan(recipeId, _groupId);

        (await GetAsync(recipeId, _viewerId)).Should().NotBeNull();
    }

    [Fact]
    public async Task GetDetails_DeletedRecipeInOtherGroupMealPlan_IsHidden()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: true);
        AddMealPlan(recipeId, _otherGroupId);

        (await GetAsync(recipeId, _viewerId)).Should().BeNull();
    }

    private Guid AddComment(Guid recipeId, Guid userId, short? rating = null, bool isApproved = true)
    {
        var id = Guid.NewGuid();
        _db.Comments.Add(new Comment { Id = id, RecipeId = recipeId, UserId = userId, Text = "text", Rating = rating, IsApproved = isApproved, CreatedAt = DateTime.UtcNow });
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
        return id;
    }

    private void RevokePermissions(Guid userId)
    {
        var user = _db.Users.Single(u => u.Id == userId);
        user.CanComment = false;
        user.CanCreateRecipes = false;
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
    }

    private RecipeCreateDto ValidRecipeDto() => new()
    {
        Title = "Soup", CookingTime = 10, ServingsAmount = 2, ServingUnit = _pieceId, Difficulty = 1,
        RecipeIngredients = [new RecipeIngredientDisplayDto { Ingredient = new() { Id = Guid.NewGuid() }, Unit = new() { Id = _pieceId }, Quantity = 1 }],
        RecipeSteps = [new RecipeStepDisplayDto { StepNumber = 1, Description = "Cook" }]
    };

    private static void ShouldFail(GeneralResponse result, int statusCode, string errorCode)
    {
        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(statusCode);
        result.ErrorCode.Should().Be(errorCode);
    }

    [Fact]
    public async Task Create_UserWithoutPermission_IsRejected()
    {
        RevokePermissions(_authorId);

        var result = await CreateService().CreateRecipeAsync(_authorId, ValidRecipeDto(), null, "en");

        ShouldFail(result, 403, ApiErrors.Recipe.CreationNotAllowed);
        _db.Recipes.Should().BeEmpty();
    }

    public static TheoryData<Action<RecipeCreateDto>> InvalidRecipeChanges => new()
    {
        dto => dto.Title = " ",
        dto => dto.CookingTime = 0,
        dto => dto.ServingsAmount = 0,
        dto => dto.RecipeIngredients.Clear(),
        dto => dto.RecipeIngredients[0].Quantity = 0,
        dto => dto.RecipeSteps[0].Description = "",
        dto => dto.RecipeIngredients.Add(dto.RecipeIngredients[0])
    };

    [Theory]
    [MemberData(nameof(InvalidRecipeChanges))]
    public async Task Create_InvalidData_IsRejected(Action<RecipeCreateDto> change)
    {
        var dto = ValidRecipeDto();
        change(dto);

        var result = await CreateService().CreateRecipeAsync(_authorId, dto, null, "en");

        ShouldFail(result, 400, ApiErrors.Recipe.InvalidData);
        _db.Recipes.Should().BeEmpty();
    }

    [Theory]
    [MemberData(nameof(InvalidRecipeChanges))]
    public async Task Update_InvalidData_IsRejected(Action<RecipeCreateDto> change)
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        var dto = ValidRecipeDto();
        change(dto);

        var result = await CreateService().UpdateRecipeAsync(recipeId, _authorId, dto, null, "en");

        ShouldFail(result, 400, ApiErrors.Recipe.InvalidData);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task UpdateAndDelete_MissingOrDeletedRecipe_ReturnRecipeNotFound(bool exists)
    {
        var recipeId = exists ? AddRecipe(isApproved: true, isDeleted: true) : Guid.NewGuid();
        var service = CreateService();

        ShouldFail(await service.UpdateRecipeAsync(recipeId, _authorId, ValidRecipeDto(), null, "en"), 404, ApiErrors.Recipe.NotFound);
        ShouldFail(await service.DeleteRecipeAsync(recipeId, _authorId), 404, ApiErrors.Recipe.NotFound);
    }

    [Fact]
    public async Task UpdateAndDelete_OtherUsersRecipe_ReturnNotOwner()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        var service = CreateService();

        ShouldFail(await service.UpdateRecipeAsync(recipeId, _viewerId, ValidRecipeDto(), null, "en"), 403, ApiErrors.Recipe.NotOwner);
        ShouldFail(await service.DeleteRecipeAsync(recipeId, _viewerId), 403, ApiErrors.Recipe.NotOwner);
        (await _db.Recipes.SingleAsync(r => r.Id == recipeId)).IsDeleted.Should().BeFalse();
    }

    [Fact]
    public async Task ToggleFavoriteAndAdminToggles_MissingRecipe_ReturnRecipeNotFound()
    {
        var service = CreateService();

        ShouldFail(await service.ToggleFavoriteAsync(Guid.NewGuid(), _viewerId), 404, ApiErrors.Recipe.NotFound);
        ShouldFail(await service.AdminPublishRecipeAsync(Guid.NewGuid(), null), 404, ApiErrors.Recipe.NotFound);
        ShouldFail(await service.AdminToggleApprovalAsync(Guid.NewGuid()), 404, ApiErrors.Recipe.NotFound);
        ShouldFail(await service.AdminToggleCheckedAsync(Guid.NewGuid()), 404, ApiErrors.Recipe.NotFound);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task ToggleFavorite_UnapprovedOrDeletedRecipe_CannotBeAdded(bool isApproved, bool isDeleted)
    {
        var recipeId = AddRecipe(isApproved, isDeleted);

        var result = await CreateService().ToggleFavoriteAsync(recipeId, _viewerId);

        ShouldFail(result, 404, ApiErrors.Recipe.NotFound);
        _db.RecipeUsers.Should().BeEmpty();
    }

    [Fact]
    public async Task ToggleFavorite_UnfavoritedDeletedRecipe_CannotBeReAdded()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: true);
        _db.RecipeUsers.Add(new RecipeUser { RecipeId = recipeId, UserId = _viewerId, IsFavorite = false });
        await _db.SaveChangesAsync();

        var result = await CreateService().ToggleFavoriteAsync(recipeId, _viewerId);

        ShouldFail(result, 404, ApiErrors.Recipe.NotFound);
    }

    [Fact]
    public async Task ToggleFavorite_FavoritedDeletedRecipe_CanBeRemoved()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: true);
        _db.RecipeUsers.Add(new RecipeUser { RecipeId = recipeId, UserId = _viewerId, IsFavorite = true });
        await _db.SaveChangesAsync();

        var result = await CreateService().ToggleFavoriteAsync(recipeId, _viewerId);

        result.Successful.Should().BeTrue();
        result.IsFavorite.Should().BeFalse();
    }

    [Fact]
    public async Task ToggleFavorite_ApprovedRecipe_IsAdded()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);

        var result = await CreateService().ToggleFavoriteAsync(recipeId, _viewerId);

        result.Successful.Should().BeTrue();
        result.IsFavorite.Should().BeTrue();
    }

    [Fact]
    public async Task PostComment_UserWithoutPermission_IsRejected()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        RevokePermissions(_viewerId);

        var result = await CreateService().PostCommentAsync(_viewerId, new CommentCreateDto { RecipeId = recipeId, Text = "Nice" }, "en");

        ShouldFail(result, 403, ApiErrors.Comment.NotAllowed);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task PostComment_UnavailableRecipe_ReturnsRecipeNotFound(bool exists, bool isApproved)
    {
        var recipeId = exists ? AddRecipe(isApproved, isDeleted: isApproved) : Guid.NewGuid();

        var result = await CreateService().PostCommentAsync(_viewerId, new CommentCreateDto { RecipeId = recipeId, Text = "Nice" }, "en");

        ShouldFail(result, 404, ApiErrors.Recipe.NotFound);
        _db.Comments.Should().BeEmpty();
    }

    [Fact]
    public async Task PostComment_ParentFromOtherRecipe_ReturnsParentNotFound()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        var otherRecipeId = AddRecipe(isApproved: true, isDeleted: false);
        var parentId = AddComment(otherRecipeId, _authorId);

        var result = await CreateService().PostCommentAsync(_viewerId, new CommentCreateDto { RecipeId = recipeId, Text = "Reply", ParentCommentId = parentId }, "en");

        ShouldFail(result, 404, ApiErrors.Comment.ParentNotFound);
    }

    [Fact]
    public async Task PostComment_SecondRating_ReturnsAlreadyRated()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        AddComment(recipeId, _viewerId, rating: 4);

        var result = await CreateService().PostCommentAsync(_viewerId, new CommentCreateDto { RecipeId = recipeId, Text = "Again", Rating = 5 }, "en");

        ShouldFail(result, 409, ApiErrors.Comment.AlreadyRated);
    }

    [Fact]
    public async Task UpdateAndDeleteComment_MissingComment_ReturnCommentNotFound()
    {
        var service = CreateService();

        ShouldFail(await service.UpdateCommentAsync(Guid.NewGuid(), _viewerId, new CommentCreateDto { Text = "x" }), 404, ApiErrors.Comment.NotFound);
        ShouldFail(await service.DeleteCommentAsync(Guid.NewGuid(), _viewerId), 404, ApiErrors.Comment.NotFound);
        ShouldFail(await service.AdminToggleCommentApprovalAsync(Guid.NewGuid()), 404, ApiErrors.Comment.NotFound);
    }

    [Fact]
    public async Task UpdateAndDeleteComment_OtherUsersComment_ReturnNotOwner()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        var commentId = AddComment(recipeId, _authorId);
        var service = CreateService();

        ShouldFail(await service.UpdateCommentAsync(commentId, _viewerId, new CommentCreateDto { Text = "x" }), 403, ApiErrors.Comment.NotOwner);
        ShouldFail(await service.DeleteCommentAsync(commentId, _viewerId), 403, ApiErrors.Comment.NotOwner);
        (await _db.Comments.SingleAsync(c => c.Id == commentId)).IsDeleted.Should().BeFalse();
    }

    [Fact]
    public async Task UpdateComment_UnapprovedComment_ReturnsNotAllowed()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        var commentId = AddComment(recipeId, _viewerId, isApproved: false);

        var result = await CreateService().UpdateCommentAsync(commentId, _viewerId, new CommentCreateDto { Text = "x" });

        ShouldFail(result, 403, ApiErrors.Comment.NotAllowed);
    }

    private Guid AddIngredient(bool isDeleted, Guid? recipeId = null)
    {
        var categoryId = _db.ShoppingCategories.Select(c => (Guid?)c.Id).FirstOrDefault();
        if (categoryId is null)
        {
            categoryId = Guid.NewGuid();
            _db.ShoppingCategories.Add(new ShoppingCategory { Id = categoryId.Value, Code = "other" });
        }

        var id = Guid.NewGuid();
        _db.Ingredients.Add(new Ingredient { Id = id, UserId = _authorId, DefaultUnitId = _pieceId, ShoppingCategoryId = categoryId.Value, Names = new() { ["en"] = "Egg" }, IsDeleted = isDeleted });
        _db.IngredientUnits.Add(new IngredientUnit { IngredientId = id, UnitId = _pieceId, AmountInGrams = 50 });
        if (recipeId.HasValue) _db.RecipeIngredients.Add(new RecipeIngredient { RecipeId = recipeId.Value, IngredientId = id, UnitId = _pieceId, Quantity = 1, ConversionFactor = 1 });
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
        return id;
    }

    private RecipeCreateDto RecipeDtoWith(Guid ingredientId)
    {
        var dto = ValidRecipeDto();
        dto.RecipeIngredients[0].Ingredient.Id = ingredientId;
        return dto;
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateAndUpdate_MissingOrDeletedNewIngredient_ReturnIngredientNotFound(bool exists)
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        var ingredientId = exists ? AddIngredient(isDeleted: true) : Guid.NewGuid();
        var service = CreateService();

        ShouldFail(await service.CreateRecipeAsync(_authorId, RecipeDtoWith(ingredientId), null, "en"), 404, ApiErrors.Recipe.IngredientNotFound);
        ShouldFail(await service.UpdateRecipeAsync(recipeId, _authorId, RecipeDtoWith(ingredientId), null, "en"), 404, ApiErrors.Recipe.IngredientNotFound);
        (await _db.RecipeIngredients.CountAsync()).Should().Be(0);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CreateAndUpdate_UnitWithoutConversion_ReturnUnitNotFound(bool unitExists)
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        var ingredientId = AddIngredient(isDeleted: false);
        var unitId = Guid.NewGuid();
        if (unitExists)
        {
            _db.Units.Add(new Unit { Id = unitId, Code = "cup" });
            await _db.SaveChangesAsync();
            _db.ChangeTracker.Clear();
        }
        var service = CreateService();

        var dto = RecipeDtoWith(ingredientId);
        dto.RecipeIngredients[0].Unit.Id = unitId;

        ShouldFail(await service.CreateRecipeAsync(_authorId, dto, null, "en"), 404, ApiErrors.Recipe.UnitNotFound);
        ShouldFail(await service.UpdateRecipeAsync(recipeId, _authorId, dto, null, "en"), 404, ApiErrors.Recipe.UnitNotFound);
        (await _db.Recipes.CountAsync()).Should().Be(1);
        (await _db.RecipeIngredients.CountAsync()).Should().Be(0);
    }

    [Fact]
    public async Task Create_ComputesNutritionFromConversionFactor()
    {
        var ingredientId = AddIngredient(isDeleted: false);
        await _db.Ingredients.Where(i => i.Id == ingredientId).ExecuteUpdateAsync(u => u.SetProperty(i => i.Calories, 200m));

        var result = await CreateService().CreateRecipeAsync(_authorId, RecipeDtoWith(ingredientId), null, "en");

        result.Successful.Should().BeTrue();
        var recipe = await _db.Recipes.AsNoTracking().Include(r => r.RecipeIngredients).SingleAsync(r => r.Id == result.Id);
        recipe.Calories.Should().Be(50m);
        recipe.RecipeIngredients.Should().ContainSingle().Which.ConversionFactor.Should().Be(50);
    }

    [Fact]
    public async Task Update_DeletedIngredientAlreadyInRecipe_IsKept()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        var ingredientId = AddIngredient(isDeleted: true, recipeId);

        var result = await CreateService().UpdateRecipeAsync(recipeId, _authorId, RecipeDtoWith(ingredientId), null, "en");

        result.Successful.Should().BeTrue();
        (await _db.RecipeIngredients.AsNoTracking().SingleAsync()).IngredientId.Should().Be(ingredientId);
    }

    [Fact]
    public async Task Update_RecomputesDietsAndCategories()
    {
        var ingredientId = AddIngredient(isDeleted: false);
        await _db.Ingredients.Where(i => i.Id == ingredientId).ExecuteUpdateAsync(u => u.SetProperty(i => i.IsVegetarian, true));
        var courses = new Category { Id = Guid.NewGuid(), Names = new(), PictureUrl = "c.png" };
        var soups = new Category { Id = Guid.NewGuid(), Names = new(), PictureUrl = "c.png", ParentCategoryId = courses.Id };
        var vegan = new Category { Id = Guid.NewGuid(), Names = new(), PictureUrl = "c.png", Code = CategoryCodes.Vegan };
        var vegetarian = new Category { Id = Guid.NewGuid(), Names = new(), PictureUrl = "c.png", Code = CategoryCodes.Vegetarian };
        _db.Categories.AddRange(courses, soups, vegan, vegetarian);
        await _db.SaveChangesAsync();

        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        await _db.Recipes.Where(r => r.Id == recipeId).ExecuteUpdateAsync(u => u.SetProperty(r => r.IsVegan, true));
        var dto = RecipeDtoWith(ingredientId);
        dto.CategoriesIds = [soups.Id, vegan.Id];

        (await CreateService().UpdateRecipeAsync(recipeId, _authorId, dto, null, "en")).Successful.Should().BeTrue();

        var recipe = await _db.Recipes.AsNoTracking().Include(r => r.Categories).SingleAsync(r => r.Id == recipeId);
        recipe.IsVegan.Should().BeFalse();
        recipe.IsVegetarian.Should().BeTrue();
        recipe.Categories.Select(c => c.Id).Should().BeEquivalentTo([soups.Id, courses.Id, vegetarian.Id]);
    }

    [Fact]
    public async Task Update_IgnoresConversionFactorFromClient()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        var ingredientId = AddIngredient(isDeleted: false);
        _db.InventoryItems.Add(new InventoryItem { Id = Guid.NewGuid(), GroupId = _otherGroupId, IngredientId = ingredientId, UnitId = _pieceId, Quantity = 2, QuantityInGrams = 100 });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();

        var dto = RecipeDtoWith(ingredientId);
        dto.RecipeIngredients[0].ConversionFactor = 0;

        (await CreateService().UpdateRecipeAsync(recipeId, _authorId, dto, null, "en")).Successful.Should().BeTrue();

        (await _db.RecipeIngredients.AsNoTracking().SingleAsync()).ConversionFactor.Should().Be(50);
        (await GetAsync(recipeId, _authorId))!.RecipeIngredients.Should().ContainSingle().Which.QuantityInInventory.Should().Be(2);
    }

    [Theory]
    [InlineData(true, "Polévka", "Vař")]
    [InlineData(false, "překlad", "překlad")]
    public async Task Update_OtherLanguage_IsKeptForAdminAndTranslatedForAuthor(bool byAdmin, string expectedTitle, string expectedStep)
    {
        var (recipeId, dto) = await AddTranslatedRecipeAsync();
        dto.Title = "Better soup";
        dto.RecipeSteps[0].Description = "Cook slowly";
        var translation = Mock.Of<ITranslationService>(t => t.TranslateTextAsync(It.IsAny<string>(), "cs") == Task.FromResult<string?>("překlad"));

        (await CreateService(translation).UpdateRecipeAsync(recipeId, byAdmin ? _adminId : _authorId, dto, null, "en")).Successful.Should().BeTrue();

        var recipe = await _db.Recipes.AsNoTracking().Include(r => r.RecipeSteps).SingleAsync(r => r.Id == recipeId);
        recipe.Titles.Should().BeEquivalentTo(new Dictionary<string, string> { ["en"] = "Better soup", ["cs"] = expectedTitle });
        recipe.RecipeSteps.Should().ContainSingle().Which.Descriptions.Should().BeEquivalentTo(new Dictionary<string, string> { ["en"] = "Cook slowly", ["cs"] = expectedStep });
    }

    [Fact]
    public async Task Update_FailedSave_KeepsOriginalRecipe()
    {
        var (recipeId, dto) = await AddTranslatedRecipeAsync();
        dto.Title = "Better soup";
        dto.ServingUnit = Guid.NewGuid();

        (await CreateService().UpdateRecipeAsync(recipeId, _authorId, dto, null, "en")).Successful.Should().BeFalse();

        var recipe = await _db.Recipes.AsNoTracking().Include(r => r.RecipeSteps).Include(r => r.RecipeIngredients).SingleAsync(r => r.Id == recipeId);
        recipe.Titles["en"].Should().Be("Soup");
        recipe.RecipeSteps.Should().ContainSingle();
        recipe.RecipeIngredients.Should().ContainSingle();
    }

    private async Task<(Guid RecipeId, RecipeCreateDto Dto)> AddTranslatedRecipeAsync()
    {
        var recipeId = AddRecipe(isApproved: true, isDeleted: false);
        var dto = RecipeDtoWith(AddIngredient(isDeleted: false, recipeId));
        dto.RecipeSteps[0].Id = Guid.NewGuid();

        var recipe = await _db.Recipes.SingleAsync(r => r.Id == recipeId);
        recipe.Titles = new() { ["en"] = "Soup", ["cs"] = "Polévka" };
        _db.RecipeSteps.Add(new RecipeStep { Id = dto.RecipeSteps[0].Id, RecipeId = recipeId, StepNumber = 1, Descriptions = new() { ["en"] = "Cook", ["cs"] = "Vař" } });
        await _db.SaveChangesAsync();
        _db.ChangeTracker.Clear();
        return (recipeId, dto);
    }

    [Fact]
    public async Task Publish_RepeatedRequest_KeepsRecipeApprovedWithSinglePhoto()
    {
        var recipeId = AddRecipe(isApproved: false, isDeleted: false);
        var webRoot = Directory.CreateTempSubdirectory();
        try
        {
            var service = CreateServiceWithImages(webRoot.FullName);

            (await service.AdminPublishRecipeAsync(recipeId, PngFile())).Successful.Should().BeTrue();
            (await service.AdminPublishRecipeAsync(recipeId, PngFile())).Successful.Should().BeTrue();

            var recipe = await _db.Recipes.AsNoTracking().SingleAsync(r => r.Id == recipeId);
            recipe.IsApproved.Should().BeTrue();
            recipe.Checked.Should().BeTrue();
            webRoot.GetFiles("*", SearchOption.AllDirectories).Should().ContainSingle().Which.Name.Should().Be(recipe.PhotoUrl);
        }
        finally
        {
            webRoot.Delete(recursive: true);
        }
    }

    [Fact]
    public async Task Publish_InvalidPhoto_LeavesRecipeUnchanged()
    {
        var recipeId = AddRecipe(isApproved: false, isDeleted: false);
        var webRoot = Directory.CreateTempSubdirectory();
        try
        {
            var service = CreateServiceWithImages(webRoot.FullName);

            ShouldFail(await service.AdminPublishRecipeAsync(recipeId, null), 400, ApiErrors.Image.Invalid);
            ShouldFail(await service.AdminPublishRecipeAsync(recipeId, FormFile([1, 2, 3])), 400, ApiErrors.Image.Invalid);

            var recipe = await _db.Recipes.AsNoTracking().SingleAsync(r => r.Id == recipeId);
            recipe.IsApproved.Should().BeFalse();
            recipe.PhotoUrl.Should().Be("r.png");
        }
        finally
        {
            webRoot.Delete(recursive: true);
        }
    }

    private RecipeBackendService CreateServiceWithImages(string webRoot)
    {
        var env = Mock.Of<IWebHostEnvironment>(e => e.WebRootPath == webRoot);
        var images = new ImageProcessingService(env, NullLogger<ImageProcessingService>.Instance);
        return new RecipeBackendService(_db, Mock.Of<ITranslationService>(), images, NullLogger<RecipeBackendService>.Instance, TimeProvider.System);
    }

    private static FormFile PngFile()
    {
        using var bitmap = new SKBitmap(4, 3);
        using var data = bitmap.Encode(SKEncodedImageFormat.Png, 100);
        return FormFile(data.ToArray());
    }

    private static FormFile FormFile(byte[] content) =>
        new(new MemoryStream(content), 0, content.Length, "image", "photo.png");
}
