namespace WowStopwatcher.Core;

/// <summary>A stopwatch's total over one month (sum of its day totals).</summary>
/// <param name="StopwatchId">The stopwatch id.</param>
/// <param name="Name">The stopwatch name.</param>
/// <param name="Color">The stopwatch color.</param>
/// <param name="IsDeleted">True for a hidden stopwatch.</param>
/// <param name="Total">The stopwatch's time that month (always above zero).</param>
/// <param name="BarShare">This total divided by the largest per-stopwatch sum of any month of the year (0..1): the segment's share of the full bar width.</param>
public sealed record MonthStopwatchTotal(
    string StopwatchId,
    string Name,
    string Color,
    bool IsDeleted,
    TimeSpan Total,
    double BarShare);
