namespace WowStopwatcher.Core.Invoicing;

/// <summary>Lifecycle of an invoice: pending, sent, paid.</summary>
public enum InvoiceStatus
{
    /// <summary>Open: untouched days follow the tracked time.</summary>
    Pending,

    /// <summary>Sent: every day is stored and the invoice no longer changes.</summary>
    Sent,

    /// <summary>Paid: frozen like sent; it can only go back to sent.</summary>
    Paid,
}
