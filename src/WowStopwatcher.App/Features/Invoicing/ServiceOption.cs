namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>An entry of the service dropdown of an invoice line; <see cref="Id"/> is null for the default service.</summary>
/// <param name="Id">The service id, or null for "Default".</param>
/// <param name="Name">The text shown.</param>
public sealed record ServiceOption(string? Id, string Name)
{
    /// <inheritdoc />
    public override string ToString() => Name;
}
