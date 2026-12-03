using System.Globalization;
using System.Text.Json;
using WowStopwatcher.Core;
using WowStopwatcher.Core.Invoicing;
using WowStopwatcher.Core.Localization;

namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>
/// The application layer of Invoicing: lists months and days, edits days, resolves placeholders, makes previews and files,
/// and marks invoices as sent or pending. Sessions are never changed. View models call this and format nothing themselves.
/// </summary>
public sealed class InvoicingService
{
    private const int PreviewCacheSize = 8;

    private readonly ICompanyRepository _companies;
    private readonly IInvoiceRepository _invoices;
    private readonly ISessionRepository _sessions;
    private readonly IStopwatchRepository _stopwatches;
    private readonly IScriptEvaluator _evaluator;
    private readonly DocxTemplateScanner _scanner;
    private readonly InvoicePdfBuilder _builder;
    private readonly InvoiceTemplateStore _templates;
    private readonly PdfPreviewRenderer _renderer;
    private readonly PdfConverterSelector _converter;
    private readonly TimeProvider _time;
    private readonly Dictionary<string, byte[]> _previewCache = [];
    private readonly object _previewLock = new();

    public InvoicingService(
        ICompanyRepository companies,
        IInvoiceRepository invoices,
        ISessionRepository sessions,
        IStopwatchRepository stopwatches,
        IScriptEvaluator evaluator,
        DocxTemplateScanner scanner,
        InvoicePdfBuilder builder,
        InvoiceTemplateStore templates,
        PdfPreviewRenderer renderer,
        PdfConverterSelector converter,
        TimeProvider time)
    {
        _companies = companies;
        _invoices = invoices;
        _sessions = sessions;
        _stopwatches = stopwatches;
        _evaluator = evaluator;
        _scanner = scanner;
        _builder = builder;
        _templates = templates;
        _renderer = renderer;
        _converter = converter;
        _time = time;
    }

    /// <summary>
    /// One row per month with billed time or an invoice row, newest first.
    /// </summary>
    public IReadOnlyList<InvoiceMonthRow> GetMonths(string companyId)
    {
        var company = Require(companyId);
        var zone = _time.LocalTimeZone;
        var current = InvoicePeriod.From(Today());
        var invoices = _invoices.GetForCompany(companyId).ToDictionary(i => i.Period);
        // A day's early hours can belong to the previous day's invoice day, so the month before each session day is listed too.
        var periods = _sessions.GetLocalDays(zone)
            .SelectMany(d => new[] { InvoicePeriod.From(d), InvoicePeriod.From(d.AddDays(-1)) })
            .Concat(invoices.Keys)
            .Distinct()
            .ToList();

        var rows = new List<InvoiceMonthRow>();
        foreach (var period in periods)
        {
            invoices.TryGetValue(period, out var invoice);
            var days = DaysFor(company, period, invoice);
            var billed = InvoiceBilling.BilledMinutes(days);
            var unallocated = InvoiceBilling.UnallocatedMinutes(days);
            if (billed == 0 && unallocated == 0 && invoice is null)
            {
                continue;
            }

            var snapshot = invoice?.Status.IsFrozen() == true ? ParseSnapshot(invoice.SnapshotJson) : null;
            var minutes = snapshot?.Minutes ?? InvoiceBilling.InvoicedMinutes(days, invoice?.ReportedMinutes);
            var amount = snapshot is not null ? snapshot.Amount : InvoiceMath.Amount(minutes, company.Rate);
            var status = invoice is null || (invoice.Status == InvoiceStatus.Pending && invoice.FilePath is null)
                ? InvoiceMonthStatus.Draft
                : invoice.Status switch { InvoiceStatus.Paid => InvoiceMonthStatus.Paid, InvoiceStatus.Sent => InvoiceMonthStatus.Sent, _ => InvoiceMonthStatus.Pending };
            var fileExists = invoice?.FilePath is { } path && File.Exists(path);
            rows.Add(new InvoiceMonthRow(period, invoice, minutes, unallocated, days.Sum(d => d.TrackedMinutes), invoice?.ReportedMinutes, amount, snapshot?.Currency ?? company.Currency, status, fileExists, period == current));
        }

        return rows.OrderByDescending(r => r.Period.Year).ThenByDescending(r => r.Period.Month).ToList();
    }

    /// <summary>
    /// The days of the invoice: pending shows live days combined with stored ones; sent shows only the stored days
    /// (their tracked time still comes from sessions, for display).
    /// </summary>
    public IReadOnlyList<InvoiceDay> GetDays(string companyId, InvoicePeriod period) =>
        DaysFor(Require(companyId), period, _invoices.Get(companyId, period));

    /// <summary>The lines of one day plus the time <paramref name="stopwatchId"/> was tracked that day and whether the invoice is sent.</summary>
    public InvoiceTimeDay GetStopwatchDay(string companyId, InvoicePeriod period, DateOnly date, string stopwatchId)
    {
        var company = Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        var lines = DaysFor(company, period, invoice).FirstOrDefault(d => d.Date == date)?.Lines ?? [];
        var tracked = LiveDays(company, period).FirstOrDefault(d => d.Date == date)?.Lines
            .Where(l => l.Sources.Count == 1 && l.Sources[0].StopwatchId == stopwatchId)
            .Sum(l => l.Minutes) ?? 0;
        return new InvoiceTimeDay(lines, tracked, invoice?.Status.IsFrozen() == true, invoice?.Status == InvoiceStatus.Paid ? invoice.PaidUtc : null);
    }

    /// <summary>A UTC moment as a local date in the app language, for example the paid date.</summary>
    public string FormatLocalDate(DateTimeOffset utc) => InvoicingFormat.LocalDate(utc, _time.LocalTimeZone);

    /// <summary>Billed, unallocated, tracked, reported and invoiced minutes and the amount of the invoice. Reported time, when set, replaces the billed minutes in the invoiced minutes and the amount.</summary>
    public InvoiceSummary GetSummary(string companyId, InvoicePeriod period)
    {
        var company = Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        var days = DaysFor(company, period, invoice);
        var billed = InvoiceBilling.BilledMinutes(days);
        var frozen = invoice?.Status.IsFrozen() == true ? ParseSnapshot(invoice.SnapshotJson) : null;
        var rate = frozen?.Rate ?? company.Rate;
        var invoiced = frozen?.Minutes ?? InvoiceBilling.InvoicedMinutes(days, invoice?.ReportedMinutes);
        return new InvoiceSummary(
            billed,
            InvoiceBilling.UnallocatedMinutes(days),
            days.Sum(d => d.TrackedMinutes),
            invoiced,
            invoice?.ReportedMinutes,
            InvoiceMath.Amount(invoiced, rate),
            rate,
            frozen?.Currency ?? company.Currency);
    }

    /// <summary>Income of the current month per company (not deleted), in each company's currency; companies with nothing to bill are left out.</summary>
    public IReadOnlyList<CompanyMonthIncome> GetMonthIncome()
    {
        var period = InvoicePeriod.From(Today());
        var result = new List<CompanyMonthIncome>();
        foreach (var company in _companies.GetAll(includeDeleted: false))
        {
            var summary = GetSummary(company.Id, period);
            if (summary.Amount != 0)
            {
                result.Add(new CompanyMonthIncome(company.Name, company.Color, summary.Amount, summary.Currency));
            }
        }

        return result;
    }

    /// <summary>
    /// The default sample hours of the preview: the current month's invoiced time (reported when set, otherwise billed; frozen when sent)
    /// in hours, rounded to 2 decimals, or 1 when that is 0.
    /// </summary>
    public decimal GetDefaultSampleHours(string companyId)
    {
        var hours = Math.Round(GetSummary(companyId, InvoicePeriod.From(Today())).InvoicedMinutes / 60m, 2);
        return hours > 0 ? hours : 1m;
    }

    /// <summary>
    /// Sets the time reported for the month, which replaces the total of the billed lines in the invoice (the per-line table stays the billed lines),
    /// or with null clears it. Returns false and changes nothing when the invoice is sent or the value is outside 1 to <see cref="InvoiceBilling.MaxReportedMinutes"/>.
    /// Clearing on a month without an invoice row does nothing and returns true.
    /// </summary>
    public bool SetReportedMinutes(string companyId, InvoicePeriod period, int? minutes)
    {
        Require(companyId);
        if (minutes is { } value && !InvoiceBilling.IsValidReportedMinutes(value))
        {
            return false;
        }

        var invoice = _invoices.Get(companyId, period);
        if (invoice?.Status.IsFrozen() == true)
        {
            return false;
        }

        if (minutes is null)
        {
            if (invoice is not null)
            {
                _invoices.SetReportedMinutes(invoice.Id, null);
            }

            return true;
        }

        _invoices.SetReportedMinutes((invoice ?? _invoices.GetOrCreate(companyId, period)).Id, minutes);
        return true;
    }

    /// <summary>The invoice row of the month; null until the first edit, generation or mark as sent.</summary>
    public Invoice? GetInvoice(string companyId, InvoicePeriod period)
    {
        Require(companyId);
        return _invoices.Get(companyId, period);
    }

    /// <summary>Names of the billed stopwatches that are running now and are inside the invoice day <paramref name="date"/>.</summary>
    public IReadOnlyList<string> GetRunningStopwatchNames(string companyId, DateOnly date)
    {
        var company = Require(companyId);
        var assigned = _companies.GetAssignedStopwatchIds(company.Id);
        var names = _stopwatches.GetAll(includeDeleted: true).ToDictionary(s => s.Id, s => s.Name);
        var now = _time.GetUtcNow();
        var range = RangeFor(company, date);
        return _sessions.GetOpen()
            .Where(s => assigned.Contains(s.StopwatchId) && s.StartUtc < range.EndUtc && now >= range.StartUtc && now < range.EndUtc)
            .Select(s => names.TryGetValue(s.StopwatchId, out var name) ? name : s.StopwatchId)
            .Distinct()
            .ToList();
    }

    /// <summary>The ranges of every invoice day of the month.</summary>
    public IReadOnlyList<InvoiceDayRange> GetDayRanges(string companyId, InvoicePeriod period)
    {
        var company = Require(companyId);
        return InvoiceDayRanges.ForPeriod(period, company.DayStartMinutes, null, _time.LocalTimeZone);
    }

    /// <summary>
    /// Changes one day: <paramref name="edit"/> gets the day's current lines and returns the new ones. Only this day is stored
    /// (as edited). Rejected when the invoice is sent. Editor exceptions (<see cref="ArgumentException"/>) are not caught.
    /// </summary>
    public EditDayResult EditDay(
        string companyId,
        InvoicePeriod period,
        DateOnly date,
        Func<IReadOnlyList<InvoiceLine>, IReadOnlyList<InvoiceLine>> edit)
    {
        var company = Require(companyId);
        var existing = _invoices.Get(companyId, period);
        if (existing?.Status.IsFrozen() == true)
        {
            return EditDayResult.InvoiceSent;
        }

        if (!period.Contains(date))
        {
            return EditDayResult.Unchanged;
        }

        var current = DaysFor(company, period, existing).FirstOrDefault(d => d.Date == date)?.Lines ?? [];
        var updated = edit(current);
        if (updated.Any(l => l.Minutes <= 0 || l.Date != date))
        {
            return EditDayResult.Unchanged;
        }

        var invoice = existing ?? _invoices.GetOrCreate(companyId, period);
        if (updated.Count == 0)
        {
            _invoices.DeleteDay(invoice.Id, date);
            return EditDayResult.Saved;
        }

        _invoices.ReplaceDay(invoice.Id, new StoredInvoiceDay(date, true, updated));
        return EditDayResult.Saved;
    }

    /// <summary>
    /// Merges lines of neighbouring days (<paramref name="lines"/>: day and line index of each) into one line on <paramref name="target"/>,
    /// storing all involved days (as edited, even when a day is left without lines) in one transaction. The moved time is remembered
    /// on the merged line, so it does not show as drift. <see cref="EditDayResult.InvoiceSent"/> when the invoice is sent;
    /// <see cref="EditDayResult.Unchanged"/> when fewer than two lines, a date outside the period, a gap between the days,
    /// a target that is not one of the days, a custom line or an invalid index.
    /// </summary>
    public EditDayResult MergeDays(
        string companyId,
        InvoicePeriod period,
        IReadOnlyList<(DateOnly Date, int Index)> lines,
        DateOnly target)
    {
        var company = Require(companyId);
        var existing = _invoices.Get(companyId, period);
        if (existing?.Status.IsFrozen() == true)
        {
            return EditDayResult.InvoiceSent;
        }

        if (lines.Count < 2 || lines.Any(l => !period.Contains(l.Date)))
        {
            return EditDayResult.Unchanged;
        }

        var current = DaysFor(company, period, existing).ToDictionary(d => d.Date, d => d.Lines);
        if (lines.Any(l => !current.ContainsKey(l.Date)))
        {
            return EditDayResult.Unchanged;
        }

        IReadOnlyList<(DateOnly Date, IReadOnlyList<InvoiceLine> Lines)> merged;
        try
        {
            merged = InvoiceLineEditor.MergeAcrossDays(current, lines, target);
        }
        catch (ArgumentException)
        {
            return EditDayResult.Unchanged;
        }

        var invoice = existing ?? _invoices.GetOrCreate(companyId, period);
        _invoices.ReplaceDays(invoice.Id, merged.Select(d => new StoredInvoiceDay(d.Date, true, d.Lines)).ToList());
        return EditDayResult.Saved;
    }

    /// <summary>Drops the stored lines of the day, so it follows the tracked time again.</summary>
    public EditDayResult ResetDay(string companyId, InvoicePeriod period, DateOnly date)
    {
        Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        if (invoice is null)
        {
            return EditDayResult.Unchanged;
        }

        if (invoice.Status.IsFrozen())
        {
            return EditDayResult.InvoiceSent;
        }

        _invoices.DeleteDay(invoice.Id, date);
        return EditDayResult.Saved;
    }

    /// <summary>Adds the difference between tracked and invoiced minutes of an edited day to its last tracked (non-custom) line.</summary>
    public EditDayResult ApplyDrift(string companyId, InvoicePeriod period, DateOnly date)
    {
        var company = Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        if (invoice?.Status.IsFrozen() == true)
        {
            return EditDayResult.InvoiceSent;
        }

        var day = DaysFor(company, period, invoice).FirstOrDefault(d => d.Date == date);
        var target = day is null ? -1 : day.Lines.ToList().FindLastIndex(l => !l.IsCustom);
        if (invoice is null || day is null || !day.Edited || day.DriftMinutes == 0 || target < 0)
        {
            return EditDayResult.Unchanged;
        }

        var lines = day.Lines.ToList();
        var last = lines[target];
        var minutes = last.Minutes + day.DriftMinutes;
        if (minutes <= 0)
        {
            return EditDayResult.Unchanged;
        }

        lines[target] = last with { Minutes = minutes };
        _invoices.ReplaceDay(invoice.Id, new StoredInvoiceDay(date, true, lines));
        return EditDayResult.Saved;
    }

    /// <summary>
    /// Appends a new line of <paramref name="minutes"/> with <paramref name="note"/> taken from the positive drift of an edited day,
    /// so its existing lines stay untouched. Unchanged when the time is not between 1 minute and the drift; the rest stays as drift.
    /// </summary>
    public EditDayResult AddDriftAsLine(string companyId, InvoicePeriod period, DateOnly date, int minutes, string note)
    {
        var company = Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        if (invoice?.Status.IsFrozen() == true)
        {
            return EditDayResult.InvoiceSent;
        }

        var day = DaysFor(company, period, invoice).FirstOrDefault(d => d.Date == date);
        if (invoice is null || day is null || !day.Edited || day.DriftMinutes <= 0 || minutes <= 0 || minutes > day.DriftMinutes)
        {
            return EditDayResult.Unchanged;
        }

        var sources = LiveDays(company, period).FirstOrDefault(d => d.Date == date)?.Lines
            .SelectMany(l => l.Sources)
            .DistinctBy(s => s.StopwatchId)
            .ToList();
        if (sources is null || sources.Count == 0)
        {
            return EditDayResult.Unchanged;
        }

        var lines = day.Lines.ToList();
        lines.Add(new InvoiceLine(date, minutes, note, sources));
        _invoices.ReplaceDay(invoice.Id, new StoredInvoiceDay(date, true, lines));
        return EditDayResult.Saved;
    }

    /// <summary>Resolves every placeholder of the company for the invoice of <paramref name="period"/> (frozen values when sent).</summary>
    public IReadOnlyDictionary<string, PlaceholderResult> ResolvePlaceholders(string companyId, InvoicePeriod period)
    {
        var company = Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        return BuildInputs(company, period, invoice, DaysFor(company, period, invoice), invoice?.Number ?? company.NextInvoiceNumber).Placeholders;
    }

    /// <summary>Resolves the placeholders for the current month with one synthetic line of <paramref name="sampleHours"/>.</summary>
    /// <param name="definitions">Placeholder definitions to use instead of the stored ones (an unsaved draft); null uses the stored ones.</param>
    public IReadOnlyDictionary<string, PlaceholderResult> ResolvePlaceholdersForSample(string companyId, decimal sampleHours, IReadOnlyList<PlaceholderDefinition>? definitions = null) =>
        BuildSampleInputs(Require(companyId), sampleHours, definitions).Placeholders;

    /// <summary>Compares the markers of the company's template with the built-in names and the defined placeholders.</summary>
    public TemplateWarnings GetTemplateWarnings(string companyId)
    {
        var company = Require(companyId);
        var path = TemplatePath(company);
        var defined = _companies.GetPlaceholders(companyId).Select(p => p.Alias).ToList();
        var hasTemplate = path is not null && File.Exists(path);

        // Template markers first, then the file name pattern's markers.
        var markers = (hasTemplate ? _scanner.Scan(path!) : [])
            .Concat(TemplateMarkers.Find(company.FileNamePattern))
            .Distinct()
            .ToList();
        var unknown = markers.Where(m => !InvoiceBuiltins.IsBuiltin(m) && !defined.Contains(m)).ToList();
        var unused = defined.Where(a => !markers.Contains(a)).ToList();
        return new TemplateWarnings(hasTemplate, markers, unknown, unused);
    }

    /// <summary>The suggested file name for the invoice (invoice number: the assigned one, else the next one).</summary>
    public string SuggestFileName(string companyId, InvoicePeriod period)
    {
        var company = Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        var inputs = BuildInputs(company, period, invoice, DaysFor(company, period, invoice), invoice?.Number ?? company.NextInvoiceNumber);
        return InvoiceFileName.Render(company.FileNamePattern, name => inputs.Values.GetValueOrDefault(name));
    }

    /// <summary>
    /// Makes the first page of a sample invoice (current month, one line of <paramref name="sampleHours"/>) as PNG.
    /// Results are cached by input hash.
    /// </summary>
    public async Task<PreviewResult> BuildPreviewAsync(string companyId, decimal sampleHours, CancellationToken cancellationToken)
    {
        var company = Require(companyId);
        var inputs = BuildSampleInputs(company, sampleHours);
        var blocks = Blockers(company, inputs, out var templatePath);
        if (blocks.Count > 0 || templatePath is null)
        {
            return new PreviewResult(null, blocks);
        }

        var hash = Hash(inputs, company);
        lock (_previewLock)
        {
            if (_previewCache.TryGetValue(hash, out var cached))
            {
                return new PreviewResult(cached);
            }
        }

        string? pdf = null;
        try
        {
            pdf = await _builder.BuildAsync(templatePath, inputs.Values, LineValues(inputs), ServiceValues(inputs), cancellationToken);
            var png = _renderer.RenderFirstPage(pdf);
            lock (_previewLock)
            {
                if (_previewCache.Count >= PreviewCacheSize)
                {
                    _previewCache.Clear();
                }

                _previewCache[hash] = png;
            }

            return new PreviewResult(png);
        }
        catch (PdfConversionException ex)
        {
            return new PreviewResult(null, PdfError: ex.Code, Detail: ex.Message);
        }
        finally
        {
            if (pdf is not null)
            {
                InvoicePdfBuilder.DeleteTemp(pdf);
            }
        }
    }

    /// <summary>
    /// Makes the PDF and moves it to <paramref name="destinationPath"/> (the caller already confirmed replacing an existing file),
    /// then records it with the input hash. Only allocated time (lines with a note) is billed; with none and no reported time, nothing is generated; reported time replaces the billed total. Blocked, with reasons, when a used placeholder has an error or the template or a converter is missing.
    /// </summary>
    public async Task<GenerateResult> GenerateAsync(string companyId, InvoicePeriod period, string destinationPath, CancellationToken cancellationToken)
    {
        var company = Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        var inputs = BuildInputs(company, period, invoice, DaysFor(company, period, invoice), invoice?.Number ?? company.NextInvoiceNumber);
        var blocks = Blockers(company, inputs, out var templatePath);
        if (blocks.Count > 0 || templatePath is null)
        {
            return new GenerateResult(GenerateOutcome.Blocked, Blocks: blocks);
        }

        if (inputs.Minutes == 0)
        {
            return new GenerateResult(GenerateOutcome.NothingAllocated);
        }

        string? pdf = null;
        try
        {
            pdf = await _builder.BuildAsync(templatePath, inputs.Values, LineValues(inputs), ServiceValues(inputs), cancellationToken);
            try
            {
                var folder = Path.GetDirectoryName(destinationPath);
                if (!string.IsNullOrEmpty(folder))
                {
                    Directory.CreateDirectory(folder);
                }

                File.Move(pdf, destinationPath, overwrite: true);
            }
            catch (UnauthorizedAccessException)
            {
                return new GenerateResult(GenerateOutcome.FileInUse);
            }
            catch (IOException ex) when (File.Exists(destinationPath))
            {
                return new GenerateResult(GenerateOutcome.FileInUse, Detail: ex.Message);
            }
            catch (IOException ex)
            {
                return new GenerateResult(GenerateOutcome.Failed, Detail: ex.Message);
            }

            invoice ??= _invoices.GetOrCreate(companyId, period);
            _invoices.MarkGenerated(invoice.Id, destinationPath, _time.GetUtcNow(), Hash(inputs, company));
            SaveServicesCopy(_invoices.Get(companyId, period) ?? invoice, company);
            return new GenerateResult(GenerateOutcome.Generated, destinationPath, invoice.Number ?? company.NextInvoiceNumber);
        }
        catch (PdfConversionException ex)
        {
            return new GenerateResult(GenerateOutcome.Failed, PdfError: ex.Code, Detail: ex.Message);
        }
        finally
        {
            if (pdf is not null)
            {
                InvoicePdfBuilder.DeleteTemp(pdf);
            }
        }
    }

    /// <summary>
    /// Freezes the invoice: stores a snapshot and every live day. If lines or values changed since the file was generated and
    /// <paramref name="confirmChanged"/> is false, nothing is changed and <see cref="MarkSentResult.ChangedSinceGeneration"/> is returned.
    /// </summary>
    public MarkSentResult MarkSent(string companyId, InvoicePeriod period, bool confirmChanged) =>
        MarkSent(companyId, period, confirmChanged, out _);

    /// <summary>
    /// Like <see cref="MarkSent(string, InvoicePeriod, bool)"/>; after the status is saved, the PDF is moved to the company's sent folder
    /// (when set). <paramref name="move"/> tells whether it moved, failed or clashes with a file there (ask, then <see cref="ResolveFileClash"/>).
    /// </summary>
    public MarkSentResult MarkSent(string companyId, InvoicePeriod period, bool confirmChanged, out SentFileMove move)
    {
        move = SentFileMove.None;
        var company = Require(companyId);
        var existing = _invoices.Get(companyId, period);
        if (existing?.Status.IsFrozen() == true)
        {
            return MarkSentResult.AlreadySent;
        }

        var days = DaysFor(company, period, existing);
        var inputs = BuildInputs(company, period, existing, days, existing?.Number ?? company.NextInvoiceNumber);
        if (!confirmChanged && existing?.GeneratedInputHash is { } generated && generated != Hash(inputs, company))
        {
            return MarkSentResult.ChangedSinceGeneration;
        }

        var invoice = existing ?? _invoices.GetOrCreate(companyId, period);

        // Built-ins overridden by a placeholder are frozen with the other values; the rest are computed again from the frozen numbers.
        var overridden = _companies.GetPlaceholders(companyId)
            .Where(d => d.Kind != PlaceholderKind.Automatic && InvoiceBuiltins.IsBuiltin(d.Alias) && !IsRowMarker(d.Alias))
            .Select(d => d.Alias)
            .ToHashSet(StringComparer.Ordinal);
        var snapshot = new InvoiceSnapshot(
            inputs.Rate,
            inputs.Currency,
            inputs.Minutes,
            InvoiceMath.Amount(inputs.Minutes, inputs.Rate),
            inputs.Values.Where(p => !InvoiceBuiltins.IsBuiltin(p.Key) || overridden.Contains(p.Key)).ToDictionary(p => p.Key, p => p.Value),
            invoice.FilePath is null ? null : Path.GetFileName(invoice.FilePath),
            company.TemplateSha256);
        SaveServicesCopy(_invoices.Get(companyId, period) ?? invoice, company);
        var toFreeze = days.Where(d => !d.Edited).Select(d => new StoredInvoiceDay(d.Date, false, d.Lines)).ToList();
        _invoices.MarkSent(invoice.Id, _time.GetUtcNow(), JsonSerializer.Serialize(snapshot), toFreeze);
        move = company.SentFolder is { } sent && !string.IsNullOrWhiteSpace(sent)
            ? TryMove(invoice.Id, _invoices.Get(companyId, period)?.FilePath, sent.Trim(), replace: false, numbered: false)
            : SentFileMove.None;
        return MarkSentResult.Sent;
    }

    /// <summary>Makes a sent invoice editable again; days that were not edited go live. Returns false when it was not sent.</summary>
    public bool MarkPending(string companyId, InvoicePeriod period) => MarkPending(companyId, period, out _);

    /// <summary>
    /// Like <see cref="MarkPending(string, InvoicePeriod)"/>; a PDF that lies in the company's sent folder goes back to its output folder (when set).
    /// </summary>
    public bool MarkPending(string companyId, InvoicePeriod period, out SentFileMove move)
    {
        move = SentFileMove.None;
        var company = Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        if (invoice is null || invoice.Status != InvoiceStatus.Sent)
        {
            return false;
        }

        _invoices.MarkPending(invoice.Id);
        if (!string.IsNullOrWhiteSpace(company.SentFolder)
            && !string.IsNullOrWhiteSpace(company.OutputFolder)
            && invoice.FilePath is { } path
            && IsInFolder(path, company.SentFolder.Trim()))
        {
            move = TryMove(invoice.Id, path, company.OutputFolder.Trim(), replace: false, numbered: false);
        }

        return true;
    }

    /// <summary>
    /// Finishes a move that clashed with an existing file: <paramref name="replace"/> overwrites it, otherwise the file is saved under the
    /// first free numbered name. The invoice status is not touched.
    /// </summary>
    public SentFileMove ResolveFileClash(string companyId, InvoicePeriod period, string targetFolder, bool replace)
    {
        Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        return invoice is null ? SentFileMove.None : TryMove(invoice.Id, invoice.FilePath, targetFolder, replace, numbered: !replace);
    }

    /// <summary>Stores a PDF the user located as the invoice's file. Status, snapshot and hash are not touched. Returns false without an invoice.</summary>
    public bool SetFilePath(string companyId, InvoicePeriod period, string path)
    {
        Require(companyId);
        if (_invoices.Get(companyId, period) is not { } invoice || string.IsNullOrWhiteSpace(path))
        {
            return false;
        }

        _invoices.SetFilePath(invoice.Id, path);
        return true;
    }

    private static string TrimEnd(string path) => path.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);

    private static bool IsInFolder(string filePath, string folder)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var directory = Path.GetDirectoryName(Path.GetFullPath(filePath));
        return directory is not null && string.Equals(TrimEnd(directory), TrimEnd(Path.GetFullPath(folder)), comparison);
    }

    private SentFileMove TryMove(long invoiceId, string? filePath, string folder, bool replace, bool numbered)
    {
        if (filePath is null || !File.Exists(filePath) || IsInFolder(filePath, folder))
        {
            return SentFileMove.None;
        }

        try
        {
            var name = Path.GetFileName(filePath);
            var target = Path.Combine(folder, name);
            if (File.Exists(target) && !replace)
            {
                var free = UniqueFileName.Next(name, n => File.Exists(Path.Combine(folder, n)));
                if (!numbered)
                {
                    return new SentFileMove(SentFileMoveOutcome.Clash, folder, name, free);
                }

                target = Path.Combine(folder, free);
            }

            Directory.CreateDirectory(folder);
            File.Move(filePath, target, overwrite: replace);
            _invoices.SetFilePath(invoiceId, target);
            return new SentFileMove(SentFileMoveOutcome.Moved, folder);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or NotSupportedException)
        {
            return new SentFileMove(SentFileMoveOutcome.Failed, folder);
        }
    }

    /// <summary>Marks a sent invoice as paid (stores the paid time). Returns false when it was not sent; nothing else changes.</summary>
    public bool MarkPaid(string companyId, InvoicePeriod period)
    {
        Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        if (invoice is null || invoice.Status != InvoiceStatus.Sent)
        {
            return false;
        }

        _invoices.MarkPaid(invoice.Id, _time.GetUtcNow());
        return true;
    }

    /// <summary>Makes a paid invoice sent again and clears the paid time. Returns false when it was not paid.</summary>
    public bool MarkUnpaid(string companyId, InvoicePeriod period)
    {
        Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        if (invoice is null || invoice.Status != InvoiceStatus.Paid)
        {
            return false;
        }

        _invoices.MarkUnpaid(invoice.Id);
        return true;
    }

    private Company Require(string companyId) =>
        _companies.Get(companyId) ?? throw new InvalidOperationException($"Company {companyId} does not exist.");

    private DateOnly Today() => LocalDays.ToLocalDate(_time.GetUtcNow(), _time.LocalTimeZone);

    private string? TemplatePath(Company company) =>
        company.TemplateFile is { Length: > 0 } file ? _templates.Resolve(file) : null;

    private IReadOnlyList<InvoiceDay> DaysFor(Company company, InvoicePeriod period, Invoice? invoice)
    {
        var stored = invoice is null ? [] : _invoices.GetStoredDays(invoice.Id);
        var live = LiveDays(company, period);
        var days = InvoiceReconciler.Compose(live, stored);
        if (invoice?.Status.IsFrozen() == true)
        {
            var storedDates = stored.Select(d => d.Date).ToHashSet();
            days = days.Where(d => storedDates.Contains(d.Date)).ToList();
        }

        return days;
    }

    private IReadOnlyList<InvoiceDay> LiveDays(Company company, InvoicePeriod period)
    {
        var zone = _time.LocalTimeZone;
        var ranges = InvoiceDayRanges.ForPeriod(period, company.DayStartMinutes, null, zone);
        var (from, to) = InvoiceDayRanges.WindowUtc(ranges);

        // Sessions are found by their start; one day earlier also finds a session that began before the first day and runs into it.
        var names = _stopwatches.GetAll(includeDeleted: true).ToDictionary(s => s.Id, s => s.Name);
        return InvoiceLineBuilder.Build(
            _sessions.GetInRange(from.AddDays(-1), to),
            names,
            _companies.GetAssignedStopwatchIds(company.Id),
            period,
            zone,
            _time.GetUtcNow(),
            company.DayStartMinutes);
    }

    private InvoiceDayRange RangeFor(Company company, DateOnly date) =>
        InvoiceDayRanges.For(date, company.DayStartMinutes, null, _time.LocalTimeZone);

    private Inputs BuildSampleInputs(Company company, decimal sampleHours, IReadOnlyList<PlaceholderDefinition>? definitions = null)
    {
        var today = Today();
        var period = InvoicePeriod.From(today);
        var minutes = Math.Max(1, (int)Math.Round(sampleHours * 60m, MidpointRounding.AwayFromZero));
        var line = new InvoiceLine(today, minutes, "Sample", [new InvoiceLineSource("sample", "Sample")]);
        var day = new InvoiceDay(today, false, [line], minutes, false);
        return BuildInputs(company, period, null, [day], company.NextInvoiceNumber, definitions);
    }

    private Inputs BuildInputs(Company company, InvoicePeriod period, Invoice? invoice, IReadOnlyList<InvoiceDay> days, int? number, IReadOnlyList<PlaceholderDefinition>? draftDefinitions = null)
    {
        var culture = Loc.Culture;
        var lines = InvoiceBilling.BilledLines(days);
        var minutes = InvoiceBilling.InvoicedMinutes(days, invoice?.ReportedMinutes);
        var frozen = invoice?.Status.IsFrozen() == true ? ParseSnapshot(invoice.SnapshotJson) : null;
        var rate = frozen?.Rate ?? company.Rate;
        var currency = frozen?.Currency ?? company.Currency;
        var amount = InvoiceMath.Amount(minutes, rate);

        var definitions = draftDefinitions ?? _companies.GetPlaceholders(company.Id);
        var context = new ScriptContext(
            InvoiceMath.Hours(minutes),
            minutes,
            rate,
            amount,
            currency,
            period.Key,
            period.FirstDay,
            period.LastDay,
            period.FirstDay.ToString("MMMM yyyy", CultureInfo.InvariantCulture),
            invoice?.Number,
            lines,
            _ => null,
            culture,
            company.DateFormat);
        Dictionary<string, PlaceholderResult> placeholders;
        if (frozen is not null)
        {
            placeholders = frozen.Values.ToDictionary(p => p.Key, p => new PlaceholderResult(p.Value, null));
        }
        else
        {
            placeholders = new Dictionary<string, PlaceholderResult>(
                PlaceholderResolver.Resolve(definitions, context, _evaluator), StringComparer.Ordinal);
        }

        var values = InvoiceBuiltins.Create(minutes, rate, currency, company.Name, period, number, Today(), culture, company.DateFormat);
        foreach (var (alias, result) in placeholders)
        {
            if (result.IsOk && !IsRowMarker(alias))
            {
                values[alias] = result.Value ?? string.Empty;
            }
        }

        // An automatic row shows the computed built-in value.
        foreach (var definition in definitions)
        {
            if (definition.Kind == PlaceholderKind.Automatic && values.TryGetValue(definition.Alias, out var computed))
            {
                placeholders[definition.Alias] = new PlaceholderResult(computed, null);
            }
        }

        var (rawServices, rawDefaultName, defaultKind) = ResolveServices(company, invoice);
        var serviceNames = ServiceNameResolver.Resolve(rawServices, rawDefaultName, defaultKind, values, placeholders, context, _evaluator);
        var serviceRows = InvoiceServiceRows.Build(lines, serviceNames.Services, serviceNames.DefaultName, invoice?.ReportedMinutes);
        return new Inputs(
            lines, minutes, rate, currency, placeholders, values, culture, company.DateFormat,
            serviceNames.Services, serviceNames.DefaultName, serviceRows, context, serviceNames, rawServices);
    }

    /// <summary>
    /// Resolves the service names of the invoice of <paramref name="period"/> (the month's copy when it has one): static text with markers replaced, or script results.
    /// A name whose script failed keeps its raw text and has an error in <see cref="ServiceNames.ByService"/> (or <see cref="ServiceNames.Default"/>).
    /// </summary>
    public ServiceNames ResolveServiceNames(string companyId, InvoicePeriod period)
    {
        var company = Require(companyId);
        var invoice = _invoices.Get(companyId, period);
        return BuildInputs(company, period, invoice, DaysFor(company, period, invoice), invoice?.Number ?? company.NextInvoiceNumber).ServiceNames;
    }

    /// <summary>Resolves the stored service names of the company for the current month with one synthetic line of <paramref name="sampleHours"/>.</summary>
    public ServiceNames ResolveServiceNamesForSample(string companyId, decimal sampleHours)
    {
        var company = Require(companyId);
        var inputs = BuildSampleInputs(company, sampleHours);
        return inputs.ServiceNames;
    }

    /// <summary>
    /// Resolves one service name draft (text or script, not saved) for the sample invoice, like <see cref="ResolveServiceNamesForSample"/>.
    /// </summary>
    public PlaceholderResult RenderServiceNameForSample(string companyId, decimal sampleHours, string text, PlaceholderKind kind)
    {
        var company = Require(companyId);
        var inputs = BuildSampleInputs(company, sampleHours);
        var draft = new CompanyService("draft", companyId, text, 0, false, kind);
        return ServiceNameResolver.Resolve([draft], null, PlaceholderKind.Static, inputs.Values, inputs.Placeholders, inputs.Context, _evaluator).ByService["draft"];
    }

    /// <summary>
    /// The services (deleted ones included) and default service name to use for <paramref name="period"/>: the month's saved copy when it has one
    /// (plus live services that are not in it yet), otherwise the live ones.
    /// </summary>
    public (IReadOnlyList<CompanyService> Services, string? DefaultServiceName, PlaceholderKind DefaultServiceKind) GetServiceContext(Company company, InvoicePeriod period) =>
        ResolveServices(company, _invoices.Get(company.Id, period));

    private (IReadOnlyList<CompanyService> Services, string? DefaultServiceName, PlaceholderKind DefaultServiceKind) ResolveServices(Company company, Invoice? invoice)
    {
        var live = _companies.GetServices(company.Id, includeDeleted: true);
        var copy = ParseServicesCopy(invoice?.ServicesJson);
        if (copy is null)
        {
            return (live, company.DefaultServiceName, company.DefaultServiceKind);
        }

        var services = copy.Services.Select(x => new CompanyService(x.Id, company.Id, x.Name, x.SortOrder, x.IsDeleted, x.Kind)).ToList();
        var known = services.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        services.AddRange(live.Where(x => !known.Contains(x.Id)));
        return (services, copy.DefaultServiceName, copy.DefaultServiceKind);
    }

    /// <summary>
    /// Changes the name (text or script, see <paramref name="kind"/>) of a service for this month only (the month's copy; the company list is not touched).
    /// A blank name, an unknown service or a sent month (its copy is locked) changes nothing and returns false. Without a copy yet, one is made from the live services first.
    /// </summary>
    /// <param name="kind">Static or script; null keeps the service's current kind.</param>
    public bool RenameMonthService(string companyId, InvoicePeriod period, string serviceId, string name, PlaceholderKind? kind = null)
    {
        var company = Require(companyId);
        var trimmed = name.Trim();
        var invoice = _invoices.Get(companyId, period);
        var (services, defaultName, defaultKind) = ResolveServices(company, invoice);
        var target = services.FirstOrDefault(x => x.Id == serviceId);
        if (invoice?.Status.IsFrozen() == true || trimmed.Length == 0 || target is null)
        {
            return false;
        }

        var newKind = kind ?? target.Kind;
        if (target.Name == trimmed && target.Kind == newKind)
        {
            return true;
        }

        var items = services
            .Select(x => x.Id == serviceId
                ? new InvoiceServicesCopyItem(x.Id, trimmed, x.SortOrder, x.IsDeleted, newKind)
                : new InvoiceServicesCopyItem(x.Id, x.Name, x.SortOrder, x.IsDeleted, x.Kind))
            .ToList();
        SaveMonthCopy(companyId, period, invoice, new InvoiceServicesCopy(defaultName, items, defaultKind));
        return true;
    }

    /// <summary>
    /// Sets the default service name (text or script) for this month only (the month's copy; the company is not touched).
    /// A blank name or a sent month (its copy is locked) changes nothing and returns false.
    /// </summary>
    /// <param name="kind">Static or script; null keeps the current kind.</param>
    public bool SetMonthDefaultServiceName(string companyId, InvoicePeriod period, string name, PlaceholderKind? kind = null)
    {
        var company = Require(companyId);
        var trimmed = name.Trim();
        var invoice = _invoices.Get(companyId, period);
        var (services, defaultName, defaultKind) = ResolveServices(company, invoice);
        if (invoice?.Status.IsFrozen() == true || trimmed.Length == 0)
        {
            return false;
        }

        var newKind = kind ?? defaultKind;
        if ((defaultName ?? string.Empty).Trim() == trimmed && defaultKind == newKind)
        {
            return true;
        }

        var items = services.Select(x => new InvoiceServicesCopyItem(x.Id, x.Name, x.SortOrder, x.IsDeleted, x.Kind)).ToList();
        SaveMonthCopy(companyId, period, invoice, new InvoiceServicesCopy(trimmed, items, newKind));
        return true;
    }

    private void SaveMonthCopy(string companyId, InvoicePeriod period, Invoice? invoice, InvoiceServicesCopy copy) =>
        _invoices.SetServicesJson((invoice ?? _invoices.GetOrCreate(companyId, period)).Id, JsonSerializer.Serialize(copy));

    // Saves the month's copy when there is none; otherwise only adds services that are not in it yet (names already saved are kept). A sent month is never changed.
    private void SaveServicesCopy(Invoice invoice, Company company)
    {
        if (invoice.Status.IsFrozen())
        {
            return;
        }

        var live = _companies.GetServices(company.Id, includeDeleted: true);
        var copy = ParseServicesCopy(invoice.ServicesJson) ?? new InvoiceServicesCopy(company.DefaultServiceName, [], company.DefaultServiceKind);
        var known = copy.Services.Select(x => x.Id).ToHashSet(StringComparer.Ordinal);
        var added = live.Where(x => !known.Contains(x.Id)).ToList();
        if (invoice.ServicesJson is not null && added.Count == 0)
        {
            return;
        }

        copy.Services.AddRange(added.Select(x => new InvoiceServicesCopyItem(x.Id, x.Name, x.SortOrder, x.IsDeleted, x.Kind)));
        _invoices.SetServicesJson(invoice.Id, JsonSerializer.Serialize(copy));
    }

    private static InvoiceServicesCopy? ParseServicesCopy(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<InvoiceServicesCopy>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private List<GenerateBlockReason> Blockers(Company company, Inputs inputs, out string? templatePath)
    {
        var blocks = new List<GenerateBlockReason>();
        templatePath = TemplatePath(company);
        if (templatePath is null)
        {
            blocks.Add(new GenerateBlockReason(GenerateBlockKind.NoTemplate));
        }
        else if (!File.Exists(templatePath))
        {
            blocks.Add(new GenerateBlockReason(GenerateBlockKind.TemplateMissing));
        }

        if (!_converter.IsAvailable)
        {
            blocks.Add(new GenerateBlockReason(GenerateBlockKind.NoConverter));
        }

        if (templatePath is not null && File.Exists(templatePath))
        {
            foreach (var marker in _scanner.Scan(templatePath))
            {
                if (inputs.Placeholders.TryGetValue(marker, out var result) && !result.IsOk)
                {
                    blocks.Add(new GenerateBlockReason(GenerateBlockKind.PlaceholderError, marker, result.Error, result.ErrorCode));
                }
            }
        }

        // A service name used by the invoice must resolve.
        var usedIds = inputs.Lines.Select(l => l.ServiceId).ToHashSet();
        foreach (var service in inputs.RawServices.Where(s => usedIds.Contains(s.Id)))
        {
            if (inputs.ServiceNames.ByService.TryGetValue(service.Id, out var result) && !result.IsOk)
            {
                blocks.Add(new GenerateBlockReason(GenerateBlockKind.ServiceNameError, ServiceLabel(service.Name), result.Error, result.ErrorCode));
            }
        }

        // The default name is used by billed lines without a known service (even when reported hours drop the default row)
        // and by the default row, which also appears when reported hours exceed the billed ones.
        var usesDefault = inputs.ServiceRows.Any(r => r.IsDefault)
            || inputs.Lines.Any(l => l.ServiceId is null || inputs.RawServices.All(s => s.Id != l.ServiceId));
        if (usesDefault && !inputs.ServiceNames.Default.IsOk)
        {
            blocks.Add(new GenerateBlockReason(
                GenerateBlockKind.ServiceNameError, null, inputs.ServiceNames.Default.Error, inputs.ServiceNames.Default.ErrorCode));
        }

        return blocks;
    }

    // The service name shown in a block reason: the first line of its text or script, shortened.
    private static string ServiceLabel(string? text)
    {
        var line = (text ?? string.Empty).Split('\n')[0].Trim();
        return line.Length > 40 ? line[..40] + "..." : line;
    }

    private static bool IsRowMarker(string name) => InvoiceBuiltins.IsLineMarker(name) || InvoiceBuiltins.IsServiceMarker(name);

    private static IReadOnlyList<IReadOnlyDictionary<string, string>> LineValues(Inputs inputs) =>
        inputs.Lines
            .Select(l => (IReadOnlyDictionary<string, string>)InvoiceBuiltins.CreateLine(
                l, inputs.Rate, inputs.Culture, inputs.DateFormat, InvoiceServiceRows.NameOf(l.ServiceId, inputs.Services, inputs.DefaultServiceName)))
            .ToList();

    private static IReadOnlyList<IReadOnlyDictionary<string, string>> ServiceValues(Inputs inputs) =>
        inputs.ServiceRows.Select(r => (IReadOnlyDictionary<string, string>)InvoiceBuiltins.CreateService(r, inputs.Rate)).ToList();

    // "today" is left out so a file does not count as changed just because the day passed.
    // The service rows (name and minutes) are hashed too, so renaming a service marks the file as changed.
    private static string Hash(Inputs inputs, Company company)
    {
        var values = inputs.Values.Where(p => p.Key != InvoiceBuiltins.Today).ToDictionary(p => p.Key, p => (string?)p.Value);
        for (var i = 0; i < inputs.ServiceRows.Count; i++)
        {
            values[$"~service.{i}"] = $"{inputs.ServiceRows[i].Name}|{inputs.ServiceRows[i].Minutes}";
        }

        return InvoiceInputHash.Compute(inputs.Lines, values, inputs.Rate, inputs.Currency, company.TemplateSha256);
    }

    private static InvoiceSnapshot? ParseSnapshot(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<InvoiceSnapshot>(json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private sealed record Inputs(
        IReadOnlyList<InvoiceLine> Lines,
        int Minutes,
        decimal Rate,
        string Currency,
        IReadOnlyDictionary<string, PlaceholderResult> Placeholders,
        Dictionary<string, string> Values,
        System.Globalization.CultureInfo Culture,
        string? DateFormat,
        IReadOnlyList<CompanyService> Services,
        string? DefaultServiceName,
        IReadOnlyList<InvoiceServiceRow> ServiceRows,
        ScriptContext Context,
        ServiceNames ServiceNames,
        IReadOnlyList<CompanyService> RawServices);
}
