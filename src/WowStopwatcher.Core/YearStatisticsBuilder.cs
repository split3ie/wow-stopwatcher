namespace WowStopwatcher.Core;

/// <summary>Builds a year summary (one row per month) from day statistics.</summary>
public static class YearStatisticsBuilder
{
    private sealed class Item(string id, string name, string color, bool deleted)
    {
        public string Id { get; } = id;
        public string Name { get; } = name;
        public string Color { get; } = color;
        public bool Deleted { get; } = deleted;
        public TimeSpan Total { get; set; }
    }

    /// <param name="days">Day statistics (any order, any years).</param>
    /// <param name="year">The year to summarize.</param>
    /// <param name="today">The current local date: in the current year later months are omitted, a future year is empty.</param>
    public static YearStatistics Build(IReadOnlyList<DayStatistics> days, int year, DateOnly today)
    {
        var lastMonth = year < today.Year ? 12 : year == today.Year ? today.Month : 0;

        var raw = new List<(int Month, TimeSpan Total, int Sessions, List<Item> Items)>();
        for (var month = lastMonth; month >= 1; month--)
        {
            var monthDays = days.Where(d => d.Date.Year == year && d.Date.Month == month).OrderBy(d => d.Date).ToList();
            var items = new List<Item>();
            foreach (var day in monthDays)
            {
                foreach (var t in day.Totals.Where(t => t.Total > TimeSpan.Zero))
                {
                    var item = items.Find(i => i.Id == t.StopwatchId);
                    if (item is null)
                    {
                        item = new Item(t.StopwatchId, t.Name, t.Color, t.IsDeleted);
                        items.Add(item);
                    }
                    item.Total += t.Total;
                }
            }
            raw.Add((month, TimeSpan.FromTicks(monthDays.Sum(d => d.Total.Ticks)), monthDays.Sum(d => d.SessionCount), items));
        }

        var maxTicks = raw.Count == 0 ? 0 : raw.Max(m => m.Items.Sum(i => i.Total.Ticks));
        double Share(long ticks) => maxTicks <= 0 ? 0 : (double)ticks / maxTicks;

        var months = raw
            .Select(m => new MonthStatistics(
                year,
                m.Month,
                m.Total,
                m.Sessions,
                m.Items.Select(i => new MonthStopwatchTotal(i.Id, i.Name, i.Color, i.Deleted, i.Total, Share(i.Total.Ticks))).ToList(),
                Share(m.Items.Sum(i => i.Total.Ticks))))
            .ToList();
        return new YearStatistics(year, months);
    }
}
