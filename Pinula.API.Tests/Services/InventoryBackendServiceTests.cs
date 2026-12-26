using FluentAssertions;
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

public class InventoryBackendServiceTests : IDisposable
{
    private static readonly DateTime Today = new(2030, 1, 10, 0, 0, 0, DateTimeKind.Utc);

    private readonly PinulaDbContext _db;
    private readonly SqliteConnection _connection;
    private readonly Guid _groupId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _gramId = Guid.NewGuid();
    private readonly Guid _pieceId = Guid.NewGuid();
    private readonly Guid _literId = Guid.NewGuid();
    private readonly Guid _categoryId = Guid.NewGuid();
    private readonly Guid _flourId = Guid.NewGuid();
    private readonly Guid _recipeId = Guid.NewGuid();

    public InventoryBackendServiceTests()
    {
        (_db, _connection) = TestDbContextFactory.CreateInMemoryDbContext();

        _db.Groups.Add(new Group { Id = _groupId, Name = "Home", InviteCode = "AAAA-BBBB-CCCC" });
        _db.Users.Add(new User
        {
            Id = _userId, Email = "cook@example.com", Name = "Test", Surname = "Cook",
            Role = "user", PasswordHash = "hash", GroupId = _groupId
        });
        _db.Units.AddRange(
            new Unit { Id = _gramId, Code = "g" },
            new Unit { Id = _pieceId, Code = "pcs" },
            new Unit { Id = _literId, Code = "l" });
        _db.ShoppingCategories.Add(new ShoppingCategory { Id = _categoryId, Code = "other" });
        _db.Ingredients.Add(new Ingredient
        {
            Id = _flourId, UserId = _userId, DefaultUnitId = _gramId, ShoppingCategoryId = _categoryId,
            IngredientUnits =
            [
                new IngredientUnit { UnitId = _gramId, AmountInGrams = 1 },
                new IngredientUnit { UnitId = _pieceId, AmountInGrams = 50 }
            ]
        });
        _db.Recipes.Add(new Recipe { Id = _recipeId, UserId = _userId, PhotoUrl = "r.png", ServingUnitId = _pieceId });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    #region Helpers

    private Guid AddStock(decimal grams, Guid? ingredientId = null, Guid? groupId = null)
    {
        var id = Guid.NewGuid();
        _db.InventoryItems.Add(new InventoryItem
        {
            Id = id, GroupId = groupId ?? _groupId, IngredientId = ingredientId ?? _flourId, UnitId = _gramId,
            Quantity = grams, QuantityInGrams = grams
        });
        _db.SaveChanges();
        return id;
    }

    private Guid AddShoppingItem(decimal grams)
    {
        var id = Guid.NewGuid();
        _db.ShoppingListItems.Add(new ShoppingListItem
        {
            Id = id, GroupId = _groupId, IngredientId = _flourId, UnitId = _gramId,
            ShoppingCategoryId = _categoryId, Quantity = grams, QuantityInGrams = grams, IsPurchased = false
        });
        _db.SaveChanges();
        return id;
    }

    private Guid AddBrandedFlour()
    {
        var id = Guid.NewGuid();
        _db.Ingredients.Add(new Ingredient
        {
            Id = id, UserId = _userId, DefaultUnitId = _gramId, ShoppingCategoryId = _categoryId, BaseIngredientId = _flourId,
            IngredientUnits = [new IngredientUnit { UnitId = _gramId, AmountInGrams = 1 }]
        });
        _db.SaveChanges();
        return id;
    }

    // A planned meal whose whole demand waits on the shopping list. One piece weighs 50 g.
    private (Guid MealPlanIngredientId, Guid ShoppingItemId) AddMealShortfall(decimal grams, DateTime? date = null,
        Guid? ingredientId = null, bool inPieces = false, bool isPurchased = false, bool isCooked = false,
        Guid? groupId = null, MealType mealType = MealType.Lunch)
    {
        var factor = inPieces ? 50 : 1;
        var unitId = inPieces ? _pieceId : _gramId;
        var mealPlanIngredientId = Guid.NewGuid();
        var shoppingItemId = Guid.NewGuid();
        _db.MealPlans.Add(new MealPlan
        {
            GroupId = groupId ?? _groupId, RecipeId = _recipeId, Date = date ?? Today.AddDays(1),
            MealType = mealType, IsCooked = isCooked,
            MealPlanIngredients =
            [
                new MealPlanIngredient
                {
                    Id = mealPlanIngredientId, IngredientId = ingredientId ?? _flourId, UnitId = unitId,
                    Quantity = grams / factor, ConversionFactor = factor
                }
            ]
        });
        _db.ShoppingListItems.Add(new ShoppingListItem
        {
            Id = shoppingItemId, GroupId = groupId ?? _groupId, IngredientId = ingredientId ?? _flourId, UnitId = unitId,
            ShoppingCategoryId = _categoryId, Quantity = grams / factor, QuantityInGrams = grams,
            IsPurchased = isPurchased, MealPlanIngredientId = mealPlanIngredientId
        });
        _db.SaveChanges();
        return (mealPlanIngredientId, shoppingItemId);
    }

    private async Task CreateStockAsync(decimal grams, Guid? ingredientId = null)
    {
        await using var db = NewContext();
        var result = await CreateService(db).CreateInventoryItemAsync(_groupId,
            new() { IngredientId = ingredientId ?? _flourId, UnitId = _gramId, Quantity = grams });
        result.Successful.Should().BeTrue();
    }

    // Every operation gets its own context, like a request does in production.
    private PinulaDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PinulaDbContext>().UseSqlite(_connection).Options);

    private static InventoryBackendService CreateService(PinulaDbContext db, IGroupLock? groupLock = null) =>
        new(db, NullLogger<InventoryBackendService>.Instance, groupLock ?? Mock.Of<IGroupLock>(),
            new StockAllocationService(db, new FixedTimeProvider(Today.AddHours(15))));

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }

    #endregion

    #region Group access

    [Theory]
    [InlineData("deleteStock", ApiErrors.Inventory.NotFound)]
    [InlineData("updateStock", ApiErrors.Inventory.NotFound)]
    [InlineData("deleteShopping", ApiErrors.ShoppingList.NotFound)]
    [InlineData("purchaseShopping", ApiErrors.ShoppingList.NotFound)]
    public async Task ItemOfAnotherGroup_ReturnsNotFoundAndStaysUnchanged(string operation, string errorCode)
    {
        var stockId = AddStock(500);
        var shoppingItemId = AddShoppingItem(200);
        var otherGroupId = Guid.NewGuid();
        await using var db = NewContext();
        var service = CreateService(db);

        var result = operation switch
        {
            "deleteStock" => await service.DeleteInventoryItemAsync(otherGroupId, stockId),
            "updateStock" => await service.UpdateInventoryItemAsync(otherGroupId, new(){Id = stockId, ExpirationDate = null, Quantity = 100}),
            "deleteShopping" => await service.DeleteShoppingListItemAsync(otherGroupId, shoppingItemId),
            "purchaseShopping" => await service.SetShoppingListItemsPurchasedAsync(otherGroupId, new() { Ids = [shoppingItemId], IsPurchased = true }),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        ShouldFail(result, 404, errorCode);

        await using var check = NewContext();
        (await check.InventoryItems.SingleAsync()).QuantityInGrams.Should().Be(500);
        (await check.ShoppingListItems.SingleAsync()).IsPurchased.Should().BeFalse();
    }

    #endregion

    #region Group lock

    [Theory]
    [InlineData("createStock")]
    [InlineData("updateStock")]
    [InlineData("deleteStock")]
    [InlineData("deleteShopping")]
    [InlineData("purchaseShopping")]
    [InlineData("unpack")]
    public async Task StockChangingOperations_LockTheirGroupOnceInsideTransaction(string operation)
    {
        var stockId = AddStock(500);
        var shoppingItemId = AddShoppingItem(200);
        await using var db = NewContext();
        var inTransaction = false;
        var groupLock = new Mock<IGroupLock>();
        groupLock.Setup(l => l.AcquireAsync(It.IsAny<Guid>(), It.IsAny<CancellationToken>()))
            .Returns(() =>
            {
                inTransaction = db.Database.CurrentTransaction is not null;
                return Task.CompletedTask;
            });
        var service = CreateService(db, groupLock.Object);

        var result = operation switch
        {
            "createStock" => await service.CreateInventoryItemAsync(_groupId, new() { IngredientId = _flourId, UnitId = _gramId, Quantity = 100 }),
            "updateStock" => await service.UpdateInventoryItemAsync(_groupId, new() { Id = stockId, Quantity = 100 }),
            "deleteStock" => await service.DeleteInventoryItemAsync(_groupId, stockId),
            "deleteShopping" => await service.DeleteShoppingListItemAsync(_groupId, shoppingItemId),
            "purchaseShopping" => await service.SetShoppingListItemsPurchasedAsync(_groupId, new() { Ids = [shoppingItemId], IsPurchased = true }),
            "unpack" => await service.UnpackShoppingAsync(_groupId, new()
            {
                Items = [new() { ShoppingListItemId = shoppingItemId, IngredientId = _flourId, UnitId = _gramId, Quantity = 200 }]
            }),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        result.Successful.Should().BeTrue();
        inTransaction.Should().BeTrue();
        groupLock.Verify(l => l.AcquireAsync(_groupId, It.IsAny<CancellationToken>()), Times.Once);
        groupLock.VerifyNoOtherCalls();
    }

    #endregion

    #region Grams from database

    [Fact]
    public async Task CreateStockAndShoppingItem_ComputeGramsFromIngredientUnit()
    {
        await using var db = NewContext();
        var service = CreateService(db);

        (await service.CreateInventoryItemAsync(_groupId, new() { IngredientId = _flourId, UnitId = _pieceId, Quantity = 3 })).Successful.Should().BeTrue();
        (await service.CreateShoppingListItemAsync(_groupId, new() { IngredientId = _flourId, UnitId = _pieceId, Quantity = 2 })).Successful.Should().BeTrue();

        await using var check = NewContext();
        (await check.InventoryItems.SingleAsync()).QuantityInGrams.Should().Be(150);
        (await check.ShoppingListItems.SingleAsync()).QuantityInGrams.Should().Be(100);
    }

    private void DeleteFlour()
    {
        _db.Ingredients.Single(i => i.Id == _flourId).IsDeleted = true;
        _db.SaveChanges();
        _db.ChangeTracker.Clear();
    }

    [Fact]
    public async Task CreateStockAndShoppingItem_DeletedIngredient_IsRejected()
    {
        DeleteFlour();
        await using var db = NewContext();
        var service = CreateService(db);

        ShouldFail(await service.CreateInventoryItemAsync(_groupId, new() { IngredientId = _flourId, UnitId = _gramId, Quantity = 3 }), 404, ApiErrors.Inventory.IngredientNotFound);
        ShouldFail(await service.CreateShoppingListItemAsync(_groupId, new() { IngredientId = _flourId, UnitId = _gramId, Quantity = 2 }), 404, ApiErrors.ShoppingList.IngredientNotFound);

        await using var check = NewContext();
        (await check.InventoryItems.AnyAsync()).Should().BeFalse();
        (await check.ShoppingListItems.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Unpack_DeletedIngredient_StillMovesPurchasedItemToPantry()
    {
        var shoppingItemId = AddShoppingItem(100);
        DeleteFlour();

        await MoveToPantryAsync((shoppingItemId, 100));

        await using var check = NewContext();
        (await check.InventoryItems.SingleAsync()).IngredientId.Should().Be(_flourId);
    }

    [Fact]
    public async Task Unpack_ComputesGramsAndRemovesShoppingItem()
    {
        var shoppingItemId = AddShoppingItem(100);
        await using var db = NewContext();

        var result = await CreateService(db).UnpackShoppingAsync(_groupId,
            new() { Items = [new() { ShoppingListItemId = shoppingItemId, IngredientId = _flourId, UnitId = _pieceId, Quantity = 2 }] });

        result.Successful.Should().BeTrue();
        await using var check = NewContext();
        var item = await check.InventoryItems.SingleAsync();
        item.Quantity.Should().Be(2);
        item.QuantityInGrams.Should().Be(100);
        (await check.ShoppingListItems.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task UpdateStock_StoredZeroQuantity_IsRepairedInsteadOfDividingByZero()
    {
        var stockId = AddStock(0);
        await using var db = NewContext();

        var result = await CreateService(db).UpdateInventoryItemAsync(_groupId, new() { Id = stockId, Quantity = 300 });

        result.Successful.Should().BeTrue();
        await using var check = NewContext();
        var item = await check.InventoryItems.SingleAsync();
        item.Quantity.Should().Be(300);
        item.QuantityInGrams.Should().Be(300);
    }

    [Fact]
    public async Task UpdateStock_UnitRemovedFromIngredient_KeepsStoredRatio()
    {
        var stockId = AddStock(500);
        _db.IngredientUnits.RemoveRange(_db.IngredientUnits);
        await _db.SaveChangesAsync();
        await using var db = NewContext();

        var result = await CreateService(db).UpdateInventoryItemAsync(_groupId, new() { Id = stockId, Quantity = 200 });

        result.Successful.Should().BeTrue();
        await using var check = NewContext();
        (await check.InventoryItems.SingleAsync()).QuantityInGrams.Should().Be(200);
    }

    #endregion

    #region Covering meal shortfalls

    [Theory]
    [InlineData("create")]
    [InlineData("unpack")]
    [InlineData("increase")]
    public async Task AddedStock_CoversMealShortfallAndRemovesItsShoppingItem(string operation)
    {
        var meal = AddMealShortfall(200);
        var manualItemId = operation == "unpack" ? AddShoppingItem(1000) : Guid.Empty;
        var stockId = operation == "increase" ? AddStock(100) : Guid.Empty;
        await using var db = NewContext();
        var service = CreateService(db);

        var result = operation switch
        {
            "create" => await service.CreateInventoryItemAsync(_groupId, new() { IngredientId = _flourId, UnitId = _gramId, Quantity = 1000 }),
            "unpack" => await service.UnpackShoppingAsync(_groupId,
                new() { Items = [new() { ShoppingListItemId = manualItemId, IngredientId = _flourId, UnitId = _gramId, Quantity = 1000 }] }),
            "increase" => await service.UpdateInventoryItemAsync(_groupId, new() { Id = stockId, Quantity = 1000 }),
            _ => throw new ArgumentOutOfRangeException(nameof(operation))
        };

        result.Successful.Should().BeTrue();
        await using var check = NewContext();
        var stock = await check.InventoryItems.Include(i => i.Allocations).SingleAsync();
        stock.QuantityInGrams.Should().Be(1000);
        var allocation = stock.Allocations.Should().ContainSingle().Subject;
        allocation.MealPlanIngredientId.Should().Be(meal.MealPlanIngredientId);
        allocation.AllocatedQuantityInGrams.Should().Be(200);
        (await check.ShoppingListItems.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task IncreasedStock_DoesNotReuseGramsReservedForAnotherMeal()
    {
        var reserved = AddMealShortfall(100);
        await CreateStockAsync(100);
        var waiting = AddMealShortfall(200);
        var stockId = (await _db.InventoryItems.AsNoTracking().SingleAsync()).Id;
        await using var db = NewContext();

        (await CreateService(db).UpdateInventoryItemAsync(_groupId, new() { Id = stockId, Quantity = 150 })).Successful.Should().BeTrue();

        await using var check = NewContext();
        var allocations = await check.InventoryMealPlanAllocations.ToDictionaryAsync(a => a.MealPlanIngredientId, a => a.AllocatedQuantityInGrams);
        allocations.Should().HaveCount(2);
        allocations[reserved.MealPlanIngredientId].Should().Be(100);
        allocations[waiting.MealPlanIngredientId].Should().Be(50);
        (await check.ShoppingListItems.SingleAsync()).QuantityInGrams.Should().Be(150);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UpdateStock_WithoutIncrease_AllocatesNothing(bool decrease)
    {
        AddMealShortfall(200);
        var stockId = AddStock(500);
        await using var db = NewContext();

        var result = await CreateService(db).UpdateInventoryItemAsync(_groupId, new()
        {
            Id = stockId, Quantity = decrease ? 400 : null, ExpirationDate = decrease ? null : Today.AddDays(30)
        });

        result.Successful.Should().BeTrue();
        await using var check = NewContext();
        (await check.InventoryMealPlanAllocations.AnyAsync()).Should().BeFalse();
        (await check.ShoppingListItems.SingleAsync()).QuantityInGrams.Should().Be(200);
    }

    [Fact]
    public async Task PartialCover_ShrinksShoppingItemInItsOwnUnit()
    {
        AddMealShortfall(200, inPieces: true);

        await CreateStockAsync(50);

        await using var check = NewContext();
        (await check.InventoryMealPlanAllocations.SingleAsync()).AllocatedQuantityInGrams.Should().Be(50);
        var item = await check.ShoppingListItems.SingleAsync();
        item.UnitId.Should().Be(_pieceId);
        item.Quantity.Should().Be(3);
        item.QuantityInGrams.Should().Be(150);
    }

    [Fact]
    public async Task ScarceStock_GoesToEarlierMealsFirst()
    {
        var later = AddMealShortfall(200, Today.AddDays(5));
        var dinner = AddMealShortfall(200, Today.AddDays(1), mealType: MealType.Dinner);
        var breakfast = AddMealShortfall(200, Today.AddDays(1), mealType: MealType.Breakfast);

        await CreateStockAsync(300);

        await using var check = NewContext();
        var allocations = await check.InventoryMealPlanAllocations.ToDictionaryAsync(a => a.MealPlanIngredientId, a => a.AllocatedQuantityInGrams);
        allocations.Should().HaveCount(2);
        allocations[breakfast.MealPlanIngredientId].Should().Be(200);
        allocations[dinner.MealPlanIngredientId].Should().Be(100);
        var items = await check.ShoppingListItems.ToDictionaryAsync(i => i.Id, i => i.QuantityInGrams);
        items.Should().HaveCount(2);
        items[dinner.ShoppingItemId].Should().Be(100);
        items[later.ShoppingItemId].Should().Be(200);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task BrandedStock_CoversBaseIngredientButNotTheOtherWayAround(bool brandedStock)
    {
        var brandedId = AddBrandedFlour();
        AddMealShortfall(200, ingredientId: brandedStock ? _flourId : brandedId);

        await CreateStockAsync(1000, brandedStock ? brandedId : _flourId);

        await using var check = NewContext();
        (await check.InventoryMealPlanAllocations.AnyAsync()).Should().Be(brandedStock);
        (await check.ShoppingListItems.AnyAsync()).Should().Be(!brandedStock);
    }

    [Theory]
    [InlineData("purchased")]
    [InlineData("manual")]
    [InlineData("past")]
    [InlineData("cooked")]
    [InlineData("otherGroup")]
    public async Task AddedStock_LeavesUnrelatedShoppingItemUntouched(string kind)
    {
        var otherGroupId = Guid.NewGuid();
        _db.Groups.Add(new Group { Id = otherGroupId, Name = "Other", InviteCode = "DDDD-EEEE-FFFF" });
        await _db.SaveChangesAsync();
        if (kind == "manual") AddShoppingItem(200);
        else
            AddMealShortfall(200, kind == "past" ? Today.AddDays(-1) : null, isPurchased: kind == "purchased",
                isCooked: kind == "cooked", groupId: kind == "otherGroup" ? otherGroupId : null);

        await CreateStockAsync(1000);

        await using var check = NewContext();
        (await check.InventoryMealPlanAllocations.AnyAsync()).Should().BeFalse();
        (await check.ShoppingListItems.SingleAsync()).QuantityInGrams.Should().Be(200);
    }

    [Fact]
    public async Task AddedStock_CoversMealPlannedForToday()
    {
        AddMealShortfall(200, Today);

        await CreateStockAsync(1000);

        await using var check = NewContext();
        (await check.ShoppingListItems.AnyAsync()).Should().BeFalse();
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Unpack_LinkedAndManualItemTogether_AllocatesLinkedItemOnlyOnce(bool isPurchased)
    {
        var moved = AddMealShortfall(200, isPurchased: isPurchased);
        var waiting = AddMealShortfall(300, Today.AddDays(2));
        var manualItemId = AddShoppingItem(1000);
        await using var db = NewContext();

        var result = await CreateService(db).UnpackShoppingAsync(_groupId, new()
        {
            Items =
            [
                new() { ShoppingListItemId = moved.ShoppingItemId, IngredientId = _flourId, UnitId = _gramId, Quantity = 200 },
                new() { ShoppingListItemId = manualItemId, IngredientId = _flourId, UnitId = _gramId, Quantity = 1000 }
            ]
        });

        result.Successful.Should().BeTrue();
        await using var check = NewContext();
        var allocations = await check.InventoryMealPlanAllocations.Include(a => a.InventoryItem).ToDictionaryAsync(a => a.MealPlanIngredientId);
        allocations.Should().HaveCount(2);
        allocations[moved.MealPlanIngredientId].AllocatedQuantityInGrams.Should().Be(200);
        allocations[moved.MealPlanIngredientId].InventoryItem.QuantityInGrams.Should().Be(200);
        allocations[waiting.MealPlanIngredientId].AllocatedQuantityInGrams.Should().Be(300);
        allocations[waiting.MealPlanIngredientId].InventoryItem.QuantityInGrams.Should().Be(1000);
        (await check.ShoppingListItems.AnyAsync()).Should().BeFalse();
    }

    [Fact]
    public async Task Unpack_MoreThanMealNeeds_ReservesOnlyTheNeedAndOffersRestToOtherMeals()
    {
        var moved = AddMealShortfall(200, isPurchased: true);
        var waiting = AddMealShortfall(300, Today.AddDays(2));

        await MoveToPantryAsync((moved.ShoppingItemId, 1000));

        (await AllocatedGramsByMealAsync()).Should().BeEquivalentTo(
            new Dictionary<Guid, decimal> { [moved.MealPlanIngredientId] = 200, [waiting.MealPlanIngredientId] = 300 });
        await using var check = NewContext();
        (await check.ShoppingListItems.AnyAsync()).Should().BeFalse();
    }

    [Theory]
    [InlineData(50, 150)]
    [InlineData(200, 0)]
    public async Task Unpack_MealPartlyCoveredSincePurchase_ReservesOnlyWhatIsStillNeeded(int alreadyAllocated, int expected)
    {
        var moved = AddMealShortfall(200, isPurchased: true);
        var stockId = AddStock(500);
        _db.InventoryMealPlanAllocations.Add(new InventoryMealPlanAllocation
        {
            Id = Guid.NewGuid(), InventoryItemId = stockId, MealPlanIngredientId = moved.MealPlanIngredientId,
            AllocatedQuantityInGrams = alreadyAllocated
        });
        await _db.SaveChangesAsync();

        await MoveToPantryAsync((moved.ShoppingItemId, 200));

        await using var check = NewContext();
        var newAllocations = await check.InventoryMealPlanAllocations.Where(a => a.InventoryItemId != stockId).ToListAsync();
        newAllocations.Sum(a => a.AllocatedQuantityInGrams).Should().Be(expected);
        newAllocations.Should().HaveCount(expected > 0 ? 1 : 0);
    }

    [Fact]
    public async Task Unpack_MealReducedSincePurchase_ReservesOnlyTheNewNeed()
    {
        var moved = AddMealShortfall(200, isPurchased: true);
        (await _db.MealPlanIngredients.SingleAsync()).Quantity = 80;
        await _db.SaveChangesAsync();

        await MoveToPantryAsync((moved.ShoppingItemId, 200));

        (await AllocatedGramsByMealAsync()).Should().Equal(new Dictionary<Guid, decimal> { [moved.MealPlanIngredientId] = 80 });
    }

    [Fact]
    public async Task Unpack_ShoppingItemSplitIntoMoreStockItems_DoesNotExceedTheNeed()
    {
        var moved = AddMealShortfall(200, isPurchased: true);

        await MoveToPantryAsync((moved.ShoppingItemId, 150), (moved.ShoppingItemId, 150));

        (await AllocatedGramsByMealAsync()).Should().Equal(new Dictionary<Guid, decimal> { [moved.MealPlanIngredientId] = 200 });
    }

    [Theory]
    [InlineData(300, 300, 0, 500)]
    [InlineData(600, 300, 300, 500)]
    [InlineData(1200, 300, 500, 100)]
    public async Task Unpack_ScannedProduct_CoversMealsByDateThenManualItems(int bought, int first, int second, int manualLeft)
    {
        var brandId = AddBrandedFlour();
        var manualItemId = AddShoppingItem(500);
        var later = AddMealShortfall(500, Today.AddDays(2), isPurchased: true);
        var sooner = AddMealShortfall(300);
        await using var db = NewContext();

        await CreateService(db).UnpackShoppingAsync(_groupId, new() { Items = [new() { IngredientId = brandId, UnitId = _gramId, Quantity = bought }] });

        var allocated = await AllocatedGramsByMealAsync();
        allocated.GetValueOrDefault(sooner.MealPlanIngredientId).Should().Be(first);
        allocated.GetValueOrDefault(later.MealPlanIngredientId).Should().Be(second);
        await using var check = NewContext();
        var list = await check.ShoppingListItems.ToDictionaryAsync(i => i.Id, i => i.QuantityInGrams);
        list.GetValueOrDefault(later.ShoppingItemId).Should().Be(500 - second);
        list.GetValueOrDefault(manualItemId).Should().Be(manualLeft);
        list.Should().NotContainKey(sooner.ShoppingItemId);
    }

    [Fact]
    public async Task Unpack_OtherBrand_LeavesExactProductOnListAndReturnsUnscannedItem()
    {
        var exact = AddMealShortfall(200, ingredientId: AddBrandedFlour(), isPurchased: true);
        await using var db = NewContext();

        await CreateService(db).UnpackShoppingAsync(_groupId, new()
        {
            Items = [new() { IngredientId = AddBrandedFlour(), UnitId = _gramId, Quantity = 200 }],
            ReturnedIds = [exact.ShoppingItemId]
        });

        await using var check = NewContext();
        (await check.InventoryItems.CountAsync()).Should().Be(1);
        (await check.InventoryMealPlanAllocations.AnyAsync()).Should().BeFalse();
        var left = await check.ShoppingListItems.SingleAsync();
        left.QuantityInGrams.Should().Be(200);
        left.IsPurchased.Should().BeFalse();
    }

    [Fact]
    public async Task Unpack_ItemOfCookedMeal_IsRemovedWithoutReservation()
    {
        var cooked = AddMealShortfall(200, isPurchased: true, isCooked: true);

        await MoveToPantryAsync((cooked.ShoppingItemId, 200));

        (await AllocatedGramsByMealAsync()).Should().BeEmpty();
        await using var check = NewContext();
        (await check.ShoppingListItems.AnyAsync()).Should().BeFalse();
    }

    private async Task MoveToPantryAsync(params (Guid ShoppingItemId, decimal Grams)[] items)
    {
        await using var db = NewContext();
        var result = await CreateService(db).UnpackShoppingAsync(_groupId, new()
        {
            Items = items.Select(i => new InventoryItemCreateDto
            {
                ShoppingListItemId = i.ShoppingItemId, IngredientId = _flourId, UnitId = _gramId, Quantity = i.Grams
            }).ToList()
        });
        result.Successful.Should().BeTrue();
    }

    private async Task<Dictionary<Guid, decimal>> AllocatedGramsByMealAsync()
    {
        await using var db = NewContext();
        return (await db.InventoryMealPlanAllocations.AsNoTracking().ToListAsync())
            .GroupBy(a => a.MealPlanIngredientId)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.AllocatedQuantityInGrams));
    }

    [Fact]
    public async Task RemainderThatRoundsToZero_RemovesShoppingItem()
    {
        AddMealShortfall(200.0004m);

        await CreateStockAsync(200);

        await using var check = NewContext();
        (await check.ShoppingListItems.AnyAsync()).Should().BeFalse();
    }

    #endregion

    #region Releasing reservations

    private Guid AddReservedMeal(Guid stockId, decimal reserved, decimal onList = 0, DateTime? date = null,
        bool inPieces = false, bool isPurchased = false)
    {
        var meal = AddMealShortfall(reserved + onList, date, inPieces: inPieces, isPurchased: isPurchased);
        var shoppingItem = _db.ShoppingListItems.Single(i => i.Id == meal.ShoppingItemId);
        if (onList == 0) _db.ShoppingListItems.Remove(shoppingItem);
        else
        {
            shoppingItem.Quantity = onList / (inPieces ? 50 : 1);
            shoppingItem.QuantityInGrams = onList;
        }
        _db.InventoryMealPlanAllocations.Add(new InventoryMealPlanAllocation
        {
            Id = Guid.NewGuid(), InventoryItemId = stockId, MealPlanIngredientId = meal.MealPlanIngredientId,
            AllocatedQuantityInGrams = reserved
        });
        _db.SaveChanges();
        return meal.MealPlanIngredientId;
    }

    private async Task SetStockAsync(Guid stockId, decimal grams)
    {
        await using var db = NewContext();
        var service = CreateService(db);
        var result = grams == 0
            ? await service.DeleteInventoryItemAsync(_groupId, stockId)
            : await service.UpdateInventoryItemAsync(_groupId, new() { Id = stockId, Quantity = grams });
        result.Successful.Should().BeTrue();
    }

    private async Task<Dictionary<Guid, decimal>> AllocatedGramsByStockAsync()
    {
        await using var db = NewContext();
        return (await db.InventoryMealPlanAllocations.AsNoTracking().ToListAsync())
            .GroupBy(a => a.InventoryItemId)
            .ToDictionary(g => g.Key, g => g.Sum(a => a.AllocatedQuantityInGrams));
    }

    private async Task<List<ShoppingListItem>> ShoppingListAsync()
    {
        await using var db = NewContext();
        return await db.ShoppingListItems.AsNoTracking().ToListAsync();
    }

    [Theory]
    [InlineData(100, 300)]
    [InlineData(0, 400)]
    public async Task ReducedOrDeletedStock_PutsMissingAmountOnShoppingList(int newGrams, int missing)
    {
        var stockId = AddStock(500);
        var mealId = AddReservedMeal(stockId, 400, inPieces: true);

        await SetStockAsync(stockId, newGrams);

        (await AllocatedGramsByStockAsync()).GetValueOrDefault(stockId).Should().Be(newGrams);
        var item = (await ShoppingListAsync()).Should().ContainSingle().Subject;
        item.MealPlanIngredientId.Should().Be(mealId);
        item.GroupId.Should().Be(_groupId);
        item.IngredientId.Should().Be(_flourId);
        item.ShoppingCategoryId.Should().Be(_categoryId);
        item.UnitId.Should().Be(_pieceId);
        item.Quantity.Should().Be(missing / 50m);
        item.QuantityInGrams.Should().Be(missing);
        item.IsPurchased.Should().BeFalse();
    }

    [Fact]
    public async Task ReducedStock_StillCoveringReservations_ChangesNothing()
    {
        var stockId = AddStock(500);
        AddReservedMeal(stockId, 300);

        await SetStockAsync(stockId, 300);

        (await AllocatedGramsByStockAsync())[stockId].Should().Be(300);
        (await ShoppingListAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(100, 500, false)]
    [InlineData(100, 120, false)]
    [InlineData(0, 500, false)]
    [InlineData(0, 120, true)]
    public async Task ReleasedMeal_IsCoveredFromOtherStockFirst(int newGrams, int otherGrams, bool brandedStock)
    {
        var stockId = AddStock(400);
        AddReservedMeal(stockId, 400);
        var otherId = AddStock(otherGrams, brandedStock ? AddBrandedFlour() : null);
        var fromOther = Math.Min(400 - newGrams, otherGrams);

        await SetStockAsync(stockId, newGrams);

        var allocated = await AllocatedGramsByStockAsync();
        allocated.GetValueOrDefault(stockId).Should().Be(newGrams);
        allocated[otherId].Should().Be(fromOther);
        (await ShoppingListAsync()).Sum(i => i.QuantityInGrams).Should().Be(400 - newGrams - fromOther);
    }

    [Fact]
    public async Task ReleasedMeal_DoesNotUseStockOfAnotherGroup()
    {
        var otherGroupId = Guid.NewGuid();
        _db.Groups.Add(new Group { Id = otherGroupId, Name = "Other", InviteCode = "DDDD-EEEE-FFFF" });
        await _db.SaveChangesAsync();
        AddStock(500, groupId: otherGroupId);
        var stockId = AddStock(400);
        AddReservedMeal(stockId, 400);

        await SetStockAsync(stockId, 0);

        (await AllocatedGramsByStockAsync()).Should().BeEmpty();
        (await ShoppingListAsync()).Single().QuantityInGrams.Should().Be(400);
    }

    [Theory]
    [InlineData(450, 50, 200, 200, 0)]
    [InlineData(350, 0, 200, 150, 50)]
    [InlineData(150, 0, 150, 0, 250)]
    public async Task ReducedStock_ReleasesPastMealsThenTheFarthest(int newGrams, int past, int near, int far, int onList)
    {
        var stockId = AddStock(600);
        var nearId = AddReservedMeal(stockId, 200, date: Today);
        var pastId = AddReservedMeal(stockId, 200, date: Today.AddDays(-3));
        var farId = AddReservedMeal(stockId, 200, date: Today.AddDays(5));

        await SetStockAsync(stockId, newGrams);

        var allocated = await AllocatedGramsByMealAsync();
        allocated.GetValueOrDefault(pastId).Should().Be(past);
        allocated.GetValueOrDefault(nearId).Should().Be(near);
        allocated.GetValueOrDefault(farId).Should().Be(far);
        var items = await ShoppingListAsync();
        items.Should().NotContain(i => i.MealPlanIngredientId == pastId);
        items.Sum(i => i.QuantityInGrams).Should().Be(onList);
    }

    [Fact]
    public async Task ReleasedPastMeal_GetsNeitherOtherStockNorShoppingItem()
    {
        var stockId = AddStock(200);
        AddReservedMeal(stockId, 200, date: Today.AddDays(-1));
        AddStock(500);

        await SetStockAsync(stockId, 0);

        (await AllocatedGramsByStockAsync()).Should().BeEmpty();
        (await ShoppingListAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ReleasedMeal_KeepsSingleShoppingItemWithWholeShortfall(bool isPurchased)
    {
        var stockId = AddStock(200);
        AddReservedMeal(stockId, 200, 100, isPurchased: isPurchased);
        var itemId = (await ShoppingListAsync()).Single().Id;

        await SetStockAsync(stockId, 150);

        var item = (await ShoppingListAsync()).Should().ContainSingle().Subject;
        item.Id.Should().Be(itemId);
        item.Quantity.Should().Be(150);
        item.QuantityInGrams.Should().Be(150);
        item.IsPurchased.Should().BeFalse();
    }

    [Fact]
    public async Task ReleasedMeal_CoveredFromOtherStock_KeepsPurchasedItem()
    {
        var stockId = AddStock(200);
        AddReservedMeal(stockId, 200, 100, isPurchased: true);
        var otherId = AddStock(220);

        await SetStockAsync(stockId, 0);

        (await AllocatedGramsByStockAsync()).Should().Equal(new Dictionary<Guid, decimal> { [otherId] = 220 });
        var item = (await ShoppingListAsync()).Should().ContainSingle().Subject;
        item.QuantityInGrams.Should().Be(100);
        item.IsPurchased.Should().BeTrue();
    }

    [Fact]
    public async Task IncreasedStock_ThatWasOverbooked_IsCutToItsNewSize()
    {
        var stockId = AddStock(100);
        AddReservedMeal(stockId, 300);

        await SetStockAsync(stockId, 250);

        (await AllocatedGramsByStockAsync())[stockId].Should().Be(250);
        (await ShoppingListAsync()).Single().QuantityInGrams.Should().Be(50);
    }

    #endregion

    #region Error codes

    [Theory]
    [InlineData("ingredient", 404, ApiErrors.Inventory.IngredientNotFound)]
    [InlineData("unit", 404, ApiErrors.Inventory.UnitNotFound)]
    [InlineData("quantity", 400, ApiErrors.Inventory.InvalidQuantity)]
    [InlineData("negative", 400, ApiErrors.Inventory.InvalidQuantity)]
    [InlineData("roundsToZero", 400, ApiErrors.Inventory.InvalidQuantity)]
    [InlineData("unitOfOtherIngredient", 404, ApiErrors.Inventory.UnitNotFound)]
    public async Task CreateStock_InvalidInput_ReturnsErrorCodeAndSavesNothing(string invalid, int statusCode, string errorCode)
    {
        var dto = new InventoryItemCreateDto { IngredientId = _flourId, UnitId = _gramId, Quantity = 100 };
        if (invalid == "ingredient") dto.IngredientId = Guid.NewGuid();
        if (invalid == "unit") dto.UnitId = Guid.NewGuid();
        if (invalid == "quantity") dto.Quantity = 0;
        if (invalid == "negative") dto.Quantity = -1;
        if (invalid == "roundsToZero") dto.Quantity = 0.0001m;
        if (invalid == "unitOfOtherIngredient") dto.UnitId = _literId;
        await using var db = NewContext();

        var result = await CreateService(db).CreateInventoryItemAsync(_groupId, dto);

        ShouldFail(result, statusCode, errorCode);
        await using var check = NewContext();
        (await check.InventoryItems.AnyAsync()).Should().BeFalse();
    }

    [Theory]
    [InlineData("ingredient", 404, ApiErrors.ShoppingList.IngredientNotFound)]
    [InlineData("unit", 404, ApiErrors.ShoppingList.UnitNotFound)]
    [InlineData("quantity", 400, ApiErrors.ShoppingList.InvalidQuantity)]
    [InlineData("negative", 400, ApiErrors.ShoppingList.InvalidQuantity)]
    [InlineData("roundsToZero", 400, ApiErrors.ShoppingList.InvalidQuantity)]
    [InlineData("unitOfOtherIngredient", 404, ApiErrors.ShoppingList.UnitNotFound)]
    public async Task CreateShoppingItem_InvalidInput_ReturnsErrorCodeAndSavesNothing(string invalid, int statusCode, string errorCode)
    {
        var dto = new ShoppingItemCreateDto { IngredientId = _flourId, UnitId = _gramId, Quantity = 100 };
        if (invalid == "ingredient") dto.IngredientId = Guid.NewGuid();
        if (invalid == "unit") dto.UnitId = Guid.NewGuid();
        if (invalid == "quantity") dto.Quantity = 0;
        if (invalid == "negative") dto.Quantity = -1;
        if (invalid == "roundsToZero") dto.Quantity = 0.0001m;
        if (invalid == "unitOfOtherIngredient") dto.UnitId = _literId;
        await using var db = NewContext();

        var result = await CreateService(db).CreateShoppingListItemAsync(_groupId, dto);

        ShouldFail(result, statusCode, errorCode);
        await using var check = NewContext();
        (await check.ShoppingListItems.AnyAsync()).Should().BeFalse();
    }

    [Theory]
    [InlineData(10, 500, 0)]
    [InlineData(6, 300, 100)]
    public async Task UpdateStock_ChangedUnit_ConvertsQuantityAndKeepsReservationsThatFit(int pieces, int grams, int onList)
    {
        var stockId = AddStock(500);
        var mealId = AddReservedMeal(stockId, 400);
        await using var db = NewContext();

        var result = await CreateService(db).UpdateInventoryItemAsync(_groupId, new() { Id = stockId, Quantity = pieces, UnitId = _pieceId });

        result.Successful.Should().BeTrue();
        await using var check = NewContext();
        var item = await check.InventoryItems.SingleAsync();
        (item.UnitId, item.Quantity, item.QuantityInGrams).Should().Be((_pieceId, pieces, grams));
        (await AllocatedGramsByMealAsync())[mealId].Should().Be(400 - onList);
        (await ShoppingListAsync()).Sum(i => i.QuantityInGrams).Should().Be(onList);
    }

    [Fact]
    public async Task UpdateStock_ZeroQuantity_ReturnsErrorCodeAndKeepsStock()
    {
        var stockId = AddStock(500);
        await using var db = NewContext();

        var result = await CreateService(db).UpdateInventoryItemAsync(_groupId, new() { Id = stockId, Quantity = 0 });

        ShouldFail(result, 400, ApiErrors.Inventory.InvalidQuantity);
        await using var check = NewContext();
        (await check.InventoryItems.SingleAsync()).Quantity.Should().Be(500);
    }

    [Theory]
    [InlineData("ingredient", 404, ApiErrors.Inventory.IngredientNotFound)]
    [InlineData("unit", 404, ApiErrors.Inventory.UnitNotFound)]
    [InlineData("unitOfOtherIngredient", 404, ApiErrors.Inventory.UnitNotFound)]
    [InlineData("quantity", 400, ApiErrors.Inventory.InvalidQuantity)]
    [InlineData("negative", 400, ApiErrors.Inventory.InvalidQuantity)]
    [InlineData("roundsToZero", 400, ApiErrors.Inventory.InvalidQuantity)]
    public async Task Unpack_OneInvalidItem_ReturnsErrorCodeAndMovesNothing(string invalid, int statusCode, string errorCode)
    {
        var valid = new InventoryItemCreateDto { ShoppingListItemId = AddShoppingItem(200), IngredientId = _flourId, UnitId = _gramId, Quantity = 200 };
        var dto = new InventoryItemCreateDto { ShoppingListItemId = AddShoppingItem(100), IngredientId = _flourId, UnitId = _gramId, Quantity = 100 };
        if (invalid == "ingredient") dto.IngredientId = Guid.NewGuid();
        if (invalid == "unit") dto.UnitId = Guid.NewGuid();
        if (invalid == "unitOfOtherIngredient") dto.UnitId = _literId;
        if (invalid == "quantity") dto.Quantity = 0;
        if (invalid == "negative") dto.Quantity = -1;
        if (invalid == "roundsToZero") dto.Quantity = 0.0001m;
        await using var db = NewContext();

        var result = await CreateService(db).UnpackShoppingAsync(_groupId, new() { Items = [valid, dto] });

        ShouldFail(result, statusCode, errorCode);
        await using var check = NewContext();
        (await check.InventoryItems.AnyAsync()).Should().BeFalse();
        (await check.ShoppingListItems.CountAsync()).Should().Be(2);
    }

    private static void ShouldFail(GeneralResponse result, int statusCode, string errorCode)
    {
        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(statusCode);
        result.ErrorCode.Should().Be(errorCode);
    }

    #endregion

    #region Display

    [Fact]
    public async Task GetAll_BrandedStock_ReturnsCategoryAndDefaultUnitOfItsBase()
    {
        var bakingId = Guid.NewGuid();
        _db.ShoppingCategories.Add(new ShoppingCategory { Id = bakingId, Code = "baking" });
        var brandedId = AddBrandedFlour();
        var flour = await _db.Ingredients.SingleAsync(i => i.Id == _flourId);
        flour.ShoppingCategoryId = bakingId;
        flour.DefaultUnitId = _pieceId;
        await _db.SaveChangesAsync();
        AddStock(200, brandedId);
        AddStock(100);
        await using var db = NewContext();

        var items = await CreateService(db).GetAllInventoryItemsAsync(_groupId, "http://localhost", "cs");

        items.Should().OnlyContain(i => i.ShoppingCategory.Id == bakingId);
        var branded = items.Single(i => i.Ingredient.Id == brandedId);
        branded.BaseIngredient!.DefaultUnit.Id.Should().Be(_pieceId);
        branded.BaseIngredient.DefaultUnit.ConversionFactor.Should().Be(50);
        items.Single(i => i.Ingredient.Id == _flourId).Ingredient.DefaultUnit.ConversionFactor.Should().Be(50);
    }

    [Fact]
    public async Task GetAll_BaseWithoutDefaultUnitConversion_ReturnsZeroConversion()
    {
        var brandedId = AddBrandedFlour();
        (await _db.Ingredients.SingleAsync(i => i.Id == _flourId)).DefaultUnitId = _literId;
        await _db.SaveChangesAsync();
        AddStock(200, brandedId);
        await using var db = NewContext();

        var items = await CreateService(db).GetAllInventoryItemsAsync(_groupId, "http://localhost", "cs");

        items.Single().BaseIngredient!.DefaultUnit.ConversionFactor.Should().Be(0);
    }

    [Fact]
    public async Task GetAllShoppingItems_BrandedProduct_ReturnsCategoryAndDefaultUnitOfItsBase()
    {
        var bakingId = Guid.NewGuid();
        _db.ShoppingCategories.Add(new ShoppingCategory { Id = bakingId, Code = "baking" });
        var brandedId = AddBrandedFlour();
        var flour = await _db.Ingredients.SingleAsync(i => i.Id == _flourId);
        flour.ShoppingCategoryId = bakingId;
        flour.DefaultUnitId = _pieceId;
        _db.ShoppingListItems.Add(new ShoppingListItem
        {
            Id = Guid.NewGuid(), GroupId = _groupId, IngredientId = brandedId, UnitId = _gramId, ShoppingCategoryId = _categoryId,
            Quantity = 200, QuantityInGrams = 200
        });
        await _db.SaveChangesAsync();
        await using var db = NewContext();

        var item = (await CreateService(db).GetAllShoppingListItemsAsync(_groupId, "http://localhost", "cs")).Single();

        item.ShoppingCategory.Id.Should().Be(bakingId);
        item.BaseIngredient!.DefaultUnit.Id.Should().Be(_pieceId);
        item.BaseIngredient.DefaultUnit.ConversionFactor.Should().Be(50);
    }

    [Fact]
    public async Task SetPurchased_ChangesOnlyRequestedItemsAndSkipsDeletedOnes()
    {
        var first = AddShoppingItem(100);
        var second = AddShoppingItem(200);
        var other = AddShoppingItem(300);
        await using var db = NewContext();

        var result = await CreateService(db).SetShoppingListItemsPurchasedAsync(_groupId, new() { Ids = [first, second, Guid.NewGuid()], IsPurchased = true });

        result.Successful.Should().BeTrue();
        await using var check = NewContext();
        (await check.ShoppingListItems.Where(i => i.IsPurchased).Select(i => i.Id).ToListAsync()).Should().BeEquivalentTo([first, second]);
        (await check.ShoppingListItems.SingleAsync(i => i.Id == other)).IsPurchased.Should().BeFalse();
    }

    #endregion
}
