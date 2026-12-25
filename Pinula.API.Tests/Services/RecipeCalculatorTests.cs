using FluentAssertions;
using Pinula.API.Models;
using Pinula.API.Services;
using Pinula.Shared.Constants;

namespace Pinula.API.Tests.Services;

public class RecipeCalculatorTests
{
    private readonly Category _cuisines = NewCategory();
    private readonly Category _italian;
    private readonly Category _pizza;
    private readonly Category _diets = NewCategory(CategoryCodes.Diets);
    private readonly Category _keto;
    private readonly Dictionary<Guid, Category> _categories;

    public RecipeCalculatorTests()
    {
        _italian = NewCategory(parent: _cuisines);
        _pizza = NewCategory(parent: _italian);
        _keto = NewCategory(parent: _diets);

        string[] dietCodes = [CategoryCodes.Vegan, CategoryCodes.Vegetarian, CategoryCodes.GlutenFree, CategoryCodes.LactoseFree, CategoryCodes.HighProtein, CategoryCodes.LowCarb];
        _categories = dietCodes.Select(code => NewCategory(code, _diets))
            .Concat([_cuisines, _italian, _pizza, _diets, _keto])
            .ToDictionary(c => c.Id);
    }

    private static Category NewCategory(string? code = null, Category? parent = null) =>
        new() { Id = Guid.NewGuid(), Code = code, Names = new(), PictureUrl = "c.png", ParentCategoryId = parent?.Id };

    private static Recipe NewRecipe(decimal calories = 0, decimal proteins = 0, decimal carbohydrates = 0) =>
        new() { PhotoUrl = "r.png", Calories = calories, Proteins = proteins, Carbohydrates = carbohydrates };

    private Guid IdOf(string code) => _categories.Values.Single(c => c.Code == code).Id;

    private static IEnumerable<Guid> IdsOf(Recipe recipe) => recipe.Categories.Select(c => c.Id);

    [Fact]
    public void ApplyCategories_AddsAllParentsAndRemovesDeselected()
    {
        var recipe = NewRecipe();
        recipe.Categories.Add(_keto);

        RecipeCalculator.ApplyCategories(recipe, [_pizza.Id], _categories);

        IdsOf(recipe).Should().BeEquivalentTo([_pizza.Id, _italian.Id, _cuisines.Id]);
    }

    [Fact]
    public void ApplyCategories_ReplacesSelectedDietsWithComputedOnes()
    {
        var recipe = NewRecipe();
        recipe.IsGlutenFree = true;

        RecipeCalculator.ApplyCategories(recipe, [_diets.Id, IdOf(CategoryCodes.Vegan)], _categories);

        IdsOf(recipe).Should().BeEquivalentTo([_diets.Id, IdOf(CategoryCodes.GlutenFree)]);
    }

    [Fact]
    public void ApplyCategories_NoDietMet_DropsDietsRoot()
    {
        var recipe = NewRecipe();

        RecipeCalculator.ApplyCategories(recipe, [_diets.Id, IdOf(CategoryCodes.Vegan)], _categories);

        recipe.Categories.Should().BeEmpty();
    }

    [Fact]
    public void ApplyCategories_KeepsManualDietWithoutCode()
    {
        var recipe = NewRecipe();

        RecipeCalculator.ApplyCategories(recipe, [_keto.Id], _categories);

        IdsOf(recipe).Should().BeEquivalentTo([_keto.Id, _diets.Id]);
    }

    [Theory]
    [InlineData(400, 20, 60, CategoryCodes.HighProtein)]
    [InlineData(400, 19.9, 26, CategoryCodes.LowCarb)]
    [InlineData(400, 19.9, 26.1, null)]
    [InlineData(0, 0, 0, null)]
    public void ApplyCategories_AssignsNutritionDietsByEnergyShare(decimal calories, decimal proteins, decimal carbohydrates, string? expectedCode)
    {
        var recipe = NewRecipe(calories, proteins, carbohydrates);

        RecipeCalculator.ApplyCategories(recipe, [], _categories);

        recipe.Categories.Where(c => c.Code != CategoryCodes.Diets).Select(c => c.Code)
            .Should().BeEquivalentTo(expectedCode is null ? [] : new[] { expectedCode });
    }
}
