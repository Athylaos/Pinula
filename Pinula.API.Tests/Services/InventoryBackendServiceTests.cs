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

namespace Pinula.API.Tests.Services;

public class InventoryBackendServiceTests : IDisposable
{
    private readonly PinulaDbContext _db;
    private readonly SqliteConnection _connection;
    private readonly Guid _groupId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _gramId = Guid.NewGuid();
    private readonly Guid _pieceId = Guid.NewGuid();
    private readonly Guid _literId = Guid.NewGuid();
    private readonly Guid _categoryId = Guid.NewGuid();
    private readonly Guid _flourId = Guid.NewGuid();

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
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    #region Helpers

    private Guid AddStock(decimal grams)
    {
        var id = Guid.NewGuid();
        _db.InventoryItems.Add(new InventoryItem
        {
            Id = id, GroupId = _groupId, IngredientId = _flourId, UnitId = _gramId,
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

    // Every operation gets its own context, like a request does in production.
    private PinulaDbContext NewContext() =>
        new(new DbContextOptionsBuilder<PinulaDbContext>().UseSqlite(_connection).Options);

    private static InventoryBackendService CreateService(PinulaDbContext db, IGroupLock? groupLock = null) =>
        new(db, NullLogger<InventoryBackendService>.Instance, groupLock ?? Mock.Of<IGroupLock>());

    #endregion

    #region Group access

    [Theory]
    [InlineData("deleteStock", ApiErrors.Inventory.NotFound)]
    [InlineData("updateStock", ApiErrors.Inventory.NotFound)]
    [InlineData("deleteShopping", ApiErrors.ShoppingList.NotFound)]
    [InlineData("toggleShopping", ApiErrors.ShoppingList.NotFound)]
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
            "toggleShopping" => await service.ToggleShoppingListItemPurchasedAsync(otherGroupId, shoppingItemId),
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
    [InlineData("updateStock")]
    [InlineData("deleteStock")]
    [InlineData("deleteShopping")]
    [InlineData("toggleShopping")]
    [InlineData("convert")]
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
            "updateStock" => await service.UpdateInventoryItemAsync(_groupId, new() { Id = stockId, Quantity = 100 }),
            "deleteStock" => await service.DeleteInventoryItemAsync(_groupId, stockId),
            "deleteShopping" => await service.DeleteShoppingListItemAsync(_groupId, shoppingItemId),
            "toggleShopping" => await service.ToggleShoppingListItemPurchasedAsync(_groupId, shoppingItemId),
            "convert" => await service.ConvertShoppingItemsToPantryAsync(_groupId,
            [
                new()
                {
                    ShoppingListItemId = shoppingItemId, IngredientId = _flourId, UnitId = _gramId,
                    Quantity = 200
                }
            ]),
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

    [Fact]
    public async Task Convert_ComputesGramsAndRemovesShoppingItem()
    {
        var shoppingItemId = AddShoppingItem(100);
        await using var db = NewContext();

        var result = await CreateService(db).ConvertShoppingItemsToPantryAsync(_groupId,
            [new() { ShoppingListItemId = shoppingItemId, IngredientId = _flourId, UnitId = _pieceId, Quantity = 2 }]);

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
    public async Task Convert_OneInvalidItem_ReturnsErrorCodeAndMovesNothing(string invalid, int statusCode, string errorCode)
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

        var result = await CreateService(db).ConvertShoppingItemsToPantryAsync(_groupId, [valid, dto]);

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
}
