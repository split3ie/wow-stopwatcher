namespace WowStopwatcher.Core;

/// <summary>Lays out a month as full weeks for a calendar view.</summary>
public static class CalendarMonthGrid
{
    /// <summary>Builds the weeks of a month: 4 to 6 rows of 7 cells, starting on <paramref name="firstDayOfWeek"/>.</summary>
    public static IReadOnlyList<IReadOnlyList<CalendarCell>> Build(int year, int month, DayOfWeek firstDayOfWeek)
    {
        var first = new DateOnly(year, month, 1);
        var last = new DateOnly(year, month, DateTime.DaysInMonth(year, month));
        var lead = ((int)first.DayOfWeek - (int)firstDayOfWeek + 7) % 7;
        var start = first.AddDays(-lead);
        var end = last.AddDays(6 - ((int)last.DayOfWeek - (int)firstDayOfWeek + 7) % 7);

        var weeks = new List<IReadOnlyList<CalendarCell>>();
        for (var weekStart = start; weekStart <= end; weekStart = weekStart.AddDays(7))
        {
            weeks.Add(Enumerable.Range(0, 7)
                .Select(i => weekStart.AddDays(i))
                .Select(d => new CalendarCell(d, d.Year == year && d.Month == month))
                .ToList());
        }
        return weeks;
    }
}
