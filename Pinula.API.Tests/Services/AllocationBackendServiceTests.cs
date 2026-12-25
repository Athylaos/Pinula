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

public class AllocationBackendServiceTests : IDisposable
{
    private static readonly DateTime Today = new(2030, 1, 10, 0, 0, 0, DateTimeKind.Utc);

    private readonly PinulaDbContext _db;
    private readonly SqliteConnection _connection;
    private readonly Guid _groupId = Guid.NewGuid();
    private readonly Guid _otherGroupId = Guid.NewGuid();
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _gramId = Guid.NewGuid();
    private readonly Guid _categoryId = Guid.NewGuid();
    private readonly Guid _recipeId = Guid.NewGuid();
    private readonly Guid _milkId = Guid.NewGuid();
    private readonly Guid _alnaturaId = Guid.NewGuid();
    private readonly Guid _alproId = Guid.NewGuid();
    private readonly Guid _flourId = Guid.NewGuid();

    public AllocationBackendServiceTests()
    {
        (_db, _connection) = TestDbContextFactory.CreateInMemoryDbContext();

        _db.Groups.AddRange(
            new Group { Id = _groupId, Name = "Home", InviteCode = "AAAA-BBBB-CCCC" },
            new Group { Id = _otherGroupId, Name = "Other", InviteCode = "DDDD-EEEE-FFFF" });
        _db.Users.Add(new User { Id = _userId, Email = "cook@example.com", Name = "Test", Surname = "Cook", Role = "user", PasswordHash = "hash", GroupId = _groupId });
        _db.Units.Add(new Unit { Id = _gramId, Code = "g" });
        _db.ShoppingCategories.Add(new ShoppingCategory { Id = _categoryId, Code = "other" });
        _db.Ingredients.AddRange(
            NewIngredient(_milkId, "Oat drink"),
            NewIngredient(_alnaturaId, "Oat drink barista", _milkId, "Alnatura"),
            NewIngredient(_alproId, "Oat drink original", _milkId, "Alpro"),
            NewIngredient(_flourId, "Flour"));
        _db.Recipes.Add(new Recipe { Id = _recipeId, UserId = _userId, PhotoUrl = "r.png", ServingUnitId = _gramId, Titles = new() { ["en"] = "Pancakes" } });
        _db.SaveChanges();
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private Ingredient NewIngredient(Guid id, string name, Guid? baseId = null, string? brand = null) => new()
    {
        Id = id, UserId = _userId, DefaultUnitId = _gramId, ShoppingCategoryId = _categoryId, BaseIngredientId = baseId, Brand = brand,
        Names = new() { ["en"] = name }, IngredientUnits = [new IngredientUnit { UnitId = _gramId, AmountInGrams = 1 }]
    };

    private Guid AddStock(decimal grams, Guid? ingredientId = null, Guid? groupId = null)
    {
        var id = Guid.NewGuid();
        _db.InventoryItems.Add(new InventoryItem
        {
            Id = id, GroupId = groupId ?? _groupId, IngredientId = ingredientId ?? _alnaturaId, UnitId = _gramId, Quantity = grams, QuantityInGrams = grams
        });
        _db.SaveChanges();
        return id;
    }

    private Guid AddMeal(decimal need, decimal onList = 0, Guid? ingredientId = null, int inDays = 1, bool isCooked = false, Guid? groupId = null)
    {
        var id = Guid.NewGuid();
        _db.MealPlans.Add(new MealPlan
        {
            GroupId = groupId ?? _groupId, RecipeId = _recipeId, Date = Today.AddDays(inDays), IsCooked = isCooked,
            MealPlanIngredients = [new MealPlanIngredient { Id = id, IngredientId = ingredientId ?? _milkId, UnitId = _gramId, Quantity = need, ConversionFactor = 1 }]
        });
        if (onList > 0)
            _db.ShoppingListItems.Add(new ShoppingListItem
            {
                Id = Guid.NewGuid(), GroupId = groupId ?? _groupId, IngredientId = ingredientId ?? _milkId, UnitId = _gramId,
                ShoppingCategoryId = _categoryId, Quantity = onList, QuantityInGrams = onList, MealPlanIngredientId = id
            });
        _db.SaveChanges();
        return id;
    }

    private Guid Reserve(Guid stockId, Guid mealId, decimal grams)
    {
        var id = Guid.NewGuid();
        _db.InventoryMealPlanAllocations.Add(new InventoryMealPlanAllocation { Id = id, InventoryItemId = stockId, MealPlanIngredientId = mealId, AllocatedQuantityInGrams = grams });
        _db.SaveChanges();
        return id;
    }

    private PinulaDbContext NewContext() => new(new DbContextOptionsBuilder<PinulaDbContext>().UseSqlite(_connection).Options);

    private sealed class FixedTimeProvider : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => Today.AddHours(15);
    }

    private async Task<T> RunAsync<T>(Func<AllocationBackendService, Task<T>> action)
    {
        await using var db = NewContext();
        var time = new FixedTimeProvider();
        return await action(new AllocationBackendService(db, Mock.Of<IGroupLock>(), new StockAllocationService(db, time), time));
    }

    private async Task<T> RunInventoryAsync<T>(Func<InventoryBackendService, Task<T>> action)
    {
        await using var db = NewContext();
        return await action(new InventoryBackendService(db, NullLogger<InventoryBackendService>.Instance, Mock.Of<IGroupLock>(), new StockAllocationService(db, new FixedTimeProvider())));
    }

    private async Task<Dictionary<(Guid Stock, Guid Meal), decimal>> AllocationsAsync()
    {
        await using var db = NewContext();
        return await db.InventoryMealPlanAllocations.ToDictionaryAsync(a => (a.InventoryItemId, a.MealPlanIngredientId), a => a.AllocatedQuantityInGrams);
    }

    private async Task<Dictionary<Guid, decimal>> ShoppingAsync()
    {
        await using var db = NewContext();
        return await db.ShoppingListItems.ToDictionaryAsync(s => s.MealPlanIngredientId!.Value, s => s.QuantityInGrams);
    }

    private async Task<decimal> SetAsideAsync(Guid stockId)
    {
        await using var db = NewContext();
        return (await db.InventoryItems.SingleAsync(i => i.Id == stockId)).SetAsideGrams;
    }

    [Theory]
    [InlineData(300, 0, 200)]
    [InlineData(0, 0, 500)]
    [InlineData(0, 350, 150)]
    [InlineData(0, 800, 0)]
    public async Task Reduce_SetsGramsAsideAndCoversMealFromOtherStockThenShoppingList(int grams, int otherStock, int onList)
    {
        var stockId = AddStock(1000);
        var otherId = otherStock > 0 ? AddStock(otherStock, _alproId) : Guid.Empty;
        var mealId = AddMeal(500);
        var allocationId = Reserve(stockId, mealId, 500);

        var result = await RunAsync(s => s.ReduceAllocationAsync(_groupId, allocationId, new() { Grams = grams }));

        result.Successful.Should().BeTrue();
        var allocations = await AllocationsAsync();
        allocations.GetValueOrDefault((stockId, mealId)).Should().Be(grams);
        allocations.GetValueOrDefault((otherId, mealId)).Should().Be(Math.Min(otherStock, 500));
        (await ShoppingAsync()).GetValueOrDefault(mealId).Should().Be(onList);
        (await SetAsideAsync(stockId)).Should().Be(500 - grams);
    }

    [Fact]
    public async Task SetAsideGrams_AreNotReservedAutomaticallyUntilReturned()
    {
        var stockId = AddStock(500);
        var mealId = AddMeal(500);
        var allocationId = Reserve(stockId, mealId, 500);
        await RunAsync(s => s.ReduceAllocationAsync(_groupId, allocationId, new() { Grams = 0 }));

        await RunInventoryAsync(s => s.UpdateInventoryItemAsync(_groupId, new() { Id = stockId, Quantity = 600 }));

        (await AllocationsAsync())[(stockId, mealId)].Should().Be(100);

        await RunInventoryAsync(s => s.UpdateInventoryItemAsync(_groupId, new() { Id = stockId, SetAsideGrams = 0 }));

        (await AllocationsAsync()).Values.Sum().Should().Be(500);
        (await ShoppingAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(900, 200, 500, 0)]
    [InlineData(700, 0, 500, 0)]
    [InlineData(400, 0, 400, 100)]
    public async Task ReducedStock_UsesSetAsideGramsBeforeReservations(int newGrams, int setAside, int reserved, int onList)
    {
        var stockId = AddStock(1000);
        _db.InventoryItems.Single().SetAsideGrams = 300;
        var mealId = AddMeal(500);
        Reserve(stockId, mealId, 500);

        await RunInventoryAsync(s => s.UpdateInventoryItemAsync(_groupId, new() { Id = stockId, Quantity = newGrams }));

        (await SetAsideAsync(stockId)).Should().Be(setAside);
        (await AllocationsAsync())[(stockId, mealId)].Should().Be(reserved);
        (await ShoppingAsync()).GetValueOrDefault(mealId).Should().Be(onList);
    }

    [Theory]
    [InlineData(150, 150, 0, 350)]
    [InlineData(700, 500, 200, 0)]
    public async Task Reduce_GivesChosenMealOnlyWhatItMisses(int missing, int given, int stillOnList, int setAside)
    {
        var stockId = AddStock(500);
        var laterId = AddMeal(500, inDays: 3);
        var allocationId = Reserve(stockId, laterId, 500);
        var todayId = AddMeal(missing, missing, inDays: 0);

        var result = await RunAsync(s => s.ReduceAllocationAsync(_groupId, allocationId, new() { Grams = 0, GiveToMealPlanIngredientId = todayId }));

        result.Successful.Should().BeTrue();
        var allocations = await AllocationsAsync();
        allocations.Should().ContainSingle().Which.Should().Be(new KeyValuePair<(Guid, Guid), decimal>((stockId, todayId), given));
        (await SetAsideAsync(stockId)).Should().Be(setAside);
        var shopping = await ShoppingAsync();
        shopping[laterId].Should().Be(500);
        shopping.GetValueOrDefault(todayId).Should().Be(stillOnList);
    }

    [Theory]
    [InlineData("cooked")]
    [InlineData("past")]
    [InlineData("covered")]
    [InlineData("otherKind")]
    [InlineData("otherGroup")]
    [InlineData("itself")]
    public async Task Reduce_MealThatDoesNotWait_IsRejectedAndChangesNothing(string kind)
    {
        var stockId = AddStock(500);
        var mealId = AddMeal(500);
        var allocationId = Reserve(stockId, mealId, 400);
        var receiverId = kind switch
        {
            "cooked" => AddMeal(100, isCooked: true),
            "past" => AddMeal(100, inDays: -1),
            "covered" => AddMeal(100),
            "otherKind" => AddMeal(100, ingredientId: _flourId),
            "otherGroup" => AddMeal(100, groupId: _otherGroupId),
            _ => mealId
        };
        if (kind == "covered") Reserve(stockId, receiverId, 100);

        var result = await RunAsync(s => s.ReduceAllocationAsync(_groupId, allocationId, new() { Grams = 0, GiveToMealPlanIngredientId = receiverId }));

        result.ErrorCode.Should().Be(ApiErrors.Allocation.MealNotWaiting);
        (await AllocationsAsync())[(stockId, mealId)].Should().Be(400);
    }

    [Fact]
    public async Task Reduce_PastMeal_IsNotPutOnShoppingList()
    {
        var mealId = AddMeal(500, inDays: -1);
        var allocationId = Reserve(AddStock(500), mealId, 500);

        await RunAsync(s => s.ReduceAllocationAsync(_groupId, allocationId, new() { Grams = 0 }));

        (await AllocationsAsync()).Should().BeEmpty();
        (await ShoppingAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData(500, 1000, 0, 500)]
    [InlineData(200, 1000, 300, 200)]
    [InlineData(500, 250, 350, 150)]
    public async Task Move_TakesOnlyWhatFitsAndOffersFreedStockToWaitingMeal(int grams, int targetSize, int left, int moved)
    {
        var sourceId = AddStock(500);
        var targetId = AddStock(targetSize, _alproId);
        _db.InventoryItems.Single(i => i.Id == targetId).SetAsideGrams = targetSize - 100;
        var mealId = AddMeal(600, ingredientId: _alnaturaId);
        var waitingId = AddMeal(1000, 1000, inDays: 2);
        var allocationId = Reserve(sourceId, mealId, 500);
        Reserve(targetId, mealId, 100);

        var result = await RunAsync(s => s.MoveAllocationAsync(_groupId, allocationId, new() { InventoryItemId = targetId, Grams = grams }));

        result.Successful.Should().BeTrue();
        var allocations = await AllocationsAsync();
        allocations.GetValueOrDefault((sourceId, mealId)).Should().Be(left);
        allocations[(targetId, mealId)].Should().Be(100 + moved);
        allocations[(sourceId, waitingId)].Should().Be(moved);
        (await SetAsideAsync(sourceId)).Should().Be(0);
        (await SetAsideAsync(targetId)).Should().Be(targetSize - 100 - moved);
        (await ShoppingAsync()).Should().Equal(new Dictionary<Guid, decimal> { [waitingId] = 1000 - moved });
    }

    [Theory]
    [InlineData("otherKind", 100, ApiErrors.Allocation.InvalidTarget)]
    [InlineData("sameItem", 100, ApiErrors.Allocation.InvalidTarget)]
    [InlineData("otherGroup", 100, ApiErrors.Inventory.NotFound)]
    [InlineData("full", 100, ApiErrors.Allocation.NoFreeStock)]
    [InlineData("free", 0, ApiErrors.Allocation.InvalidQuantity)]
    [InlineData("free", 501, ApiErrors.Allocation.InvalidQuantity)]
    public async Task Move_InvalidRequest_ReturnsErrorCodeAndChangesNothing(string target, int grams, string errorCode)
    {
        var sourceId = AddStock(500);
        var mealId = AddMeal(500);
        var allocationId = Reserve(sourceId, mealId, 500);
        var targetId = target switch
        {
            "otherKind" => AddStock(500, _flourId),
            "sameItem" => sourceId,
            "otherGroup" => AddStock(500, _alproId, _otherGroupId),
            _ => AddStock(500, _alproId)
        };
        if (target == "full") Reserve(targetId, AddMeal(500), 500);

        var result = await RunAsync(s => s.MoveAllocationAsync(_groupId, allocationId, new() { InventoryItemId = targetId, Grams = grams }));

        result.ErrorCode.Should().Be(errorCode);
        (await AllocationsAsync())[(sourceId, mealId)].Should().Be(500);
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(500)]
    public async Task Reduce_InvalidQuantity_IsRejected(int grams)
    {
        var allocationId = Reserve(AddStock(500), AddMeal(500), 500);

        var result = await RunAsync(s => s.ReduceAllocationAsync(_groupId, allocationId, new() { Grams = grams }));

        result.ErrorCode.Should().Be(ApiErrors.Allocation.InvalidQuantity);
    }

    [Fact]
    public async Task AllocationOfAnotherGroup_CannotBeSeenOrChanged()
    {
        var stockId = AddStock(500, groupId: _otherGroupId);
        var mealId = AddMeal(500, groupId: _otherGroupId);
        var allocationId = Reserve(stockId, mealId, 500);
        var ownStockId = AddStock(500);

        var reduced = await RunAsync(s => s.ReduceAllocationAsync(_groupId, allocationId, new() { Grams = 0 }));
        var moved = await RunAsync(s => s.MoveAllocationAsync(_groupId, allocationId, new() { InventoryItemId = ownStockId, Grams = 100 }));

        reduced.ErrorCode.Should().Be(ApiErrors.Allocation.NotFound);
        moved.ErrorCode.Should().Be(ApiErrors.Allocation.NotFound);
        (await RunAsync(s => s.GetWaitingMealsAsync(_groupId, stockId, "en"))).Should().BeNull();
        (await AllocationsAsync())[(stockId, mealId)].Should().Be(500);
    }

    [Fact]
    public async Task WaitingMeals_AreUpcomingMealsOfSameKindWithSomethingMissing()
    {
        var stockId = AddStock(100);
        var declinedId = AddMeal(300, inDays: 5);
        var partlyId = AddMeal(250, 150, _alproId, inDays: 0);
        Reserve(stockId, partlyId, 100);
        AddMeal(100, 100, inDays: -1);
        AddMeal(100, 100, isCooked: true);
        AddMeal(100, 100, _flourId);
        AddMeal(100, 100, groupId: _otherGroupId);

        var meals = await RunAsync(s => s.GetWaitingMealsAsync(_groupId, stockId, "en"));

        meals!.Select(m => (m.MealPlanIngredientId, m.MissingGrams, m.IsOnShoppingList)).Should().Equal((partlyId, 150, true), (declinedId, 300, false));
        meals![0].Should().BeEquivalentTo(new { RecipeName = "Pancakes", IngredientName = "Oat drink original", Brand = "Alpro", Date = new DateOnly(2030, 1, 10) });
    }

    private Guid PlanOf(Guid ingredientId) => _db.MealPlanIngredients.AsNoTracking().Single(i => i.Id == ingredientId).MealPlanId;

    private Task<GeneralResponse> ConfirmAsync(Guid mealId, params ConfirmedSourceDto[] sources)
    {
        foreach (var source in sources) source.MealPlanIngredientId = mealId;
        return RunAsync(s => s.ConfirmProposalAsync(_groupId, PlanOf(mealId), new() { Sources = [.. sources] }));
    }

    [Fact]
    public async Task Proposal_SuggestsOnlyFreeStockThatRecipeAcceptsAndListsTheRest()
    {
        var alnaturaId = AddStock(500);
        _db.InventoryItems.Single().SetAsideGrams = 100;
        var otherMealId = AddMeal(300, inDays: 4);
        var allocationId = Reserve(alnaturaId, otherMealId, 300);
        var alproId = AddStock(400, _alproId);
        AddStock(900, _flourId);
        AddStock(900, groupId: _otherGroupId);
        var mealId = AddMeal(1000, ingredientId: _alnaturaId);

        var proposal = (await RunAsync(s => s.GetProposalAsync(_groupId, PlanOf(mealId), "en")))!.Single();

        proposal.Should().BeEquivalentTo(new { NeededGrams = 1000m, ReservedGrams = 0m, MissingGrams = 1000m });
        proposal.Sources.Select(s => (s.InventoryItemId, s.Kind, s.IsSubstitute, s.AvailableGrams, s.SuggestedGrams, s.AllocationId)).Should().Equal(
            (alnaturaId, AllocationSourceKind.Free, false, 100, 100, null),
            (alproId, AllocationSourceKind.Free, true, 400, 0, null),
            (alnaturaId, AllocationSourceKind.SetAside, false, 100, 0, null),
            (alnaturaId, AllocationSourceKind.OtherMeal, false, 300, 0, allocationId));
        proposal.Sources[^1].Should().BeEquivalentTo(new { RecipeName = "Pancakes", Date = new DateOnly(2030, 1, 14) });
    }

    [Fact]
    public async Task Proposal_DoesNotSuggestSameStockTwiceWithinOneMeal()
    {
        AddStock(500);
        var baseId = AddMeal(400);
        var exactId = Guid.NewGuid();
        _db.MealPlanIngredients.Add(new MealPlanIngredient { Id = exactId, MealPlanId = PlanOf(baseId), IngredientId = _alnaturaId, UnitId = _gramId, Quantity = 300, ConversionFactor = 1 });
        _db.SaveChanges();

        var proposal = await RunAsync(s => s.GetProposalAsync(_groupId, PlanOf(baseId), "en"));

        proposal!.Single(p => p.MealPlanIngredientId == exactId).Sources.Single().SuggestedGrams.Should().Be(300);
        proposal!.Single(p => p.MealPlanIngredientId == baseId).Sources.Single().SuggestedGrams.Should().Be(200);
    }

    [Fact]
    public async Task Confirm_ReservesChosenStockAndSendsRobbedMealToShoppingList()
    {
        var stockId = AddStock(1000);
        _db.InventoryItems.Single().SetAsideGrams = 200;
        var otherMealId = AddMeal(700, inDays: 4);
        var allocationId = Reserve(stockId, otherMealId, 700);
        var alproId = AddStock(50, _alproId);
        var mealId = AddMeal(600, 600);

        var result = await ConfirmAsync(mealId,
            new() { InventoryItemId = stockId, Kind = AllocationSourceKind.Free, Grams = 100 },
            new() { InventoryItemId = stockId, Kind = AllocationSourceKind.SetAside, Grams = 150 },
            new() { InventoryItemId = stockId, Kind = AllocationSourceKind.OtherMeal, AllocationId = allocationId, Grams = 250 });

        result.Successful.Should().BeTrue();
        (await AllocationsAsync()).Should().BeEquivalentTo(new Dictionary<(Guid, Guid), decimal>
        {
            [(stockId, mealId)] = 500, [(stockId, otherMealId)] = 450, [(alproId, otherMealId)] = 50
        });
        (await SetAsideAsync(stockId)).Should().Be(50);
        (await ShoppingAsync()).Should().BeEquivalentTo(new Dictionary<Guid, decimal> { [mealId] = 100, [otherMealId] = 200 });
    }

    [Fact]
    public async Task Confirm_SubstituteBrand_IsReservedOnlyUpToTheNeed()
    {
        var alproId = AddStock(500, _alproId);
        var mealId = AddMeal(300, 300, _alnaturaId);

        await ConfirmAsync(mealId, new ConfirmedSourceDto { InventoryItemId = alproId, Kind = AllocationSourceKind.Free, Grams = 400 });

        (await AllocationsAsync())[(alproId, mealId)].Should().Be(300);
        (await ShoppingAsync()).Should().BeEmpty();
    }

    [Theory]
    [InlineData("moreThanFree", 409, ApiErrors.Allocation.StockChanged)]
    [InlineData("releasedReservation", 409, ApiErrors.Allocation.StockChanged)]
    [InlineData("itemOfOtherGroup", 409, ApiErrors.Allocation.StockChanged)]
    [InlineData("otherKind", 400, ApiErrors.Allocation.InvalidTarget)]
    [InlineData("zero", 400, ApiErrors.Allocation.InvalidQuantity)]
    [InlineData("cooked", 409, ApiErrors.MealPlan.AlreadyCooked)]
    public async Task Confirm_InvalidSource_IsRejectedAndReservesNothing(string kind, int statusCode, string errorCode)
    {
        var stockId = AddStock(500);
        var mealId = AddMeal(900, isCooked: kind == "cooked");
        var source = new ConfirmedSourceDto { InventoryItemId = stockId, Kind = AllocationSourceKind.Free, Grams = 100 };
        if (kind == "moreThanFree") source.Grams = 501;
        if (kind == "releasedReservation") (source.Kind, source.AllocationId) = (AllocationSourceKind.OtherMeal, Guid.NewGuid());
        if (kind == "itemOfOtherGroup") source.InventoryItemId = AddStock(500, groupId: _otherGroupId);
        if (kind == "otherKind") source.InventoryItemId = AddStock(500, _flourId);
        if (kind == "zero") source.Grams = 0;

        var result = await ConfirmAsync(mealId, new() { InventoryItemId = stockId, Kind = AllocationSourceKind.Free, Grams = 100 }, source);

        (result.StatusCode, result.ErrorCode).Should().Be((statusCode, errorCode));
        (await AllocationsAsync()).Should().BeEmpty();
    }

    [Fact]
    public async Task PastMeal_KeepsOwnReservationWhileItsProposalIsUsed()
    {
        var stockId = AddStock(500);
        var mealId = AddMeal(400, inDays: -1);
        Reserve(stockId, mealId, 100);
        var olderMealId = AddMeal(400, inDays: -2);
        Reserve(stockId, olderMealId, 400);

        var proposal = (await RunAsync(s => s.GetProposalAsync(_groupId, PlanOf(mealId), "en")))!.Single();
        proposal.ReservedGrams.Should().Be(100);
        proposal.Sources.Should().ContainSingle().Which.SuggestedGrams.Should().Be(300);

        await ConfirmAsync(mealId, new ConfirmedSourceDto { InventoryItemId = stockId, Kind = AllocationSourceKind.Free, Grams = 300 });

        (await AllocationsAsync()).Should().Equal(new Dictionary<(Guid, Guid), decimal> { [(stockId, mealId)] = 400 });
    }

    [Fact]
    public async Task MealPlanOfAnotherGroup_HasNoProposalAndCannotBeReserved()
    {
        var mealId = AddMeal(100, groupId: _otherGroupId);

        (await RunAsync(s => s.GetProposalAsync(_groupId, PlanOf(mealId), "en"))).Should().BeNull();
        (await ConfirmAsync(mealId)).ErrorCode.Should().Be(ApiErrors.MealPlan.NotFound);
    }
}
