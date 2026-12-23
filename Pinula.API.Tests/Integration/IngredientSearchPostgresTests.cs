using FluentAssertions;
using Microsoft.Extensions.Logging.Abstractions;
using Moq;

using Pinula.API.Context;
using Pinula.API.Interface;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.API.Tests.TestHelpers;
using Pinula.Shared.DTOs;
using Pinula.Shared.Enums;

namespace Pinula.API.Tests.Integration;

[Collection(PostgresCollection.Name)]
[Trait("Category", "Integration")]
public class IngredientSearchPostgresTests
{
    private readonly PostgresFixture _postgres;
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _otherUserId = Guid.NewGuid();
    private readonly Guid _gramId = Guid.NewGuid();
    private readonly Guid _categoryId = Guid.NewGuid();

    public IngredientSearchPostgresTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private Ingredient Base(string cs, string en, IngredientSource source = IngredientSource.NutriDb, int popularity = 0) => new()
    {
        Id = Guid.NewGuid(), UserId = _otherUserId, DefaultUnitId = _gramId, ShoppingCategoryId = _categoryId,
        IngredientCreated = DateTime.UtcNow, IsApproved = true, Names = new() { ["cs"] = cs, ["en"] = en },
        Type = IngredientType.Base, Source = source, Popularity = popularity
    };

    private Ingredient Product(string cs, string en, string brand, int popularity = 0)
    {
        var product = Base(cs, en, IngredientSource.OpenFoodFacts, popularity);
        product.Type = IngredientType.Product;
        product.Brand = brand;
        return product;
    }

    private async Task<List<string>> SearchAsync(string term, string lang, params Ingredient[] ingredients)
    {
        Skip.IfNot(_postgres.IsAvailable, "Docker is not available.");

        await using var db = _postgres.NewContext();
        await using var transaction = await db.Database.BeginTransactionAsync();
        await SeedAsync(db, ingredients);

        var service = new IngredientBackendService(db, Mock.Of<ITranslationService>(), Mock.Of<IImageProcessingService>(), NullLogger<IngredientBackendService>.Instance);
        var results = await service.GetFilteredPreviews(new IngredientFilterParameters { SearchTerm = term, Amount = 25 }, _userId, "", lang);

        return results.Select(i => i.Name).ToList();
    }

    private async Task SeedAsync(PinulaDbContext db, Ingredient[] ingredients)
    {
        foreach (var userId in new[] { _userId, _otherUserId })
        {
            db.Users.Add(new User
            {
                Id = userId, Email = $"{userId}@example.com", Name = "Test", Surname = "Cook",
                Role = "user", PasswordHash = "hash", UserCreated = DateTime.UtcNow
            });
        }
        db.Units.Add(new Unit { Id = _gramId, Code = $"g-{_gramId}" });
        db.ShoppingCategories.Add(new ShoppingCategory { Id = _categoryId, Code = $"other-{_categoryId}" });
        db.Ingredients.AddRange(ingredients);
        await db.SaveChangesAsync();
    }

    [SkippableTheory]
    [InlineData("milko jogurt")]
    [InlineData("JOGURT Milko")]
    public async Task Search_CombinesBrandAndNameInAnyOrder(string term)
    {
        var results = await SearchAsync(term, "cs",
            Base("Ovčí jogurt", "Sheep milk yogurt"),
            Product("Jogurt vanilka", "Vanilla yogurt", "Milko", 5),
            Product("Jogurt čokoláda", "Chocolate yogurt", "Milko", 10),
            Product("Jogurt jahoda", "Strawberry yogurt", "Olma", 50),
            Product("Tvaroh", "Quark", "Milko", 50));

        results.Should().Equal("Jogurt čokoláda", "Jogurt vanilka");
    }

    [SkippableTheory]
    [InlineData("rajče", "cs", "Rajčata")]
    [InlineData("RAJCATA", "cs", "Rajčata")]
    [InlineData("tomato", "en", "Tomatoes")]
    [InlineData("eggs", "en", "Egg")]
    [InlineData("cherries", "en", "Cherry")]
    [InlineData("yoghurt", "en", "Plain yogurt")]
    [InlineData("tomatoes", "cs", "Rajčata")]
    [InlineData("vejce", "en", "Egg")]
    public async Task Search_HandlesWordEndingsAndBothLanguages(string term, string lang, string expected)
    {
        var results = await SearchAsync(term, lang,
            Base("Rajčata", "Tomatoes"),
            Base("Vejce", "Egg"),
            Base("Třešeň", "Cherry"),
            Base("Bílý jogurt", "Plain yogurt"));

        results.Should().Equal(expected);
    }

    [SkippableFact]
    public async Task Search_ListsExactNameThenCatalogueBasesThenPackagedBasesThenProducts()
    {
        var results = await SearchAsync("rýže", "cs",
            Product("Rýže", "Rice", "Lagris", 500),
            Base("Mléčná rýže", "Rice pudding", IngredientSource.OpenFoodFacts, 100),
            Base("Hnědá rýže", "Brown rice", popularity: 1),
            Base("Bílá rýže", "White rice", popularity: 5),
            Base("Rýže", "Rice"));

        results.Should().Equal("Rýže", "Bílá rýže", "Hnědá rýže", "Mléčná rýže", "Rýže");
    }

    [SkippableFact]
    public async Task Search_LimitsBasesSoProductsStayVisible()
    {
        var bases = Enumerable.Range(1, 15).Select(n => Base($"Sýr {n}", $"Cheese {n}"));
        var products = Enumerable.Range(1, 20).Select(n => Product($"Plátkový sýr {n}", $"Sliced cheese {n}", "Pilos"));

        var results = await SearchAsync("sýr", "cs", [.. bases, .. products]);

        results.Should().HaveCount(25);
        results.Take(10).Should().OnlyContain(name => name.StartsWith("Sýr"));
        results.Skip(10).Should().OnlyContain(name => name.StartsWith("Plátkový"));
    }

    [SkippableFact]
    public async Task Search_HidesDeletedAndOtherUsersUnapprovedIngredients()
    {
        var deleted = Base("Smazané vejce", "Deleted egg");
        deleted.IsDeleted = true;
        var unapproved = Base("Cizí vejce", "Unapproved egg");
        unapproved.IsApproved = false;
        var mine = Base("Moje vejce", "My egg");
        mine.IsApproved = false;
        mine.UserId = _userId;

        var results = await SearchAsync("egg", "en", Base("Vejce", "Egg"), deleted, unapproved, mine);

        results.Should().Equal("Egg", "My egg");
    }

    [SkippableTheory]
    [InlineData("%")]
    [InlineData("_")]
    public async Task Search_TreatsWildcardsAsText(string term)
    {
        var results = await SearchAsync(term, "cs", Base("Mouka", "Flour"));

        results.Should().BeEmpty();
    }
}
