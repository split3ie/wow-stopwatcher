namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>Which inline form of the invoice details toolbar is open.</summary>
public enum InvoiceDetailsFormKind
{
    /// <summary>No form.</summary>
    None,

    /// <summary>Split the selected line into two.</summary>
    Split,

    /// <summary>Set a new time for the selected line.</summary>
    Adjust,

    /// <summary>Add a custom time line to a day of the month.</summary>
    Add,

    /// <summary>Merge selected lines of neighbouring days into one line on a chosen day.</summary>
    MergeDays,

    /// <summary>Add part of a day's untracked drift as a new line, with a note.</summary>
    AddDrift,
}
