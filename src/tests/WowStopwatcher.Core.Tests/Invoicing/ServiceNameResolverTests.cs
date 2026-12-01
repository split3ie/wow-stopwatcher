using WowStopwatcher.Core.Invoicing;

namespace WowStopwatcher.Core.Tests.Invoicing;

public class ServiceNameResolverTests
{
    private static readonly ScriptContext Context = new(
        1.5m, 90, 20m, 30m, "EUR", "2026-11", new DateOnly(2026, 11, 1), new DateOnly(2026, 11, 30), "November 2026", null, [], _ => "ignored");

    private static readonly Dictionary<string, string> Values = new() { ["period.name"] = "November 2026", ["client"] = "Acme" };

    private static readonly Dictionary<string, PlaceholderResult> Placeholders = new()
    {
        ["client"] = new PlaceholderResult("Acme", null),
        ["broken"] = new PlaceholderResult(null, "boom", ScriptErrorCode.Runtime),
    };

    /// <summary>Script grammar: "ref:a" returns placeholder a ("null" when unknown), "fail:msg" throws, "lit:x" returns x.</summary>
    private sealed class FakeEvaluator : IScriptEvaluator
    {
        public string Evaluate(string script, ScriptContext context)
        {
            var parts = script.Split(':', 2);
            var argument = parts.Length > 1 ? parts[1] : string.Empty;
            return parts[0] switch
            {
                "ref" => context.Placeholder(argument) ?? "null",
                "fail" => throw new ScriptEvaluationException(argument),
                "lit" => argument,
                _ => throw new ScriptEvaluationException("bad"),
            };
        }
    }

    private static CompanyService Svc(string id, string name, PlaceholderKind kind = PlaceholderKind.Static) =>
        new(id, "c", name, 0, false, kind);

    private static ServiceNames Resolve(IReadOnlyList<CompanyService> services, string? defaultName = null, PlaceholderKind defaultKind = PlaceholderKind.Static) =>
        ServiceNameResolver.Resolve(services, defaultName, defaultKind, Values, Placeholders, Context, new FakeEvaluator());

    [Fact]
    public void Static_ReplacesKnownMarkersAndKeepsUnknownOnes()
    {
        var names = Resolve([Svc("a", "Work for {{ client }} ({{period.name}}) {{nope}}")]);

        Assert.Equal("Work for Acme (November 2026) {{nope}}", names.Services.Single().Name);
        Assert.True(names.ByService["a"].IsOk);
    }

    [Fact]
    public void Script_RunsWithTheEvaluatorAndReadsPlaceholders()
    {
        var names = Resolve([Svc("a", "ref:client", PlaceholderKind.Script), Svc("b", "lit:Dev", PlaceholderKind.Script)]);

        Assert.Equal(["Acme", "Dev"], names.Services.Select(s => s.Name));
    }

    [Fact]
    public void Script_CannotReadAFailedPlaceholder()
    {
        var names = Resolve([Svc("a", "ref:broken", PlaceholderKind.Script)]);

        Assert.Equal("null", names.Services.Single().Name);
    }

    [Fact]
    public void FailingScript_GivesAnErrorAndKeepsTheRawText()
    {
        var names = Resolve([Svc("a", "fail:oops", PlaceholderKind.Script), Svc("b", "Fine")]);

        Assert.False(names.ByService["a"].IsOk);
        Assert.Equal("oops", names.ByService["a"].Error);
        Assert.Equal(ScriptErrorCode.Runtime, names.ByService["a"].ErrorCode);
        Assert.Equal("fail:oops", names.Services[0].Name);
        Assert.True(names.ByService["b"].IsOk);
    }

    [Fact]
    public void ResolvedServices_AreStaticAndKeepTheirOtherFields()
    {
        var service = new CompanyService("a", "c", "lit:x", 3, true, PlaceholderKind.Script);

        var resolved = Resolve([service]).Services.Single();

        Assert.Equal(new CompanyService("a", "c", "x", 3, true), resolved);
    }

    [Fact]
    public void DefaultName_IsResolvedLikeAService()
    {
        Assert.Equal("Acme work", Resolve([], "  {{client}} work ").DefaultName);
        Assert.Equal("Dev", Resolve([], "lit:Dev", PlaceholderKind.Script).DefaultName);
        Assert.Equal(string.Empty, Resolve([], null).DefaultName);
    }

    [Fact]
    public void FailingDefaultScript_GivesAnErrorAndKeepsTheRawText()
    {
        var names = Resolve([], "fail:no", PlaceholderKind.Script);

        Assert.False(names.Default.IsOk);
        Assert.Equal("fail:no", names.DefaultName);
    }

    [Fact]
    public void DefaultEqualToAListedService_MatchesOnResolvedNames()
    {
        var names = Resolve([Svc("a", "lit:Testing", PlaceholderKind.Script)], "{{client}}", PlaceholderKind.Static);
        var line = new InvoiceLine(new DateOnly(2026, 11, 3), 30, "n", [new InvoiceLineSource("s", "S")]);

        var rows = InvoiceServiceRows.Build([line], names.Services, names.DefaultName, null);
        Assert.Equal([("Acme", 30)], rows.Select(r => (r.Name, r.Minutes)));

        names = Resolve([Svc("a", "lit:Acme", PlaceholderKind.Script)], "{{client}}", PlaceholderKind.Static);
        rows = InvoiceServiceRows.Build([line], names.Services, names.DefaultName, null);
        Assert.Equal([("Acme", 30)], rows.Select(r => (r.Name, r.Minutes)));
        Assert.Single(rows);
    }
}
