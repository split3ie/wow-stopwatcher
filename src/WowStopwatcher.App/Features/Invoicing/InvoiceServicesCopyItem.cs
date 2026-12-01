using WowStopwatcher.Core.Invoicing;

namespace WowStopwatcher.App.Features.Invoicing;

/// <summary>A service saved in an <see cref="InvoiceServicesCopy"/>; <paramref name="Kind"/> is missing (static) in copies saved before service names could be scripts.</summary>
public sealed record InvoiceServicesCopyItem(string Id, string Name, int SortOrder, bool IsDeleted, PlaceholderKind Kind = PlaceholderKind.Static);
