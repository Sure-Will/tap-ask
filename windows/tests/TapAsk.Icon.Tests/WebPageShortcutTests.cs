using TapAsk;
using Xunit;

namespace TapAsk.WindowsTests;

public class WebPageShortcutTests
{
    [Theory]
    [InlineData(Keys.Control | Keys.F, (int)WebPageShortcut.Find)]
    [InlineData(Keys.Control | Keys.Oemplus, (int)WebPageShortcut.ZoomIn)]
    [InlineData(Keys.Control | Keys.Shift | Keys.Oemplus, (int)WebPageShortcut.ZoomIn)]
    [InlineData(Keys.Control | Keys.Add, (int)WebPageShortcut.ZoomIn)]
    [InlineData(Keys.Control | Keys.OemMinus, (int)WebPageShortcut.ZoomOut)]
    [InlineData(Keys.Control | Keys.Subtract, (int)WebPageShortcut.ZoomOut)]
    [InlineData(Keys.Control | Keys.D0, (int)WebPageShortcut.ResetZoom)]
    [InlineData(Keys.Control | Keys.NumPad0, (int)WebPageShortcut.ResetZoom)]
    [InlineData(Keys.Control | Keys.D1, (int)WebPageShortcut.None)]
    [InlineData(Keys.Control | Keys.R, (int)WebPageShortcut.None)]
    [InlineData(Keys.Control | Keys.Oemcomma, (int)WebPageShortcut.None)]
    [InlineData(Keys.Control | Keys.C, (int)WebPageShortcut.None)]
    [InlineData(Keys.Control | Keys.P, (int)WebPageShortcut.None)]
    [InlineData(Keys.Control | Keys.Shift | Keys.F, (int)WebPageShortcut.None)]
    [InlineData(Keys.Control | Keys.Alt | Keys.F, (int)WebPageShortcut.None)]
    [InlineData(Keys.F12, (int)WebPageShortcut.None)]
    public void OnlyTheRequestedKeysAreHandled(Keys keyData, int expected) =>
        Assert.Equal(expected, (int)WebPageShortcuts.For(keyData));

    [Fact]
    public void ZoomUsesBoundedStepsAndResetsToActualSize()
    {
        Assert.Equal(1.1, WebPageShortcuts.ZoomAfter(1, WebPageShortcut.ZoomIn));
        Assert.Equal(0.9, WebPageShortcuts.ZoomAfter(1, WebPageShortcut.ZoomOut));
        Assert.Equal(1, WebPageShortcuts.ZoomAfter(2, WebPageShortcut.ResetZoom));
        Assert.Equal(5, WebPageShortcuts.ZoomAfter(5, WebPageShortcut.ZoomIn));
        Assert.Equal(0.25, WebPageShortcuts.ZoomAfter(0.25, WebPageShortcut.ZoomOut));
    }
}
