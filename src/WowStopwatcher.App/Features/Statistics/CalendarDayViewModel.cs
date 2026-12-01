using System.Globalization;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WowStopwatcher.Core;

namespace WowStopwatcher.App.Features.Statistics;

/// <summary>One day cell of the Statistics calendar.</summary>
public sealed partial class CalendarDayViewModel : ObservableObject
{
    private readonly StatisticsCalendarViewModel _owner;

    public CalendarDayViewModel(StatisticsCalendarViewModel owner) => _owner = owner;

    public DateOnly Date { get; private set; }

    /// <summary>The day number, empty for days of the adjacent months.</summary>
    [ObservableProperty]
    private string _text = string.Empty;

    [ObservableProperty]
    private bool _isInMonth;

    [ObservableProperty]
    private bool _hasData;

    [ObservableProperty]
    private bool _isToday;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>Only days of the shown month with tracked time can be opened.</summary>
    [ObservableProperty]
    private bool _canSelect;

    internal void Update(CalendarCell cell, bool hasData, bool isToday, bool canSelect, bool isSelected)
    {
        Date = cell.Date;
        IsInMonth = cell.IsInMonth;
        Text = cell.IsInMonth ? cell.Date.Day.ToString(CultureInfo.InvariantCulture) : string.Empty;
        HasData = cell.IsInMonth && hasData;
        IsToday = cell.IsInMonth && isToday;
        CanSelect = cell.IsInMonth && canSelect;
        IsSelected = cell.IsInMonth && isSelected;
    }

    [RelayCommand]
    private void Select()
    {
        if (CanSelect)
        {
            _owner.SelectDay(this);
        }
    }
}
