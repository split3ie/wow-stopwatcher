using System.Globalization;

namespace WowStopwatcher.App.Features.Statistics;

/// <summary>Standalone month names for the Statistics calendar and year rows.</summary>
internal static class MonthNames
{
    /// <summary>The name of a month (1..12) in the culture, first letter upper case.</summary>
    public static string Of(CultureInfo culture, int month)
    {
        var name = culture.DateTimeFormat.MonthNames[month - 1];
        return name.Length == 0 ? name : char.ToUpper(name[0], culture) + name[1..];
    }
}
