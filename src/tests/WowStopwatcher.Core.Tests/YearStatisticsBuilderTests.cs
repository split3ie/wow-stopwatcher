namespace WowStopwatcher.Core.Tests;

public class YearStatisticsBuilderTests
{
    private static DayStatistics Day(DateOnly date, TimeSpan wall, int sessions, params (string Id, int Minutes, bool Deleted)[] totals) =>
        new(date, [],
            totals.Select(t => new DayStopwatchTotal(t.Id, t.Id.ToUpperInvariant(), "#" + t.Id, t.Deleted, TimeSpan.FromMinutes(t.Minutes), 0, null, false)).ToList(),
            0, 0, sessions, wall);

    private static DayStatistics Day(int y, int m, int d, int wallMinutes, params (string Id, int Minutes, bool Deleted)[] totals) =>
        Day(new DateOnly(y, m, d), TimeSpan.FromMinutes(wallMinutes), totals.Length, totals);

    [Fact]
    public void CurrentYear_OmitsFutureMonths_NewestFirst()
    {
        var result = YearStatisticsBuilder.Build([], 2026, new DateOnly(2026, 3, 15));
        Assert.Equal([3, 2, 1], result.Months.Select(m => m.Month));
    }

    [Fact]
    public void PastYear_HasTwelveMonths()
    {
        var result = YearStatisticsBuilder.Build([], 2025, new DateOnly(2026, 3, 15));
        Assert.Equal(12, result.Months.Count);
        Assert.Equal(12, result.Months[0].Month);
        Assert.Equal(1, result.Months[^1].Month);
    }

    [Fact]
    public void FutureYear_IsEmpty()
    {
        Assert.Empty(YearStatisticsBuilder.Build([], 2027, new DateOnly(2026, 3, 15)).Months);
    }

    [Fact]
    public void EmptyMonths_HaveZeroTotalsAndNoSegments()
    {
        var m = YearStatisticsBuilder.Build([], 2025, new DateOnly(2026, 3, 15)).Months[0];
        Assert.Equal(TimeSpan.Zero, m.Total);
        Assert.Equal(0, m.SessionCount);
        Assert.Empty(m.Stopwatches);
        Assert.Equal(0, m.BarShare);
    }

    [Fact]
    public void SumsDaysAndStopwatchesPerMonth()
    {
        var days = new[]
        {
            Day(2026, 2, 1, 60, ("a", 60, false)),
            Day(2026, 2, 2, 90, ("b", 30, false), ("a", 60, false)),
            Day(2026, 1, 5, 30, ("a", 30, false)),
        };
        var result = YearStatisticsBuilder.Build(days, 2026, new DateOnly(2026, 3, 15));
        var feb = result.Months.Single(m => m.Month == 2);
        Assert.Equal(TimeSpan.FromMinutes(150), feb.Total);
        Assert.Equal(3, feb.SessionCount);
        Assert.Equal(["a", "b"], feb.Stopwatches.Select(s => s.StopwatchId));
        Assert.Equal([TimeSpan.FromMinutes(120), TimeSpan.FromMinutes(30)], feb.Stopwatches.Select(s => s.Total));
    }

    [Fact]
    public void BarShares_AreRelativeToBusiestMonth()
    {
        var days = new[]
        {
            Day(2026, 1, 1, 200, ("a", 100, false), ("b", 100, false)),
            Day(2026, 2, 1, 100, ("a", 100, false)),
        };
        var result = YearStatisticsBuilder.Build(days, 2026, new DateOnly(2026, 3, 15));
        var jan = result.Months.Single(m => m.Month == 1);
        var feb = result.Months.Single(m => m.Month == 2);
        var mar = result.Months.Single(m => m.Month == 3);
        Assert.Equal(1.0, jan.BarShare);
        Assert.Equal([0.5, 0.5], jan.Stopwatches.Select(s => s.BarShare));
        Assert.Equal(0.5, feb.BarShare);
        Assert.Equal([0.5], feb.Stopwatches.Select(s => s.BarShare));
        Assert.Equal(0, mar.BarShare);
    }

    [Fact]
    public void OverlappingStopwatches_SumAboveWallClock()
    {
        var days = new[] { Day(2026, 1, 1, 60, ("a", 60, false), ("b", 60, false)) };
        var jan = YearStatisticsBuilder.Build(days, 2026, new DateOnly(2026, 1, 20)).Months.Single();
        Assert.Equal(TimeSpan.FromMinutes(60), jan.Total);
        Assert.Equal(TimeSpan.FromMinutes(120), TimeSpan.FromTicks(jan.Stopwatches.Sum(s => s.Total.Ticks)));
        Assert.Equal(1.0, jan.BarShare);
    }

    [Fact]
    public void DeletedStopwatches_AreStillCounted()
    {
        var days = new[] { Day(2026, 1, 1, 60, ("a", 60, true)) };
        var jan = YearStatisticsBuilder.Build(days, 2026, new DateOnly(2026, 1, 20)).Months.Single();
        var sw = Assert.Single(jan.Stopwatches);
        Assert.True(sw.IsDeleted);
        Assert.Equal(TimeSpan.FromMinutes(60), sw.Total);
    }

    [Fact]
    public void ZeroTimeStopwatches_AreOmitted()
    {
        var days = new[] { Day(2026, 1, 1, 60, ("a", 60, false), ("b", 0, false)) };
        var jan = YearStatisticsBuilder.Build(days, 2026, new DateOnly(2026, 1, 20)).Months.Single();
        Assert.Equal(["a"], jan.Stopwatches.Select(s => s.StopwatchId));
    }

    [Fact]
    public void IgnoresDaysOfOtherYears()
    {
        var days = new[] { Day(2025, 1, 1, 60, ("a", 60, false)) };
        var jan = YearStatisticsBuilder.Build(days, 2026, new DateOnly(2026, 1, 20)).Months.Single();
        Assert.Equal(TimeSpan.Zero, jan.Total);
    }
}
