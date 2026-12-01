using WowStopwatcher.Core.Invoicing;

namespace WowStopwatcher.Core.Tests.Invoicing;

public class InvoiceServiceRowsTests
{
    private static readonly DateOnly Day = new(2026, 11, 3);
    private static readonly InvoiceLineSource Src = new("a", "Alpha");

    private static CompanyService Svc(string id, string name, int order, bool deleted = false) => new(id, "c", name, order, deleted);

    private static InvoiceLine Line(int minutes, string? serviceId) => new(Day, minutes, "n", [Src]) { ServiceId = serviceId };

    private static List<(string, int)> Rows(IEnumerable<InvoiceLine> lines, IReadOnlyList<CompanyService> services, string? def, int? reported = null) =>
        InvoiceServiceRows.Build(lines, services, def, reported).Select(r => (r.Name, r.Minutes)).ToList();

    [Fact]
    public void GroupsByService_InSortOrder()
    {
        var services = new[] { Svc("b", "Dev", 1), Svc("a", "Testing", 0) };

        Assert.Equal([("Testing", 90), ("Dev", 30)], Rows([Line(30, "b"), Line(60, "a"), Line(30, "a")], services, null));
    }

    [Fact]
    public void LinesWithoutOrWithUnknownService_CountUnderTheDefaultName()
    {
        var services = new[] { Svc("a", "Testing", 0) };

        Assert.Equal([("Testing", 10), ("General", 50)], Rows([Line(10, "a"), Line(20, null), Line(30, "gone")], services, " General "));
    }

    [Fact]
    public void NoDefaultName_GivesAnEmptyName()
    {
        Assert.Equal([("", 20)], Rows([Line(20, null)], [], null));
        Assert.Equal([("", 20)], Rows([Line(20, null)], [], "  "));
    }

    [Fact]
    public void DefaultEqualToAListedName_MergesIntoThatRow()
    {
        var services = new[] { Svc("a", "Testing", 0), Svc("b", "Dev", 1) };

        Assert.Equal([("Testing", 10), ("Dev", 50)], Rows([Line(10, "a"), Line(20, "b"), Line(30, null)], services, "dev"));
    }

    [Fact]
    public void IsDefault_marks_the_default_row_only()
    {
        var services = new[] { Svc("a", "Testing", 0) };

        var rows = InvoiceServiceRows.Build([Line(10, "a"), Line(20, null)], services, "General", null);

        Assert.Equal([false, true], rows.Select(r => r.IsDefault));
    }

    [Fact]
    public void IsDefault_is_set_on_the_listed_row_the_default_merged_into()
    {
        var services = new[] { Svc("a", "Testing", 0), Svc("b", "Dev", 1) };

        var rows = InvoiceServiceRows.Build([Line(10, "a"), Line(20, "b"), Line(30, null)], services, "dev", null);

        Assert.Equal([false, true], rows.Select(r => r.IsDefault));
    }

    [Fact]
    public void IsDefault_is_set_on_a_default_row_created_by_the_reported_difference()
    {
        var services = new[] { Svc("a", "Testing", 0) };

        var rows = InvoiceServiceRows.Build([Line(10, "a")], services, "General", 40);

        Assert.Equal([("Testing", false), ("General", true)], rows.Select(r => (r.Name, r.IsDefault)));
    }

    [Fact]
    public void DeletedServicesWithTime_FollowTheLiveOnesBeforeTheDefault()
    {
        var services = new[] { Svc("old", "Old", 0, deleted: true), Svc("a", "Testing", 1), Svc("unused", "Unused", 2) };

        Assert.Equal([("Testing", 10), ("Old", 20), ("General", 30)], Rows([Line(20, "old"), Line(10, "a"), Line(30, null)], services, "General"));
    }

    [Fact]
    public void ZeroMinuteRows_AreLeftOut()
    {
        Assert.Empty(Rows([], [Svc("a", "Testing", 0)], "General"));
    }

    [Fact]
    public void ReportedMoreThanBilled_AddsTheDifferenceToTheDefaultRow()
    {
        var services = new[] { Svc("a", "Testing", 0) };

        Assert.Equal([("Testing", 60), ("General", 15)], Rows([Line(60, "a")], services, "General", 75));
    }

    [Fact]
    public void ReportedMoreThanBilled_WithDefaultMergedIntoAListedService_AddsToThatRow()
    {
        var services = new[] { Svc("a", "Testing", 0) };

        Assert.Equal([("Testing", 75)], Rows([Line(60, "a")], services, "testing", 75));
        Assert.Equal([("Testing", 15)], Rows([], services, "testing", 15));
    }

    [Fact]
    public void ReportedLessThanBilled_TakesFromTheDefaultRowFirst()
    {
        var services = new[] { Svc("a", "Testing", 0) };

        Assert.Equal([("Testing", 60), ("General", 10)], Rows([Line(60, "a"), Line(30, null)], services, "General", 70));
    }

    [Fact]
    public void ReportedLessThanBilled_BeyondTheDefault_TakesFromTheLargestRowsFirst()
    {
        var services = new[] { Svc("a", "Testing", 0), Svc("b", "Dev", 1) };

        var rows = Rows([Line(60, "a"), Line(40, "b"), Line(10, null)], services, "General", 50);

        Assert.Equal([("Testing", 10), ("Dev", 40)], rows);
        Assert.Equal(50, rows.Sum(r => r.Item2));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(20)]
    [InlineData(95)]
    [InlineData(110)]
    [InlineData(300)]
    public void RowsAlwaysSumToTheInvoicedMinutes(int reported)
    {
        var services = new[] { Svc("a", "Testing", 0), Svc("b", "Dev", 1) };
        var lines = new[] { Line(60, "a"), Line(25, "b"), Line(25, null) };

        var rows = InvoiceServiceRows.Build(lines, services, "General", reported);

        Assert.Equal(reported, rows.Sum(r => r.Minutes));
        Assert.All(rows, r => Assert.True(r.Minutes > 0));
    }

    [Fact]
    public void NameOf_ResolvesServiceOrDefault()
    {
        var services = new[] { Svc("a", "Testing", 0, deleted: true) };

        Assert.Equal("Testing", InvoiceServiceRows.NameOf("a", services, "General"));
        Assert.Equal("General", InvoiceServiceRows.NameOf(null, services, " General "));
        Assert.Equal("General", InvoiceServiceRows.NameOf("gone", services, "General"));
        Assert.Equal(string.Empty, InvoiceServiceRows.NameOf(null, services, null));
    }
}
