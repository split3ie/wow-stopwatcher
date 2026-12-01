namespace WowStopwatcher.Core;

/// <summary>Statistics of one year.</summary>
/// <param name="Year">The year.</param>
/// <param name="Months">One entry per month, newest month first.</param>
public sealed record YearStatistics(int Year, IReadOnlyList<MonthStatistics> Months);
