using System.Collections.ObjectModel;
using System.Globalization;
using Avalonia.Threading;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using WowStopwatcher.App.Shell;
using WowStopwatcher.App.ViewModels;
using WowStopwatcher.Core;
using WowStopwatcher.Core.Localization;

namespace WowStopwatcher.App.Features.Statistics;

/// <summary>The Statistics page: one card per logged day. Created fresh each time the page is opened.</summary>
public sealed partial class StatisticsViewModel : ObservableObject
{
    private static readonly TimeSpan RefreshInterval = TimeSpan.FromSeconds(1);

    private readonly IStopwatchState _state;
    private readonly IStopwatchMaintenance _maintenance;
    private readonly IStopwatchRepository _stopwatches;
    private readonly ISessionRepository _sessions;
    private readonly TimeProvider _time;
    private readonly IDialogService _dialog;
    private readonly IReadOnlyList<IStatisticsStopwatchAction> _actions;
    private readonly Dictionary<string, IReadOnlyList<IStatisticsStopwatchAction>> _actionsByStopwatch = [];
    private readonly DispatcherTimer _timer;
    private bool _expandedToday;
    private StatisticsResult? _result;
    private DateOnly _today;

    public StatisticsViewModel(
        IStopwatchState state,
        IStopwatchMaintenance maintenance,
        IStopwatchRepository stopwatches,
        ISessionRepository sessions,
        TimeProvider time,
        IDialogService dialog,
        IEnumerable<IStatisticsStopwatchAction> actions)
    {
        _state = state;
        _maintenance = maintenance;
        _stopwatches = stopwatches;
        _sessions = sessions;
        _time = time;
        _dialog = dialog;
        _actions = actions.ToList();

        _timer = new DispatcherTimer(RefreshInterval, DispatcherPriority.Normal, (_, _) => Reload());
        _today = _state.GetSnapshot().Today;
        Calendar = new StatisticsCalendarViewModel(_today, Loc.Culture.DateTimeFormat.FirstDayOfWeek, Loc.Culture);
        Calendar.ViewChanged += (_, _) => OnViewChanged();
        Reload();
    }

    public StatisticsCalendarViewModel Calendar { get; }

    /// <summary>Every logged day, newest first; the cards of the shown period are in <see cref="VisibleDays"/>.</summary>
    public ObservableCollection<DayViewModel> Days { get; } = [];

    /// <summary>The day cards of the shown month, or the single card of the shown day.</summary>
    public ObservableCollection<DayViewModel> VisibleDays { get; } = [];

    /// <summary>The month rows of the shown year, newest first.</summary>
    public ObservableCollection<YearMonthRowViewModel> YearRows { get; } = [];

    public bool IsYearMode => Calendar.IsYearMode;

    public bool IsMonthMode => Calendar.IsMonthMode;

    public bool IsDayMode => Calendar.IsDayMode;

    /// <summary>True when the shown period has something to show.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasNoContent))]
    private bool _hasContent;

    public bool HasNoContent => !HasContent;

    [ObservableProperty]
    private string _emptyText = string.Empty;

    public ObservableCollection<LegendItemViewModel> Legend { get; } = [];

    [ObservableProperty]
    private bool _hasDays;

    [ObservableProperty]
    private bool _isSelecting;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasSelection))]
    private int _selectedCount;

    public bool HasSelection => SelectedCount > 0;

    [ObservableProperty]
    private string _selectedText = Loc.T("stats.selected", ("count", 0));

    /// <summary>Called by the view while it is on screen: refreshes every second so today's bar grows.</summary>
    public void Start()
    {
        Reload();
        _timer.Start();
    }

    public void Stop() => _timer.Stop();

    internal void OnSelectionChanged()
    {
        SelectedCount = Days.Count(d => d.IsSelected);
        SelectedText = Loc.T("stats.selected", ("count", SelectedCount));
    }

    [RelayCommand]
    private void StartSelect() => IsSelecting = true;

    [RelayCommand]
    private void CancelSelect() => EndSelect();

    [RelayCommand]
    private void ClearAll()
    {
        var count = Days.Count;
        if (count == 0)
        {
            return;
        }

        _dialog.Show(
            Loc.T("stats.clearAll.title"),
            Loc.T("stats.clearAll.body", ("days", Loc.Plural("stats.days", count))),
            Loc.T("stats.clearAll"),
            () =>
            {
                _maintenance.ResetAllToday();
                _sessions.DeleteAll();
                EndSelect();
                Reload();
            });
    }

    [RelayCommand]
    private void ClearSelected()
    {
        var selected = Days.Where(d => d.IsSelected).Select(d => d.Date).ToList();
        if (selected.Count == 0)
        {
            return;
        }

        var snapshot = _state.GetSnapshot();
        var includesToday = selected.Contains(snapshot.Today);
        var stopsRunning = includesToday && snapshot.IsAnyRunning;
        var days = Loc.Plural("stats.selectedDays", selected.Count);
        var body = Loc.T(stopsRunning ? "stats.clearSelected.bodyStopsRunning" : "stats.clearSelected.body", ("days", days));
        var count = Loc.Plural("stats.days", selected.Count);

        _dialog.Show(Loc.T("stats.clearSelected.title", ("days", count)), body, Loc.T("stats.clearSelected.confirm", ("days", count)), () =>
        {
            var zone = _time.LocalTimeZone;
            var today = _state.GetSnapshot().Today;
            if (selected.Contains(today))
            {
                // The engine owns today's sessions and its cache, so it stops the running stopwatch and deletes them.
                _maintenance.ResetAllToday();
            }

            var others = selected.Where(d => d != today).ToList();
            if (others.Count > 0)
            {
                _sessions.DeleteForLocalDays(others, zone);
            }

            EndSelect();
            Reload();
        });
    }

    /// <summary>The actions that apply to a stopwatch; asked once per page, which is created fresh each time it is opened.</summary>
    internal IReadOnlyList<IStatisticsStopwatchAction> ActionsFor(string stopwatchId)
    {
        if (!_actionsByStopwatch.TryGetValue(stopwatchId, out var applicable))
        {
            applicable = _actions.Where(a => a.AppliesTo(stopwatchId)).ToList();
            _actionsByStopwatch[stopwatchId] = applicable;
        }

        return applicable;
    }

    /// <summary>Un-hides a stopwatch and refreshes the page so its row updates right away.</summary>
    internal void Restore(string id)
    {
        if (_maintenance.Restore(id))
        {
            Reload();
        }
    }

    private void EndSelect()
    {
        foreach (var day in Days)
        {
            day.IsSelected = false;
        }

        IsSelecting = false;
    }

    private void Reload()
    {
        var zone = _time.LocalTimeZone;
        var definitions = _stopwatches.GetAll(includeDeleted: true);

        IReadOnlyList<Session> sessions = [];
        var localDays = _sessions.GetLocalDays(zone);
        if (localDays.Count > 0)
        {
            var from = LocalDays.DayRangeUtc(localDays[^1], zone).StartUtc;
            var to = LocalDays.DayRangeUtc(localDays[0], zone).EndUtc;
            sessions = _sessions.GetInRange(from, to);
        }

        var result = DailyStatisticsBuilder.Build(sessions, definitions, _time.GetUtcNow(), zone, _stopwatches.GetGoalChanges(), _stopwatches.GetGoalResets());
        var today = _state.GetSnapshot().Today;
        var names = definitions.ToDictionary(d => d.Id, d => d.Name);

        _result = result;
        _today = today;
        UpdateLegend(definitions);
        UpdateDays(result, today, names);
        HasDays = Days.Count > 0;
        Calendar.Update(today, result.Days.Where(d => d.Total > TimeSpan.Zero || d.SessionCount > 0).Select(d => d.Date).ToHashSet());
        UpdateView();
        OnSelectionChanged();
    }

    private void OnViewChanged()
    {
        EndSelect();
        OnPropertyChanged(nameof(IsYearMode));
        OnPropertyChanged(nameof(IsMonthMode));
        OnPropertyChanged(nameof(IsDayMode));
        UpdateView();
        OnSelectionChanged();
    }

    /// <summary>Fills the right-hand panel for the calendar's mode from the last loaded statistics.</summary>
    private void UpdateView()
    {
        if (_result is null)
        {
            return;
        }

        var culture = Loc.Culture;
        var year = Calendar.DisplayYear;
        var month = Calendar.DisplayMonth;
        string period;
        List<DayViewModel> visible = [];

        foreach (var day in Days)
        {
            day.AlwaysExpanded = Calendar.IsDayMode;
        }

        switch (Calendar.Mode)
        {
            case StatisticsViewMode.Year:
                var stats = YearStatisticsBuilder.Build(_result.Days, year, _today);
                CollectionSync.Resize(YearRows, stats.Months.Count, () => new YearMonthRowViewModel(Calendar));
                for (var i = 0; i < stats.Months.Count; i++)
                {
                    YearRows[i].Update(stats.Months[i], culture);
                }

                HasContent = stats.Months.Any(m => m.Stopwatches.Count > 0 || m.Total > TimeSpan.Zero);
                period = year.ToString(CultureInfo.InvariantCulture);
                break;
            case StatisticsViewMode.Day:
                var date = Calendar.SelectedDate;
                visible = Days.Where(d => d.Date == date).ToList();
                HasContent = visible.Count > 0;
                period = date.ToString(Loc.T("stats.format.dayWithYear"), culture);
                break;
            default:
                visible = Days.Where(d => d.Date.Year == year && d.Date.Month == month).ToList();
                HasContent = visible.Count > 0;
                period = $"{MonthNames.Of(culture, month)} {year.ToString(CultureInfo.InvariantCulture)}";
                break;
        }

        if (Calendar.Mode != StatisticsViewMode.Year)
        {
            YearRows.Clear();
        }

        SyncVisibleDays(visible);
        EmptyText = HasDays ? Loc.T("stats.emptyPeriod", ("period", period)) : Loc.T("stats.empty");
    }

    private void SyncVisibleDays(List<DayViewModel> target)
    {
        for (var i = VisibleDays.Count - 1; i >= 0; i--)
        {
            if (!target.Contains(VisibleDays[i]))
            {
                VisibleDays.RemoveAt(i);
            }
        }

        for (var i = 0; i < target.Count; i++)
        {
            var at = VisibleDays.IndexOf(target[i]);
            if (at < 0)
            {
                VisibleDays.Insert(i, target[i]);
            }
            else if (at != i)
            {
                VisibleDays.Move(at, i);
            }
        }
    }

    private void UpdateLegend(IReadOnlyList<StopwatchDefinition> definitions)
    {
        var active = definitions.Where(d => !d.IsDeleted).ToList();
        CollectionSync.Resize(Legend, active.Count, () => new LegendItemViewModel());
        for (var i = 0; i < active.Count; i++)
        {
            Legend[i].Update(active[i]);
            if (active[i].HasGoal)
            {
                Legend[i].Name = Loc.T("stats.legend.goal", ("name", Legend[i].Name), ("goal", TimeFormat.GoalLabel(active[i].Goal!.Value)));
            }
        }
    }

    private void UpdateDays(StatisticsResult result, DateOnly today, IReadOnlyDictionary<string, string> names)
    {
        for (var i = 0; i < result.Days.Count; i++)
        {
            var stats = result.Days[i];
            var current = -1;
            for (var j = i; j < Days.Count; j++)
            {
                if (Days[j].Date == stats.Date)
                {
                    current = j;
                    break;
                }
            }

            if (current < 0)
            {
                Days.Insert(i, new DayViewModel(this, stats.Date));
            }
            else if (current != i)
            {
                Days.Move(current, i);
            }

            Days[i].Update(stats, result, today, names, _time.LocalTimeZone);
        }

        while (Days.Count > result.Days.Count)
        {
            Days.RemoveAt(Days.Count - 1);
        }

        // Today's card starts expanded; after that the user's choice wins.
        if (!_expandedToday)
        {
            _expandedToday = true;
            var todayCard = Days.FirstOrDefault(d => d.Date == today);
            if (todayCard is not null)
            {
                todayCard.IsExpanded = true;
            }
        }
    }
}
