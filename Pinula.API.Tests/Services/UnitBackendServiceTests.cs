using FluentAssertions;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging.Abstractions;
using Pinula.API.Context;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.API.Tests.TestHelpers;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;

namespace Pinula.API.Tests.Services;

public class UnitBackendServiceTests : IDisposable
{
    private readonly PinulaDbContext _db;
    private readonly SqliteConnection _connection;
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _groupId = Guid.NewGuid();
    private readonly Guid _categoryId = Guid.NewGuid();
    private readonly Guid _gramId = Guid.NewGuid();

    public UnitBackendServiceTests()
    {
        (_db, _connection) = TestDbContextFactory.CreateInMemoryDbContext();
        _db.Groups.Add(new Group { Id = _groupId, Name = "Home", InviteCode = "AAAA-BBBB-CCCC" });
        _db.Users.Add(new User { Id = _userId, Email = "cook@example.com", Name = "Test", Surname = "Cook", Role = "user", PasswordHash = "hash" });
        _db.ShoppingCategories.Add(new ShoppingCategory { Id = _categoryId, Code = "other" });
        _db.Units.Add(new Unit { Id = _gramId, Code = "g", Names = new() { ["en"] = "gram", ["cs"] = "gram" } });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private UnitBackendService CreateService() => new(_db, NullLogger<UnitBackendService>.Instance);

    private Guid AddUnit(string code)
    {
        var id = Guid.NewGuid();
        _db.Units.Add(new Unit { Id = id, Code = code, Names = new() { ["en"] = code, ["cs"] = code } });
        _db.SaveChanges();
        return id;
    }

    private Guid AddIngredient(Guid defaultUnitId, Guid? additionalUnitId = null)
    {
        var id = Guid.NewGuid();
        var units = new List<IngredientUnit> { new() { UnitId = defaultUnitId, AmountInGrams = 1 } };
        if (additionalUnitId.HasValue) units.Add(new IngredientUnit { UnitId = additionalUnitId.Value, AmountInGrams = 100 });

        _db.Ingredients.Add(new Ingredient { Id = id, UserId = _userId, DefaultUnitId = defaultUnitId, ShoppingCategoryId = _categoryId, IngredientUnits = units });
        _db.SaveChanges();
        return id;
    }

    private static void ShouldFail(GeneralResponse result, int statusCode, string errorCode)
    {
        result.Successful.Should().BeFalse();
        result.StatusCode.Should().Be(statusCode);
        result.ErrorCode.Should().Be(errorCode);
    }

    private static UnitDto ValidDto(string code = "kg") =>
        new() { Code = code, Names = new() { ["en"] = "kilogram", ["cs"] = "kilogram" } };

    [Fact]
    public async Task Create_ValidUnit_IsSavedTrimmed()
    {
        var dto = new UnitDto { Code = " kg ", Names = new() { ["en"] = " kilogram ", ["cs"] = " kilogram " }, IsServingUnit = true };

        var result = await CreateService().CreateUnitAsync(dto);

        result.Successful.Should().BeTrue();
        result.StatusCode.Should().Be(201);
        var saved = _db.Units.Single(u => u.Id == result.Id);
        saved.Code.Should().Be("kg");
        saved.Names.Should().BeEquivalentTo(new Dictionary<string, string> { ["en"] = "kilogram", ["cs"] = "kilogram" });
        saved.IsServingUnit.Should().BeTrue();
    }

    [Theory]
    [InlineData("", "kilogram", "kilogram")]
    [InlineData("kg", " ", "kilogram")]
    [InlineData("kg", "kilogram", null)]
    public async Task Create_MissingCodeOrName_ReturnsInvalidData(string code, string? nameEn, string? nameCs)
    {
        var names = new Dictionary<string, string>();
        if (nameEn != null) names["en"] = nameEn;
        if (nameCs != null) names["cs"] = nameCs;

        var result = await CreateService().CreateUnitAsync(new UnitDto { Code = code, Names = names });

        ShouldFail(result, 400, ApiErrors.Unit.InvalidData);
        _db.Units.Should().HaveCount(1);
    }

    [Theory]
    [InlineData("g")]
    [InlineData(" G ")]
    public async Task Create_DuplicateCode_ReturnsCodeAlreadyExists(string code)
    {
        var result = await CreateService().CreateUnitAsync(ValidDto(code));

        ShouldFail(result, 409, ApiErrors.Unit.CodeAlreadyExists);
        _db.Units.Should().HaveCount(1);
    }

    [Fact]
    public async Task Delete_MissingUnit_ReturnsNotFound()
    {
        ShouldFail(await CreateService().DeleteUnitAsync(Guid.NewGuid()), 404, ApiErrors.Unit.NotFound);
    }

    [Fact]
    public async Task Delete_UnusedUnit_IsRemoved()
    {
        var id = AddUnit("cup");

        var result = await CreateService().DeleteUnitAsync(id);

        result.Successful.Should().BeTrue();
        _db.Units.Any(u => u.Id == id).Should().BeFalse();
    }

    [Fact]
    public async Task Delete_UnitUsedAsIngredientConversion_ReturnsInUse()
    {
        var id = AddUnit("cup");
        AddIngredient(_gramId, id);

        ShouldFail(await CreateService().DeleteUnitAsync(id), 409, ApiErrors.Unit.InUse);
        _db.Units.Any(u => u.Id == id).Should().BeTrue();
    }

    [Fact]
    public async Task Delete_UnitUsedAsServingUnit_ReturnsInUse()
    {
        var id = AddUnit("pcs");
        _db.Recipes.Add(new Recipe { Id = Guid.NewGuid(), UserId = _userId, PhotoUrl = "r.png", ServingUnitId = id });
        _db.SaveChanges();

        ShouldFail(await CreateService().DeleteUnitAsync(id), 409, ApiErrors.Unit.InUse);
    }

    [Fact]
    public async Task Delete_UnitUsedInInventory_ReturnsInUse()
    {
        var id = AddUnit("cup");
        var ingredientId = AddIngredient(_gramId);
        _db.InventoryItems.Add(new InventoryItem { Id = Guid.NewGuid(), GroupId = _groupId, IngredientId = ingredientId, UnitId = id, Quantity = 1, QuantityInGrams = 100 });
        _db.SaveChanges();

        ShouldFail(await CreateService().DeleteUnitAsync(id), 409, ApiErrors.Unit.InUse);
    }
}
