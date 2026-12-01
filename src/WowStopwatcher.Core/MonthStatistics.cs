namespace WowStopwatcher.Core;

/// <summary>Statistics of one month of a year summary.</summary>
/// <param name="Year">The year.</param>
/// <param name="Month">The month, 1..12.</param>
/// <param name="Total">Sum of the days' wall-clock totals (overlaps count once per day).</param>
/// <param name="SessionCount">Number of sessions that month.</param>
/// <param name="Stopwatches">Per-stopwatch totals (only stopwatches with time), ordered by first appearance from the month's first day on.</param>
/// <param name="BarShare">The sum of the stopwatch totals divided by the largest such sum among the year's months (0..1; 0 when all are zero).</param>
public sealed record MonthStatistics(
    int Year,
    int Month,
    TimeSpan Total,
    int SessionCount,
    IReadOnlyList<MonthStopwatchTotal> Stopwatches,
    double BarShare);
