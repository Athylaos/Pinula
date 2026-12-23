using System.Net;
using System.Text;

using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;

using Pinula.API.Context;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.API.Tests.TestHelpers;
using Pinula.Shared.Constants;
using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;

namespace Pinula.API.Tests.Integration;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public class BarcodeLookupPostgresTests(PostgresFixture postgres)
{
    private const string Barcode = "8590000000001";
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _baseId = Guid.NewGuid();
    private readonly Dictionary<string, Guid> _units = new[] { "g", "ml", "package", "piece" }.ToDictionary(c => c, _ => Guid.NewGuid());

    private async Task<BarcodeLookupResponse> LookupAsync(HttpStatusCode status, string body, bool withMapping = false)
    {
        Skip.IfNot(postgres.IsAvailable, "Docker is not available.");

        await using var db = postgres.NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await SeedAsync(db, withMapping);

        var httpClient = new HttpClient(new StubHandler(status, body)) { BaseAddress = new Uri("https://off.test/") };
        var service = new BarcodeLookupService(db, new OpenFoodFactsClient(httpClient), NullLogger<BarcodeLookupService>.Instance);
        return await service.LookupAsync(Barcode, _userId, "", "cs");
    }

    private async Task SeedAsync(PinulaDbContext db, bool withMapping)
    {
        var categoryId = Guid.NewGuid();
        Ingredient NewIngredient(Guid id, string name, IngredientType type, Guid? baseId = null) => new()
        {
            Id = id, UserId = _userId, DefaultUnitId = _units["ml"], ShoppingCategoryId = categoryId, IngredientCreated = DateTime.UtcNow,
            IsApproved = true, Names = new() { ["cs"] = name, ["en"] = name }, Type = type, BaseIngredientId = baseId
        };

        db.Users.Add(new User { Id = _userId, Email = $"{_userId}@example.com", Name = "Test", Surname = "Cook", Role = "user", PasswordHash = "hash", UserCreated = DateTime.UtcNow });
        db.Units.AddRange(_units.Select(u => new Unit { Id = u.Value, Code = u.Key }));
        db.ShoppingCategories.Add(new ShoppingCategory { Id = categoryId, Code = $"other-{categoryId}" });
        var oatDrink = NewIngredient(_baseId, "Ovesný nápoj", IngredientType.Base);
        oatDrink.IngredientUnits = [new IngredientUnit { UnitId = _units["ml"], AmountInGrams = 1.03m }];
        db.Ingredients.AddRange(oatDrink, NewIngredient(Guid.NewGuid(), "Ovesný nápoj barista", IngredientType.Product, _baseId));
        if (withMapping) db.OffCategoryMappings.Add(new OffCategoryMapping { OffCategoryTag = "en:test-oat-drinks", BaseIngredientId = _baseId });
        await db.SaveChangesAsync();
    }

    [SkippableTheory]
    [InlineData(true, "Neznámý název")]
    [InlineData(false, "Ovesný nápoj barista bio")]
    public async Task UnknownProduct_ReturnsDraftWithSuggestedBaseAndUnits(bool withMapping, string name)
    {
        var result = await LookupAsync(HttpStatusCode.OK, $$"""
            {"status":1,"product":{"lang":"cs","product_name":"{{name}}","brands":"Alpro, Danone","categories_tags":["en:beverages","en:test-oat-drinks"],
            "allergens_tags":["en:gluten","en:made-up"],"nutriments":{"energy-kcal_100g":"46","sugars_100g":3.4,"fat_100g":"","salt_100g":900},
            "product_quantity":"1000","product_quantity_unit":"ml","nova_group":4} }
            """, withMapping);

        var draft = result.Draft!;
        draft.Names["cs"].Should().Be(name);
        draft.Brand.Should().Be("Alpro");
        draft.Type.Should().Be(IngredientType.Product);
        draft.Calories.Should().Be(46);
        draft.Salt.Should().Be(0);
        draft.Allergens.Should().Equal("gluten");
        draft.IsGlutenFree.Should().BeFalse();
        draft.IsVegan.Should().BeNull();
        draft.BaseIngredientId.Should().Be(_baseId);
        draft.DefaultUnitId.Should().Be(_units["ml"]);
        draft.AdditionalUnits.Should().ContainSingle(u => u.UnitId == _units["package"]).Which.ToDefaultUnit.Should().Be(1030);
    }

    [SkippableFact]
    public async Task UnknownBarcode_ReturnsNothing()
    {
        var result = await LookupAsync(HttpStatusCode.NotFound, "{}");

        result.Successful.Should().BeTrue();
        result.Draft.Should().BeNull();
        result.Ingredient.Should().BeNull();
    }

    [SkippableFact]
    public async Task UnavailableOpenFoodFacts_ReturnsLookupFailed()
    {
        var result = await LookupAsync(HttpStatusCode.TooManyRequests, "<html></html>");

        result.StatusCode.Should().Be(503);
        result.ErrorCode.Should().Be(ApiErrors.Ingredient.BarcodeLookupFailed);
    }

    private sealed class StubHandler(HttpStatusCode status, string body) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(new HttpResponseMessage(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") });
    }
}
