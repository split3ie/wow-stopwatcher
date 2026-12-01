namespace WowStopwatcher.App.Features.Statistics;

/// <summary>What the right-hand panel of the Statistics page shows.</summary>
public enum StatisticsViewMode
{
    /// <summary>One bar row per month of a year.</summary>
    Year,

    /// <summary>The day cards of one month (the default).</summary>
    Month,

    /// <summary>One expanded day card.</summary>
    Day,
}
