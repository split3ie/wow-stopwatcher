namespace WowStopwatcher.Core.Invoicing;

/// <summary>
/// The invoice of one company for one month. A row exists only after the first edit, generation or mark as sent.
/// </summary>
/// <param name="Id">Database id.</param>
/// <param name="CompanyId">Billed company.</param>
/// <param name="Period">Calendar month.</param>
/// <param name="Status">Pending, sent or paid.</param>
/// <param name="Number">Invoice number, assigned when the invoice is marked as sent and kept afterwards, also after it is marked pending again.</param>
/// <param name="FilePath">Path of the last generated PDF.</param>
/// <param name="GeneratedUtc">When the PDF was last generated.</param>
/// <param name="GeneratedInputHash">See <see cref="InvoiceInputHash"/>; taken at the last generation.</param>
/// <param name="SentUtc">When it was marked as sent.</param>
/// <param name="SnapshotJson">Values frozen when it was marked as sent.</param>
/// <param name="ReportedMinutes">Total minutes reported for the month; replaces the sum of the billed lines. Null: the sum of the billed lines is used.</param>
/// <param name="ServicesJson">The month's saved copy of the company's services and default service name (JSON); null until the PDF is generated or the month is marked as sent. Kept when the invoice is made pending again.</param>
/// <param name="PaidUtc">When it was marked as paid; null unless paid.</param>
public sealed record Invoice(
    long Id,
    string CompanyId,
    InvoicePeriod Period,
    InvoiceStatus Status,
    int? Number,
    string? FilePath,
    DateTimeOffset? GeneratedUtc,
    string? GeneratedInputHash,
    DateTimeOffset? SentUtc,
    string? SnapshotJson,
    int? ReportedMinutes = null,
    string? ServicesJson = null,
    DateTimeOffset? PaidUtc = null);
