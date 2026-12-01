namespace WowStopwatcher.Core.Tests;

public class StatisticsPeriodTests
{
    private static readonly DateOnly Today = new(2026, 11, 20);

    [Theory]
    [InlineData(2025, true)]
    [InlineData(2026, false)]
    [InlineData(2027, false)]
    public void CanGoNextYear(int year, bool expected) =>
        Assert.Equal(expected, StatisticsPeriod.CanGoNextYear(year, Today));

    [Theory]
    [InlineData(2025, 12, true)]
    [InlineData(2026, 10, true)]
    [InlineData(2026, 11, false)]
    [InlineData(2026, 12, false)]
    [InlineData(2027, 1, false)]
    public void CanGoNextMonth(int year, int month, bool expected) =>
        Assert.Equal(expected, StatisticsPeriod.CanGoNextMonth(year, month, Today));

    [Fact]
    public void NextMonth_RollsOverYear()
    {
        Assert.Equal(new YearMonth(2026, 1), StatisticsPeriod.NextMonth(2025, 12));
        Assert.Equal(new YearMonth(2025, 6), StatisticsPeriod.NextMonth(2025, 5));
    }

    [Fact]
    public void PreviousMonth_RollsOverYear()
    {
        Assert.Equal(new YearMonth(2025, 12), StatisticsPeriod.PreviousMonth(2026, 1));
        Assert.Equal(new YearMonth(2025, 4), StatisticsPeriod.PreviousMonth(2025, 5));
    }

    [Fact]
    public void MoveYears_KeepsMonth()
    {
        Assert.Equal(new YearMonth(2025, 5), StatisticsPeriod.MoveYears(2024, 5, 1, Today));
        Assert.Equal(new YearMonth(2023, 5), StatisticsPeriod.MoveYears(2024, 5, -1, Today));
    }

    [Fact]
    public void MoveYears_ClampsFutureMonthToToday()
    {
        Assert.Equal(new YearMonth(2026, 11), StatisticsPeriod.MoveYears(2025, 12, 1, Today));
        Assert.Equal(new YearMonth(2026, 11), StatisticsPeriod.MoveYears(2025, 11, 1, Today));
        Assert.Equal(new YearMonth(2026, 10), StatisticsPeriod.MoveYears(2025, 10, 1, Today));
    }
}
