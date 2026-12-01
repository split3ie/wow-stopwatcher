using System.Collections.ObjectModel;
using CommunityToolkit.Mvvm.ComponentModel;
using WowStopwatcher.Core.Invoicing;
using WowStopwatcher.Core.Localization;

namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>The invoices list of one company: a row per month and the actions to generate, open, mark and show details.</summary>
public sealed partial class InvoicesViewModel : ObservableObject
{
    private readonly InvoicingDependencies _d;
    private readonly string _companyId;
    private readonly Action<InvoicePeriod> _showDetails;
    private readonly Action? _numberChanged;
    private readonly IExchangeRateService _rates;
    private readonly CancellationTokenSource _cancel = new();
    private int _version;

    internal InvoicesViewModel(
        InvoicingDependencies dependencies,
        IExchangeRateService rates,
        string companyId,
        bool amountsHidden,
        Action<InvoicePeriod> showDetails,
        Action? numberChanged = null)
    {
        _numberChanged = numberChanged;
        _d = dependencies;
        _rates = rates;
        _companyId = companyId;
        _amountsHidden = amountsHidden;
        _showDetails = showDetails;
        Refresh();
        _ = LoadRatesAsync(++_version, _cancel.Token);
    }

    /// <summary>Today's rates for the USD line under the amounts; null until loaded or when unavailable.</summary>
    internal ExchangeRates? LoadedRates { get; private set; }

    /// <summary>Stops a rates request that is still running.</summary>
    internal void Cancel()
    {
        _version++;
        _cancel.Cancel();
    }

    private async Task LoadRatesAsync(int version, CancellationToken cancellationToken)
    {
        ExchangeRates? rates;
        try
        {
            rates = await Task.Run(() => _rates.GetRatesAsync(cancellationToken), cancellationToken);
        }
        catch (OperationCanceledException)
        {
            return;
        }

        _d.Dispatcher.Post(() =>
        {
            if (version != _version)
            {
                return;
            }

            LoadedRates = rates;
            foreach (var row in Rows)
            {
                row.RefreshUsd();
            }
        });
    }

    public ObservableCollection<InvoiceRowViewModel> Rows { get; } = [];

    public bool HasRows => Rows.Count > 0;

    [ObservableProperty]
    private bool _amountsHidden;

    [ObservableProperty]
    private bool _isBusy;

    [ObservableProperty]
    [NotifyPropertyChangedFor(nameof(HasStatus))]
    private string _statusText = string.Empty;

    [ObservableProperty]
    private bool _isStatusError;

    public bool HasStatus => StatusText.Length > 0;

    partial void OnAmountsHiddenChanged(bool value)
    {
        foreach (var row in Rows)
        {
            row.RefreshMask();
        }
    }

    internal void SetAmountsHidden(bool hidden) => AmountsHidden = hidden;

    internal string FormatDate(DateTimeOffset utc) => _d.Service.FormatLocalDate(utc);

    /// <summary>Reads the months again.</summary>
    public void Refresh()
    {
        Rows.Clear();
        try
        {
            foreach (var month in _d.Service.GetMonths(_companyId))
            {
                Rows.Add(new InvoiceRowViewModel(this, month));
            }
        }
        catch (InvalidOperationException)
        {
            // The company no longer exists; the page reloads its tabs.
        }

        OnPropertyChanged(nameof(HasRows));
    }

    private void Report(string text, bool isError)
    {
        StatusText = text;
        IsStatusError = isError;
    }

    internal void OpenFile(InvoiceRowViewModel row)
    {
        if (row.Data.Invoice?.FilePath is not { } path || !_d.Files.OpenFile(path))
        {
            Report(Loc.T("invoicing.list.openFailed"), true);
        }
    }

    internal void ShowInFolder(InvoiceRowViewModel row)
    {
        if (row.Data.Invoice?.FilePath is not { } path || !_d.Files.ShowInFolder(path))
        {
            Report(Loc.T("invoicing.list.openFailed"), true);
        }
    }

    /// <summary>Lets the user pick the PDF when the stored file is gone and stores it as the invoice's file.</summary>
    internal async Task FindFileAsync(InvoiceRowViewModel row)
    {
        var path = await _d.Picker.PickOpenFileAsync(Loc.T("invoicing.list.findFileTitle"), Loc.T("invoicing.list.findFileFilter"), ["pdf"]);
        if (path is not null && _d.Service.SetFilePath(_companyId, row.Period, path))
        {
            Report(string.Empty, false);
            Refresh();
        }
    }

    /// <summary>Opens the reported-hours editor of one row; any other open editor closes.</summary>
    internal void OpenReportedEditor(InvoiceRowViewModel row)
    {
        foreach (var other in Rows.Where(r => r != row))
        {
            other.EndReportedEdit();
        }

        row.BeginReportedEdit();
    }

    /// <summary>Saves (or with null clears) the reported time of a month and reads the list again.</summary>
    internal void SaveReported(InvoiceRowViewModel row, int? minutes)
    {
        if (_d.Service.SetReportedMinutes(_companyId, row.Period, minutes))
        {
            Report(string.Empty, false);
        }
        else
        {
            Report(Loc.T(row.IsFrozen ? "invoicing.details.error.sent" : "invoicing.details.error.failed"), true);
        }

        Refresh();
    }

    internal void ShowDetails(InvoiceRowViewModel row) => _showDetails(row.Period);

    /// <summary>Warns about unallocated time, picks the destination and makes the PDF.</summary>
    internal async Task GenerateAsync(InvoiceRowViewModel row)
    {
        if (IsBusy)
        {
            return;
        }

        if (row.HasUnallocated)
        {
            _d.Dialog.Show(
                Loc.T("invoicing.generate.unallocatedTitle"),
                Loc.T("invoicing.generate.unallocatedBody", ("time", InvoicingFormat.Duration(row.Data.UnallocatedMinutes))),
                Loc.T("invoicing.generate.anyway"),
                () => _ = ChooseDestinationAsync(row));
            return;
        }

        await ChooseDestinationAsync(row);
    }

    private async Task ChooseDestinationAsync(InvoiceRowViewModel row)
    {
        if (_d.Companies.Get(_companyId) is not { } company)
        {
            return;
        }

        string suggested;
        try
        {
            suggested = _d.Service.SuggestFileName(_companyId, row.Period);
        }
        catch (InvalidOperationException)
        {
            return;
        }

        if (company.AskDestination)
        {
            // The system dialog asks before replacing an existing file.
            var picked = await _d.Picker.PickSaveFileAsync(Loc.T("invoicing.generate.saveTitle"), suggested, "pdf");
            if (picked is not null)
            {
                await RunGenerateAsync(row, picked);
            }

            return;
        }

        if (string.IsNullOrWhiteSpace(company.OutputFolder))
        {
            Report(Loc.T("invoicing.generate.noFolder"), true);
            return;
        }

        var path = Path.Combine(company.OutputFolder, suggested);
        if (File.Exists(path))
        {
            _d.Dialog.Show(
                Loc.T("invoicing.generate.replaceTitle"),
                Loc.T("invoicing.generate.replaceBody", ("name", suggested)),
                Loc.T("invoicing.generate.replace"),
                () => _ = RunGenerateAsync(row, path));
            return;
        }

        await RunGenerateAsync(row, path);
    }

    private async Task RunGenerateAsync(InvoiceRowViewModel row, string path)
    {
        IsBusy = true;
        Report(string.Empty, false);
        try
        {
            var result = await Task.Run(() => _d.Service.GenerateAsync(_companyId, row.Period, path, CancellationToken.None));
            switch (result.Outcome)
            {
                case GenerateOutcome.Generated:
                    Report(Loc.T("invoicing.generate.done", ("name", Path.GetFileName(result.FilePath ?? path))), false);
                    break;
                case GenerateOutcome.Blocked:
                    Report(InvoicingMessages.Blocks(result.Blocks ?? []), true);
                    break;
                case GenerateOutcome.NothingAllocated:
                    Report(Loc.T("invoicing.generate.nothing"), true);
                    break;
                case GenerateOutcome.FileInUse:
                    Report(Loc.T("invoicing.generate.inUse"), true);
                    break;
                default:
                    Report(InvoicingMessages.Pdf(result.PdfError, result.Detail), true);
                    break;
            }
        }
        catch (InvalidOperationException ex)
        {
            Report(ex.Message, true);
        }
        finally
        {
            IsBusy = false;
            Refresh();
        }
    }

    /// <summary>Marks the invoice as sent (asking first when it changed since the file was made) or as pending again.</summary>
    internal void ToggleSent(InvoiceRowViewModel row)
    {
        if (row.IsPaid)
        {
            return;
        }

        if (row.IsSent)
        {
            if (_d.Service.MarkPending(_companyId, row.Period, out var back))
            {
                Report(Loc.T("invoicing.mark.pendingDone"), false);
                SentFileMoveHandler.Handle(back, _d.Service, _d.Dialog, _companyId, row.Period, Report, Refresh);
            }

            Refresh();
            return;
        }

        MarkSent(row, confirmChanged: false);
    }

    /// <summary>Marks a sent invoice as paid, or a paid one as sent again.</summary>
    internal void TogglePaid(InvoiceRowViewModel row)
    {
        if (row.IsPaid)
        {
            if (_d.Service.MarkUnpaid(_companyId, row.Period))
            {
                Report(Loc.T("invoicing.mark.unpaidDone"), false);
            }
        }
        else if (row.IsSent && _d.Service.MarkPaid(_companyId, row.Period))
        {
            Report(Loc.T("invoicing.mark.paidDone"), false);
        }

        Refresh();
    }

    private void MarkSent(InvoiceRowViewModel row, bool confirmChanged)
    {
        switch (_d.Service.MarkSent(_companyId, row.Period, confirmChanged, out var move))
        {
            case MarkSentResult.ChangedSinceGeneration:
                _d.Dialog.Show(
                    Loc.T("invoicing.mark.changedTitle"),
                    Loc.T("invoicing.mark.changedBody"),
                    Loc.T("invoicing.mark.changedConfirm"),
                    () => MarkSent(row, confirmChanged: true));
                return;
            case MarkSentResult.Sent:
                Report(Loc.T("invoicing.mark.sentDone"), false);
                SentFileMoveHandler.Handle(move, _d.Service, _d.Dialog, _companyId, row.Period, Report, Refresh);
                _numberChanged?.Invoke();
                break;
        }

        Refresh();
    }
}
