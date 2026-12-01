using WowStopwatcher.App.Features.Invoicing;

namespace WowStopwatcher.App.Tests.Invoicing;

public sealed class UniqueFileNameTests
{
    [Fact]
    public void A_free_name_is_kept()
    {
        Assert.Equal("inv.pdf", UniqueFileName.Next("inv.pdf", _ => false));
    }

    [Fact]
    public void A_taken_name_gets_the_first_free_number_before_the_extension()
    {
        HashSet<string> taken = ["inv.pdf", "inv (2).pdf", "inv (3).pdf"];

        Assert.Equal("inv (4).pdf", UniqueFileName.Next("inv.pdf", taken.Contains));
        Assert.Equal("inv (2).pdf", UniqueFileName.Next("inv.pdf", n => n == "inv.pdf"));
    }

    [Fact]
    public void A_name_without_an_extension_is_numbered_at_the_end()
    {
        Assert.Equal("inv (2)", UniqueFileName.Next("inv", n => n == "inv"));
    }
}
