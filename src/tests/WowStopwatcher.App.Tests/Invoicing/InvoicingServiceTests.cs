using Microsoft.Extensions.Time.Testing;
using WowStopwatcher.App.Features.Invoicing;
using WowStopwatcher.Core;
using WowStopwatcher.Core.Invoicing;
using WowStopwatcher.Core.Tests;
using WowStopwatcher.Data;
using static WowStopwatcher.App.Tests.Invoicing.DocxTestFactory;

namespace WowStopwatcher.App.Tests.Invoicing;

public sealed class InvoicingServiceTests : IDisposable
{
    private const string CompanyId = "c1";
    private static readonly InvoicePeriod November = new(2026, 11);
    private static readonly DateOnly Nov2 = new(2026, 11, 2);
    private static readonly DateOnly Nov3 = new(2026, 11, 3);

    private readonly string _folder = Path.Combine(Path.GetTempPath(), "wowstopwatcher-tests-" + Guid.NewGuid().ToString("N"));
    private readonly FakeCompanyRepository _companies = new();
    private readonly FakeInvoiceRepository _invoices;
    private readonly FakeSessionRepository _sessions = new();
    private readonly FakeStopwatchRepository _stopwatches = new();
    private readonly InvoiceTemplateStore _store;
    private readonly InvoicingService _service;

    public InvoicingServiceTests()
    {
        Directory.CreateDirectory(_folder);
        _invoices = new FakeInvoiceRepository(_companies);
        _store = new InvoiceTemplateStore(new SqliteDatabase(Path.Combine(_folder, "db", "test.db")));

        _stopwatches.Items.Add(new StopwatchDefinition("a", "English", "#2F6FEB", null, null, 0));
        _stopwatches.Items.Add(new StopwatchDefinition("other", "Other", "#2F6FEB", null, null, 1));
        _companies.Companies.Add(new Company(CompanyId, "ACME", "#2F6FEB", 0, 60m, "EUR", null, null, null, "Invoice {{period.month}}", true, null, 5));
        _companies.Assigned[CompanyId] = ["a"];

        _sessions.Items.Add(new Session(1, "a", Utc(2026, 11, 2, 10), Utc(2026, 11, 2, 11)));
        _sessions.Items.Add(new Session(2, "a", Utc(2026, 11, 3, 9), Utc(2026, 11, 3, 9, 30)));
        _sessions.Items.Add(new Session(3, "a", Utc(2026, 10, 5, 9), Utc(2026, 10, 5, 10)));
        _sessions.Items.Add(new Session(4, "other", Utc(2026, 9, 5, 9), Utc(2026, 9, 5, 10)));

        _service = CreateService(new StubConverter(available: true));
    }

    public void Dispose() => Directory.Delete(_folder, recursive: true);

    private static DateTimeOffset Utc(int y, int m, int d, int h, int min = 0) => new(y, m, d, h, min, 0, TimeSpan.Zero);

    private InvoicingService CreateService(IPdfConverter converter)
    {
        var time = new FakeTimeProvider(Utc(2026, 11, 15, 12));
        var selector = new PdfConverterSelector([converter]);
        return new InvoicingService(
            _companies,
            _invoices,
            _sessions,
            _stopwatches,
            new JintScriptEvaluator(),
            new DocxTemplateScanner(),
            new InvoicePdfBuilder(new DocxTemplateFiller(), selector),
            _store,
            new PdfPreviewRenderer(),
            selector,
            time);
    }

    private void UseTemplate(string body)
    {
        var source = Path.Combine(_folder, "template.docx");
        Create(source, [Para(TextRun(body))]);
        var stored = _store.Import(CompanyId, source);
        _companies.Update(_companies.Get(CompanyId)! with { TemplateFile = stored.FileName, TemplateName = stored.OriginalName, TemplateSha256 = stored.Sha256 });
    }

    private void Allocate(DateOnly date) =>
        _service.EditDay(CompanyId, November, date, lines => InvoiceLineEditor.SetNote(lines, 0, "work"));

    [Fact]
    public void Months_list_has_billed_months_and_invoice_rows_newest_first()
    {
        _invoices.GetOrCreate(CompanyId, new InvoicePeriod(2026, 8));

        var months = _service.GetMonths(CompanyId);

        Assert.Equal(["2026-11", "2026-10", "2026-08"], months.Select(m => m.Period.Key).ToArray());
        var november = months[0];
        Assert.Equal(0, november.InvoicedMinutes);
        Assert.Equal(90, november.UnallocatedMinutes);
        Assert.Equal(0m, november.Amount);
        Assert.True(november.IsCurrentMonth);
        Assert.Equal(InvoiceMonthStatus.Draft, november.Status);
        Assert.False(november.FileExists);
        Assert.False(months[1].IsCurrentMonth);
        Assert.Equal(0, months[2].InvoicedMinutes);

        Allocate(Nov2);
        var allocated = _service.GetMonths(CompanyId)[0];
        Assert.Equal(60, allocated.InvoicedMinutes);
        Assert.Equal(30, allocated.UnallocatedMinutes);
        Assert.Equal(60m, allocated.Amount);
        var summary = _service.GetSummary(CompanyId, November);
        Assert.Equal(new InvoiceSummary(60, 30, 90, 60, null, 60m, 60m, "EUR"), summary);
    }

    [Fact]
    public void Editing_a_day_stores_only_that_day()
    {
        var result = _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.Adjust(lines, 0, 45));

        Assert.Equal(EditDayResult.Saved, result);
        var stored = _invoices.GetStoredDays(_invoices.Get(CompanyId, November)!.Id);
        var only = Assert.Single(stored);
        Assert.Equal(Nov2, only.Date);
        Assert.True(only.Edited);
        var days = _service.GetDays(CompanyId, November);
        Assert.Equal(45, days[0].InvoicedMinutes);
        Assert.Equal(15, days[0].DriftMinutes);
        Assert.False(days[1].Edited);
        Assert.Equal(30, days[1].InvoicedMinutes);
    }

    [Fact]
    public void Apply_drift_adds_the_difference_to_the_last_line_and_reset_makes_the_day_live()
    {
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.Adjust(lines, 0, 45));

        Assert.Equal(EditDayResult.Saved, _service.ApplyDrift(CompanyId, November, Nov2));
        var day = _service.GetDays(CompanyId, November)[0];
        Assert.Equal(60, day.InvoicedMinutes);
        Assert.Equal(0, day.DriftMinutes);

        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.Adjust(lines, 0, 10));
        Assert.Equal(EditDayResult.Saved, _service.ResetDay(CompanyId, November, Nov2));
        Assert.False(_service.GetDays(CompanyId, November)[0].Edited);
    }

    [Fact]
    public void Add_drift_as_line_appends_the_drift_as_a_new_unnoted_line()
    {
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.SetNote(InvoiceLineEditor.Adjust(lines, 0, 45), 0, "work"));

        Assert.Equal(EditDayResult.Saved, _service.AddDriftAsLine(CompanyId, November, Nov2, 15, string.Empty));

        var day = _service.GetDays(CompanyId, November)[0];
        Assert.Equal(2, day.Lines.Count);
        Assert.Equal(45, day.Lines[0].Minutes);
        Assert.Equal("work", day.Lines[0].Note);
        Assert.Equal(15, day.Lines[1].Minutes);
        Assert.Equal(string.Empty, day.Lines[1].Note);
        Assert.Equal("a", Assert.Single(day.Lines[1].Sources).StopwatchId);
        Assert.Equal(0, day.DriftMinutes);
    }

    [Fact]
    public void Add_drift_as_line_ignores_negative_drift()
    {
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.Adjust(lines, 0, 75));

        Assert.Equal(EditDayResult.Unchanged, _service.AddDriftAsLine(CompanyId, November, Nov2, 15, string.Empty));
        Assert.Single(_service.GetDays(CompanyId, November)[0].Lines);
    }

    [Fact]
    public void Add_drift_as_line_with_part_of_the_drift_keeps_the_rest_as_drift()
    {
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.Adjust(lines, 0, 30));

        Assert.Equal(EditDayResult.Saved, _service.AddDriftAsLine(CompanyId, November, Nov2, 20, "x"));

        var day = _service.GetDays(CompanyId, November)[0];
        Assert.Equal(2, day.Lines.Count);
        Assert.Equal(20, day.Lines[1].Minutes);
        Assert.Equal("x", day.Lines[1].Note);
        Assert.Equal(10, day.DriftMinutes);
    }

    [Theory]
    [InlineData(31)]
    [InlineData(0)]
    [InlineData(-5)]
    public void Add_drift_as_line_refuses_a_time_outside_the_drift(int minutes)
    {
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.Adjust(lines, 0, 30));

        Assert.Equal(EditDayResult.Unchanged, _service.AddDriftAsLine(CompanyId, November, Nov2, minutes, "x"));
        Assert.Single(_service.GetDays(CompanyId, November)[0].Lines);
    }

    [Fact]
    public void Add_drift_as_line_is_refused_on_a_sent_invoice()
    {
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.Adjust(lines, 0, 45));
        _service.MarkSent(CompanyId, November, confirmChanged: false);

        Assert.Equal(EditDayResult.InvoiceSent, _service.AddDriftAsLine(CompanyId, November, Nov2, 15, string.Empty));
    }

    [Fact]
    public void Merging_days_moves_the_time_to_the_target_without_drift_and_keeps_the_emptied_day_edited()
    {
        var result = _service.MergeDays(CompanyId, November, [(Nov2, 0), (Nov3, 0)], Nov3);

        Assert.Equal(EditDayResult.Saved, result);
        var days = _service.GetDays(CompanyId, November);
        Assert.Empty(days[0].Lines);
        Assert.True(days[0].Edited);
        var merged = Assert.Single(days[1].Lines);
        Assert.Equal(90, merged.Minutes);
        Assert.Equal([new InvoiceLineMove(Nov2, 60)], merged.MovedIn);
        Assert.All(days, d => Assert.Equal(0, d.DriftMinutes));
        Assert.Equal(2, _invoices.GetStoredDays(_invoices.Get(CompanyId, November)!.Id).Count);
    }

    [Fact]
    public void Merging_days_is_refused_when_sent_or_when_days_have_a_gap()
    {
        _sessions.Items.Add(new Session(5, "a", Utc(2026, 11, 5, 9), Utc(2026, 11, 5, 9, 30)));

        Assert.Equal(EditDayResult.Unchanged, _service.MergeDays(CompanyId, November, [(Nov2, 0), (new DateOnly(2026, 11, 5), 0)], Nov2));
        Assert.Equal(EditDayResult.Unchanged, _service.MergeDays(CompanyId, November, [(Nov2, 0), (Nov3, 0)], new DateOnly(2026, 11, 5)));
        Assert.Equal(EditDayResult.Unchanged, _service.MergeDays(CompanyId, November, [(Nov2, 0)], Nov2));
        Assert.Null(_invoices.Get(CompanyId, November));

        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false));

        Assert.Equal(EditDayResult.InvoiceSent, _service.MergeDays(CompanyId, November, [(Nov2, 0), (Nov3, 0)], Nov2));
    }

    [Fact]
    public void A_sent_invoice_rejects_edits_and_freezes_the_days()
    {
        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false));

        var result = _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.Adjust(lines, 0, 45));

        Assert.Equal(EditDayResult.InvoiceSent, result);
        var invoice = _invoices.Get(CompanyId, November)!;
        Assert.Equal(InvoiceStatus.Sent, invoice.Status);
        Assert.Equal(2, _invoices.GetStoredDays(invoice.Id).Count);
        Assert.All(_invoices.GetStoredDays(invoice.Id), d => Assert.False(d.Edited));
        Assert.Equal(MarkSentResult.AlreadySent, _service.MarkSent(CompanyId, November, confirmChanged: false));
        Assert.Equal(InvoiceMonthStatus.Sent, _service.GetMonths(CompanyId)[0].Status);
    }

    [Fact]
    public void A_sent_invoice_ignores_time_tracked_later()
    {
        _service.MarkSent(CompanyId, November, confirmChanged: false);
        _sessions.Items.Add(new Session(9, "a", Utc(2026, 11, 4, 9), Utc(2026, 11, 4, 10)));

        var days = _service.GetDays(CompanyId, November);

        Assert.Equal([Nov2, Nov3], days.Select(d => d.Date).ToArray());
    }

    [Fact]
    public void Mark_pending_makes_unedited_days_live_again()
    {
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.Adjust(lines, 0, 45));
        _service.MarkSent(CompanyId, November, confirmChanged: false);

        Assert.True(_service.MarkPending(CompanyId, November));

        var invoice = _invoices.Get(CompanyId, November)!;
        Assert.Equal(InvoiceStatus.Pending, invoice.Status);
        Assert.Equal([Nov2], _invoices.GetStoredDays(invoice.Id).Select(d => d.Date).ToArray());
        Assert.False(_service.MarkPending(CompanyId, November));
    }

    [Fact]
    public void Mark_paid_works_only_from_sent_and_mark_unpaid_goes_back_to_sent()
    {
        Assert.False(_service.MarkPaid(CompanyId, November));
        Assert.False(_service.MarkUnpaid(CompanyId, November));
        _service.MarkSent(CompanyId, November, confirmChanged: false);
        var sent = _invoices.Get(CompanyId, November)!;

        Assert.False(_service.MarkUnpaid(CompanyId, November));
        Assert.True(_service.MarkPaid(CompanyId, November));

        var paid = _invoices.Get(CompanyId, November)!;
        Assert.Equal(InvoiceStatus.Paid, paid.Status);
        Assert.NotNull(paid.PaidUtc);
        Assert.Equal(sent.Number, paid.Number);
        Assert.Equal(sent.SentUtc, paid.SentUtc);
        Assert.Equal(sent.SnapshotJson, paid.SnapshotJson);
        Assert.Equal(InvoiceMonthStatus.Paid, _service.GetMonths(CompanyId)[0].Status);
        Assert.False(_service.MarkPaid(CompanyId, November));

        Assert.True(_service.MarkUnpaid(CompanyId, November));

        var back = _invoices.Get(CompanyId, November)!;
        Assert.Equal(InvoiceStatus.Sent, back.Status);
        Assert.Null(back.PaidUtc);
        Assert.Equal(sent.SnapshotJson, back.SnapshotJson);
        Assert.Equal(InvoiceMonthStatus.Sent, _service.GetMonths(CompanyId)[0].Status);
    }

    [Fact]
    public void A_paid_invoice_refuses_mark_pending_and_edits()
    {
        _service.MarkSent(CompanyId, November, confirmChanged: false);
        _service.MarkPaid(CompanyId, November);

        Assert.False(_service.MarkPending(CompanyId, November));
        Assert.Equal(EditDayResult.InvoiceSent, _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.Adjust(lines, 0, 45)));
        Assert.Equal(EditDayResult.InvoiceSent, _service.MergeDays(CompanyId, November, [(Nov2, 0), (Nov3, 0)], Nov2));
        Assert.False(_service.SetReportedMinutes(CompanyId, November, 90));
        Assert.Equal(MarkSentResult.AlreadySent, _service.MarkSent(CompanyId, November, confirmChanged: false));
        Assert.Equal(InvoiceStatus.Paid, _invoices.Get(CompanyId, November)!.Status);
        var day = _service.GetStopwatchDay(CompanyId, November, Nov2, "a");
        Assert.True(day.IsSent);
        Assert.NotNull(day.PaidUtc);
    }

    [Fact]
    public async Task Generating_shows_the_next_number_without_assigning_it()
    {
        UseTemplate("Invoice {{period.month}} {{hours}}");
        Allocate(Nov2);
        var destination = Path.Combine(_folder, "out", "gen.pdf");

        var generated = await _service.GenerateAsync(CompanyId, November, destination, CancellationToken.None);

        Assert.Equal(5, generated.InvoiceNumber);
        Assert.Null(_invoices.Get(CompanyId, November)!.Number);
        Assert.Equal(5, _companies.Get(CompanyId)!.NextInvoiceNumber);
    }

    [Fact]
    public void Mark_sent_assigns_the_number_and_pending_then_sent_keeps_it()
    {
        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false));
        Assert.Equal(5, _invoices.Get(CompanyId, November)!.Number);
        Assert.Equal(6, _companies.Get(CompanyId)!.NextInvoiceNumber);

        Assert.True(_service.MarkPending(CompanyId, November));
        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false));

        Assert.Equal(5, _invoices.Get(CompanyId, November)!.Number);
        Assert.Equal(6, _companies.Get(CompanyId)!.NextInvoiceNumber);
    }

    [Fact]
    public async Task Mark_sent_asks_when_the_input_changed_since_generation()
    {
        UseTemplate("Invoice {{period.month}} {{hours}}");
        Allocate(Nov2);
        var destination = Path.Combine(_folder, "out", "inv.pdf");
        var generated = await _service.GenerateAsync(CompanyId, November, destination, CancellationToken.None);
        Assert.Equal(GenerateOutcome.Generated, generated.Outcome);
        Assert.Equal(5, generated.InvoiceNumber);
        Assert.True(File.Exists(destination));

        // A change after generation.
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.Adjust(lines, 0, 45));
        Assert.Equal(MarkSentResult.ChangedSinceGeneration, _service.MarkSent(CompanyId, November, confirmChanged: false));
        Assert.Equal(InvoiceStatus.Pending, _invoices.Get(CompanyId, November)!.Status);

        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: true));
        var snapshot = _invoices.Get(CompanyId, November)!.SnapshotJson;
        Assert.Contains("\"Minutes\":45", snapshot);
        Assert.Contains("inv.pdf", snapshot);
    }

    [Fact]
    public async Task Mark_sent_needs_no_confirmation_when_nothing_changed()
    {
        UseTemplate("Invoice {{period.month}} {{hours}}");
        Allocate(Nov2);
        var destination = Path.Combine(_folder, "out", "inv.pdf");
        await _service.GenerateAsync(CompanyId, November, destination, CancellationToken.None);

        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false));
    }

    [Fact]
    public async Task Generation_is_blocked_by_a_placeholder_error_used_in_the_template()
    {
        UseTemplate("Total {{bad}} {{good}}");
        _companies.Placeholders[CompanyId] =
        [
            new PlaceholderDefinition(1, CompanyId, "bad", PlaceholderKind.Script, "throw new Error('nope')", false, 0),
            new PlaceholderDefinition(2, CompanyId, "good", PlaceholderKind.Static, "fine", false, 1),
            new PlaceholderDefinition(3, CompanyId, "unused", PlaceholderKind.Script, "return (", false, 2),
        ];
        var destination = Path.Combine(_folder, "out", "inv.pdf");

        var result = await _service.GenerateAsync(CompanyId, November, destination, CancellationToken.None);

        Assert.Equal(GenerateOutcome.Blocked, result.Outcome);
        var block = Assert.Single(result.Blocks!);
        Assert.Equal(GenerateBlockKind.PlaceholderError, block.Kind);
        Assert.Equal("bad", block.Alias);
        Assert.Equal(ScriptErrorCode.Runtime, block.ErrorCode);
        Assert.False(File.Exists(destination));
        Assert.Null(_invoices.Get(CompanyId, November));
    }

    [Fact]
    public async Task Nothing_is_generated_when_no_line_has_a_note()
    {
        UseTemplate("Invoice {{hours}}");
        var destination = Path.Combine(_folder, "out", "inv.pdf");

        var result = await _service.GenerateAsync(CompanyId, November, destination, CancellationToken.None);

        Assert.Equal(GenerateOutcome.NothingAllocated, result.Outcome);
        Assert.False(File.Exists(destination));
    }

    [Fact]
    public void Reported_time_replaces_the_billed_total_in_summary_and_month_row()
    {
        Allocate(Nov2);

        Assert.True(_service.SetReportedMinutes(CompanyId, November, 150));

        var summary = _service.GetSummary(CompanyId, November);
        Assert.Equal(new InvoiceSummary(60, 30, 90, 150, 150, 150m, 60m, "EUR"), summary);
        var row = _service.GetMonths(CompanyId)[0];
        Assert.Equal(150, row.InvoicedMinutes);
        Assert.Equal(150, row.ReportedMinutes);
        Assert.Equal(90, row.TrackedMinutes);
        Assert.Equal(150m, row.Amount);
        Assert.Equal(60, _service.GetSummary(CompanyId, November).BilledMinutes);

        Assert.True(_service.SetReportedMinutes(CompanyId, November, null));
        Assert.Equal(new InvoiceSummary(60, 30, 90, 60, null, 60m, 60m, "EUR"), _service.GetSummary(CompanyId, November));
    }

    [Fact]
    public void Default_sample_hours_use_reported_time_then_billed_time_then_one()
    {
        Assert.Equal(1m, _service.GetDefaultSampleHours(CompanyId));

        Allocate(Nov2);
        Assert.Equal(1m, _service.GetDefaultSampleHours(CompanyId));

        _service.EditDay(CompanyId, November, Nov3, lines => InvoiceLineEditor.SetNote(lines, 0, "more"));
        Assert.Equal(1.5m, _service.GetDefaultSampleHours(CompanyId));

        _service.SetReportedMinutes(CompanyId, November, 450);
        Assert.Equal(7.5m, _service.GetDefaultSampleHours(CompanyId));
    }

    [Fact]
    public void Reported_time_is_validated_and_clearing_without_a_row_does_nothing()
    {
        Assert.True(_service.SetReportedMinutes(CompanyId, November, null));
        Assert.Null(_invoices.Get(CompanyId, November));

        Assert.False(_service.SetReportedMinutes(CompanyId, November, 0));
        Assert.False(_service.SetReportedMinutes(CompanyId, November, InvoiceBilling.MaxReportedMinutes + 1));
        Assert.Null(_invoices.Get(CompanyId, November));

        Assert.True(_service.SetReportedMinutes(CompanyId, November, InvoiceBilling.MaxReportedMinutes));
        Assert.Equal(InvoiceBilling.MaxReportedMinutes, _invoices.Get(CompanyId, November)!.ReportedMinutes);
    }

    [Fact]
    public async Task Reported_time_allows_generation_without_noted_lines_and_feeds_the_values()
    {
        UseTemplate("Invoice {{hours}}");
        var destination = Path.Combine(_folder, "out", "inv.pdf");
        var before = await _service.GenerateAsync(CompanyId, November, destination, CancellationToken.None);
        Assert.Equal(GenerateOutcome.NothingAllocated, before.Outcome);

        _service.SetReportedMinutes(CompanyId, November, 120);
        var result = await _service.GenerateAsync(CompanyId, November, destination, CancellationToken.None);

        Assert.Equal(GenerateOutcome.Generated, result.Outcome);
        _companies.Update(_companies.Get(CompanyId)! with { FileNamePattern = "{{hours}}" });
        Assert.Equal("2.pdf", _service.SuggestFileName(CompanyId, November));
    }

    [Fact]
    public async Task Changing_the_reported_time_changes_the_input_hash()
    {
        UseTemplate("{{hours}}");
        _service.SetReportedMinutes(CompanyId, November, 120);
        await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "o", "a.pdf"), CancellationToken.None);

        _service.SetReportedMinutes(CompanyId, November, 180);

        Assert.Equal(MarkSentResult.ChangedSinceGeneration, _service.MarkSent(CompanyId, November, confirmChanged: false));
    }

    [Fact]
    public void Reported_time_is_refused_when_sent_and_kept_after_mark_pending()
    {
        _service.SetReportedMinutes(CompanyId, November, 120);
        _service.MarkSent(CompanyId, November, confirmChanged: false);

        Assert.False(_service.SetReportedMinutes(CompanyId, November, 30));
        Assert.False(_service.SetReportedMinutes(CompanyId, November, null));
        Assert.Equal(120, _service.GetSummary(CompanyId, November).InvoicedMinutes);
        Assert.Equal(120, _service.GetMonths(CompanyId)[0].InvoicedMinutes);

        Assert.True(_service.MarkPending(CompanyId, November));
        Assert.Equal(120, _invoices.Get(CompanyId, November)!.ReportedMinutes);
        Assert.True(_service.SetReportedMinutes(CompanyId, November, 30));
    }

    [Fact]
    public async Task Renaming_a_service_after_generation_does_not_change_the_input_hash()
    {
        UseTemplate("{{hours}}");
        _companies.AddService(new CompanyService("s1", CompanyId, "Testing", 0));
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.SetService(InvoiceLineEditor.SetNote(lines, 0, "work"), 0, "s1"));
        await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "o", "a.pdf"), CancellationToken.None);

        _companies.RenameService("s1", "QA");

        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false));
    }

    private static readonly InvoicePeriod October = InvoicePeriod.From(new DateOnly(2026, 10, 5));

    private void SetupServices()
    {
        _companies.AddService(new CompanyService("s1", CompanyId, "Testing", 0));
        _companies.AddService(new CompanyService("s2", CompanyId, "Support", 1));
        _companies.Update(_companies.Get(CompanyId)! with { DefaultServiceName = "General" });
    }

    private void ChangeServices()
    {
        _companies.RenameService("s1", "QA");
        _companies.DeleteService("s2");
        _companies.Update(_companies.Get(CompanyId)! with { DefaultServiceName = "Misc" });
    }

    private async Task GenerateNovemberAsync(string file = "a.pdf")
    {
        UseTemplate("{{hours}}");
        Allocate(Nov2);
        var result = await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "o", file), CancellationToken.None);
        Assert.Equal(GenerateOutcome.Generated, result.Outcome);
    }

    [Fact]
    public async Task A_generated_month_keeps_its_saved_service_names_and_default_name()
    {
        SetupServices();
        await GenerateNovemberAsync();

        ChangeServices();

        var company = _companies.Get(CompanyId)!;
        var (services, defaultName, _) = _service.GetServiceContext(company, November);
        Assert.Equal("General", defaultName);
        Assert.Equal(["Testing", "Support"], services.Select(s => s.Name));
        Assert.All(services, s => Assert.False(s.IsDeleted));

        // Regenerating keeps the saved names and does not count as a change.
        var again = await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "o", "b.pdf"), CancellationToken.None);
        Assert.Equal(GenerateOutcome.Generated, again.Outcome);
        Assert.Equal("General", _service.GetServiceContext(company, November).DefaultServiceName);
        Assert.Equal("Testing", _service.GetServiceContext(company, November).Services.First(x => x.Id == "s1").Name);
        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false));
    }

    [Fact]
    public async Task A_month_that_was_never_generated_uses_the_live_services()
    {
        SetupServices();
        await GenerateNovemberAsync();
        ChangeServices();

        var (services, defaultName, _) = _service.GetServiceContext(_companies.Get(CompanyId)!, October);

        Assert.Equal("Misc", defaultName);
        Assert.Equal("QA", services.First(s => s.Id == "s1").Name);
        Assert.True(services.First(s => s.Id == "s2").IsDeleted);
    }

    [Fact]
    public async Task A_service_added_after_generation_is_used_and_added_to_the_copy_on_regeneration()
    {
        SetupServices();
        await GenerateNovemberAsync();
        _companies.AddService(new CompanyService("s3", CompanyId, "Design", 2));
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.SetService(lines, 0, "s3"));

        Assert.Equal("Design", _service.GetServiceContext(_companies.Get(CompanyId)!, November).Services.First(x => x.Id == "s3").Name);

        await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "o", "b.pdf"), CancellationToken.None);
        _companies.RenameService("s3", "UX");

        var services = _service.GetServiceContext(_companies.Get(CompanyId)!, November).Services;
        Assert.Equal("Design", services.First(x => x.Id == "s3").Name);
        Assert.Equal("Testing", services.First(x => x.Id == "s1").Name);
    }

    [Fact]
    public async Task A_sent_month_stays_frozen()
    {
        SetupServices();
        await GenerateNovemberAsync();
        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false));

        ChangeServices();
        _companies.AddService(new CompanyService("s3", CompanyId, "Design", 2));

        var (services, defaultName, _) = _service.GetServiceContext(_companies.Get(CompanyId)!, November);
        Assert.Equal("General", defaultName);
        Assert.Equal("Testing", services.First(x => x.Id == "s1").Name);
        Assert.Equal("Support", services.First(x => x.Id == "s2").Name);
        Assert.False(services.First(x => x.Id == "s2").IsDeleted);
    }

    [Fact]
    public void Marking_sent_saves_the_copy_when_the_month_was_not_generated()
    {
        SetupServices();
        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false));

        ChangeServices();

        var (services, defaultName, _) = _service.GetServiceContext(_companies.Get(CompanyId)!, November);
        Assert.Equal("General", defaultName);
        Assert.Equal(["Testing", "Support"], services.Select(x => x.Name));
    }

    [Fact]
    public void A_sent_invoice_without_a_copy_uses_the_live_services()
    {
        SetupServices();
        var invoice = _invoices.GetOrCreate(CompanyId, October);
        _invoices.MarkSent(invoice.Id, Utc(2026, 11, 1, 0), "{\"Rate\":60,\"Currency\":\"EUR\",\"Minutes\":60,\"Amount\":60,\"Values\":{},\"FileName\":null,\"TemplateSha256\":null}", []);
        ChangeServices();

        var (services, defaultName, _) = _service.GetServiceContext(_companies.Get(CompanyId)!, October);
        Assert.Equal("Misc", defaultName);
        Assert.Equal("QA", services.First(s => s.Id == "s1").Name);
    }

    [Fact]
    public async Task Renaming_a_service_in_a_month_changes_only_that_month()
    {
        SetupServices();
        await GenerateNovemberAsync();
        var company = _companies.Get(CompanyId)!;

        Assert.True(_service.RenameMonthService(CompanyId, November, "s1", "  Quality  "));

        Assert.Equal("Quality", _service.GetServiceContext(company, November).Services.First(x => x.Id == "s1").Name);
        Assert.Equal("Support", _service.GetServiceContext(company, November).Services.First(x => x.Id == "s2").Name);
        Assert.Equal("Testing", _service.GetServiceContext(company, October).Services.First(x => x.Id == "s1").Name);
        Assert.Equal("Testing", _companies.GetServices(CompanyId, includeDeleted: true).First(x => x.Id == "s1").Name);
    }

    [Fact]
    public void Renaming_a_service_creates_the_copy_when_the_month_has_none()
    {
        SetupServices();
        Assert.Null(_invoices.Get(CompanyId, November));

        Assert.True(_service.RenameMonthService(CompanyId, November, "s1", "Quality"));
        _companies.RenameService("s2", "Later");

        var (services, defaultName, _) = _service.GetServiceContext(_companies.Get(CompanyId)!, November);
        Assert.Equal("Quality", services.First(x => x.Id == "s1").Name);
        Assert.Equal("Support", services.First(x => x.Id == "s2").Name);
        Assert.Equal("General", defaultName);
    }

    [Fact]
    public async Task A_blank_or_unknown_service_name_is_ignored()
    {
        SetupServices();
        await GenerateNovemberAsync();

        Assert.False(_service.RenameMonthService(CompanyId, November, "s1", "   "));
        Assert.False(_service.RenameMonthService(CompanyId, November, "nope", "X"));
        Assert.False(_service.SetMonthDefaultServiceName(CompanyId, November, " "));

        var (services, defaultName, _) = _service.GetServiceContext(_companies.Get(CompanyId)!, November);
        Assert.Equal("Testing", services.First(x => x.Id == "s1").Name);
        Assert.Equal("General", defaultName);
    }

    [Fact]
    public async Task The_default_service_name_is_set_per_month()
    {
        SetupServices();
        await GenerateNovemberAsync();

        Assert.True(_service.SetMonthDefaultServiceName(CompanyId, November, " Consulting "));

        var company = _companies.Get(CompanyId)!;
        Assert.Equal("Consulting", _service.GetServiceContext(company, November).DefaultServiceName);
        Assert.Equal("General", _service.GetServiceContext(company, October).DefaultServiceName);
        Assert.Equal("General", company.DefaultServiceName);
    }

    [Fact]
    public async Task A_rename_marks_a_generated_month_as_changed()
    {
        SetupServices();
        UseTemplate("{{hours}}");
        Allocate(Nov2);
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.SetService(lines, 0, "s1"));
        await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "o", "a.pdf"), CancellationToken.None);

        _service.RenameMonthService(CompanyId, November, "s1", "Quality");

        Assert.Equal(MarkSentResult.ChangedSinceGeneration, _service.MarkSent(CompanyId, November, confirmChanged: false));
    }

    [Fact]
    public async Task A_sent_month_refuses_service_name_changes()
    {
        SetupServices();
        UseTemplate("{{hours}}");
        Allocate(Nov2);
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.SetService(lines, 0, "s1"));
        await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "o", "a.pdf"), CancellationToken.None);
        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false));

        Assert.False(_service.RenameMonthService(CompanyId, November, "s1", "Quality"));
        Assert.False(_service.RenameMonthService(CompanyId, November, "s1", "return 'x'", PlaceholderKind.Script));
        Assert.False(_service.SetMonthDefaultServiceName(CompanyId, November, "Consulting"));

        var (services, defaultName, defaultKind) = _service.GetServiceContext(_companies.Get(CompanyId)!, November);
        Assert.Equal("Testing", services.First(x => x.Id == "s1").Name);
        Assert.Equal(PlaceholderKind.Static, services.First(x => x.Id == "s1").Kind);
        Assert.Equal("General", defaultName);
        Assert.Equal(PlaceholderKind.Static, defaultKind);
    }

    [Fact]
    public async Task A_month_service_can_become_a_script_and_keeps_its_kind_in_the_copy()
    {
        SetupServices();
        await GenerateNovemberAsync();

        Assert.True(_service.RenameMonthService(CompanyId, November, "s1", "return 'Quality'", PlaceholderKind.Script));
        Assert.True(_service.SetMonthDefaultServiceName(CompanyId, November, "return 'Consulting'", PlaceholderKind.Script));
        _companies.RenameService("s2", "Later");

        var company = _companies.Get(CompanyId)!;
        var (services, defaultName, defaultKind) = _service.GetServiceContext(company, November);
        Assert.Equal(PlaceholderKind.Script, services.First(x => x.Id == "s1").Kind);
        Assert.Equal(PlaceholderKind.Static, services.First(x => x.Id == "s2").Kind);
        Assert.Equal("return 'Consulting'", defaultName);
        Assert.Equal(PlaceholderKind.Script, defaultKind);

        var names = _service.ResolveServiceNames(CompanyId, November);
        Assert.Equal("Quality", names.Services.First(x => x.Id == "s1").Name);
        Assert.Equal("Consulting", names.DefaultName);
        Assert.Equal(PlaceholderKind.Static, _service.GetServiceContext(company, October).Services.First(x => x.Id == "s1").Kind);
    }

    [Fact]
    public void A_copy_saved_before_service_kinds_existed_reads_as_static()
    {
        SetupServices();
        var invoice = _invoices.GetOrCreate(CompanyId, November);
        _invoices.SetServicesJson(invoice.Id, "{\"DefaultServiceName\":\"Old\",\"Services\":[{\"Id\":\"s1\",\"Name\":\"Legacy\",\"SortOrder\":0,\"IsDeleted\":false}]}");

        var (services, defaultName, defaultKind) = _service.GetServiceContext(_companies.Get(CompanyId)!, November);

        Assert.Equal("Old", defaultName);
        Assert.Equal(PlaceholderKind.Static, defaultKind);
        Assert.Equal(("Legacy", PlaceholderKind.Static), (services.First(x => x.Id == "s1").Name, services.First(x => x.Id == "s1").Kind));
    }

    [Fact]
    public void Service_names_resolve_static_markers_and_scripts_that_read_placeholders()
    {
        _companies.Placeholders[CompanyId] = [new PlaceholderDefinition(1, CompanyId, "client", PlaceholderKind.Static, "Acme", false, 0)];
        _companies.AddService(new CompanyService("s1", CompanyId, "Work for {{client}} in {{period.month}} {{nope}}", 0));
        _companies.AddService(new CompanyService("s2", CompanyId, "return ph('client') + '!'", 1, false, PlaceholderKind.Script));
        _companies.Update(_companies.Get(CompanyId)! with { DefaultServiceName = "{{company.name}} general" });

        var names = _service.ResolveServiceNames(CompanyId, November);

        Assert.Equal(["Work for Acme in 2026-11 {{nope}}", "Acme!"], names.Services.Select(x => x.Name));
        Assert.Equal("ACME general", names.DefaultName);
        Assert.All(names.ByService.Values, r => Assert.True(r.IsOk));
    }

    [Fact]
    public async Task Generation_is_blocked_by_a_service_name_script_error_of_a_used_service()
    {
        UseTemplate("{{hours}}");
        _companies.AddService(new CompanyService("s1", CompanyId, "throw new Error('nope')", 0, false, PlaceholderKind.Script));
        _companies.AddService(new CompanyService("s2", CompanyId, "return (", 1, false, PlaceholderKind.Script));
        Allocate(Nov2);
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.SetService(lines, 0, "s1"));

        var result = await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "out", "inv.pdf"), CancellationToken.None);

        Assert.Equal(GenerateOutcome.Blocked, result.Outcome);
        var block = Assert.Single(result.Blocks!);
        Assert.Equal(GenerateBlockKind.ServiceNameError, block.Kind);
        Assert.Equal("throw new Error('nope')", block.Alias);
        Assert.Equal(ScriptErrorCode.Runtime, block.ErrorCode);
    }

    [Fact]
    public async Task Generation_is_blocked_by_a_default_service_name_script_error_when_lines_use_the_default()
    {
        UseTemplate("{{hours}}");
        _companies.Update(_companies.Get(CompanyId)! with { DefaultServiceName = "return (", DefaultServiceKind = PlaceholderKind.Script });
        Allocate(Nov2);

        var result = await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "out", "inv.pdf"), CancellationToken.None);

        Assert.Equal(GenerateOutcome.Blocked, result.Outcome);
        var block = Assert.Single(result.Blocks!);
        Assert.Equal(GenerateBlockKind.ServiceNameError, block.Kind);
        Assert.Null(block.Alias);
        Assert.Equal(ScriptErrorCode.Syntax, block.ErrorCode);
    }

    [Fact]
    public async Task Generation_is_blocked_by_a_default_service_name_script_error_when_reported_hours_create_the_default_row()
    {
        UseTemplate("{{hours}}");
        _companies.AddService(new CompanyService("s1", CompanyId, "Work", 0));
        _companies.Update(_companies.Get(CompanyId)! with { DefaultServiceName = "return (", DefaultServiceKind = PlaceholderKind.Script });
        Allocate(Nov2);
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.SetService(lines, 0, "s1"));
        Assert.True(_service.SetReportedMinutes(CompanyId, November, 450));

        var result = await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "out", "inv.pdf"), CancellationToken.None);

        Assert.Equal(GenerateOutcome.Blocked, result.Outcome);
        var block = Assert.Single(result.Blocks!);
        Assert.Equal(GenerateBlockKind.ServiceNameError, block.Kind);
        Assert.Null(block.Alias);
    }

    [Fact]
    public async Task Generation_is_blocked_by_a_default_service_name_script_error_when_reported_hours_drop_the_default_row()
    {
        UseTemplate("{{hours}}");
        _companies.Update(_companies.Get(CompanyId)! with { DefaultServiceName = "return (", DefaultServiceKind = PlaceholderKind.Script });
        _companies.AddService(new CompanyService("s1", CompanyId, "Work", 0));
        Allocate(Nov2);
        Allocate(Nov3);
        _service.EditDay(CompanyId, November, Nov2, lines => InvoiceLineEditor.SetService(lines, 0, "s1"));
        // Billed: 60 min on s1 and 30 min unassigned. Reporting 40 removes the default row.
        Assert.True(_service.SetReportedMinutes(CompanyId, November, 40));

        var result = await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "out", "inv.pdf"), CancellationToken.None);

        Assert.Equal(GenerateOutcome.Blocked, result.Outcome);
        var block = Assert.Single(result.Blocks!);
        Assert.Equal(GenerateBlockKind.ServiceNameError, block.Kind);
        Assert.Null(block.Alias);
    }

    [Fact]
    public void A_service_name_draft_renders_for_the_sample_invoice()
    {
        var ok = _service.RenderServiceNameForSample(CompanyId, 2m, "return period.name", PlaceholderKind.Script);
        var bad = _service.RenderServiceNameForSample(CompanyId, 2m, "return (", PlaceholderKind.Script);

        Assert.True(ok.IsOk);
        Assert.False(bad.IsOk);
    }

    [Fact]
    public async Task Only_noted_lines_reach_the_file_values_and_hash()
    {
        UseTemplate("{{hours}}");
        Allocate(Nov2);
        var withUnallocated = await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "o", "a.pdf"), CancellationToken.None);
        Assert.Equal(GenerateOutcome.Generated, withUnallocated.Outcome);
        var hash = _invoices.Get(CompanyId, November)!.GeneratedInputHash;

        // More unallocated time does not change what is billed, so nothing counts as changed.
        _sessions.Items.Add(new Session(8, "a", Utc(2026, 11, 6, 9), Utc(2026, 11, 6, 10)));
        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false));
        Assert.NotNull(hash);
    }

    [Fact]
    public async Task Generation_is_blocked_without_template_or_converter()
    {
        var noTemplate = await _service.GenerateAsync(CompanyId, November, Path.Combine(_folder, "a.pdf"), CancellationToken.None);
        Assert.Contains(noTemplate.Blocks!, b => b.Kind == GenerateBlockKind.NoTemplate);

        UseTemplate("x");
        var noConverter = await CreateService(new StubConverter(available: false))
            .GenerateAsync(CompanyId, November, Path.Combine(_folder, "a.pdf"), CancellationToken.None);
        Assert.Contains(noConverter.Blocks!, b => b.Kind == GenerateBlockKind.NoConverter);
    }

    [Fact]
    public void Template_warnings_list_unknown_markers_and_unused_placeholders()
    {
        UseTemplate("{{hours}} {{mystery}} {{used}}");
        _companies.Placeholders[CompanyId] =
        [
            new PlaceholderDefinition(1, CompanyId, "used", PlaceholderKind.Static, "x", false, 0),
            new PlaceholderDefinition(2, CompanyId, "spare", PlaceholderKind.Static, "y", false, 1),
        ];

        var warnings = _service.GetTemplateWarnings(CompanyId);

        Assert.Equal(["mystery"], warnings.UnknownMarkers);
        Assert.Equal(["spare"], warnings.UnusedPlaceholders);
    }

    [Fact]
    public void Template_warnings_include_file_name_markers_even_without_a_template()
    {
        _companies.Update(_companies.Get(CompanyId)! with { FileNamePattern = "{{period.month}}_{{used}}_{{mystery}}" });
        _companies.Placeholders[CompanyId] =
        [
            new PlaceholderDefinition(1, CompanyId, "used", PlaceholderKind.Static, "x", false, 0),
            new PlaceholderDefinition(2, CompanyId, "spare", PlaceholderKind.Static, "y", false, 1),
        ];

        var warnings = _service.GetTemplateWarnings(CompanyId);

        Assert.False(warnings.HasTemplate);
        Assert.Equal(["period.month", "used", "mystery"], warnings.Markers);
        Assert.Equal(["mystery"], warnings.UnknownMarkers);
        Assert.Equal(["spare"], warnings.UnusedPlaceholders);
    }

    [Fact]
    public void A_built_in_alias_with_a_static_row_overrides_the_value_but_not_the_summary()
    {
        Allocate(Nov2);
        _companies.Update(_companies.Get(CompanyId)! with { FileNamePattern = "{{company.name}}-{{hours}}-{{currency}}" });
        _companies.Placeholders[CompanyId] =
        [
            new PlaceholderDefinition(1, CompanyId, "company.name", PlaceholderKind.Static, "Override", false, 0),
            new PlaceholderDefinition(2, CompanyId, "currency", PlaceholderKind.Automatic, string.Empty, false, 1),
        ];

        Assert.Equal("Override-1-EUR.pdf", _service.SuggestFileName(CompanyId, November));
        Assert.Equal(new InvoiceSummary(60, 30, 90, 60, null, 60m, 60m, "EUR"), _service.GetSummary(CompanyId, November));
    }

    [Fact]
    public void An_automatic_row_shows_the_computed_built_in_value()
    {
        _companies.Placeholders[CompanyId] = [new PlaceholderDefinition(1, CompanyId, "currency", PlaceholderKind.Automatic, string.Empty, false, 0)];

        var result = _service.ResolvePlaceholdersForSample(CompanyId, 1m)["currency"];

        Assert.True(result.IsOk);
        Assert.Equal("EUR", result.Value);
    }

    [Fact]
    public void A_sent_invoice_freezes_an_overridden_built_in()
    {
        Allocate(Nov2);
        _companies.Update(_companies.Get(CompanyId)! with { FileNamePattern = "{{company.name}}-{{currency}}" });
        _companies.Placeholders[CompanyId] =
        [
            new PlaceholderDefinition(1, CompanyId, "company.name", PlaceholderKind.Static, "Frozen", false, 0),
            new PlaceholderDefinition(2, CompanyId, "currency", PlaceholderKind.Automatic, string.Empty, false, 1),
        ];

        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false));
        var snapshot = _invoices.Get(CompanyId, November)!.SnapshotJson!;
        Assert.Contains("Frozen", snapshot);

        _companies.Placeholders[CompanyId] = [new PlaceholderDefinition(1, CompanyId, "company.name", PlaceholderKind.Static, "Changed", false, 0)];

        Assert.Equal("Frozen-EUR.pdf", _service.SuggestFileName(CompanyId, November));
    }

    [Fact]
    public void Suggested_file_name_uses_the_pattern_and_the_next_number()
    {
        _companies.Update(_companies.Get(CompanyId)! with { FileNamePattern = "{{company.name}}-{{invoice.number}}-{{period.month}}" });

        Assert.Equal("ACME-5-2026-11.pdf", _service.SuggestFileName(CompanyId, November));
    }

    [Fact]
    public void Sample_placeholders_use_the_sample_hours()
    {
        _companies.Placeholders[CompanyId] = [new PlaceholderDefinition(1, CompanyId, "total", PlaceholderKind.Script, "return hours + ' h'", false, 0)];

        var result = _service.ResolvePlaceholdersForSample(CompanyId, 2.5m);

        Assert.Equal("2.5 h", result["total"].Value);
    }

    [Fact]
    public void Sample_placeholders_show_the_next_invoice_number()
    {
        _companies.Update(_companies.Get(CompanyId)! with { NextInvoiceNumber = 7 });
        _companies.Placeholders[CompanyId] = [new PlaceholderDefinition(1, CompanyId, InvoiceBuiltins.InvoiceNumber, PlaceholderKind.Automatic, string.Empty, false, 0)];

        var result = _service.ResolvePlaceholdersForSample(CompanyId, 1m)[InvoiceBuiltins.InvoiceNumber];

        Assert.True(result.IsOk);
        Assert.Equal("7", result.Value);
    }

    [Fact]
    public void Hide_amounts_is_on_by_default_and_notifies_when_changed()
    {
        var settings = new InvoicingSettings(new FakeSettingsRepository());
        var raised = 0;
        settings.HideAmountsChanged += (_, _) => raised++;

        Assert.True(settings.HideAmounts);
        settings.HideAmounts = true;
        Assert.Equal(0, raised);
        settings.HideAmounts = false;

        Assert.False(settings.HideAmounts);
        Assert.Equal(1, raised);
    }

    private void UseNightShift()
    {
        _companies.Update(_companies.Get(CompanyId)! with { DayStartMinutes = 20 * 60 });

        // Shift 20:00 on Nov 9 to 04:00 on Nov 10, stored split at midnight.
        _sessions.Items.Add(new Session(10, "a", Utc(2026, 11, 9, 20), Utc(2026, 11, 10, 0)));
        _sessions.Items.Add(new Session(11, "a", Utc(2026, 11, 10, 0), Utc(2026, 11, 10, 4)));
    }

    [Fact]
    public void Day_start_joins_a_shift_split_at_midnight_into_one_day()
    {
        UseNightShift();

        var day = _service.GetDays(CompanyId, November).Single(d => d.Date == new DateOnly(2026, 11, 9));

        Assert.Equal(480, day.TrackedMinutes);
        Assert.DoesNotContain(_service.GetDays(CompanyId, November), d => d.Date == new DateOnly(2026, 11, 10));
        Assert.Equal(480, _service.GetStopwatchDay(CompanyId, November, new DateOnly(2026, 11, 9), "a").TrackedMinutes);
    }

    [Fact]
    public void Time_before_the_first_start_goes_to_the_previous_month_and_the_month_is_listed()
    {
        _companies.Update(_companies.Get(CompanyId)! with { DayStartMinutes = 20 * 60 });
        _sessions.Items.Add(new Session(10, "a", Utc(2026, 11, 1, 1), Utc(2026, 11, 1, 2)));

        var october = _service.GetDays(CompanyId, new InvoicePeriod(2026, 10)).Single(d => d.Date == new DateOnly(2026, 10, 31));

        Assert.Equal(60, october.TrackedMinutes);
    }

    [Fact]
    public void Running_stopwatch_names_use_the_invoice_day_range()
    {
        UseNightShift();
        _sessions.Items.Clear();
        _sessions.Items.Add(new Session(20, "a", Utc(2026, 11, 15, 8), null));  // now is Nov 15 12:00

        Assert.Equal(["English"], _service.GetRunningStopwatchNames(CompanyId, new DateOnly(2026, 11, 14)));
        Assert.Empty(_service.GetRunningStopwatchNames(CompanyId, new DateOnly(2026, 11, 15)));
    }

    private sealed class StubConverter(bool available) : IPdfConverter
    {
        public string Name => "Stub";

        public bool IsAvailable => available;

        public Task ConvertAsync(string docxPath, string outputPdfPath, CancellationToken cancellationToken)
        {
            File.WriteAllText(outputPdfPath, "%PDF-stub");
            return Task.CompletedTask;
        }
    }

    private string SentSetup(out string output, out string sent, string fileName = "inv.pdf", bool createFile = true)
    {
        output = Path.Combine(_folder, "out");
        sent = Path.Combine(_folder, "sent");
        Directory.CreateDirectory(output);
        var file = Path.Combine(output, fileName);
        if (createFile)
        {
            File.WriteAllText(file, "pdf");
        }

        _companies.Update(_companies.Get(CompanyId)! with { OutputFolder = output, SentFolder = sent });
        _invoices.SetFilePath(_invoices.GetOrCreate(CompanyId, November).Id, file);
        return file;
    }

    [Fact]
    public void Mark_sent_moves_the_file_to_the_sent_folder_and_updates_the_path()
    {
        var file = SentSetup(out _, out var sent);

        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false, out var move));

        var expected = Path.Combine(sent, "inv.pdf");
        Assert.Equal(SentFileMoveOutcome.Moved, move.Outcome);
        Assert.False(File.Exists(file));
        Assert.True(File.Exists(expected));
        Assert.Equal(expected, _invoices.Get(CompanyId, November)!.FilePath);
    }

    [Fact]
    public void Mark_sent_with_a_clash_changes_the_status_and_leaves_the_file()
    {
        var file = SentSetup(out _, out var sent);
        Directory.CreateDirectory(sent);
        File.WriteAllText(Path.Combine(sent, "inv.pdf"), "old");
        File.WriteAllText(Path.Combine(sent, "inv (2).pdf"), "old2");

        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false, out var move));

        Assert.Equal(SentFileMoveOutcome.Clash, move.Outcome);
        Assert.Equal("inv (3).pdf", move.NumberedName);
        Assert.Equal(sent, move.TargetFolder);
        Assert.Equal(InvoiceStatus.Sent, _invoices.Get(CompanyId, November)!.Status);
        Assert.True(File.Exists(file));
        Assert.Equal(file, _invoices.Get(CompanyId, November)!.FilePath);
    }

    [Fact]
    public void Resolving_a_clash_with_replace_overwrites_the_existing_file()
    {
        var file = SentSetup(out _, out var sent);
        Directory.CreateDirectory(sent);
        File.WriteAllText(Path.Combine(sent, "inv.pdf"), "old");
        _service.MarkSent(CompanyId, November, confirmChanged: false, out var move);

        var result = _service.ResolveFileClash(CompanyId, November, move.TargetFolder!, replace: true);

        var target = Path.Combine(sent, "inv.pdf");
        Assert.Equal(SentFileMoveOutcome.Moved, result.Outcome);
        Assert.Equal("pdf", File.ReadAllText(target));
        Assert.False(File.Exists(file));
        Assert.Equal(target, _invoices.Get(CompanyId, November)!.FilePath);
    }

    [Fact]
    public void Resolving_a_clash_with_save_as_uses_the_numbered_name_and_keeps_the_existing_file()
    {
        SentSetup(out _, out var sent);
        Directory.CreateDirectory(sent);
        File.WriteAllText(Path.Combine(sent, "inv.pdf"), "old");
        _service.MarkSent(CompanyId, November, confirmChanged: false, out var move);

        var result = _service.ResolveFileClash(CompanyId, November, move.TargetFolder!, replace: false);

        var target = Path.Combine(sent, "inv (2).pdf");
        Assert.Equal(SentFileMoveOutcome.Moved, result.Outcome);
        Assert.Equal("old", File.ReadAllText(Path.Combine(sent, "inv.pdf")));
        Assert.Equal("pdf", File.ReadAllText(target));
        Assert.Equal(target, _invoices.Get(CompanyId, November)!.FilePath);
    }

    [Fact]
    public void Mark_pending_moves_the_file_back_to_the_output_folder()
    {
        var file = SentSetup(out _, out _);
        _service.MarkSent(CompanyId, November, confirmChanged: false, out _);

        Assert.True(_service.MarkPending(CompanyId, November, out var move));

        Assert.Equal(SentFileMoveOutcome.Moved, move.Outcome);
        Assert.True(File.Exists(file));
        Assert.Equal(file, _invoices.Get(CompanyId, November)!.FilePath);
    }

    [Fact]
    public void Mark_pending_with_a_clash_in_the_output_folder_asks()
    {
        var file = SentSetup(out _, out var sent);
        _service.MarkSent(CompanyId, November, confirmChanged: false, out _);
        File.WriteAllText(file, "other");

        Assert.True(_service.MarkPending(CompanyId, November, out var move));

        Assert.Equal(SentFileMoveOutcome.Clash, move.Outcome);
        Assert.Equal(InvoiceStatus.Pending, _invoices.Get(CompanyId, November)!.Status);
        Assert.Equal(Path.Combine(sent, "inv.pdf"), _invoices.Get(CompanyId, November)!.FilePath);
    }

    [Fact]
    public void Without_a_sent_folder_mark_sent_does_not_move_the_file()
    {
        var file = SentSetup(out _, out _);
        _companies.Update(_companies.Get(CompanyId)! with { SentFolder = null });

        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false, out var move));

        Assert.Equal(SentFileMoveOutcome.NotNeeded, move.Outcome);
        Assert.True(File.Exists(file));
        Assert.Equal(file, _invoices.Get(CompanyId, November)!.FilePath);
    }

    [Fact]
    public void A_missing_file_is_not_moved_and_does_not_block_mark_sent()
    {
        SentSetup(out _, out _, createFile: false);

        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false, out var move));

        Assert.Equal(SentFileMoveOutcome.NotNeeded, move.Outcome);
    }

    [Fact]
    public void A_failed_move_still_marks_the_invoice_as_sent()
    {
        var file = SentSetup(out _, out var sent);
        File.WriteAllText(sent, "a file where the folder should be");

        Assert.Equal(MarkSentResult.Sent, _service.MarkSent(CompanyId, November, confirmChanged: false, out var move));

        Assert.Equal(SentFileMoveOutcome.Failed, move.Outcome);
        Assert.Equal(InvoiceStatus.Sent, _invoices.Get(CompanyId, November)!.Status);
        Assert.True(File.Exists(file));
        Assert.Equal(file, _invoices.Get(CompanyId, November)!.FilePath);
    }

    [Fact]
    public void SetFilePath_changes_only_the_path_of_a_sent_invoice()
    {
        SentSetup(out _, out _);
        _companies.Update(_companies.Get(CompanyId)! with { SentFolder = null });
        _service.MarkSent(CompanyId, November, confirmChanged: false);
        var before = _invoices.Get(CompanyId, November)!;

        Assert.True(_service.SetFilePath(CompanyId, November, Path.Combine(_folder, "found.pdf")));

        var after = _invoices.Get(CompanyId, November)!;
        Assert.Equal(Path.Combine(_folder, "found.pdf"), after.FilePath);
        Assert.Equal(before with { FilePath = after.FilePath }, after);
    }
}
