using TapAsk;
using TapAsk.Core;
using Xunit;

namespace TapAsk.WindowsTests;

public class ExternalLinkMenuTests
{
    private static readonly NavigationPolicy Policy = new(
        new Provider("test", "Test", new Uri("https://test.example/"), ["test.example"]), []);

    [Fact]
    public void EligibleLinkIsOfferedFirst()
    {
        var menu = new List<string> { "copy", "inspect" };
        var offered = ExternalLinkMenu.Offer(menu, "browser", Policy, true, true,
            "https://other.example/path", "https://test.example/", "https://test.example/page");
        Assert.Equal(new[] { "browser", "copy", "inspect" }, menu);
        Assert.Equal("other.example", offered?.Link.Host);
    }

    [Theory]
    [InlineData(false, true, "https://other.example/", "https://test.example/", "https://test.example/")]
    [InlineData(true, false, "https://other.example/", "https://test.example/", "https://test.example/")]
    [InlineData(true, true, "http://other.example/", "https://test.example/", "https://test.example/")]
    [InlineData(true, true, "https://test.example/", "https://test.example/", "https://test.example/")]
    [InlineData(true, true, "https://other.example/", "https://untrusted.example/", "https://test.example/")]
    [InlineData(true, true, "https://other.example/", "https://test.example/", "")]
    public void IneligibleTargetLeavesMenuUnchanged(bool active, bool hasLink, string link, string frame, string page)
    {
        var menu = new List<string> { "copy" };
        Assert.Null(ExternalLinkMenu.Offer(menu, "browser", Policy, active, hasLink, link, frame, page));
        Assert.Equal(new[] { "copy" }, menu);
    }

    [Fact]
    public void BlockedExternalLinkStartsWithTheRightClickInstruction()
    {
        Assert.Equal("请右键链接，在浏览器中打开\nother.example",
            NavigationMessages.Blocked(NavigationDecision.Browser, "other.example", "Test"));
        Assert.DoesNotContain("右键", NavigationMessages.Blocked(NavigationDecision.Cancel, "other.example", "Test"));
    }

    [Fact]
    public void AGenericBlockDoesNotSuppressTheExternalLinkInstruction()
    {
        var gate = new NavigationNoticeGate();
        Assert.True(gate.ShouldShow(NavigationMessages.Kind(NavigationDecision.Cancel), "other.example", TimeSpan.Zero));
        Assert.True(gate.ShouldShow(NavigationMessages.Kind(NavigationDecision.Browser), "other.example", TimeSpan.FromSeconds(1)));
        Assert.False(gate.ShouldShow(NavigationMessages.Kind(NavigationDecision.Browser), "other.example", TimeSpan.FromSeconds(2)));
    }
}
