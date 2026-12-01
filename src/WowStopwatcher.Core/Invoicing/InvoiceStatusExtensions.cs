namespace WowStopwatcher.Core.Invoicing;

/// <summary>Helpers for <see cref="InvoiceStatus"/>.</summary>
public static class InvoiceStatusExtensions
{
    /// <summary>True when the invoice no longer changes: sent or paid.</summary>
    public static bool IsFrozen(this InvoiceStatus status) => status is InvoiceStatus.Sent or InvoiceStatus.Paid;
}
