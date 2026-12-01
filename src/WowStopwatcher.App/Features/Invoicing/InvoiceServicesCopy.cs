using WowStopwatcher.Core.Invoicing;

namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>
/// The per-month copy of a company's services (stored as JSON in <c>invoices.services_json</c>): all services, deleted ones too, and the default service name.
/// Saved when the month's PDF is generated or the month is marked as sent; later only services that are not in it yet are added, names are never overwritten.
/// </summary>
/// <param name="DefaultServiceName">The default service name when the copy was first saved.</param>
/// <param name="Services">The saved services.</param>
/// <param name="DefaultServiceKind">Whether the default name is static text or a script; missing (static) in copies saved before service names could be scripts.</param>
public sealed record InvoiceServicesCopy(string? DefaultServiceName, List<InvoiceServicesCopyItem> Services, PlaceholderKind DefaultServiceKind = PlaceholderKind.Static);
