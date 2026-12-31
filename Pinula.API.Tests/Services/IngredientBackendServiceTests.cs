using FluentAssertions;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;
using Pinula.API.Context;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.API.Tests.TestHelpers;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;

namespace Pinula.API.Tests.Services;

public class IngredientBackendServiceTests : IDisposable
{
    private readonly PinulaDbContext _db;
    private readonly SqliteConnection _connection;
    private readonly Mock<IImageProcessingService> _images = new();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _categoryId = Guid.NewGuid();
    private readonly Guid _existingId = Guid.NewGuid();
    private readonly Dictionary<string, Guid> _units = new[] { "g", "kg", "ml", "l", "pcs", "cup" }.ToDictionary(c => c, _ => Guid.NewGuid());

    public IngredientBackendServiceTests()
    {
        (_db, _connection) = TestDbContextFactory.CreateInMemoryDbContext();
        _db.Users.Add(new User { Id = _userId, Email = "cook@example.com", Name = "Test", Surname = "Cook", Role = "user", PasswordHash = "hash" });
        _db.Units.AddRange(_units.Select(u => new Unit { Id = u.Value, Code = u.Key }));
        _db.ShoppingCategories.Add(new ShoppingCategory { Id = _categoryId, Code = "other" });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    #region Helpers

    private PinulaDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PinulaDbContext>().UseSqlite(_connection).Options);

    private void AddExistingIngredient()
    {
        _db.Ingredients.Add(new Ingredient
        {
            Id = _existingId, UserId = _userId, DefaultUnitId = _units["pcs"], ShoppingCategoryId = _categoryId,
            Names = new() { ["en"] = "Old egg", ["cs"] = "Staré vejce" },
            IngredientUnits =
            [
                new IngredientUnit { UnitId = _units["pcs"], AmountInGrams = 55 },
                new IngredientUnit { UnitId = _units["cup"], AmountInGrams = 240 }
            ]
        });
        _db.SaveChanges();
    }

    private async Task<(int StatusCode, string? ErrorCode)> SaveAsync(bool update, string defaultUnit, params (string Unit, decimal Grams)[] conversions)
    {
        if (update) AddExistingIngredient();

        var dto = new IngredientCreateDto
        {
            Id = _existingId, Names = new() { ["en"] = "Egg", ["cs"] = "Vejce" },
            DefaultUnitId = _units[defaultUnit], ShoppingCategoryId = _categoryId,
            AdditionalUnits = conversions.Select(c => new CreateIngredientUnitDto { UnitId = _units[c.Unit], ToDefaultUnit = c.Grams }).ToList()
        };
        _images.SetReturnsDefault(Task.FromResult(new ImageProcessResult(true, FileName: "new.webp")));
        var image = Mock.Of<IFormFile>(f => f.Length == 10);
        var environment = Mock.Of<IWebHostEnvironment>(e => e.WebRootPath == "wwwroot");

        await using var db = NewContext();
        var service = new IngredientBackendService(db, Mock.Of<ITranslationService>(), _images.Object, NullLogger<IngredientBackendService>.Instance);

        if (update)
        {
            var updated = await service.AdminUpdate(dto, image, environment, "en", _userId);
            return (updated.StatusCode, updated.ErrorCode);
        }

        var created = await service.Create(dto, image, environment, "en", _userId);
        return (created.StatusCode, created.ErrorCode);
    }

    private async Task<Dictionary<string, decimal>> ConversionsAsync()
    {
        await using var db = NewContext();
        return await db.IngredientUnits.Include(iu => iu.Unit).ToDictionaryAsync(iu => iu.Unit.Code, iu => iu.AmountInGrams);
    }

    private async Task ShouldBeRejectedAsync(bool update, (int StatusCode, string? ErrorCode) result, string errorCode)
    {
        result.Should().Be((400, errorCode));
        _images.Invocations.Should().BeEmpty();

        await using var db = NewContext();
        if (!update)
        {
            (await db.Ingredients.AnyAsync()).Should().BeFalse();
            return;
        }

        (await db.Ingredients.SingleAsync()).Names["en"].Should().Be("Old egg");
        (await ConversionsAsync()).Should().BeEquivalentTo(new Dictionary<string, decimal> { ["pcs"] = 55, ["cup"] = 240 });
    }

    #endregion

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_AddsGramAndKilogramAndReplacesOtherConversions(bool update)
    {
        var result = await SaveAsync(update, "pcs", ("pcs", 60), ("ml", 1.5m));

        result.StatusCode.Should().Be(update ? 200 : 201);
        result.ErrorCode.Should().BeNull();
        (await ConversionsAsync()).Should().BeEquivalentTo(
            new Dictionary<string, decimal> { ["g"] = 1, ["kg"] = 1000, ["pcs"] = 60, ["ml"] = 1.5m, ["l"] = 1500 });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_WrongGramAndKilogram_AreCorrected(bool update)
    {
        await SaveAsync(update, "g", ("g", 5), ("kg", 1));

        (await ConversionsAsync()).Should().BeEquivalentTo(new Dictionary<string, decimal> { ["g"] = 1, ["kg"] = 1000 });
    }

    [Theory]
    [InlineData(false, "g")]
    [InlineData(true, "g")]
    [InlineData(false, "kg")]
    [InlineData(true, "kg")]
    public async Task Save_DefaultWeightUnit_NeedsNoConversion(bool update, string defaultUnit)
    {
        var result = await SaveAsync(update, defaultUnit);

        result.StatusCode.Should().Be(update ? 200 : 201);
    }

    [Theory]
    [InlineData(false, "l", "ml", 1.03, 1030)]
    [InlineData(true, "l", "ml", 1.03, 1030)]
    [InlineData(false, "ml", "l", 1030, 1.03)]
    [InlineData(true, "ml", "l", 1030, 1.03)]
    public async Task Save_DefaultVolumeUnit_IsDerivedFromTheOtherOne(bool update, string defaultUnit, string sentUnit, double sentGrams, double expectedGrams)
    {
        var result = await SaveAsync(update, defaultUnit, (sentUnit, (decimal)sentGrams));

        result.StatusCode.Should().Be(update ? 200 : 201);
        (await ConversionsAsync())[defaultUnit].Should().Be((decimal)expectedGrams);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_DefaultUnitWithoutConversion_IsRejected(bool update)
    {
        var result = await SaveAsync(update, "pcs", ("cup", 200));

        await ShouldBeRejectedAsync(update, result, ApiErrors.Ingredient.DefaultUnitConversionMissing);
    }

    [Theory]
    [InlineData(false, "cup", 0)]
    [InlineData(true, "cup", 0)]
    [InlineData(false, "cup", -1)]
    [InlineData(true, "cup", -1)]
    [InlineData(false, "cup", 0.0000001)]
    [InlineData(true, "cup", 0.0000001)]
    [InlineData(false, "l", 0.0001)]
    [InlineData(true, "l", 0.0001)]
    [InlineData(false, "g", 0)]
    [InlineData(true, "g", 0)]
    public async Task Save_ConversionNotAboveZero_IsRejected(bool update, string unit, double grams)
    {
        var result = await SaveAsync(update, "pcs", ("pcs", 55), (unit, (decimal)grams));

        await ShouldBeRejectedAsync(update, result, ApiErrors.Ingredient.InvalidUnitConversion);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Save_SameUnitTwice_IsRejected(bool update)
    {
        var result = await SaveAsync(update, "pcs", ("pcs", 55), ("pcs", 60));

        await ShouldBeRejectedAsync(update, result, ApiErrors.Ingredient.InvalidUnitConversion);
    }

    public enum Usage { Recipe, CookedMealPlan, MealPlan, Inventory, ShoppingList, PurchasedShoppingList, BaseOfOtherIngredient }

    private IngredientBackendService CreateService(PinulaDbContext db) =>
        new(db, Mock.Of<ITranslationService>(), _images.Object, NullLogger<IngredientBackendService>.Instance);

    private void AddUsage(Usage usage, Guid ingredientId, Guid unitId)
    {
        var groupId = Guid.NewGuid();
        _db.Groups.Add(new Group { Id = groupId, Name = "Home", InviteCode = Guid.NewGuid().ToString("N")[..14] });

        switch (usage)
        {
            case Usage.Recipe:
                _db.Recipes.Add(new Recipe
                {
                    Id = Guid.NewGuid(), UserId = _userId, PhotoUrl = "r.png", ServingUnitId = _units["pcs"],
                    RecipeIngredients = [new RecipeIngredient { IngredientId = ingredientId, UnitId = unitId, Quantity = 1, ConversionFactor = 1 }]
                });
                break;
            case Usage.MealPlan or Usage.CookedMealPlan:
                var recipeId = Guid.NewGuid();
                _db.Recipes.Add(new Recipe { Id = recipeId, UserId = _userId, PhotoUrl = "r.png", ServingUnitId = _units["pcs"] });
                _db.MealPlans.Add(new MealPlan
                {
                    Id = Guid.NewGuid(), RecipeId = recipeId, GroupId = groupId, Date = DateTime.UtcNow, Servings = 1, IsCooked = usage == Usage.CookedMealPlan,
                    MealPlanIngredients = [new MealPlanIngredient { Id = Guid.NewGuid(), IngredientId = ingredientId, UnitId = unitId, Quantity = 1, ConversionFactor = 1 }]
                });
                break;
            case Usage.Inventory:
                _db.InventoryItems.Add(new InventoryItem { Id = Guid.NewGuid(), GroupId = groupId, IngredientId = ingredientId, UnitId = unitId, Quantity = 1, QuantityInGrams = 1 });
                break;
            case Usage.ShoppingList or Usage.PurchasedShoppingList:
                _db.ShoppingListItems.Add(new ShoppingListItem { Id = Guid.NewGuid(), GroupId = groupId, IngredientId = ingredientId, UnitId = unitId, Quantity = 1, QuantityInGrams = 1, IsPurchased = usage == Usage.PurchasedShoppingList });
                break;
            case Usage.BaseOfOtherIngredient:
                _db.Ingredients.Add(new Ingredient
                {
                    Id = Guid.NewGuid(), UserId = _userId, DefaultUnitId = _units["g"], ShoppingCategoryId = _categoryId,
                    BaseIngredientId = ingredientId, Names = new() { ["en"] = "Branded egg" }
                });
                break;
        }

        _db.SaveChanges();
        _db.ChangeTracker.Clear();
    }

    private async Task<GeneralResponse> UpdateExistingAsync(params (string Unit, decimal Grams)[] conversions)
    {
        var dto = new IngredientCreateDto
        {
            Id = _existingId, Names = new() { ["en"] = "Egg", ["cs"] = "Vejce" },
            DefaultUnitId = _units["pcs"], ShoppingCategoryId = _categoryId,
            AdditionalUnits = conversions.Select(c => new CreateIngredientUnitDto { UnitId = _units[c.Unit], ToDefaultUnit = c.Grams }).ToList()
        };

        await using var db = NewContext();
        return await CreateService(db).AdminUpdate(dto, null, Mock.Of<IWebHostEnvironment>(e => e.WebRootPath == "wwwroot"), "en", _userId);
    }

    private static void ShouldFail(GeneralResponse result, int statusCode, string errorCode)
    {
        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(statusCode);
        result.ErrorCode.Should().Be(errorCode);
    }

    [Theory]
    [InlineData(Usage.Recipe)]
    [InlineData(Usage.MealPlan)]
    [InlineData(Usage.Inventory)]
    [InlineData(Usage.ShoppingList)]
    [InlineData(Usage.BaseOfOtherIngredient)]
    public async Task Delete_UsedIngredient_IsSoftDeletedAndUsageStays(Usage usage)
    {
        AddExistingIngredient();
        AddUsage(usage, _existingId, _units["pcs"]);

        await using var db = NewContext();
        var result = await CreateService(db).AdminDelete(_existingId);

        result.Successful.Should().BeTrue();
        await using var check = NewContext();
        (await check.Ingredients.SingleAsync(i => i.Id == _existingId)).IsDeleted.Should().BeTrue();
        (await check.InventoryItems.CountAsync()).Should().Be(usage == Usage.Inventory ? 1 : 0);
        (await check.ShoppingListItems.CountAsync()).Should().Be(usage == Usage.ShoppingList ? 1 : 0);
    }

    [Fact]
    public async Task Delete_UnusedIngredient_IsRemovedWithConversions()
    {
        AddExistingIngredient();

        await using var db = NewContext();
        var result = await CreateService(db).AdminDelete(_existingId);

        result.Successful.Should().BeTrue();
        await using var check = NewContext();
        (await check.Ingredients.AnyAsync()).Should().BeFalse();
        (await check.IngredientUnits.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task MissingIngredient_ReturnsNotFound()
    {
        await using var db = NewContext();
        var service = CreateService(db);

        ShouldFail(await service.AdminDelete(Guid.NewGuid()), 404, ApiErrors.Ingredient.NotFound);
        ShouldFail(await service.AdminToggleApproval(Guid.NewGuid()), 404, ApiErrors.Ingredient.NotFound);
        ShouldFail(await service.AdminToggleChecked(Guid.NewGuid()), 404, ApiErrors.Ingredient.NotFound);
        ShouldFail(await UpdateExistingAsync(("pcs", 55)), 404, ApiErrors.Ingredient.NotFound);
    }

    [Fact]
    public async Task Toggles_ReturnNewState()
    {
        AddExistingIngredient();
        var before = await _db.Ingredients.AsNoTracking().SingleAsync(i => i.Id == _existingId);
        await using var db = NewContext();
        var service = CreateService(db);

        var approval = await service.AdminToggleApproval(_existingId);
        var isChecked = await service.AdminToggleChecked(_existingId);

        approval.State.Should().Be(!before.IsApproved);
        isChecked.State.Should().Be(!before.Checked);
        await using var check = NewContext();
        (await check.Ingredients.SingleAsync(i => i.Id == _existingId)).IsApproved.Should().Be(approval.State);
    }

    [Theory]
    [InlineData(Usage.Recipe)]
    [InlineData(Usage.MealPlan)]
    [InlineData(Usage.Inventory)]
    [InlineData(Usage.ShoppingList)]
    public async Task Update_RemovingUnitInUse_IsRejected(Usage usage)
    {
        AddExistingIngredient();
        AddUsage(usage, _existingId, _units["cup"]);

        var result = await UpdateExistingAsync(("pcs", 60));

        ShouldFail(result, 409, ApiErrors.Ingredient.InUse);
        (await ConversionsAsync()).Should().BeEquivalentTo(new Dictionary<string, decimal> { ["pcs"] = 55, ["cup"] = 240 });
    }

    [Theory]
    [InlineData(Usage.CookedMealPlan)]
    [InlineData(Usage.PurchasedShoppingList)]
    public async Task Update_RemovingUnitUsedOnlyInFinishedItems_IsAllowed(Usage usage)
    {
        AddExistingIngredient();
        AddUsage(usage, _existingId, _units["cup"]);

        var result = await UpdateExistingAsync(("pcs", 60));

        result.Successful.Should().BeTrue();
        (await ConversionsAsync()).Should().NotContainKey("cup");
    }

    [Theory]
    [InlineData("egg.webp", "https://api.test/images/ingredients/egg.webp")]
    [InlineData(null, "https://api.test/images/ingredients/default_ingredient.png")]
    [InlineData("https://images.openfoodfacts.org/egg.jpg", "https://images.openfoodfacts.org/egg.jpg")]
    public async Task ImageUrl_PrefixesOnlyLocalFiles(string? storedUrl, string expectedUrl)
    {
        AddExistingIngredient();
        var ingredient = _db.Ingredients.Single(i => i.Id == _existingId);
        ingredient.ImageUrl = storedUrl;
        ingredient.Barcode = "8590000000001";
        _db.SaveChanges();

        await using var db = NewContext();
        var service = CreateService(db);
        const string baseUrl = "https://api.test/images/ingredients/";
        var search = await service.GetFilteredPreviews(new IngredientFilterParameters { Barcode = "8590000000001", Amount = 20 }, _userId, baseUrl, "en");
        var admin = await service.AdminGetPreviews(20, 0, baseUrl);

        search.Should().ContainSingle().Which.ImageUrl.Should().Be(expectedUrl);
        admin.Should().ContainSingle().Which.ImageUrl.Should().Be(expectedUrl);
        HelperFunctions.GetImageUrl("https://api.test", HelperFunctions.ImageCategory.Ingredients, storedUrl).Should().Be(expectedUrl);
    }

    [Fact]
    public async Task Create_MissingName_IsRejected()
    {
        var dto = new IngredientCreateDto { Names = new() { ["cs"] = "Vejce" }, DefaultUnitId = _units["g"] };

        await using var db = NewContext();
        var result = await CreateService(db).Create(dto, null, Mock.Of<IWebHostEnvironment>(), "en", _userId);

        ShouldFail(result, 400, ApiErrors.Ingredient.InvalidData);
    }

    [Fact]
    public async Task Create_DeletedBaseIngredient_IsRejected()
    {
        AddExistingIngredient();
        _db.Ingredients.Single(i => i.Id == _existingId).IsDeleted = true;
        _db.SaveChanges();
        var dto = new IngredientCreateDto { Names = new() { ["en"] = "Egg" }, DefaultUnitId = _units["g"], Type = IngredientType.Product, BaseIngredientId = _existingId };

        await using var db = NewContext();
        var result = await CreateService(db).Create(dto, null, Mock.Of<IWebHostEnvironment>(), "en", _userId);

        ShouldFail(result, 400, ApiErrors.Ingredient.InvalidData);
    }

    [Fact]
    public async Task Create_BaseWithParent_IsRejected()
    {
        AddExistingIngredient();
        var dto = new IngredientCreateDto { Names = new() { ["en"] = "Egg" }, DefaultUnitId = _units["g"], BaseIngredientId = _existingId };

        await using var db = NewContext();
        var result = await CreateService(db).Create(dto, null, Mock.Of<IWebHostEnvironment>(), "en", _userId);

        ShouldFail(result, 400, ApiErrors.Ingredient.InvalidData);
    }

    [Fact]
    public async Task Create_ExistingBarcode_ReturnsConflict()
    {
        AddExistingIngredient();
        _db.Ingredients.Single(i => i.Id == _existingId).Barcode = "8590000000001";
        _db.SaveChanges();
        var dto = new IngredientCreateDto { Names = new() { ["en"] = "Egg" }, DefaultUnitId = _units["g"], Type = IngredientType.Product, Barcode = "8590000000001" };

        await using var db = NewContext();
        var result = await CreateService(db).Create(dto, null, Mock.Of<IWebHostEnvironment>(), "en", _userId);

        ShouldFail(result, 409, ApiErrors.Ingredient.BarcodeExists);
    }

    [Fact]
    public async Task Create_ImageTooLarge_ReturnsImageErrorCode()
    {
        _images.SetReturnsDefault(Task.FromResult(new ImageProcessResult(false, 413, ErrorMessage: "too large")));
        var dto = new IngredientCreateDto { Names = new() { ["en"] = "Egg" }, DefaultUnitId = _units["g"] };

        await using var db = NewContext();
        var result = await CreateService(db).Create(dto, Mock.Of<IFormFile>(f => f.Length == 10), Mock.Of<IWebHostEnvironment>(), "en", _userId);

        ShouldFail(result, 413, ApiErrors.Image.TooLarge);
    }

    [Fact]
    public async Task Create_ReturnsIdOfApprovedIngredient()
    {
        var dto = new IngredientCreateDto { Names = new() { ["en"] = "Egg" }, DefaultUnitId = _units["g"], ShoppingCategoryId = _categoryId };

        await using var db = NewContext();
        var result = await CreateService(db).Create(dto, null, Mock.Of<IWebHostEnvironment>(), "en", _userId);

        result.StatusCode.Should().Be(201);
        await using var check = NewContext();
        (await check.Ingredients.SingleAsync(i => i.Id == result.Id)).IsApproved.Should().BeTrue();
    }

    [Fact]
    public async Task SetPhoto_ReplacesPhotoAndMovesIngredientOutOfQueue()
    {
        AddExistingIngredient();
        _db.Ingredients.Single(i => i.Id == _existingId).ImageUrl = $"{_existingId}.webp";
        _db.SaveChanges();
        _images.SetReturnsDefault(Task.FromResult(new ImageProcessResult(true, FileName: $"{_existingId}_new.webp")));

        await using var db = NewContext();
        var service = CreateService(db);
        (await service.AdminGetBasePhotos()).Should().ContainSingle().Which.HasNewPhoto.Should().BeFalse();

        (await service.AdminSetPhoto(_existingId, Mock.Of<IFormFile>(f => f.Length == 10))).Successful.Should().BeTrue();

        (await service.AdminGetBasePhotos()).Should().ContainSingle().Which.HasNewPhoto.Should().BeTrue();
        _images.Verify(i => i.DeleteImage("ingredients", $"{_existingId}.webp", ImageConstants.DefaultIngredient), Times.Once);
    }

    [Fact]
    public async Task SetPhoto_InvalidImage_KeepsOldPhoto()
    {
        AddExistingIngredient();
        _db.Ingredients.Single(i => i.Id == _existingId).ImageUrl = "old.webp";
        _db.SaveChanges();
        _images.SetReturnsDefault(Task.FromResult(new ImageProcessResult(false, 400, ErrorMessage: "invalid")));

        await using var db = NewContext();
        ShouldFail(await CreateService(db).AdminSetPhoto(_existingId, null), 400, ApiErrors.Image.Invalid);

        await using var check = NewContext();
        (await check.Ingredients.SingleAsync(i => i.Id == _existingId)).ImageUrl.Should().Be("old.webp");
        _images.Verify(i => i.DeleteImage(It.IsAny<string>(), It.IsAny<string?>(), It.IsAny<string?>()), Times.Never);
    }

    [Fact]
    public async Task GetBasePhotos_SkipsProductsAndDeletedIngredients()
    {
        AddExistingIngredient();
        foreach (var (type, isDeleted) in new[] { (IngredientType.Product, false), (IngredientType.Base, true) })
            _db.Ingredients.Add(new Ingredient { Id = Guid.NewGuid(), UserId = _userId, DefaultUnitId = _units["g"], ShoppingCategoryId = _categoryId, Type = type, IsDeleted = isDeleted });
        _db.SaveChanges();

        await using var db = NewContext();
        (await CreateService(db).AdminGetBasePhotos()).Should().ContainSingle().Which.Id.Should().Be(_existingId);
    }
}
