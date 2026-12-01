namespace WowStopwatcher.Core;

/// <summary>A calendar month.</summary>
/// <param name="Year">The year.</param>
/// <param name="Month">The month, 1..12.</param>
public readonly record struct YearMonth(int Year, int Month);
