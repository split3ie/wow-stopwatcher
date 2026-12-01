namespace WowStopwatcher.Core.Invoicing;

/// <summary>One row of the invoice's service table: a service name and its billed minutes.</summary>
/// <param name="Name">Service name; empty when no default service name is set.</param>
/// <param name="Minutes">Billed minutes (more than 0).</param>
public sealed record InvoiceServiceRow(string Name, int Minutes);
