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
}
