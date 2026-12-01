namespace WowStopwatcher.Core;

/// <summary>Navigation rules of the Statistics calendar: nothing after the current month can be shown.</summary>
public static class StatisticsPeriod
{
    /// <summary>True when the year after <paramref name="year"/> is not in the future.</summary>
    public static bool CanGoNextYear(int year, DateOnly today) => year < today.Year;

    /// <summary>True when the month after the given one is not in the future.</summary>
    public static bool CanGoNextMonth(int year, int month, DateOnly today) =>
        year < today.Year || (year == today.Year && month < today.Month);

    /// <summary>The month after the given one (December rolls over to January of the next year).</summary>
    public static YearMonth NextMonth(int year, int month) =>
        month == 12 ? new YearMonth(year + 1, 1) : new YearMonth(year, month + 1);

    /// <summary>The month before the given one (January rolls over to December of the previous year).</summary>
    public static YearMonth PreviousMonth(int year, int month) =>
        month == 1 ? new YearMonth(year - 1, 12) : new YearMonth(year, month - 1);

    /// <summary>Moves by whole years keeping the month; a result in the future is clamped to the current month.</summary>
    public static YearMonth MoveYears(int year, int month, int delta, DateOnly today)
    {
        var moved = new YearMonth(year + delta, month);
        var inFuture = moved.Year > today.Year || (moved.Year == today.Year && moved.Month > today.Month);
        return inFuture ? new YearMonth(today.Year, today.Month) : moved;
    }
}
