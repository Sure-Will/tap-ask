using System.Text.Json;
using Xunit;

namespace TapAsk.WindowsTests;

public class WebViewFrameTests
{
    [Fact]
    public void OldSurfaceWithNewViewportMetadataDoesNotEndTheRestore()
    {
        var target = new Size(1024, 1016);
        var metadata = new { deviceWidth = 512, deviceHeight = 508 };
        // The first preview still has the expanded surface's 96 x 49 shape.
        // The next has the restored shape rounded to 96 x 95. Headers suffice.
        var old = JsonSerializer.SerializeToElement(new { metadata, data = "iVBORw0KGgoAAAANSUhEUgAAAGAAAAAx" });
        var current = JsonSerializer.SerializeToElement(new { metadata, data = "iVBORw0KGgoAAAANSUhEUgAAAGAAAABf" });

        Assert.False(WebViewFrame.MatchesTarget(old, target));
        Assert.True(WebViewFrame.MatchesTarget(current, target));
    }

    [Fact]
    public void SimilarProportionsRequireAnIndependentRender()
    {
        var expanded = new Size(2864, 1474);
        Assert.True(WebViewFrame.NeedsFullPreview(expanded, new Size(1432, 737)));
        Assert.True(WebViewFrame.NeedsFullPreview(expanded, new Size(1974, 1016)));
        Assert.False(WebViewFrame.NeedsFullPreview(expanded, new Size(1024, 1016)));
        Assert.False(WebViewFrame.NeedsFullPreview(expanded, new Size(737, 1432)));
    }

    [Theory]
    [InlineData("iVBORw0KGgo")]
    [InlineData("iVBORw0KGgoAAAANSUhEUgAAAAAAAAAA")]
    public void TruncatedOrEmptyImageCannotConfirmASurface(string data)
    {
        var frame = JsonSerializer.SerializeToElement(new { data });
        Assert.Throws<FormatException>(() => WebViewFrame.MatchesTarget(frame, new Size(1024, 1016)));
    }
}
