namespace WowStopwatcher.Core.Tests;

public class CalendarMonthGridTests
{
    [Fact]
    public void MondayStart_PadsWithAdjacentDays()
    {
        // March 2026 starts on a Sunday and ends on a Tuesday.
        var weeks = CalendarMonthGrid.Build(2026, 3, DayOfWeek.Monday);
        Assert.Equal(new DateOnly(2026, 2, 23), weeks[0][0].Date);
        Assert.False(weeks[0][0].IsInMonth);
        Assert.Equal(new DateOnly(2026, 3, 1), weeks[0][6].Date);
        Assert.True(weeks[0][6].IsInMonth);
        Assert.Equal(new DateOnly(2026, 4, 5), weeks[^1][6].Date);
        Assert.All(weeks, w => Assert.Equal(7, w.Count));
        Assert.All(weeks, w => Assert.Equal(DayOfWeek.Monday, w[0].Date.DayOfWeek));
    }

    [Fact]
    public void SundayStart_BeginsOnSunday()
    {
        var weeks = CalendarMonthGrid.Build(2026, 3, DayOfWeek.Sunday);
        Assert.Equal(new DateOnly(2026, 3, 1), weeks[0][0].Date);
        Assert.True(weeks[0][0].IsInMonth);
        Assert.Equal(DayOfWeek.Saturday, weeks[^1][6].Date.DayOfWeek);
    }

    [Fact]
    public void MonthStartingOnFirstDayOfWeek_HasNoLeadingDays()
    {
        // February 2027 starts on a Monday and has 28 days: exactly 4 rows.
        var weeks = CalendarMonthGrid.Build(2027, 2, DayOfWeek.Monday);
        Assert.Equal(4, weeks.Count);
        Assert.All(weeks.SelectMany(w => w), c => Assert.True(c.IsInMonth));
    }

    [Fact]
    public void LeapFebruary_HasTwentyNineDaysInMonth()
    {
        var weeks = CalendarMonthGrid.Build(2024, 2, DayOfWeek.Monday);
        Assert.Equal(29, weeks.SelectMany(w => w).Count(c => c.IsInMonth));
        Assert.Equal(28, CalendarMonthGrid.Build(2025, 2, DayOfWeek.Monday).SelectMany(w => w).Count(c => c.IsInMonth));
    }

    [Fact]
    public void LongMonth_NeedsSixRows()
    {
        // March 2026 with Sunday start would be 5 rows; August 2026 starts on Saturday with 31 days: 6 rows (Sunday start).
        var weeks = CalendarMonthGrid.Build(2026, 8, DayOfWeek.Sunday);
        Assert.Equal(6, weeks.Count);
    }

    [Fact]
    public void CellsAreConsecutiveDays()
    {
        var dates = CalendarMonthGrid.Build(2026, 12, DayOfWeek.Monday).SelectMany(w => w).Select(c => c.Date).ToList();
        for (var i = 1; i < dates.Count; i++)
            Assert.Equal(dates[i - 1].AddDays(1), dates[i]);
    }
}
