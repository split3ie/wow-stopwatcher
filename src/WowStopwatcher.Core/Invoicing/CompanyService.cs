namespace WowStopwatcher.Core.Invoicing;

/// <summary>
/// A service a company is billed for (for example "Testing"). Deleted services are kept (soft delete) so lines that used them still resolve their name.
/// </summary>
/// <param name="Id">Stable identifier (see <see cref="NewId"/>).</param>
/// <param name="CompanyId">Owning company.</param>
/// <param name="Name">The name: static text (with <c>{{alias}}</c> markers) or a script, see <paramref name="Kind"/>.</param>
/// <param name="SortOrder">Position in lists; lower comes first.</param>
/// <param name="IsDeleted">True when the service was deleted.</param>
/// <param name="Kind">Static or script; <see cref="PlaceholderKind.Automatic"/> is not used.</param>
public sealed record CompanyService(string Id, string CompanyId, string Name, int SortOrder, bool IsDeleted = false, PlaceholderKind Kind = PlaceholderKind.Static)
{
    /// <summary>Creates a new unique service id.</summary>
    public static string NewId() => Guid.NewGuid().ToString("N");
}
