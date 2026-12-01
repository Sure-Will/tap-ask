using System.Runtime.ExceptionServices;
using TapAsk;
using Xunit;

namespace TapAsk.WindowsTests;

[Collection("Desktop UI")]
public class InfoOverlayTests
{
    [Fact]
    public void LongNoticeWrapsWithoutHidingTheInstruction()
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                using var owner = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    Location = new Point(-3000, -3000), ClientSize = new Size(360, 480) };
                owner.Show();
                using var overlay = new InfoOverlayForm(owner);
                overlay.InitializeOverlay();
                overlay.SetContent("请右键链接，在浏览器中打开\nvery-long-subdomain.example.example.example.example.example", show: true);
                var label = overlay.Controls.OfType<Label>().Single();
                var measured = TextRenderer.MeasureText(label.Text, label.Font, new Size(label.Width, int.MaxValue),
                    TextFormatFlags.WordBreak | TextFormatFlags.NoPrefix);
                Assert.False(label.AutoEllipsis);
                Assert.True(label.Height >= measured.Height);
                Assert.True(owner.RectangleToScreen(owner.ClientRectangle).Contains(overlay.Bounds));
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Notice layout check did not complete.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [Fact]
    public void OverlayStaysWithinOwnerAndRetryRemainsUsable()
    {
        Exception? failure = null;
        bool clicked = false;
        var thread = new Thread(() =>
        {
            try
            {
                using var owner = new Form { ShowInTaskbar = false, StartPosition = FormStartPosition.Manual,
                    Location = new Point(-3000, -3000), ClientSize = new Size(360, 480) };
                owner.Show();
                using var overlay = new InfoOverlayForm(owner, centered: true, retry: () => clicked = true);
                overlay.InitializeOverlay();
                overlay.SetContent("网页加载失败", show: true, canRetry: true);
                Assert.True(overlay.Visible);
                Assert.True(owner.RectangleToScreen(owner.ClientRectangle).Contains(overlay.Bounds));
                overlay.Controls.OfType<Button>().Single().PerformClick();
                Assert.True(clicked);
                overlay.SetContent("", show: false);
                Assert.False(overlay.Visible);
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Overlay interaction did not complete.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }
}
