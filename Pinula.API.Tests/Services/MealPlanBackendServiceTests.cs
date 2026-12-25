using System.Data.Common;
using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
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

public class MealPlanBackendServiceTests : IDisposable
{
    private static readonly DateTime Soon = new(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = new(2030, 2, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly PinulaDbContext _db;
    private readonly SqliteConnection _connection;
    private readonly Guid _groupId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _gramId = Guid.NewGuid();
    private readonly Guid _pieceId = Guid.NewGuid();
    private readonly Guid _categoryId = Guid.NewGuid();
    private readonly Guid _recipeId = Guid.NewGuid();
    private readonly Guid _flourId;
    private readonly Guid _eggId;

    public MealPlanBackendServiceTests()
    {
        (_db, _connection) = TestDbContextFactory.CreateInMemoryDbContext();

        _db.Groups.Add(new Group { Id = _groupId, Name = "Home", InviteCode = "AAAA-BBBB-CCCC" });
        _db.Users.Add(new User
        {
            Id = _userId, Email = "cook@example.com", Name = "Test", Surname = "Cook",
            Role = "user", PasswordHash = "hash", GroupId = _groupId
        });
        _db.Units.AddRange(new Unit { Id = _gramId, Code = "g" }, new Unit { Id = _pieceId, Code = "pc" });
        _db.ShoppingCategories.Add(new ShoppingCategory { Id = _categoryId, Code = "other" });
        _db.Recipes.Add(new Recipe { Id = _recipeId, UserId = _userId, PhotoUrl = "r.png", ServingUnitId = _pieceId });
        _db.SaveChanges();

        _flourId = AddIngredient();
        _eggId = AddIngredient();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    #region Helpers

    // One gram weighs 1 g, one piece weighs 50 g.
    private Guid AddIngredient(Guid? baseIngredientId = null)
    {
        var id = Guid.NewGuid();
        _db.Ingredients.Add(new Ingredient
        {
            Id = id, UserId = _userId, DefaultUnitId = _gramId, ShoppingCategoryId = _categoryId,
            BaseIngredientId = baseIngredientId,
            IngredientUnits =
            [
                new IngredientUnit { UnitId = _gramId, AmountInGrams = 1 },
                new IngredientUnit { UnitId = _pieceId, AmountInGrams = 50 }
            ]
        });
        _db.SaveChanges();
        return id;
    }

    private Guid AddStock(Guid ingredientId, decimal grams, DateTime? expiration, Guid? groupId = null)
    {
        var id = Guid.NewGuid();
        _db.InventoryItems.Add(new InventoryItem
        {
            Id = id, GroupId = groupId ?? _groupId, IngredientId = ingredientId, UnitId = _gramId,
            Quantity = grams, QuantityInGrams = grams, ExpirationDate = expiration
        });
        _db.SaveChanges();
        return id;
    }

    // Every operation gets its own context, like a request does in production.
    private PinulaDbContext NewContext(params IInterceptor[] interceptors) =>
        new(new DbContextOptionsBuilder<PinulaDbContext>().UseSqlite(_connection).AddInterceptors(interceptors).Options);

    private static readonly DateTimeOffset BeforeMeals = new(2029, 11, 1, 12, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset MealDay = new(2029, 12, 1, 23, 59, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset DayAfterMeal = new(2029, 12, 2, 0, 0, 0, TimeSpan.Zero);

    private static MealPlanBackendService CreateService(PinulaDbContext db, IGroupLock? groupLock = null, DateTimeOffset? now = null)
    {
        var time = new FixedTimeProvider(now ?? BeforeMeals);
        return new(db, NullLogger<MealPlanBackendService>.Instance, groupLock ?? Mock.Of<IGroupLock>(), new StockAllocationService(db, time), time);
    }

    private static InventoryBackendService CreateInventoryService(PinulaDbContext db, DateTimeOffset now) =>
        new(db, NullLogger<InventoryBackendService>.Instance, Mock.Of<IGroupLock>(), new StockAllocationService(db, new FixedTimeProvider(now)));

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    private RecipeIngredientDisplayDto Grams(Guid ingredientId, decimal quantity) => new()
    {
        Ingredient = new IngredientPreviewDto { Id = ingredientId },
        Unit = new UnitPreviewDto { Id = _gramId },
        Quantity = quantity,
        ConversionFactor = 1
    };

    private RecipeIngredientDisplayDto Pieces(Guid ingredientId, decimal quantity, decimal factor = 50) => new()
    {
        Ingredient = new IngredientPreviewDto { Id = ingredientId },
        Unit = new UnitPreviewDto { Id = _pieceId },
        Quantity = quantity,
        ConversionFactor = factor
    };

    private MealPlanCreateDto CreateDto(params RecipeIngredientDisplayDto[] ingredients) => new()
    {
        Date = new DateOnly(2029, 12, 1), MealType = MealType.Lunch, RecipeId = _recipeId,
        UsersId = [_userId], Ingredients = [.. ingredients]
    };

    private MealPlanUpdateDto UpdateDto(Guid planId, params RecipeIngredientDisplayDto[] ingredients) => new()
    {
        Id = planId, Date = new DateOnly(2029, 12, 1), MealType = MealType.Lunch, Servings = 1,
        UsersIds = [_userId], Ingredients = [.. ingredients]
    };

    private async Task<Guid> CreatePlanAsync(params RecipeIngredientDisplayDto[] ingredients)
    {
        await using var db = NewContext();
        var result = await CreateService(db).CreateMealPlanAsync(_groupId, CreateDto(ingredients));
        result.StatusCode.Should().Be(201);
        return result.Id!.Value;
    }

    private async Task UpdatePlanAsync(Guid planId, RecipeIngredientDisplayDto[] ingredients, params IInterceptor[] interceptors)
    {
        await using var db = NewContext(interceptors);
        var result = await CreateService(db).UpdateMealPlanAsync(_groupId, planId, UpdateDto(planId, ingredients));
        result.StatusCode.Should().Be(200);
    }

    private async Task<List<InventoryMealPlanAllocation>> AllocationsAsync()
    {
        await using var db = NewContext();
        return await db.InventoryMealPlanAllocations.AsNoTracking().Include(a => a.MealPlanIngredient).ToListAsync();
    }

    private async Task<Dictionary<Guid, decimal>> AllocatedGramsByItemAsync() =>
        (await AllocationsAsync()).GroupBy(a => a.InventoryItemId)
        .ToDictionary(g => g.Key, g => g.Sum(a => a.AllocatedQuantityInGrams));

    private async Task<List<MealPlanIngredient>> PlanIngredientsAsync()
    {
        await using var db = NewContext();
        return await db.MealPlanIngredients.AsNoTracking().ToListAsync();
    }

    private async Task<List<ShoppingListItem>> ShoppingListAsync()
    {
        await using var db = NewContext();
        return await db.ShoppingListItems.AsNoTracking().ToListAsync();
    }

    private async Task<List<MealPlan>> MealPlansAsync()
    {
        await using var db = NewContext();
        return await db.MealPlans.AsNoTracking().ToListAsync();
    }

    #endregion

    #region CreateMealPlanAsync

    [Fact]
    public async Task Create_AllocatesFromEarliestExpiringItem()
    {
        AddStock(_flourId, 500, Later);
        var soon = AddStock(_flourId, 500, Soon);

        await CreatePlanAsync(Grams(_flourId, 300));

        (await AllocatedGramsByItemAsync()).Should().Equal(new Dictionary<Guid, decimal> { [soon] = 300 });
        (await ShoppingListAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Create_UsesItemsWithoutExpirationLast()
    {
        var noDate = AddStock(_flourId, 100, null);
        var later = AddStock(_flourId, 100, Later);
        var soon = AddStock(_flourId, 100, Soon);

        await CreatePlanAsync(Grams(_flourId, 250));

        (await AllocatedGramsByItemAsync()).Should().BeEquivalentTo(
            new Dictionary<Guid, decimal> { [soon] = 100, [later] = 100, [noDate] = 50 });
    }

    [Fact]
    public async Task Create_PutsShortfallOnShoppingListInRequestedUnit()
    {
        AddStock(_eggId, 100, Soon);

        await CreatePlanAsync(Pieces(_eggId, 5));

        var allocation = (await AllocationsAsync()).Should().ContainSingle().Subject;
        allocation.AllocatedQuantityInGrams.Should().Be(100);

        var item = (await ShoppingListAsync()).Should().ContainSingle().Subject;
        item.QuantityInGrams.Should().Be(150);
        item.Quantity.Should().Be(3);
        item.UnitId.Should().Be(_pieceId);
        item.IngredientId.Should().Be(_eggId);
        item.GroupId.Should().Be(_groupId);
        item.ShoppingCategoryId.Should().Be(_categoryId);
        item.IsPurchased.Should().BeFalse();
        item.MealPlanIngredientId.Should().Be(allocation.MealPlanIngredientId);
    }

    [Fact]
    public async Task Create_RespectsAllocationsOfOtherPlans()
    {
        var stock = AddStock(_flourId, 500, Soon);
        await CreatePlanAsync(Grams(_flourId, 400));

        await CreatePlanAsync(Grams(_flourId, 300));

        (await AllocatedGramsByItemAsync())[stock].Should().Be(500);
        (await ShoppingListAsync()).Should().ContainSingle().Which.QuantityInGrams.Should().Be(200);
    }

    [Fact]
    public async Task Create_BaseAndBrandedIngredientShareBrandedStockWithoutOverbooking()
    {
        var brandedId = AddIngredient(baseIngredientId: _flourId);
        var stock = AddStock(brandedId, 500, Soon);

        await CreatePlanAsync(Grams(_flourId, 300), Grams(brandedId, 300));

        (await AllocatedGramsByItemAsync())[stock].Should().Be(500);
        (await ShoppingListAsync()).Sum(s => s.QuantityInGrams).Should().Be(100);
    }

    [Fact]
    public async Task Create_BrandedIngredientDoesNotUseBaseStock()
    {
        var brandedId = AddIngredient(baseIngredientId: _flourId);
        AddStock(_flourId, 500, Soon);

        await CreatePlanAsync(Grams(brandedId, 300), Grams(_flourId, 100));

        var allocation = (await AllocationsAsync()).Should().ContainSingle().Subject;
        allocation.MealPlanIngredient.IngredientId.Should().Be(_flourId);
        (await ShoppingListAsync()).Should().ContainSingle().Which.IngredientId.Should().Be(brandedId);
    }

    [Fact]
    public async Task Create_IgnoresStockOfOtherGroups()
    {
        var otherGroupId = Guid.NewGuid();
        _db.Groups.Add(new Group { Id = otherGroupId, Name = "Other", InviteCode = "DDDD-EEEE-FFFF" });
        AddStock(_flourId, 500, Soon, otherGroupId);

        await CreatePlanAsync(Grams(_flourId, 300));

        (await AllocationsAsync()).Should().BeEmpty();
        (await ShoppingListAsync()).Should().ContainSingle().Which.QuantityInGrams.Should().Be(300);
    }

    [Fact]
    public async Task Create_UnitNotDefinedForIngredient_IsRejectedAndSavesNothing()
    {
        AddStock(_flourId, 500, Soon);
        await RemoveFlourPieceConversionAsync();
        await using var db = NewContext();

        var result = await CreateService(db).CreateMealPlanAsync(_groupId, CreateDto(Grams(_eggId, 100), Pieces(_flourId, 2)));

        ShouldFail(result, 404, ApiErrors.MealPlan.UnitNotFound);
        (await MealPlansAsync()).Should().BeEmpty();
        (await AllocationsAsync()).Should().BeEmpty();
        (await ShoppingListAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false, true, false)]
    [InlineData(true, false, false)]
    [InlineData(true, true, true)]
    public async Task Create_UnavailableRecipe_IsRejectedAndSavesNothing(bool exists, bool isApproved, bool isDeleted)
    {
        var recipeId = Guid.NewGuid();
        if (exists)
        {
            _db.Recipes.Add(new Recipe { Id = recipeId, UserId = _userId, PhotoUrl = "r.png", ServingUnitId = _pieceId, IsApproved = isApproved, IsDeleted = isDeleted });
            await _db.SaveChangesAsync();
        }
        AddStock(_flourId, 500, Soon);
        await using var db = NewContext();

        var dto = CreateDto(Grams(_flourId, 100));
        dto.RecipeId = recipeId;

        var result = await CreateService(db).CreateMealPlanAsync(_groupId, dto);

        ShouldFail(result, 404, ApiErrors.MealPlan.RecipeNotFound);
        (await MealPlansAsync()).Should().BeEmpty();
        (await AllocationsAsync()).Should().BeEmpty();
        (await ShoppingListAsync()).Should().BeEmpty();
    }

    private void DeleteIngredient(Guid ingredientId)
    {
        _db.Ingredients.Single(i => i.Id == ingredientId).IsDeleted = true;
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task Create_DeletedIngredient_IsRejectedAndSavesNothing()
    {
        DeleteIngredient(_eggId);
        await using var db = NewContext();

        var result = await CreateService(db).CreateMealPlanAsync(_groupId, CreateDto(Grams(_flourId, 100), Grams(_eggId, 50)));

        ShouldFail(result, 404, ApiErrors.MealPlan.IngredientNotFound);
        (await MealPlansAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Update_KeepsDeletedIngredientAlreadyInPlanButRejectsNewOne()
    {
        var planId = await CreatePlanAsync(Grams(_flourId, 100));
        DeleteIngredient(_flourId);
        DeleteIngredient(_eggId);

        await using (var db = NewContext())
        {
            var kept = await CreateService(db).UpdateMealPlanAsync(_groupId, planId, UpdateDto(planId, Grams(_flourId, 200)));
            kept.Successful.Should().BeTrue();
        }

        await using (var db = NewContext())
        {
            var added = await CreateService(db).UpdateMealPlanAsync(_groupId, planId, UpdateDto(planId, Grams(_flourId, 200), Grams(_eggId, 50)));
            ShouldFail(added, 404, ApiErrors.MealPlan.IngredientNotFound);
        }

        (await PlanIngredientsAsync()).Should().ContainSingle(i => i.IngredientId == _flourId && i.Quantity == 200);
    }

    private async Task RemoveFlourPieceConversionAsync()
    {
        _db.IngredientUnits.RemoveRange(_db.IngredientUnits.Where(u => u.IngredientId == _flourId && u.UnitId == _pieceId));
        await _db.SaveChangesAsync();
    }

    [Fact]
    public async Task Create_IgnoresConversionFactorFromClient()
    {
        AddStock(_eggId, 100, Soon);

        await CreatePlanAsync(Pieces(_eggId, 3, factor: 999));

        (await PlanIngredientsAsync()).Should().ContainSingle().Which.ConversionFactor.Should().Be(50);
        (await AllocationsAsync()).Should().ContainSingle().Which.AllocatedQuantityInGrams.Should().Be(100);
        var shopping = (await ShoppingListAsync()).Should().ContainSingle().Subject;
        shopping.QuantityInGrams.Should().Be(50);
        shopping.Quantity.Should().Be(1);
    }

    #endregion

    #region UpdateMealPlanAsync

    [Fact]
    public async Task Update_AllocatesNewIngredientAndKeepsUnchangedAllocations()
    {
        AddStock(_flourId, 500, Soon);
        var eggs = AddStock(_eggId, 100, Soon);
        var planId = await CreatePlanAsync(Grams(_flourId, 300));
        var original = (await AllocationsAsync()).Single();

        await UpdatePlanAsync(planId, [Grams(_flourId, 300), Pieces(_eggId, 3)]);

        var allocations = await AllocationsAsync();
        allocations.Should().HaveCount(2);
        allocations.Should().ContainSingle(a => a.Id == original.Id && a.AllocatedQuantityInGrams == 300);
        allocations.Should().ContainSingle(a => a.InventoryItemId == eggs && a.AllocatedQuantityInGrams == 100);

        var shopping = (await ShoppingListAsync()).Should().ContainSingle().Subject;
        shopping.QuantityInGrams.Should().Be(50);
        shopping.Quantity.Should().Be(1);
    }

    [Fact]
    public async Task Update_ChangedQuantity_ReallocatesAsIfOldAllocationDidNotExist()
    {
        var stock = AddStock(_flourId, 500, Soon);
        var planId = await CreatePlanAsync(Grams(_flourId, 400));
        var original = (await AllocationsAsync()).Single();

        await UpdatePlanAsync(planId, [Grams(_flourId, 600)]);

        var allocation = (await AllocationsAsync()).Should().ContainSingle().Subject;
        allocation.Id.Should().NotBe(original.Id);
        allocation.InventoryItemId.Should().Be(stock);
        allocation.AllocatedQuantityInGrams.Should().Be(500);
        (await ShoppingListAsync()).Should().ContainSingle().Which.QuantityInGrams.Should().Be(100);
    }

    [Fact]
    public async Task Update_RemovedIngredient_FreesStockForIngredientAddedInSameUpdate()
    {
        var brandedId = AddIngredient(baseIngredientId: _flourId);
        var stock = AddStock(brandedId, 500, Soon);
        var planId = await CreatePlanAsync(Grams(brandedId, 500));

        await UpdatePlanAsync(planId, [Grams(_flourId, 500)]);

        var allocation = (await AllocationsAsync()).Should().ContainSingle().Subject;
        allocation.InventoryItemId.Should().Be(stock);
        allocation.AllocatedQuantityInGrams.Should().Be(500);
        allocation.MealPlanIngredient.IngredientId.Should().Be(_flourId);
        (await ShoppingListAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(0)]
    [InlineData(50)]
    [InlineData(999)]
    public async Task Update_UnchangedIngredient_KeepsAllocationAndShoppingItemWhateverFactorClientSends(int clientFactor)
    {
        AddStock(_eggId, 100, Soon);
        var planId = await CreatePlanAsync(Pieces(_eggId, 3));
        var allocation = (await AllocationsAsync()).Single();
        var shopping = (await ShoppingListAsync()).Single();

        await UpdatePlanAsync(planId, [Pieces(_eggId, 3, clientFactor)]);

        var keptAllocation = (await AllocationsAsync()).Should().ContainSingle().Subject;
        keptAllocation.Id.Should().Be(allocation.Id);
        keptAllocation.AllocatedQuantityInGrams.Should().Be(100);
        var keptShopping = (await ShoppingListAsync()).Should().ContainSingle().Subject;
        keptShopping.Id.Should().Be(shopping.Id);
        keptShopping.QuantityInGrams.Should().Be(50);
        (await PlanIngredientsAsync()).Should().ContainSingle().Which.ConversionFactor.Should().Be(50);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(999)]
    public async Task Update_ChangedAndAddedIngredients_AllocateWithFactorFromDatabase(int clientFactor)
    {
        var eggs = AddStock(_eggId, 200, Soon);
        var flour = AddStock(_flourId, 500, Soon);
        var planId = await CreatePlanAsync(Pieces(_eggId, 1));

        await UpdatePlanAsync(planId, [Pieces(_eggId, 6, clientFactor), Pieces(_flourId, 2, clientFactor)]);

        (await AllocatedGramsByItemAsync()).Should().BeEquivalentTo(new Dictionary<Guid, decimal> { [eggs] = 200, [flour] = 100 });
        var shopping = (await ShoppingListAsync()).Should().ContainSingle().Subject;
        shopping.QuantityInGrams.Should().Be(100);
        shopping.Quantity.Should().Be(2);
        (await PlanIngredientsAsync()).Should().HaveCount(2).And.OnlyContain(i => i.ConversionFactor == 50);
    }

    [Fact]
    public async Task Update_ChangedUnit_ReallocatesWithFactorOfNewUnit()
    {
        AddStock(_eggId, 500, Soon);
        var planId = await CreatePlanAsync(Grams(_eggId, 3));

        await UpdatePlanAsync(planId, [Pieces(_eggId, 3, factor: 0)]);

        (await AllocationsAsync()).Should().ContainSingle().Which.AllocatedQuantityInGrams.Should().Be(150);
        (await PlanIngredientsAsync()).Should().ContainSingle().Which.ConversionFactor.Should().Be(50);
    }

    [Fact]
    public async Task Update_UnitNotDefinedForIngredient_IsRejectedAndChangesNothing()
    {
        var stock = AddStock(_flourId, 100, Soon);
        var planId = await CreatePlanAsync(Grams(_flourId, 300));
        await RemoveFlourPieceConversionAsync();
        await using var db = NewContext();

        var result = await CreateService(db).UpdateMealPlanAsync(_groupId, planId, UpdateDto(planId, Pieces(_flourId, 5)));

        ShouldFail(result, 404, ApiErrors.MealPlan.UnitNotFound);
        var ingredient = (await PlanIngredientsAsync()).Should().ContainSingle().Subject;
        ingredient.Quantity.Should().Be(300);
        ingredient.UnitId.Should().Be(_gramId);
        ingredient.ConversionFactor.Should().Be(1);
        (await AllocatedGramsByItemAsync()).Should().Equal(new Dictionary<Guid, decimal> { [stock] = 100 });
        (await ShoppingListAsync()).Should().ContainSingle().Which.QuantityInGrams.Should().Be(200);
    }

    [Fact]
    public async Task Update_CookedPlan_IsRejectedAndChangesNothing()
    {
        var flour = AddStock(_flourId, 1000, Soon);
        var planId = await CreatePlanAsync(Grams(_flourId, 300));
        await using (var db = NewContext())
        {
            (await CreateService(db).MarkAsCookedAsync(_groupId, planId)).StatusCode.Should().Be(200);
        }

        await using var updateDb = NewContext();
        var result = await CreateService(updateDb).UpdateMealPlanAsync(_groupId, planId, UpdateDto(planId, Grams(_flourId, 500)));

        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(409);
        result.ErrorCode.Should().Be(ApiErrors.MealPlan.AlreadyCooked);
        (await PlanIngredientsAsync()).Should().ContainSingle().Which.Quantity.Should().Be(300);
        (await AllocationsAsync()).Should().BeEmpty();
        (await ShoppingListAsync()).Should().BeEmpty();
        await using var check = NewContext();
        (await check.InventoryItems.SingleAsync(i => i.Id == flour)).QuantityInGrams.Should().Be(700);
    }

    #endregion

    #region Past meals

    private async Task<Guid> CreatePlanOnAsync(DateOnly date, DateTimeOffset now, params RecipeIngredientDisplayDto[] ingredients)
    {
        await using var db = NewContext();
        var dto = CreateDto(ingredients);
        dto.Date = date;
        return (await CreateService(db, now: now).CreateMealPlanAsync(_groupId, dto)).Id!.Value;
    }

    [Theory]
    [InlineData("pantry")]
    [InlineData("shoppingList")]
    public async Task PastMeal_LosesReservationToWaitingMealWhenStockIsShown(string view)
    {
        var flour = AddStock(_flourId, 500, Soon);
        await CreatePlanAsync(Grams(_flourId, 400));
        await CreatePlanOnAsync(new DateOnly(2029, 12, 5), BeforeMeals, Grams(_flourId, 300));
        (await ShoppingListAsync()).Single().QuantityInGrams.Should().Be(200);

        await using var db = NewContext();
        var service = CreateInventoryService(db, DayAfterMeal);
        if (view == "pantry") (await service.GetAllInventoryItemsAsync(_groupId, "http://localhost", "cs")).Single().Allocations.Should().ContainSingle();
        else (await service.GetAllShoppingListItemsAsync(_groupId, "http://localhost", "cs")).Should().BeEmpty();

        (await AllocatedGramsByItemAsync()).Should().Equal(new Dictionary<Guid, decimal> { [flour] = 300 });
        (await ShoppingListAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("pantry")]
    [InlineData("shoppingList")]
    public async Task PastMeal_LosesUnpurchasedItemsAndKeepsPurchasedUnlinked(string view)
    {
        await CreatePlanAsync(Grams(_flourId, 400), Grams(_eggId, 100));
        await CreatePlanOnAsync(new DateOnly(2029, 12, 2), BeforeMeals, Grams(_flourId, 300));
        await _db.ShoppingListItems.Where(i => i.IngredientId == _eggId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsPurchased, true));

        await using (var db = NewContext())
            await CreateInventoryService(db, MealDay).GetAllShoppingListItemsAsync(_groupId, "http://localhost", "cs");
        (await ShoppingListAsync()).Should().HaveCount(3).And.OnlyContain(i => i.MealPlanIngredientId != null);

        await using (var db = NewContext())
        {
            var service = CreateInventoryService(db, DayAfterMeal);
            if (view == "pantry") await service.GetAllInventoryItemsAsync(_groupId, "http://localhost", "cs");
            else (await service.GetAllShoppingListItemsAsync(_groupId, "http://localhost", "cs")).Should().HaveCount(2);
        }

        var items = await ShoppingListAsync();
        items.Should().HaveCount(2);
        items.Single(i => i.IngredientId == _flourId).QuantityInGrams.Should().Be(300);
        var purchased = items.Single(i => i.IngredientId == _eggId);
        purchased.IsPurchased.Should().BeTrue();
        purchased.MealPlanIngredientId.Should().BeNull();
    }

    [Fact]
    public async Task ManualShoppingItem_StaysOnListWhenMealsPass()
    {
        await using var db = NewContext();
        await CreateInventoryService(db, BeforeMeals).CreateShoppingListItemAsync(_groupId, new() { IngredientId = _flourId, UnitId = _gramId, Quantity = 100 });
        await CreatePlanAsync(Grams(_eggId, 100));

        var items = await CreateInventoryService(db, DayAfterMeal).GetAllShoppingListItemsAsync(_groupId, "http://localhost", "cs");

        items.Should().ContainSingle().Which.Ingredient.Id.Should().Be(_flourId);
    }

    [Fact]
    public async Task MealOfToday_KeepsReservationWhenPantryIsShown()
    {
        var flour = AddStock(_flourId, 500, Soon);
        await CreatePlanAsync(Grams(_flourId, 400));

        await using (var db = NewContext())
            await CreateInventoryService(db, MealDay).GetAllInventoryItemsAsync(_groupId, "http://localhost", "cs");

        (await AllocatedGramsByItemAsync()).Should().Equal(new Dictionary<Guid, decimal> { [flour] = 400 });
    }

    [Fact]
    public async Task Create_UsesStockReservedForPastMeal()
    {
        AddStock(_flourId, 500, Soon);
        await CreatePlanAsync(Grams(_flourId, 400));

        var planId = await CreatePlanOnAsync(new DateOnly(2029, 12, 5), DayAfterMeal, Grams(_flourId, 450));

        var allocation = (await AllocationsAsync()).Should().ContainSingle().Subject;
        allocation.MealPlanIngredient.MealPlanId.Should().Be(planId);
        allocation.AllocatedQuantityInGrams.Should().Be(450);
        (await ShoppingListAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(true, 500, 100)]
    [InlineData(false, 500, 100)]
    [InlineData(true, 300, 0)]
    public async Task MarkAsCooked_PastMeal_DeductsWhatIsStillInPantry(bool wasReleased, int stock, int left)
    {
        AddStock(_flourId, stock, Soon);
        var planId = await CreatePlanAsync(Grams(_flourId, 400));
        if (wasReleased)
        {
            await using var view = NewContext();
            await CreateInventoryService(view, DayAfterMeal).GetAllInventoryItemsAsync(_groupId, "http://localhost", "cs");
            (await AllocationsAsync()).Should().BeEmpty();
        }

        await using (var db = NewContext())
            (await CreateService(db, now: DayAfterMeal).MarkAsCookedAsync(_groupId, planId)).StatusCode.Should().Be(200);

        await using var check = NewContext();
        (await check.InventoryItems.AsNoTracking().ToListAsync()).Sum(i => i.QuantityInGrams).Should().Be(left);
        (await AllocationsAsync()).Should().BeEmpty();
        (await ShoppingListAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Update_PastMealMovedToFuture_ReservesStockAndFillsShoppingListAgain(bool wasReleased)
    {
        var flour = AddStock(_flourId, 300, Soon);
        var planId = await CreatePlanAsync(Grams(_flourId, 400));
        if (wasReleased)
        {
            await using var view = NewContext();
            (await CreateInventoryService(view, DayAfterMeal).GetAllShoppingListItemsAsync(_groupId, "http://localhost", "cs")).Should().BeEmpty();
        }

        await using (var db = NewContext())
        {
            var dto = UpdateDto(planId, Grams(_flourId, 400));
            dto.Date = new DateOnly(2029, 12, 5);
            (await CreateService(db, now: DayAfterMeal).UpdateMealPlanAsync(_groupId, planId, dto)).StatusCode.Should().Be(200);
        }

        (await AllocatedGramsByItemAsync()).Should().Equal(new Dictionary<Guid, decimal> { [flour] = 300 });
        (await ShoppingListAsync()).Single().QuantityInGrams.Should().Be(100);
    }

    [Fact]
    public async Task GetMealPlan_CountsOwnReservationAndStockReservedForPastMeal()
    {
        AddStock(_flourId, 500, Soon);
        await CreatePlanAsync(Grams(_flourId, 400));
        var planId = await CreatePlanOnAsync(new DateOnly(2029, 12, 5), BeforeMeals, Grams(_eggId, 10), Grams(_flourId, 50));

        await using var db = NewContext();
        var before = await CreateService(db, now: MealDay).GetMealPlanAsync(_groupId, planId, "http://localhost", "cs");
        var after = await CreateService(db, now: DayAfterMeal).GetMealPlanAsync(_groupId, planId, "http://localhost", "cs");

        before!.Ingredients!.Single(i => i.IngredientId == _flourId).QuantityInInventory.Should().Be(100);
        after!.Ingredients!.Single(i => i.IngredientId == _flourId).QuantityInInventory.Should().Be(500);
    }

    #endregion

    #region MarkAsCookedAsync / DeleteMealPlanAsync

    [Fact]
    public async Task MarkAsCooked_DeductsStockAndRemovesAllocationsAndShoppingItems()
    {
        var depleted = AddStock(_flourId, 100, Soon);
        var partial = AddStock(_flourId, 500, Later);
        var planId = await CreatePlanAsync(Grams(_flourId, 300), Pieces(_eggId, 1));
        (await ShoppingListAsync()).Should().ContainSingle();

        await using (var db = NewContext())
            (await CreateService(db).MarkAsCookedAsync(_groupId, planId)).StatusCode.Should().Be(200);

        await using var check = NewContext();
        var items = await check.InventoryItems.AsNoTracking().ToListAsync();
        items.Should().NotContain(i => i.Id == depleted);
        var left = items.Should().ContainSingle(i => i.Id == partial).Subject;
        left.QuantityInGrams.Should().Be(300);
        left.Quantity.Should().Be(300);
        (await check.MealPlans.SingleAsync()).IsCooked.Should().BeTrue();
        (await AllocationsAsync()).Should().BeEmpty();
        (await ShoppingListAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Delete_RemovesAllocationsAndUnpurchasedItemsAndKeepsStock()
    {
        var stock = AddStock(_flourId, 100, Soon);
        var planId = await CreatePlanAsync(Grams(_flourId, 300));
        (await AllocationsAsync()).Should().ContainSingle();
        (await ShoppingListAsync()).Should().ContainSingle();

        await using (var db = NewContext())
            (await CreateService(db).DeleteMealPlanAsync(_groupId, planId)).StatusCode.Should().Be(200);

        await using var check = NewContext();
        (await check.MealPlans.AnyAsync()).Should().BeFalse();
        (await check.InventoryItems.AsNoTracking().SingleAsync(i => i.Id == stock)).QuantityInGrams.Should().Be(100);
        (await AllocationsAsync()).Should().BeEmpty();
        (await ShoppingListAsync()).Should().BeEmpty();
    }

    #endregion

    #region Freed stock

    private async Task<Dictionary<Guid, decimal>> AllocatedGramsByPlanAsync() =>
        (await AllocationsAsync()).GroupBy(a => a.MealPlanIngredient.MealPlanId)
        .ToDictionary(g => g.Key, g => g.Sum(a => a.AllocatedQuantityInGrams));

    [Theory]
    [InlineData("reduce", 100, 200)]
    [InlineData("reduceLittle", 250, 50)]
    [InlineData("removeIngredient", 0, 200)]
    [InlineData("delete", 0, 200)]
    public async Task FreedStock_GoesToMealWaitingForIt(string operation, int keptGrams, int coveredGrams)
    {
        AddStock(_flourId, 300, Soon);
        var changedId = await CreatePlanAsync(Grams(_flourId, 300));
        var waitingId = await CreatePlanAsync(Grams(_flourId, 200));

        if (operation == "delete")
        {
            await using var db = NewContext();
            (await CreateService(db).DeleteMealPlanAsync(_groupId, changedId)).StatusCode.Should().Be(200);
        }
        else if (operation == "removeIngredient")
        {
            AddStock(_eggId, 100, Soon);
            await UpdatePlanAsync(changedId, [Grams(_eggId, 100)]);
        }
        else await UpdatePlanAsync(changedId, [Grams(_flourId, keptGrams)]);

        var flour = (await AllocationsAsync()).Where(a => a.MealPlanIngredient.IngredientId == _flourId).ToList();
        flour.Where(a => a.MealPlanIngredient.MealPlanId == changedId).Sum(a => a.AllocatedQuantityInGrams).Should().Be(keptGrams);
        flour.Where(a => a.MealPlanIngredient.MealPlanId == waitingId).Sum(a => a.AllocatedQuantityInGrams).Should().Be(coveredGrams);
        (await ShoppingListAsync()).Sum(i => i.QuantityInGrams).Should().Be(200 - coveredGrams);
    }

    [Fact]
    public async Task Update_IncreasedQuantity_KeepsStockForTheEditedMeal()
    {
        AddStock(_flourId, 300, Soon);
        var editedId = await CreatePlanAsync(Grams(_flourId, 300));
        await CreatePlanAsync(Grams(_flourId, 200));

        await UpdatePlanAsync(editedId, [Grams(_flourId, 400)]);

        (await AllocatedGramsByPlanAsync()).Should().Equal(new Dictionary<Guid, decimal> { [editedId] = 300 });
        (await ShoppingListAsync()).Select(i => i.QuantityInGrams).Should().BeEquivalentTo([100m, 200m]);
    }

    [Fact]
    public async Task Update_FreedBrandedStock_CoversMealWithBaseIngredient()
    {
        var brandedId = AddIngredient(_flourId);
        AddStock(brandedId, 300, Soon);
        var editedId = await CreatePlanAsync(Grams(brandedId, 300));
        var waitingId = await CreatePlanAsync(Grams(_flourId, 200));

        await UpdatePlanAsync(editedId, [Grams(brandedId, 100)]);

        (await AllocatedGramsByPlanAsync()).Should().BeEquivalentTo(new Dictionary<Guid, decimal> { [editedId] = 100, [waitingId] = 200 });
        (await ShoppingListAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task Update_OnlyDateAndServings_ReallocatesNothing()
    {
        AddStock(_flourId, 300, Soon);
        var editedId = await CreatePlanAsync(Grams(_flourId, 300));
        await CreatePlanAsync(Grams(_flourId, 200));
        var before = (await AllocationsAsync()).Single().Id;
        var dto = UpdateDto(editedId, Grams(_flourId, 300));
        dto.Date = dto.Date.AddDays(10);
        dto.Servings = 4;

        await using (var db = NewContext())
            (await CreateService(db).UpdateMealPlanAsync(_groupId, editedId, dto)).StatusCode.Should().Be(200);

        (await AllocationsAsync()).Should().ContainSingle().Which.Id.Should().Be(before);
        (await ShoppingListAsync()).Should().ContainSingle().Which.QuantityInGrams.Should().Be(200);
    }

    [Theory]
    [InlineData(150, 200, true)]
    [InlineData(300, 300, false)]
    public async Task Update_PurchasedShoppingItem_IsKeptWhenEnoughOtherwisePutBackOnList(int newNeed, int expectedGrams, bool staysPurchased)
    {
        var planId = await CreatePlanAsync(Grams(_flourId, 200));
        var itemId = (await ShoppingListAsync()).Single().Id;
        await _db.ShoppingListItems.ExecuteUpdateAsync(s => s.SetProperty(i => i.IsPurchased, true));

        await UpdatePlanAsync(planId, [Grams(_flourId, newNeed)]);

        var item = (await ShoppingListAsync()).Should().ContainSingle().Subject;
        item.Id.Should().Be(itemId);
        item.Quantity.Should().Be(expectedGrams);
        item.QuantityInGrams.Should().Be(expectedGrams);
        item.IsPurchased.Should().Be(staysPurchased);
    }

    #endregion

    #region Purchased shopping items

    [Theory]
    [InlineData("delete")]
    [InlineData("removeIngredient")]
    public async Task PurchasedShoppingItem_OutlivesItsMealAndCanBeMovedToPantry(string operation)
    {
        var planId = await CreatePlanAsync(Grams(_flourId, 200), Grams(_eggId, 100));
        await _db.ShoppingListItems.Where(i => i.IngredientId == _flourId)
            .ExecuteUpdateAsync(s => s.SetProperty(i => i.IsPurchased, true));
        var purchasedId = (await ShoppingListAsync()).Single(i => i.IsPurchased).Id;

        if (operation == "delete")
        {
            await using var db = NewContext();
            (await CreateService(db).DeleteMealPlanAsync(_groupId, planId)).StatusCode.Should().Be(200);
        }
        else await UpdatePlanAsync(planId, [Grams(_eggId, 100)]);

        var item = (await ShoppingListAsync()).Single(i => i.IngredientId == _flourId);
        item.Id.Should().Be(purchasedId);
        item.IsPurchased.Should().BeTrue();
        item.MealPlanIngredientId.Should().BeNull();
        item.QuantityInGrams.Should().Be(200);
        (await ShoppingListAsync()).Count(i => i.IngredientId == _eggId).Should().Be(operation == "delete" ? 0 : 1);

        await using (var db = NewContext())
        {
            var inventory = new InventoryBackendService(db, NullLogger<InventoryBackendService>.Instance, Mock.Of<IGroupLock>(),
                new StockAllocationService(db, TimeProvider.System));
            var result = await inventory.ConvertShoppingItemsToPantryAsync(_groupId,
                [new() { ShoppingListItemId = purchasedId, IngredientId = _flourId, UnitId = _gramId, Quantity = 200 }]);
            result.Successful.Should().BeTrue();
        }

        await using var check = NewContext();
        (await check.InventoryItems.SingleAsync()).QuantityInGrams.Should().Be(200);
        (await AllocationsAsync()).Should().BeEmpty();
        (await ShoppingListAsync()).Should().NotContain(i => i.Id == purchasedId);
    }

    #endregion

    #region Group lock

    private static Mock<IGroupLock> LockThatRuns(Func<Task> whileWaiting)
    {
        var groupLock = new Mock<IGroupLock>();
        groupLock.Setup(l => l.AcquireAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>())).Returns(whileWaiting);
        return groupLock;
    }

    [Theory]
    [InlineData("create")]
    [InlineData("update")]
    [InlineData("delete")]
    [InlineData("cook")]
    public async Task StockChangingOperations_LockTheirGroupOnceInsideTransaction(string operation)
    {
        var planId = await CreatePlanAsync(Grams(_flourId, 300));
        await using var db = NewContext();
        var inTransaction = false;
        var groupLock = LockThatRuns(() =>
        {
            inTransaction = db.Database.CurrentTransaction is not null;
            return Task.CompletedTask;
        });
        var service = CreateService(db, groupLock.Object);

        var result = operation switch
        {
            "create" => await service.CreateMealPlanAsync(_groupId, CreateDto(Grams(_flourId, 100))),
            "update" => await service.UpdateMealPlanAsync(_groupId, planId, UpdateDto(planId, Grams(_flourId, 100))),
            "delete" => await service.DeleteMealPlanAsync(_groupId, planId),
            _ => await service.MarkAsCookedAsync(_groupId, planId)
        };

        result.Successful.Should().BeTrue();
        inTransaction.Should().BeTrue();
        groupLock.Verify(l => l.AcquireAsync(_groupId, It.IsAny<CancellationToken>()), Times.Once);
        groupLock.VerifyNoOtherCalls();
    }

    [Fact]
    public async Task Create_AllocatesByStockReadAfterLock()
    {
        AddStock(_flourId, 500, Soon);
        await using var db = NewContext();
        var groupLock = LockThatRuns(() => db.InventoryItems.ExecuteUpdateAsync(s => s.SetProperty(i => i.QuantityInGrams, 100)));

        await CreateService(db, groupLock.Object).CreateMealPlanAsync(_groupId, CreateDto(Grams(_flourId, 300)));

        (await AllocationsAsync()).Should().ContainSingle().Which.AllocatedQuantityInGrams.Should().Be(100);
        (await ShoppingListAsync()).Should().ContainSingle().Which.QuantityInGrams.Should().Be(200);
    }

    [Fact]
    public async Task MarkAsCooked_PlanCookedWhileWaiting_IsRejectedAndKeepsStock()
    {
        var stock = AddStock(_flourId, 500, Soon);
        var planId = await CreatePlanAsync(Grams(_flourId, 300));
        await using var db = NewContext();
        var groupLock = LockThatRuns(() => db.MealPlans.ExecuteUpdateAsync(s => s.SetProperty(mp => mp.IsCooked, true)));

        var result = await CreateService(db, groupLock.Object).MarkAsCookedAsync(_groupId, planId);

        result.Successful.Should().BeFalse();
        await using var check = NewContext();
        (await check.InventoryItems.SingleAsync(i => i.Id == stock)).QuantityInGrams.Should().Be(500);
        result.StatusCode.Should().Be(409);
        result.ErrorCode.Should().Be(ApiErrors.MealPlan.AlreadyCooked);
    }

    [Theory]
    [InlineData("update")]
    [InlineData("delete")]
    public async Task UpdateAndDelete_PlanDeletedWhileWaiting_ReturnNotFound(string operation)
    {
        var planId = await CreatePlanAsync(Grams(_flourId, 300));
        await using var db = NewContext();
        var groupLock = LockThatRuns(async () =>
        {
            await db.ShoppingListItems.ExecuteDeleteAsync();
            await db.MealPlans.ExecuteDeleteAsync();
        });
        var service = CreateService(db, groupLock.Object);

        var result = operation == "update"
            ? await service.UpdateMealPlanAsync(_groupId, planId, UpdateDto(planId, Grams(_flourId, 100)))
            : await service.DeleteMealPlanAsync(_groupId, planId);

        result.StatusCode.Should().Be(404);
        result.ErrorCode.Should().Be(ApiErrors.MealPlan.NotFound);
    }

    [Fact]
    public async Task PostgresGroupLock_OutsideTransaction_Throws()
    {
        var acquire = () => new PostgresGroupLock(_db).AcquireAsync(_groupId);

        await acquire.Should().ThrowAsync<InvalidOperationException>();
    }

    #endregion

    #region Query count

    [Fact]
    public async Task CreateAndUpdate_LoadInventoryInSingleQuery()
    {
        var thirdId = AddIngredient();
        var counter = new InventoryQueryCounter();

        Guid planId;
        await using (var db = NewContext(counter))
        {
            var result = await CreateService(db).CreateMealPlanAsync(_groupId, new MealPlanCreateDto
            {
                Date = new DateOnly(2029, 12, 1), RecipeId = _recipeId, UsersId = [_userId],
                Ingredients = [Grams(_flourId, 1), Grams(_eggId, 1), Grams(thirdId, 1)]
            });
            planId = result.Id!.Value;
        }
        counter.Count.Should().Be(1);

        counter.Count = 0;
        await UpdatePlanAsync(planId, [Grams(_flourId, 2), Grams(_eggId, 2), Grams(thirdId, 2)], counter);
        counter.Count.Should().Be(1);
    }

    private sealed class InventoryQueryCounter : DbCommandInterceptor
    {
        public int Count { get; set; }

        public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
            DbCommand command, CommandEventData eventData, InterceptionResult<DbDataReader> result, CancellationToken cancellationToken = default)
        {
            if (command.CommandText.Contains("FROM \"InventoryItems\"")) Count++;
            return base.ReaderExecutingAsync(command, eventData, result, cancellationToken);
        }
    }

    #endregion

    #region Group access

    [Fact]
    public async Task Update_PlanOfAnotherGroup_ReturnsNotFoundAndKeepsPlanUnchanged()
    {
        var planId = await CreatePlanAsync(Pieces(_flourId, 10));
        await using var db = NewContext();

        var result = await CreateService(db).UpdateMealPlanAsync(
            Guid.NewGuid(), planId, UpdateDto(planId, Pieces(_flourId, 5)));

        result.StatusCode.Should().Be(404);
        result.ErrorCode.Should().Be(ApiErrors.MealPlan.NotFound);
        (await PlanIngredientsAsync()).Should().ContainSingle()
            .Which.Quantity.Should().Be(10);
    }

    [Fact]
    public async Task Delete_PlanOfAnotherGroup_ReturnsNotFoundAndKeepsPlan()
    {
        var planId = await CreatePlanAsync(Pieces(_flourId, 10));
        await using var db = NewContext();

        var result = await CreateService(db).DeleteMealPlanAsync(
            Guid.NewGuid(), planId);

        result.StatusCode.Should().Be(404);
        result.ErrorCode.Should().Be(ApiErrors.MealPlan.NotFound);
        (await MealPlansAsync()).Should().ContainSingle()
            .Which.Id.Should().Be(planId);
    }

    #endregion

    #region Error codes

    [Theory]
    [InlineData("users", 400, ApiErrors.MealPlan.NoUsersSelected)]
    [InlineData("ingredient", 404, ApiErrors.MealPlan.IngredientNotFound)]
    [InlineData("unit", 404, ApiErrors.MealPlan.UnitNotFound)]
    public async Task Create_InvalidInput_ReturnsErrorCode(string invalid, int statusCode, string errorCode)
    {
        var dto = CreateDto(Grams(_flourId, 100));
        if (invalid == "users") dto.UsersId = [];
        if (invalid == "ingredient") dto.Ingredients[0].Ingredient.Id = Guid.NewGuid();
        if (invalid == "unit") dto.Ingredients[0].Unit.Id = Guid.NewGuid();
        await using var db = NewContext();

        var result = await CreateService(db).CreateMealPlanAsync(_groupId, dto);

        ShouldFail(result, statusCode, errorCode);
    }

    [Theory]
    [InlineData("users", 400, ApiErrors.MealPlan.NoUsersSelected)]
    [InlineData("noIngredients", 400, ApiErrors.MealPlan.NoIngredientsSelected)]
    [InlineData("ingredient", 404, ApiErrors.MealPlan.IngredientNotFound)]
    [InlineData("unit", 404, ApiErrors.MealPlan.UnitNotFound)]
    public async Task Update_InvalidInput_ReturnsErrorCode(string invalid, int statusCode, string errorCode)
    {
        var planId = await CreatePlanAsync(Grams(_flourId, 100));
        var dto = UpdateDto(planId, Grams(_flourId, 100));
        if (invalid == "users") dto.UsersIds = [];
        if (invalid == "noIngredients") dto.Ingredients = [];
        if (invalid == "ingredient") dto.Ingredients[0].Ingredient.Id = Guid.NewGuid();
        if (invalid == "unit") dto.Ingredients[0].Unit.Id = Guid.NewGuid();
        await using var db = NewContext();

        var result = await CreateService(db).UpdateMealPlanAsync(_groupId, planId, dto);

        ShouldFail(result, statusCode, errorCode);
    }

    [Fact]
    public async Task GroupOperations_UserAlreadyInGroup_ReturnConflict()
    {
        await using var db = NewContext();
        var service = CreateService(db);

        ShouldFail(await service.CreateGroupAsync(_userId, new GroupCreateDto { Name = "New" }), 409, ApiErrors.Group.AlreadyInGroup);
        ShouldFail(await service.JoinGroupAsync(_userId, "ANY"), 409, ApiErrors.Group.AlreadyInGroup);
    }

    [Fact]
    public async Task GroupOperations_UserWithoutGroup_ReturnErrorCodes()
    {
        await RemoveUserFromGroupAsync();
        await using var db = NewContext();
        var service = CreateService(db);

        ShouldFail(await service.JoinGroupAsync(_userId, "WRONG-CODE"), 404, ApiErrors.Group.InvalidInviteCode);
        ShouldFail(await service.LeaveGroupAsync(_userId), 400, ApiErrors.Group.NotInGroup);
    }

    [Fact]
    public async Task GroupOperations_UnknownUser_ReturnNotFound()
    {
        await using var db = NewContext();
        var service = CreateService(db);
        var unknownId = Guid.NewGuid();

        ShouldFail(await service.CreateGroupAsync(unknownId, new GroupCreateDto { Name = "New" }), 404, ApiErrors.Http.NotFound);
        ShouldFail(await service.JoinGroupAsync(unknownId, "ANY"), 404, ApiErrors.Http.NotFound);
        ShouldFail(await service.LeaveGroupAsync(unknownId), 404, ApiErrors.Http.NotFound);
    }

    [Fact]
    public async Task CreateAndRenameGroup_EmptyName_ReturnRequiredFields()
    {
        await using var db = NewContext();
        var service = CreateService(db);

        ShouldFail(await service.CreateGroupAsync(_userId, new GroupCreateDto { Name = " " }), 400, ApiErrors.Validation.RequiredFields);
        ShouldFail(await service.RenameGroupAsync(_groupId, " "), 400, ApiErrors.Validation.RequiredFields);
    }

    [Fact]
    public async Task CreateGroup_Success_ReturnsIdOfUsersNewGroup()
    {
        await RemoveUserFromGroupAsync();
        await using var db = NewContext();

        var result = await CreateService(db).CreateGroupAsync(_userId, new GroupCreateDto { Name = " New " });

        result.Successful.Should().BeTrue();
        result.StatusCode.Should().Be(201);
        result.ErrorCode.Should().BeNull();
        await using var check = NewContext();
        (await check.Users.SingleAsync(u => u.Id == _userId)).GroupId.Should().Be(result.Id);
        (await check.Groups.SingleAsync(g => g.Id == result.Id)).Name.Should().Be("New");
    }

    private async Task RemoveUserFromGroupAsync()
    {
        await using var db = NewContext();
        await db.Users.Where(u => u.Id == _userId).ExecuteUpdateAsync(s => s.SetProperty(u => u.GroupId, (Guid?)null));
    }

    private static void ShouldFail(GeneralResponse result, int statusCode, string errorCode)
    {
        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(statusCode);
        result.ErrorCode.Should().Be(errorCode);
    }

    #endregion
}
