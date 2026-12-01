namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>What happened to the PDF when an invoice was marked as sent or pending.</summary>
public enum SentFileMoveOutcome
{
    /// <summary>Nothing to move: no folder is set, the file is missing or already in place.</summary>
    NotNeeded,

    /// <summary>The file was moved and its path stored.</summary>
    Moved,

    /// <summary>The target folder already has a file with that name; nothing was moved. Ask, then call <see cref="InvoicingService.ResolveFileClash"/>.</summary>
    Clash,

    /// <summary>The move failed (IO or permission); the file stayed where it was.</summary>
    Failed,
}
