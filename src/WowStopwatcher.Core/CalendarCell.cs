namespace WowStopwatcher.Core;

/// <summary>One day cell of a calendar month grid.</summary>
/// <param name="Date">The date.</param>
/// <param name="IsInMonth">False for leading or trailing days of the adjacent months.</param>
public sealed record CalendarCell(DateOnly Date, bool IsInMonth);
