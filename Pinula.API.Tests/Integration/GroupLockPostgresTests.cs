using System.Data;

using FluentAssertions;
using Microsoft.EntityFrameworkCore;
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
public class GroupLockPostgresTests
{
    private const decimal StockGrams = 300;
    private const decimal PlannedGrams = 200;
    private const decimal UpdatedGrams = 100;
    private static readonly TimeSpan Timeout = TimeSpan.FromSeconds(30);

    private readonly PostgresFixture _postgres;

    public GroupLockPostgresTests(PostgresFixture postgres)
    {
        _postgres = postgres;
    }

    private sealed record Household(Guid GroupId, Guid UserId, Guid GramId, Guid FlourId, Guid StockId, Guid PlanId);

    private async Task<Household> SeedHouseholdWithPlanAsync()
    {
        var suffix = Guid.NewGuid().ToString("N");
        var groupId = Guid.NewGuid();
        var userId = Guid.NewGuid();
        var gramId = Guid.NewGuid();
        var categoryId = Guid.NewGuid();
        var recipeId = Guid.NewGuid();
        var flourId = Guid.NewGuid();
        var stockId = Guid.NewGuid();
        var now = DateTime.UtcNow;

        await using (var db = _postgres.NewContext())
        {
            db.Groups.Add(new Group { Id = groupId, Name = "Home", InviteCode = suffix[..14] });
            db.Users.Add(new User
            {
                Id = userId, Email = $"cook-{suffix}@example.com", Name = "Test", Surname = "Cook",
                Role = "user", PasswordHash = "hash", GroupId = groupId, UserCreated = now
            });
            db.Units.Add(new Unit { Id = gramId, Code = $"g-{suffix}" });
            db.ShoppingCategories.Add(new ShoppingCategory { Id = categoryId, Code = $"other-{suffix}" });
            db.Recipes.Add(new Recipe { Id = recipeId, UserId = userId, PhotoUrl = "r.png", ServingUnitId = gramId, RecipeCreated = now });
            db.Ingredients.Add(new Ingredient
            {
                Id = flourId, UserId = userId, DefaultUnitId = gramId, ShoppingCategoryId = categoryId, IngredientCreated = now,
                IngredientUnits = [new IngredientUnit { UnitId = gramId, AmountInGrams = 1 }]
            });
            db.InventoryItems.Add(new InventoryItem
            {
                Id = stockId, GroupId = groupId, IngredientId = flourId, UnitId = gramId,
                Quantity = StockGrams, QuantityInGrams = StockGrams,
                ExpirationDate = new DateTime(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc)
            });
            await db.SaveChangesAsync();
        }

        Guid planId;
        await using (var db = _postgres.NewContext())
        {
            var result = await CreateService(db).CreateMealPlanAsync(groupId, new MealPlanCreateDto
            {
                Date = new DateOnly(2029, 12, 1), MealType = MealType.Lunch, RecipeId = recipeId,
                UsersId = [userId], Ingredients = [Grams(flourId, gramId, PlannedGrams)]
            });
            result.StatusCode.Should().Be(201);
            planId = result.Id!.Value;
        }

        var household = new Household(groupId, userId, gramId, flourId, stockId, planId);
        (await AllocatedGramsAsync(household)).Should().Be(PlannedGrams);
        return household;
    }

    private static MealPlanBackendService CreateService(PinulaDbContext db) =>
        new(db, NullLogger<MealPlanBackendService>.Instance, new PostgresGroupLock(db),
            new StockAllocationService(db, TimeProvider.System), TimeProvider.System);

    private static RecipeIngredientDisplayDto Grams(Guid ingredientId, Guid gramId, decimal quantity) => new()
    {
        Ingredient = new IngredientPreviewDto { Id = ingredientId },
        Unit = new UnitPreviewDto { Id = gramId },
        Quantity = quantity,
        ConversionFactor = 1
    };

    private static MealPlanUpdateDto UpdateDto(Household household, decimal grams) => new()
    {
        Id = household.PlanId, Date = new DateOnly(2029, 12, 1), MealType = MealType.Lunch, Servings = 1,
        UsersIds = [household.UserId], Ingredients = [Grams(household.FlourId, household.GramId, grams)]
    };

    private async Task<decimal> AllocatedGramsAsync(Household household)
    {
        await using var db = _postgres.NewContext();
        return await db.InventoryMealPlanAllocations
            .Where(a => a.MealPlanIngredient.MealPlanId == household.PlanId)
            .SumAsync(a => a.AllocatedQuantityInGrams);
    }

    private async Task<HeldGroupLock> HoldGroupLockAsync(Guid groupId)
    {
        var db = _postgres.NewContext();
        await db.Database.BeginTransactionAsync(IsolationLevel.ReadCommitted);
        await new PostgresGroupLock(db).AcquireAsync(groupId);
        return new HeldGroupLock(db);
    }

    private sealed class HeldGroupLock(PinulaDbContext db) : IAsyncDisposable
    {
        public PinulaDbContext Db { get; } = db;

        public Task CommitAsync() => Db.Database.CommitTransactionAsync();

        public async ValueTask DisposeAsync()
        {
            if (Db.Database.CurrentTransaction is not null) await Db.Database.RollbackTransactionAsync();
            await Db.DisposeAsync();
        }
    }

    [SkippableFact]
    public async Task CookAndUpdateRace_EndsInOneSerialOrder()
    {
        Skip.IfNot(_postgres.IsAvailable, "Docker is not available.");

        for (var iteration = 0; iteration < 10; iteration++)
        {
            var household = await SeedHouseholdWithPlanAsync();
            var start = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

            var cook = Task.Run(async () =>
            {
                await start.Task;
                await using var db = _postgres.NewContext();
                return await CreateService(db).MarkAsCookedAsync(household.GroupId, household.PlanId);
            });
            var update = Task.Run(async () =>
            {
                await start.Task;
                await using var db = _postgres.NewContext();
                return await CreateService(db).UpdateMealPlanAsync(household.GroupId, household.PlanId, UpdateDto(household, UpdatedGrams));
            });

            start.SetResult();
            await Task.WhenAll(cook, update).WaitAsync(Timeout);

            var because = $"iteration {iteration} must end as if the requests ran one after another";
            var cookResult = await cook;
            var updateResult = await update;

            cookResult.StatusCode.Should().Be(200, because);
            updateResult.StatusCode.Should().BeOneOf([200, 409], because);
            if (updateResult.StatusCode == 409) updateResult.ErrorCode.Should().Be(ApiErrors.MealPlan.AlreadyCooked, because);

            var cookedGrams = updateResult.StatusCode == 409 ? PlannedGrams : UpdatedGrams;

            await using var check = _postgres.NewContext();
            var plan = await check.MealPlans.Include(mp => mp.MealPlanIngredients).SingleAsync(mp => mp.Id == household.PlanId);
            plan.IsCooked.Should().BeTrue(because);
            plan.MealPlanIngredients.Should().ContainSingle().Which.Quantity.Should().Be(cookedGrams, because);

            var mpiIds = plan.MealPlanIngredients.Select(mpi => mpi.Id).ToList();
            (await check.InventoryMealPlanAllocations.AnyAsync(a => mpiIds.Contains(a.MealPlanIngredientId))).Should().BeFalse(because);
            (await check.ShoppingListItems.AnyAsync(s => s.GroupId == household.GroupId)).Should().BeFalse(because);

            var stock = await check.InventoryItems.SingleAsync(i => i.Id == household.StockId);
            stock.QuantityInGrams.Should().Be(StockGrams - cookedGrams, because);
            stock.Quantity.Should().Be(StockGrams - cookedGrams, because);
        }
    }

    [SkippableFact]
    public async Task HeldLock_BlocksSecondRequestUntilCommit()
    {
        Skip.IfNot(_postgres.IsAvailable, "Docker is not available.");

        var household = await SeedHouseholdWithPlanAsync();
        await using var holder = await HoldGroupLockAsync(household.GroupId);
        await holder.Db.MealPlans
            .Where(mp => mp.Id == household.PlanId)
            .ExecuteUpdateAsync(s => s.SetProperty(mp => mp.IsCooked, true));

        await using var waiterDb = _postgres.NewContext();
        var cook = CreateService(waiterDb).MarkAsCookedAsync(household.GroupId, household.PlanId);

        (await Task.WhenAny(cook, Task.Delay(TimeSpan.FromMilliseconds(500)))).Should().NotBeSameAs(cook);

        await holder.CommitAsync();
        var result = await cook.WaitAsync(Timeout);

        result.StatusCode.Should().Be(409);
        result.ErrorCode.Should().Be(ApiErrors.MealPlan.AlreadyCooked);
        await using var check = _postgres.NewContext();
        (await check.InventoryItems.SingleAsync(i => i.Id == household.StockId)).QuantityInGrams.Should().Be(StockGrams);
    }

    [SkippableFact]
    public async Task HeldLock_DoesNotBlockOtherGroup()
    {
        Skip.IfNot(_postgres.IsAvailable, "Docker is not available.");

        var locked = await SeedHouseholdWithPlanAsync();
        var other = await SeedHouseholdWithPlanAsync();
        await using var holder = await HoldGroupLockAsync(locked.GroupId);

        await using var db = _postgres.NewContext();
        var result = await CreateService(db).MarkAsCookedAsync(other.GroupId, other.PlanId).WaitAsync(TimeSpan.FromSeconds(5));

        result.StatusCode.Should().Be(200);
        holder.Db.Database.CurrentTransaction.Should().NotBeNull();
    }
}
