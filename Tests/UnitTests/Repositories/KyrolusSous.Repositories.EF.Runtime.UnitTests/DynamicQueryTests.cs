using KyrolusSous.Repositories.EF.Abstractions.Dynamic;
using KyrolusSous.Repositories.EF.Runtime.Dynamic;
using Shouldly;
using Xunit;

namespace KyrolusSous.Repositories.EF.Runtime.UnitTests;

public sealed class DynamicQueryTests
{
    private sealed class Item
    {
        public int Id { get; set; }
        public string Title { get; set; } = string.Empty;
        public decimal Price { get; set; }
    }

    [Fact(DisplayName = "DynamicQueryExtensions: Applies dynamic string sort correctly")]
    public void ApplyDynamicSort_SortsAscendingAndDescending()
    {
        var items = new List<Item>
        {
            new() { Id = 1, Title = "B", Price = 20m },
            new() { Id = 2, Title = "A", Price = 30m },
            new() { Id = 3, Title = "C", Price = 10m }
        }.AsQueryable();

        var sortedByPriceDesc = items.ApplyDynamicSort("Price desc").ToList();
        sortedByPriceDesc[0].Price.ShouldBe(30m);
        sortedByPriceDesc[1].Price.ShouldBe(20m);
        sortedByPriceDesc[2].Price.ShouldBe(10m);

        var sortedByTitleAsc = items.ApplyDynamicSort("Title asc").ToList();
        sortedByTitleAsc[0].Title.ShouldBe("A");
        sortedByTitleAsc[1].Title.ShouldBe("B");
        sortedByTitleAsc[2].Title.ShouldBe("C");
    }

    [Fact(DisplayName = "DynamicQueryExtensions: Sort cache stays bounded under arbitrary expressions")]
    public void ApplyDynamicSort_BoundsSortCache()
    {
        var items = new List<Item>
        {
            new() { Id = 1, Title = "B", Price = 20m },
            new() { Id = 2, Title = "A", Price = 30m }
        }.AsQueryable();

        for (var i = 0; i < 1500; i++)
        {
            _ = items.ApplyDynamicSort($"NonExistentProp_{i} desc").ToList();
            _ = items.ApplyDynamicSort($"Price desc, NonExistentProp_{i} asc").ToList();
        }

        var cacheField = typeof(KyrolusDynamicQueryExtensions).GetField(
            "_sortCache",
            System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Static);
        cacheField.ShouldNotBeNull();
        var cache = cacheField.GetValue(null) as System.Collections.ICollection;
        cache.ShouldNotBeNull();
        cache.Count.ShouldBeLessThanOrEqualTo(1024);
    }

    [Fact(DisplayName = "DynamicQueryExtensions: Applies dynamic binary filter correctly")]
    public void ApplyDynamicFilter_FiltersByPredicate()
    {
        var items = new List<Item>
        {
            new() { Id = 1, Title = "Laptop", Price = 1000m },
            new() { Id = 2, Title = "Mouse", Price = 50m },
            new() { Id = 3, Title = "Keyboard", Price = 150m }
        }.AsQueryable();

        var expensive = items.ApplyDynamicFilter("Price", KyrolusFilterOperator.GreaterThan, 100m).ToList();
        expensive.Count.ShouldBe(2);

        var containsTop = items.ApplyDynamicFilter("Title", KyrolusFilterOperator.Contains, "top").ToList();
        containsTop.Count.ShouldBe(1);
        containsTop[0].Title.ShouldBe("Laptop");
    }

    [Fact(DisplayName = "Ef11QueryExtensions: FullJoinPairs preserves matched and unmatched rows from both sequences")]
    public void FullJoinPairs_PreservesBothSides()
    {
        var left = new List<Item>
        {
            new() { Id = 1, Title = "Laptop", Price = 1000m },
            new() { Id = 2, Title = "Mouse", Price = 50m }
        }.AsQueryable();

        var right = new List<(int ItemId, int Stock)>
        {
            (2, 15),
            (3, 40)
        }.AsQueryable();

        var joined = left.FullJoinPairs(right, i => i.Id, s => s.ItemId).ToList();

        joined.Count.ShouldBe(3);
        joined.ShouldContain(x => x.Outer != null && x.Outer.Id == 1 && x.Inner.ItemId == 0 && x.Inner.Stock == 0);
        joined.ShouldContain(x => x.Outer != null && x.Outer.Id == 2 && x.Inner.Stock == 15);
        joined.ShouldContain(x => x.Outer == null && x.Inner.ItemId == 3 && x.Inner.Stock == 40);

        var leftJoined = left.LeftJoinPairs(right, i => i.Id, s => s.ItemId).ToList();
        leftJoined.Count.ShouldBe(2);
        leftJoined.ShouldContain(x => x.Outer.Id == 1 && x.Inner.ItemId == 0);
        leftJoined.ShouldContain(x => x.Outer.Id == 2 && x.Inner.Stock == 15);

        var rightJoined = left.RightJoinPairs(right, i => i.Id, s => s.ItemId).ToList();
        rightJoined.Count.ShouldBe(2);
        rightJoined.ShouldContain(x => x.Outer != null && x.Outer.Id == 2 && x.Inner.Stock == 15);
        rightJoined.ShouldContain(x => x.Outer == null && x.Inner.ItemId == 3 && x.Inner.Stock == 40);
    }
}
