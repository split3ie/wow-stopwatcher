using WowStopwatcher.Core.Invoicing;

namespace WowStopwatcher.Core.Tests.Invoicing;

public class InvoiceLineEditorTests
{
    private static readonly DateOnly Day = new(2026, 11, 3);
    private static readonly InvoiceLineSource A = new("a", "Alpha");
    private static readonly InvoiceLineSource B = new("b", "Beta");

    private static InvoiceLine L(int minutes, InvoiceLineSource source, string note = "") => new(Day, minutes, note, [source]);

    private static List<InvoiceLine> Sample() => [L(60, A, "x"), L(30, B, "y"), L(15, A, "x")];

    [Fact]
    public void Split_ReplacesLineWithTwoParts()
    {
        var result = InvoiceLineEditor.Split(Sample(), 1, 10);

        Assert.Equal([60, 10, 20, 15], result.Select(l => l.Minutes));
        Assert.Equal("y", result[2].Note);
        Assert.Equal("b", result[2].Sources[0].StopwatchId);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    [InlineData(30)]
    [InlineData(31)]
    public void Split_InvalidFirstPart_Throws(int first)
    {
        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.Split(Sample(), 1, first));
    }

    [Theory]
    [InlineData(-1)]
    [InlineData(3)]
    public void Split_IndexOutOfRange_Throws(int index)
    {
        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.Split(Sample(), index, 5));
    }

    [Fact]
    public void Split_DoesNotChangeInput()
    {
        var input = Sample();
        InvoiceLineEditor.Split(input, 0, 10);

        Assert.Equal(3, input.Count);
        Assert.Equal(60, input[0].Minutes);
    }

    [Fact]
    public void Merge_SumsMinutes_UnitesSourcesWithoutDuplicates_JoinsDistinctNotes()
    {
        var result = InvoiceLineEditor.Merge(Sample(), [2, 0]);

        Assert.Equal(2, result.Count);
        var merged = result[0];
        Assert.Equal(75, merged.Minutes);
        Assert.Equal("x", merged.Note);
        Assert.Equal(["a"], merged.Sources.Select(s => s.StopwatchId));
        Assert.False(merged.IsMerged);
        Assert.Equal(30, result[1].Minutes);
    }

    [Fact]
    public void Merge_DifferentStopwatchesAndNotes_PutsMergedAtFirstPosition()
    {
        var result = InvoiceLineEditor.Merge(Sample(), [1, 0]);

        Assert.Equal(2, result.Count);
        Assert.Equal(90, result[0].Minutes);
        Assert.Equal("x; y", result[0].Note);
        Assert.Equal(["a", "b"], result[0].Sources.Select(s => s.StopwatchId));
        Assert.True(result[0].IsMerged);
        Assert.Equal(15, result[1].Minutes);
    }

    [Fact]
    public void Merge_SkipsEmptyNotes()
    {
        var lines = new List<InvoiceLine> { L(10, A), L(10, B, "only") };

        Assert.Equal("only", InvoiceLineEditor.Merge(lines, [0, 1])[0].Note);
    }

    [Fact]
    public void Merge_FewerThanTwoIndices_Throws()
    {
        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.Merge(Sample(), [1]));
        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.Merge(Sample(), []));
    }

    [Fact]
    public void Merge_DuplicateIndices_Throws()
    {
        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.Merge(Sample(), [1, 1]));
    }

    [Fact]
    public void Merge_IndexOutOfRange_Throws()
    {
        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.Merge(Sample(), [0, 5]));
    }

    [Fact]
    public void Adjust_SetsMinutes()
    {
        Assert.Equal([60, 45, 15], InvoiceLineEditor.Adjust(Sample(), 1, 45).Select(l => l.Minutes));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Adjust_NonPositive_Throws(int minutes)
    {
        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.Adjust(Sample(), 0, minutes));
    }

    [Fact]
    public void Adjust_IndexOutOfRange_Throws()
    {
        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.Adjust(Sample(), 9, 5));
    }

    [Fact]
    public void SetNote_Trims()
    {
        var result = InvoiceLineEditor.SetNote(Sample(), 0, "  hello  ");

        Assert.Equal("hello", result[0].Note);
        Assert.Equal("y", result[1].Note);
    }

    [Fact]
    public void SetNote_Null_BecomesEmpty()
    {
        Assert.Equal(string.Empty, InvoiceLineEditor.SetNote(Sample(), 0, null)[0].Note);
    }

    [Fact]
    public void SetNote_IndexOutOfRange_Throws()
    {
        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.SetNote(Sample(), -1, "n"));
    }

    [Fact]
    public void AddCustom_AppendsLineWithoutSources()
    {
        var result = InvoiceLineEditor.AddCustom(Sample(), Day, 25, " note ");

        var added = result[^1];
        Assert.Equal(4, result.Count);
        Assert.True(added.IsCustom);
        Assert.False(added.IsMerged);
        Assert.Equal(25, added.Minutes);
        Assert.Equal("note", added.Note);
        Assert.Equal(Day, added.Date);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-5)]
    public void AddCustom_NonPositive_Throws(int minutes) =>
        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.AddCustom(Sample(), Day, minutes, ""));

    [Fact]
    public void DeleteCustom_RemovesOnlyCustomLines()
    {
        var lines = InvoiceLineEditor.AddCustom(Sample(), Day, 25, "");

        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.DeleteCustom(lines, 0));
        Assert.Equal(Sample().Count, InvoiceLineEditor.DeleteCustom(lines, 3).Count);
    }

    [Fact]
    public void Merge_WithCustomLine_Throws()
    {
        var lines = InvoiceLineEditor.AddCustom(Sample(), Day, 25, "");

        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.Merge(lines, [0, 3]));
    }

    [Fact]
    public void Split_CustomLine_KeepsItCustom()
    {
        var lines = InvoiceLineEditor.AddCustom([], Day, 40, "n");

        var result = InvoiceLineEditor.Split(lines, 0, 15);

        Assert.Equal([15, 25], result.Select(l => l.Minutes));
        Assert.All(result, l => Assert.True(l.IsCustom));
    }

    [Fact]
    public void SetLogged_SetsAndClearsTheFlagOnlyOnThatLine()
    {
        var on = InvoiceLineEditor.SetLogged(Sample(), 1, true);

        Assert.Equal([false, true, false], on.Select(l => l.Logged));
        Assert.Equal("y", on[1].Note);
        Assert.False(InvoiceLineEditor.SetLogged(on, 1, false)[1].Logged);
        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.SetLogged(Sample(), 3, true));
    }

    [Fact]
    public void Split_Adjust_and_SetNote_KeepTheLoggedFlag()
    {
        var lines = InvoiceLineEditor.SetLogged(Sample(), 1, true);

        var split = InvoiceLineEditor.Split(lines, 1, 10);
        Assert.Equal([false, true, true, false], split.Select(l => l.Logged));
        Assert.True(InvoiceLineEditor.Adjust(lines, 1, 45)[1].Logged);
        Assert.True(InvoiceLineEditor.SetNote(lines, 1, "changed")[1].Logged);
    }

    [Fact]
    public void Merge_IsLoggedWhenAnyMergedLineIs()
    {
        var some = InvoiceLineEditor.SetLogged(Sample(), 1, true);

        Assert.True(InvoiceLineEditor.Merge(some, [0, 1])[0].Logged);
        Assert.False(InvoiceLineEditor.Merge(Sample(), [0, 1])[0].Logged);
    }

    [Fact]
    public void AddCustom_IsNotLogged()
    {
        Assert.False(InvoiceLineEditor.AddCustom(Sample(), Day, 10, "n")[3].Logged);
    }

    [Fact]
    public void SetService_SetsAndClearsTheServiceOnlyOnThatLine()
    {
        var on = InvoiceLineEditor.SetService(Sample(), 1, "s1");

        Assert.Equal([null, "s1", null], on.Select(l => l.ServiceId));
        Assert.Null(InvoiceLineEditor.SetService(on, 1, null)[1].ServiceId);
        Assert.Throws<ArgumentException>(() => InvoiceLineEditor.SetService(Sample(), 3, "s1"));
    }

    [Fact]
    public void Split_Adjust_and_SetNote_KeepTheService()
    {
        var lines = InvoiceLineEditor.SetService(Sample(), 1, "s1");

        Assert.Equal([null, "s1", "s1", null], InvoiceLineEditor.Split(lines, 1, 10).Select(l => l.ServiceId));
        Assert.Equal("s1", InvoiceLineEditor.Adjust(lines, 1, 45)[1].ServiceId);
        Assert.Equal("s1", InvoiceLineEditor.SetNote(lines, 1, "changed")[1].ServiceId);
    }

    [Fact]
    public void Merge_TakesTheServiceOfTheFirstLineThatHasOne()
    {
        var lines = InvoiceLineEditor.SetService(InvoiceLineEditor.SetService(Sample(), 1, "s1"), 2, "s2");

        Assert.Equal("s1", InvoiceLineEditor.Merge(lines, [0, 1, 2])[0].ServiceId);
        Assert.Equal("s2", InvoiceLineEditor.Merge(lines, [0, 2])[0].ServiceId);
        Assert.Null(InvoiceLineEditor.Merge(Sample(), [0, 1])[0].ServiceId);
    }

    [Fact]
    public void MergeAcrossDays_TakesTheServiceOfTheFirstSelectedLineThatHasOne()
    {
        var next = Day.AddDays(1);
        var days = new Dictionary<DateOnly, IReadOnlyList<InvoiceLine>>
        {
            [Day] = [L(60, A, "x")],
            [next] = [new InvoiceLine(next, 30, "y", [A]) { ServiceId = "s1" }],
        };

        var result = InvoiceLineEditor.MergeAcrossDays(days, [(Day, 0), (next, 0)], Day);

        Assert.Equal("s1", result[0].Lines.Single().ServiceId);
    }

    [Fact]
    public void AddCustom_HasNoService()
    {
        Assert.Null(InvoiceLineEditor.AddCustom(Sample(), Day, 10, "n")[3].ServiceId);
    }
}
