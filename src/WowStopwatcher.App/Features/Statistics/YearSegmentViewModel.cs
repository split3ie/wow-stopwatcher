using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using WowStopwatcher.Core;

namespace WowStopwatcher.App.Features.Statistics;

/// <summary>One stopwatch's colored segment of a month bar in the year view. Start and width are fractions of the track.</summary>
public sealed partial class YearSegmentViewModel : ObservableObject
{
    private string? _color;

    [ObservableProperty]
    private double _start;

    [ObservableProperty]
    private double _width;

    [ObservableProperty]
    private IBrush? _brush;

    [ObservableProperty]
    private string _tipText = string.Empty;

    internal void Update(MonthStopwatchTotal total, double start)
    {
        Start = start;
        Width = total.BarShare;
        if (_color != total.Color)
        {
            _color = total.Color;
            Brush = Avalonia.Media.Brush.Parse(total.Color);
        }

        TipText = $"{total.Name} · {TimeFormat.HoursMinutes(total.Total)}";
    }
}
