using System.Globalization;
using WowStopwatcher.App.Features.Statistics;

namespace WowStopwatcher.App.Tests;

public sealed class StatisticsCalendarViewModelTests
{
    private static readonly DateOnly Today = new(2026, 11, 15);

    private static StatisticsCalendarViewModel Create(params DateOnly[] dataDays)
    {
        var calendar = new StatisticsCalendarViewModel(Today, DayOfWeek.Monday, CultureInfo.GetCultureInfo("en-US"));
        calendar.Update(Today, dataDays.ToHashSet());
        return calendar;
    }

    [Fact]
    public void Opens_in_month_mode_of_the_current_month()
    {
        var calendar = Create();

        Assert.Equal(StatisticsViewMode.Month, calendar.Mode);
        Assert.Equal(2026, calendar.DisplayYear);
        Assert.Equal(11, calendar.DisplayMonth);
        Assert.Equal("November", calendar.MonthText);
        Assert.Equal("2026", calendar.YearText);
        Assert.Equal(7, calendar.Weekdays.Count);
        Assert.Equal(0, calendar.Cells.Count % 7);
    }

    [Fact]
    public void Year_and_month_buttons_switch_modes()
    {
        var calendar = Create();
        var changes = 0;
        calendar.ViewChanged += (_, _) => changes++;

        calendar.SelectYearCommand.Execute(null);
        Assert.Equal(StatisticsViewMode.Year, calendar.Mode);

        calendar.SelectMonthCommand.Execute(null);
        Assert.Equal(StatisticsViewMode.Month, calendar.Mode);
        Assert.Equal(2, changes);
    }

    [Fact]
    public void Clicking_a_day_with_data_opens_day_mode()
    {
        var day = new DateOnly(2026, 11, 3);
        var calendar = Create(day);

        var cell = calendar.Cells.Single(c => c.Date == day && c.IsInMonth);
        Assert.True(cell.HasData);
        cell.SelectCommand.Execute(null);

        Assert.Equal(StatisticsViewMode.Day, calendar.Mode);
        Assert.Equal(day, calendar.SelectedDate);
        Assert.True(calendar.Cells.Single(c => c.Date == day && c.IsInMonth).IsSelected);
    }

    [Fact]
    public void Days_without_data_and_days_outside_the_month_cannot_be_opened()
    {
        var calendar = Create(new DateOnly(2026, 11, 3));
        var changes = 0;
        calendar.ViewChanged += (_, _) => changes++;

        var empty = calendar.Cells.Single(c => c.Date == new DateOnly(2026, 11, 4));
        Assert.False(empty.CanSelect);
        empty.SelectCommand.Execute(null);

        var outside = calendar.Cells.First(c => !c.IsInMonth);
        Assert.False(outside.CanSelect);
        outside.SelectCommand.Execute(null);

        Assert.Equal(StatisticsViewMode.Month, calendar.Mode);
        Assert.Equal(0, changes);
    }

    [Fact]
    public void Today_is_marked()
    {
        var calendar = Create();

        Assert.True(calendar.Cells.Single(c => c.Date == Today).IsToday);
        Assert.Single(calendar.Cells, c => c.IsToday);
    }

    [Fact]
    public void Month_arrows_roll_over_the_year_and_next_stops_at_the_current_month()
    {
        var calendar = Create();

        Assert.False(calendar.CanGoNextMonth);
        calendar.NextMonthCommand.Execute(null);
        Assert.Equal(11, calendar.DisplayMonth);

        for (var i = 0; i < 10; i++)
        {
            calendar.PreviousMonthCommand.Execute(null);
        }

        Assert.Equal((2026, 1), (calendar.DisplayYear, calendar.DisplayMonth));
        calendar.PreviousMonthCommand.Execute(null);
        Assert.Equal((2025, 12), (calendar.DisplayYear, calendar.DisplayMonth));
        Assert.True(calendar.CanGoNextMonth);

        calendar.NextMonthCommand.Execute(null);
        Assert.Equal((2026, 1), (calendar.DisplayYear, calendar.DisplayMonth));
    }

    [Fact]
    public void Year_arrows_keep_the_month_and_clamp_the_future()
    {
        var calendar = Create();

        Assert.False(calendar.CanGoNextYear);
        calendar.PreviousYearCommand.Execute(null);
        Assert.Equal((2025, 11), (calendar.DisplayYear, calendar.DisplayMonth));
        Assert.True(calendar.CanGoNextYear);

        calendar.PreviousMonthCommand.Execute(null);
        calendar.PreviousMonthCommand.Execute(null);
        Assert.Equal(9, calendar.DisplayMonth);
        calendar.NextYearCommand.Execute(null);
        Assert.Equal((2026, 9), (calendar.DisplayYear, calendar.DisplayMonth));
    }

    [Fact]
    public void Year_arrows_in_year_mode_change_the_viewed_year()
    {
        var calendar = Create();
        calendar.SelectYearCommand.Execute(null);
        var changes = 0;
        calendar.ViewChanged += (_, _) => changes++;

        calendar.PreviousYearCommand.Execute(null);

        Assert.Equal(StatisticsViewMode.Year, calendar.Mode);
        Assert.Equal(2025, calendar.DisplayYear);
        Assert.Equal(1, changes);
    }

    [Fact]
    public void Flipping_the_calendar_in_day_mode_keeps_the_selected_day()
    {
        var day = new DateOnly(2026, 11, 3);
        var calendar = Create(day);
        calendar.Cells.Single(c => c.Date == day && c.IsInMonth).SelectCommand.Execute(null);
        var changes = 0;
        calendar.ViewChanged += (_, _) => changes++;

        calendar.PreviousMonthCommand.Execute(null);
        calendar.PreviousYearCommand.Execute(null);

        Assert.Equal(StatisticsViewMode.Day, calendar.Mode);
        Assert.Equal(day, calendar.SelectedDate);
        Assert.Equal((2025, 10), (calendar.DisplayYear, calendar.DisplayMonth));
        Assert.Equal(0, changes);
        Assert.DoesNotContain(calendar.Cells, c => c.IsSelected);
    }

    [Fact]
    public void Opening_a_month_row_shows_that_month()
    {
        var calendar = Create();
        calendar.SelectYearCommand.Execute(null);
        calendar.PreviousYearCommand.Execute(null);

        calendar.OpenMonth(2025, 3);

        Assert.Equal(StatisticsViewMode.Month, calendar.Mode);
        Assert.Equal((2025, 3), (calendar.DisplayYear, calendar.DisplayMonth));
    }
}
