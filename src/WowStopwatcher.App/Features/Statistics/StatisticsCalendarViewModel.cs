using System.Collections.ObjectModel;
using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WowStopwatcher.App.ViewModels;
using WowStopwatcher.Core;

namespace WowStopwatcher.App.Features.Statistics;

/// <summary>
/// The calendar panel of the Statistics page: the shown year and month, the view mode (year, month or day)
/// and the selected day. <see cref="ViewChanged"/> fires when the right-hand panel must show something else;
/// in day mode, flipping the calendar does not fire it.
/// </summary>
public sealed partial class StatisticsCalendarViewModel : ObservableObject
{
    private readonly DayOfWeek _firstDayOfWeek;
    private readonly CultureInfo _culture;
    private DateOnly _today;
    private IReadOnlySet<DateOnly> _dataDays = new HashSet<DateOnly>();
    private StatisticsViewMode _mode = StatisticsViewMode.Month;
    private int _displayYear;
    private int _displayMonth;
    private DateOnly _selectedDate;

    public StatisticsCalendarViewModel(DateOnly today, DayOfWeek firstDayOfWeek, CultureInfo culture)
    {
        _today = today;
        _firstDayOfWeek = firstDayOfWeek;
        _culture = culture;
        _displayYear = today.Year;
        _displayMonth = today.Month;
        _selectedDate = today;

        for (var i = 0; i < 7; i++)
        {
            Weekdays.Add(culture.DateTimeFormat.ShortestDayNames[((int)firstDayOfWeek + i) % 7]);
        }

        RebuildCells();
    }

    /// <summary>Raised when the mode, the shown period (year and month modes) or the selected day changes.</summary>
    public event EventHandler? ViewChanged;

    public ObservableCollection<string> Weekdays { get; } = [];

    /// <summary>The cells of the shown month in weeks of 7, starting on the first day of the week.</summary>
    public ObservableCollection<CalendarDayViewModel> Cells { get; } = [];

    public StatisticsViewMode Mode
    {
        get => _mode;
        private set
        {
            if (SetProperty(ref _mode, value))
            {
                OnPropertyChanged(nameof(IsYearMode));
                OnPropertyChanged(nameof(IsMonthMode));
                OnPropertyChanged(nameof(IsDayMode));
            }
        }
    }

    public bool IsYearMode => Mode == StatisticsViewMode.Year;

    public bool IsMonthMode => Mode == StatisticsViewMode.Month;

    public bool IsDayMode => Mode == StatisticsViewMode.Day;

    /// <summary>The year shown in the calendar (and in year mode).</summary>
    public int DisplayYear
    {
        get => _displayYear;
        private set
        {
            if (SetProperty(ref _displayYear, value))
            {
                OnPropertyChanged(nameof(YearText));
            }
        }
    }

    /// <summary>The month shown in the calendar (and in month mode), 1..12.</summary>
    public int DisplayMonth
    {
        get => _displayMonth;
        private set
        {
            if (SetProperty(ref _displayMonth, value))
            {
                OnPropertyChanged(nameof(MonthText));
            }
        }
    }

    /// <summary>The day shown in day mode.</summary>
    public DateOnly SelectedDate => _selectedDate;

    public string YearText => DisplayYear.ToString(CultureInfo.InvariantCulture);

    public string MonthText => MonthNames.Of(_culture, DisplayMonth);

    public bool CanGoNextYear => StatisticsPeriod.CanGoNextYear(DisplayYear, _today);

    public bool CanGoNextMonth => StatisticsPeriod.CanGoNextMonth(DisplayYear, DisplayMonth, _today);

    /// <summary>Refreshes the current date and the days that have tracked time (called on every page refresh).</summary>
    public void Update(DateOnly today, IReadOnlySet<DateOnly> dataDays)
    {
        _today = today;
        _dataDays = dataDays;
        NotifyNavigation();
        RebuildCells();
    }

    /// <summary>Month mode of the given month (a month row of the year view).</summary>
    public void OpenMonth(int year, int month)
    {
        DisplayYear = year;
        DisplayMonth = month;
        NotifyNavigation();
        SelectMonth();
    }

    [RelayCommand]
    private void PreviousYear() => ShowPeriod(StatisticsPeriod.MoveYears(DisplayYear, DisplayMonth, -1, _today));

    [RelayCommand]
    private void NextYear()
    {
        if (CanGoNextYear)
        {
            ShowPeriod(StatisticsPeriod.MoveYears(DisplayYear, DisplayMonth, 1, _today));
        }
    }

    [RelayCommand]
    private void PreviousMonth() => ShowPeriod(StatisticsPeriod.PreviousMonth(DisplayYear, DisplayMonth));

    [RelayCommand]
    private void NextMonth()
    {
        if (CanGoNextMonth)
        {
            ShowPeriod(StatisticsPeriod.NextMonth(DisplayYear, DisplayMonth));
        }
    }

    /// <summary>Year mode of the shown year.</summary>
    [RelayCommand]
    private void SelectYear()
    {
        Mode = StatisticsViewMode.Year;
        RebuildCells();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    /// <summary>Month mode of the shown month.</summary>
    [RelayCommand]
    private void SelectMonth()
    {
        Mode = StatisticsViewMode.Month;
        RebuildCells();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    internal void SelectDay(CalendarDayViewModel cell)
    {
        _selectedDate = cell.Date;
        OnPropertyChanged(nameof(SelectedDate));
        Mode = StatisticsViewMode.Day;
        RebuildCells();
        ViewChanged?.Invoke(this, EventArgs.Empty);
    }

    private void ShowPeriod(YearMonth period)
    {
        DisplayYear = period.Year;
        DisplayMonth = period.Month;
        NotifyNavigation();
        RebuildCells();
        if (Mode != StatisticsViewMode.Day)
        {
            ViewChanged?.Invoke(this, EventArgs.Empty);
        }
    }

    private void NotifyNavigation()
    {
        OnPropertyChanged(nameof(CanGoNextYear));
        OnPropertyChanged(nameof(CanGoNextMonth));
    }

    private void RebuildCells()
    {
        var weeks = CalendarMonthGrid.Build(DisplayYear, DisplayMonth, _firstDayOfWeek);
        CollectionSync.Resize(Cells, weeks.Count * 7, () => new CalendarDayViewModel(this));
        var index = 0;
        foreach (var cell in weeks.SelectMany(w => w))
        {
            var hasData = _dataDays.Contains(cell.Date);
            Cells[index++].Update(
                cell,
                hasData,
                cell.Date == _today,
                hasData && cell.Date <= _today,
                Mode == StatisticsViewMode.Day && cell.Date == _selectedDate);
        }
    }
}
