using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WowStopwatcher.App.ViewModels;
using WowStopwatcher.Core;
using WowStopwatcher.Core.Localization;

namespace WowStopwatcher.App.Features.Statistics;

/// <summary>One month row of the year view: name, bar split per stopwatch and the total. Opens the month when clicked.</summary>
public sealed partial class YearMonthRowViewModel : ObservableObject
{
    private readonly StatisticsCalendarViewModel _calendar;

    public YearMonthRowViewModel(StatisticsCalendarViewModel calendar) => _calendar = calendar;

    public int Year { get; private set; }

    public int Month { get; private set; }

    public ObservableCollection<YearSegmentViewModel> Segments { get; } = [];

    [ObservableProperty]
    private string _name = string.Empty;

    [ObservableProperty]
    private string _openLabel = string.Empty;

    [ObservableProperty]
    private string _totalText = string.Empty;

    internal void Update(MonthStatistics month, CultureInfo culture)
    {
        Year = month.Year;
        Month = month.Month;
        Name = MonthNames.Of(culture, month.Month);
        OpenLabel = Loc.T("stats.cal.openMonth", ("month", Name));
        TotalText = TimeFormat.HoursMinutes(month.Total);

        CollectionSync.Resize(Segments, month.Stopwatches.Count, () => new YearSegmentViewModel());
        var start = 0.0;
        for (var i = 0; i < month.Stopwatches.Count; i++)
        {
            Segments[i].Update(month.Stopwatches[i], start);
            start += month.Stopwatches[i].BarShare;
        }
    }

    [RelayCommand]
    private void Open() => _calendar.OpenMonth(Year, Month);
}
