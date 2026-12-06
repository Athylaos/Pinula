using FluentAssertions;
using Pinula.API.Models;
using Pinula.API.Services;

namespace Pinula.API.Tests.Services;

public class FefoAllocatorTests
{
    private static readonly DateTime Soon = new(2030, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private static readonly DateTime Later = new(2030, 2, 1, 0, 0, 0, DateTimeKind.Utc);

    private readonly Guid _mpiId = Guid.NewGuid();

    private static InventoryItem Item(decimal grams, DateTime? expiration = null, Guid? id = null, params decimal[] allocated) => new()
    {
        Id = id ?? Guid.NewGuid(),
        QuantityInGrams = grams,
        ExpirationDate = expiration,
        Allocations = allocated.Select(g => new InventoryMealPlanAllocation { Id = Guid.NewGuid(), AllocatedQuantityInGrams = g }).ToList()
    };

    private static IEnumerable<(Guid, decimal)> Reserved(AllocationOutcome outcome) =>
        outcome.Allocations.Select(a => (a.InventoryItemId, a.AllocatedQuantityInGrams));

    [Theory]
    [InlineData(300, 300, 0)]
    [InlineData(500, 500, 0)]
    [InlineData(700, 500, 200)]
    public void Allocate_SingleItem_ReservesUpToAvailableGrams(int needed, int expectedReserved, int expectedShortfall)
    {
        var item = Item(500, Soon);

        var outcome = new FefoAllocator([item]).Allocate(_mpiId, [item], needed);

        Reserved(outcome).Should().Equal((item.Id, expectedReserved));
        outcome.ShortfallGrams.Should().Be(expectedShortfall);
    }

    [Fact]
    public void Allocate_FillsAllocationFields()
    {
        var now = new DateTimeOffset(2029, 5, 6, 7, 8, 9, TimeSpan.Zero);
        var item = Item(500);

        var allocation = new FefoAllocator([item], timeProvider: new FixedTimeProvider(now))
            .Allocate(_mpiId, [item], 100).Allocations.Should().ContainSingle().Subject;

        allocation.Id.Should().NotBeEmpty();
        allocation.MealPlanIngredientId.Should().Be(_mpiId);
        allocation.AllocatedAt.Should().Be(now.UtcDateTime);
        allocation.AllocatedAt.Kind.Should().Be(DateTimeKind.Utc);
    }

    [Fact]
    public void Allocate_MultipleItems_FollowsExpirationWithUndatedLast()
    {
        var undated = Item(100);
        var later = Item(100, Later);
        var soon = Item(100, Soon);
        InventoryItem[] items = [undated, later, soon];

        var outcome = new FefoAllocator(items).Allocate(_mpiId, items, 250);

        Reserved(outcome).Should().Equal((soon.Id, 100), (later.Id, 100), (undated.Id, 50));
        outcome.ShortfallGrams.Should().Be(0);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void Allocate_SameExpiration_OrdersById(bool dated)
    {
        DateTime? expiration = dated ? Soon : null;
        var first = Item(100, expiration, Guid.Parse("00000000-0000-0000-0000-000000000001"));
        var second = Item(100, expiration, Guid.Parse("00000000-0000-0000-0000-000000000002"));

        foreach (var items in new InventoryItem[][] { [first, second], [second, first] })
        {
            var outcome = new FefoAllocator(items).Allocate(_mpiId, items, 150);

            Reserved(outcome).Should().Equal((first.Id, 100), (second.Id, 50));
        }
    }

    [Fact]
    public void Allocate_ExistingAllocationsReduceFreeGrams()
    {
        var item = Item(500, Soon, null, 200, 100);

        var outcome = new FefoAllocator([item]).Allocate(_mpiId, [item], 300);

        Reserved(outcome).Should().Equal((item.Id, 200));
        outcome.ShortfallGrams.Should().Be(100);
    }

    [Fact]
    public void Allocate_IgnoredAllocationsDoNotReduceFreeGrams()
    {
        var item = Item(500, Soon, null, 200, 100);
        var ignored = new HashSet<Guid> { item.Allocations.First().Id };

        var outcome = new FefoAllocator([item], ignored).Allocate(_mpiId, [item], 500);

        Reserved(outcome).Should().Equal((item.Id, 400));
        outcome.ShortfallGrams.Should().Be(100);
    }

    [Fact]
    public void Allocate_SkipsFullyAndOverallocatedItems()
    {
        var full = Item(100, Soon, null, 100);
        var overallocated = Item(100, Soon, null, 150);
        var free = Item(100, Later);
        InventoryItem[] items = [full, overallocated, free];

        var outcome = new FefoAllocator(items).Allocate(_mpiId, items, 120);

        Reserved(outcome).Should().Equal((free.Id, 100));
        outcome.ShortfallGrams.Should().Be(20);
    }

    [Fact]
    public void Allocate_SecondCallSeesWhatFirstLeft()
    {
        var item = Item(500, Soon);
        var allocator = new FefoAllocator([item]);

        allocator.Allocate(_mpiId, [item], 300);
        var second = allocator.Allocate(Guid.NewGuid(), [item], 300);

        Reserved(second).Should().Equal((item.Id, 200));
        second.ShortfallGrams.Should().Be(100);
    }

    [Fact]
    public void Allocate_NoCandidates_ReturnsWholeAmountAsShortfall()
    {
        var outcome = new FefoAllocator([]).Allocate(_mpiId, [], 300);

        outcome.Allocations.Should().BeEmpty();
        outcome.ShortfallGrams.Should().Be(300);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-10)]
    public void Allocate_NothingNeeded_ReturnsEmptyOutcome(int needed)
    {
        var item = Item(500, Soon);

        var outcome = new FefoAllocator([item]).Allocate(_mpiId, [item], needed);

        outcome.Allocations.Should().BeEmpty();
        outcome.ShortfallGrams.Should().Be(0);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
