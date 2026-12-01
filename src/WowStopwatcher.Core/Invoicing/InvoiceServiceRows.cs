namespace WowStopwatcher.Core.Invoicing;

/// <summary>Groups billed time by service for the invoice's service table.</summary>
public static class InvoiceServiceRows
{
    /// <summary>
    /// The service name of <paramref name="serviceId"/>: the listed service's name, or <paramref name="defaultServiceName"/>
    /// (trimmed; empty when null or blank) when the id is null or unknown.
    /// </summary>
    public static string NameOf(string? serviceId, IReadOnlyList<CompanyService> services, string? defaultServiceName)
    {
        var service = serviceId is null ? null : services.FirstOrDefault(s => s.Id == serviceId);
        return service?.Name ?? (defaultServiceName ?? string.Empty).Trim();
    }

    /// <summary>
    /// Builds the rows. Billed time is grouped by service; a line without a service (or with an unknown one) counts under the default service name,
    /// which merges into a listed service of the same name (ignoring case). Order: services in sort order, deleted services that have time,
    /// then the default row. Rows without minutes are left out. With <paramref name="reportedMinutes"/>, the difference to the billed total goes to the default row
    /// (created when absent); a negative difference that exceeds it removes it and is taken from the other rows, largest first, never below 0,
    /// so the rows always add up to the invoiced minutes.
    /// </summary>
    /// <param name="billedLines">Billed lines only (see <see cref="InvoiceBilling.IsBilled"/>).</param>
    /// <param name="services">The company's services, deleted ones included.</param>
    /// <param name="defaultServiceName">The company's default service name.</param>
    /// <param name="reportedMinutes">Reported minutes replacing the billed total, or null.</param>
    public static IReadOnlyList<InvoiceServiceRow> Build(
        IEnumerable<InvoiceLine> billedLines,
        IReadOnlyList<CompanyService> services,
        string? defaultServiceName,
        int? reportedMinutes)
    {
        var defaultName = (defaultServiceName ?? string.Empty).Trim();
        var byId = services.ToDictionary(s => s.Id, s => 0, StringComparer.Ordinal);
        var defaultMinutes = 0;
        var billed = 0;
        foreach (var line in billedLines)
        {
            billed += line.Minutes;
            if (line.ServiceId is not null && byId.ContainsKey(line.ServiceId))
            {
                byId[line.ServiceId] += line.Minutes;
            }
            else
            {
                defaultMinutes += line.Minutes;
            }
        }

        // The default merges into a listed service of the same name (a non-deleted one first).
        var listed = services
            .Where(s => string.Equals(s.Name.Trim(), defaultName, StringComparison.OrdinalIgnoreCase))
            .OrderBy(s => s.IsDeleted)
            .ThenBy(s => s.SortOrder)
            .FirstOrDefault();

        var rows = new List<(string Name, int Minutes, bool IsDefault)>();
        foreach (var service in services.Where(s => !s.IsDeleted).OrderBy(s => s.SortOrder).Concat(services.Where(s => s.IsDeleted).OrderBy(s => s.SortOrder)))
        {
            var minutes = byId[service.Id];
            var isDefault = listed?.Id == service.Id;
            if (isDefault)
            {
                minutes += defaultMinutes;
            }

            if (minutes > 0 || (isDefault && reportedMinutes is not null))
            {
                rows.Add((service.Name, minutes, isDefault));
            }
        }

        if (listed is null)
        {
            rows.Add((defaultName, defaultMinutes, true));
        }

        var difference = (reportedMinutes ?? billed) - billed;
        if (difference != 0)
        {
            var index = rows.FindIndex(r => r.IsDefault);
            var current = rows[index];
            rows[index] = current with { Minutes = current.Minutes + difference };
            var deficit = -rows[index].Minutes;
            if (deficit > 0)
            {
                rows[index] = rows[index] with { Minutes = 0 };
                foreach (var i in Enumerable.Range(0, rows.Count).Where(i => i != index).OrderByDescending(i => rows[i].Minutes).ToList())
                {
                    var take = Math.Min(deficit, rows[i].Minutes);
                    rows[i] = rows[i] with { Minutes = rows[i].Minutes - take };
                    deficit -= take;
                }
            }
        }

        return rows.Where(r => r.Minutes > 0).Select(r => new InvoiceServiceRow(r.Name, r.Minutes, r.IsDefault)).ToList();
    }
}
