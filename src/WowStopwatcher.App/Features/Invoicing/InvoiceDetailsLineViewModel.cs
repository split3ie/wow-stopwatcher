using Avalonia.Media;
using CommunityToolkit.Mvvm.ComponentModel;
using WowStopwatcher.Core.Invoicing;
using WowStopwatcher.Core.Localization;

namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>One line of an invoice day: its stopwatch, time and an editable note and a logged flag. Only lines with a note or logged are billed.</summary>
public sealed partial class InvoiceDetailsLineViewModel : ObservableObject
{
    private readonly InvoiceDetailsViewModel _owner;
    private readonly string _dayLabel;
    private string? _appliedServiceId;

    internal InvoiceDetailsLineViewModel(
        InvoiceDetailsViewModel owner,
        InvoiceLine line,
        int index,
        string dayLabel,
        IBrush dotBrush,
        bool isEditable,
        IReadOnlyList<ServiceOption> serviceOptions)
    {
        _owner = owner;
        _dayLabel = dayLabel;
        Date = line.Date;
        Index = index;
        DotBrush = dotBrush;
        IsEditable = isEditable;
        IsCustom = line.IsCustom;
        NameText = line.IsCustom ? Loc.T("invoicing.details.custom") : line.IsMerged ? Loc.T("invoicing.details.merged") : line.Sources[0].StopwatchName;
        PartsText = SourceKey(line);
        LabelName = line.IsCustom ? NameText : PartsText;
        IsMerged = line.IsMerged;
        Minutes = line.Minutes;
        _timeText = InvoiceTimeText.Format(line.Minutes);
        _note = line.Note;
        _logged = line.Logged;
        ServiceOptions = serviceOptions;
        _selectedService = serviceOptions.FirstOrDefault(o => o.Id == line.ServiceId) ?? serviceOptions[0];
        _appliedServiceId = _selectedService.Id;
    }

    /// <summary>The service choices: "Default" first, then the company's services.</summary>
    public IReadOnlyList<ServiceOption> ServiceOptions { get; }

    /// <summary>The chosen service; "Default" (no id) when the line has none. Saved at once.</summary>
    [ObservableProperty]
    private ServiceOption? _selectedService;

    public string ServiceLabel => Loc.T("invoicing.details.serviceLabel", ("name", LabelName), ("day", _dayLabel));

    /// <summary>The day of the line.</summary>
    public DateOnly Date { get; }

    /// <summary>Position of the line within its day.</summary>
    public int Index { get; }

    public IBrush DotBrush { get; }

    public bool IsEditable { get; }

    public bool IsReadOnly => !IsEditable;

    public string NameText { get; }

    /// <summary>The stopwatches of a merged line, joined with " + ".</summary>
    public string PartsText { get; }

    public bool IsMerged { get; }

    /// <summary>True for a custom line (time added by hand, no stopwatch).</summary>
    public bool IsCustom { get; }

    /// <summary>The name used in accessibility labels.</summary>
    private string LabelName { get; }

    public int Minutes { get; private set; }

    public string SelectLabel => Loc.T("invoicing.details.selectLine", ("name", LabelName), ("time", TimeText), ("day", _dayLabel));

    public string LoggedLabel => Loc.T("invoicing.details.loggedLabel", ("name", LabelName), ("day", _dayLabel));

    public string NoteLabel => Loc.T("invoicing.details.noteLabel", ("name", LabelName), ("day", _dayLabel));

    [ObservableProperty]
    private string _timeText;

    /// <summary>The note as typed; saved a moment after the last change.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBilled), nameof(IsUnallocated))]
    private string _note;

    /// <summary>True when the time was saved to an external time tracker; saved at once.</summary>
    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(IsBilled), nameof(IsUnallocated))]
    private bool _logged;

    [ObservableProperty]
    private bool _isSelected;

    /// <summary>True when the line has a note or is logged, so it is in the invoice.</summary>
    public bool IsBilled => Logged || !string.IsNullOrWhiteSpace(Note);

    public bool IsUnallocated => !IsBilled;

    partial void OnNoteChanged(string value) => _owner.NoteEdited(this);

    partial void OnLoggedChanged(bool value) => _owner.LoggedEdited(this);

    partial void OnSelectedServiceChanged(ServiceOption? value)
    {
        // A null comes from the dropdown while its items load; an unchanged choice is not saved again.
        if (value is null || value.Id == _appliedServiceId)
        {
            return;
        }

        _appliedServiceId = value.Id;
        _owner.ServiceEdited(this);
    }

    partial void OnIsSelectedChanged(bool value) => _owner.SelectionChanged();

    /// <summary>True when the stored line has the same stopwatches, so the row can be updated in place.</summary>
    internal bool Matches(InvoiceLine line) => IsCustom == line.IsCustom && PartsText == SourceKey(line);

    private static string SourceKey(InvoiceLine line) => string.Join(" + ", line.Sources.Select(s => s.StopwatchName));

    internal void UpdateTime(int minutes)
    {
        Minutes = minutes;
        TimeText = InvoiceTimeText.Format(minutes);
        OnPropertyChanged(nameof(SelectLabel));
    }
}
