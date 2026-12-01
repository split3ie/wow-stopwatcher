using WowStopwatcher.App.Shell;
using WowStopwatcher.Core.Invoicing;
using WowStopwatcher.Core.Localization;

namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>Shows what the user needs to know after the PDF was moved (or not) when an invoice was marked as sent or pending.</summary>
internal static class SentFileMoveHandler
{
    /// <summary>
    /// A failed move is reported as a warning through <paramref name="report"/>; a clash asks to replace the existing file or save under
    /// a numbered name (cancel leaves the PDF where it is). <paramref name="changed"/> runs after the file path changed later on.
    /// </summary>
    public static void Handle(
        SentFileMove move,
        InvoicingService service,
        IDialogService dialog,
        string companyId,
        InvoicePeriod period,
        Action<string, bool> report,
        Action changed)
    {
        switch (move.Outcome)
        {
            case SentFileMoveOutcome.Failed:
                report(Loc.T("invoicing.sentFile.moveFailed"), true);
                break;
            case SentFileMoveOutcome.Clash when move.TargetFolder is not null:
                dialog.ShowChoice(
                    Loc.T("invoicing.sentFile.clashTitle"),
                    Loc.T("invoicing.sentFile.clashBody", ("name", move.FileName ?? string.Empty)),
                    Loc.T("invoicing.sentFile.saveAs", ("name", move.NumberedName ?? string.Empty)),
                    () => Resolve(replace: false),
                    Loc.T("invoicing.sentFile.replace"),
                    () => Resolve(replace: true));
                break;
        }

        void Resolve(bool replace)
        {
            var folder = move.TargetFolder!;
            var result = service.ResolveFileClash(companyId, period, folder, replace);
            if (result.Outcome == SentFileMoveOutcome.Failed)
            {
                report(Loc.T("invoicing.sentFile.moveFailed"), true);
            }

            changed();
        }
    }
}
