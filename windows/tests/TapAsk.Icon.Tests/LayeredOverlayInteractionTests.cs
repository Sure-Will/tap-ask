using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using TapAsk;
using Xunit;

namespace TapAsk.WindowsTests;

[Collection("Desktop UI")]
public class LayeredOverlayInteractionTests
{
    [Theory]
    [InlineData(false, false)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(true, true)]
    public void MoveAndResizeActivateTheOwnerBeforeEnteringTheNativeLoop(bool resize, bool initiallyActive)
    {
        OnSta(() =>
        {
            using var owner = new MoveObserverForm();
            using var foreground = new Form { ShowInTaskbar = false };
            owner.Show();
            using var overlay = CreateOverlay(owner, resize);
            overlay.Show(owner);
            overlay.UpdatePosition();
            foreground.Show();
            (initiallyActive ? owner : foreground).Activate();
            Application.DoEvents();
            Assert.Equal(initiallyActive ? owner.Handle : foreground.Handle, GetActiveWindow());

            overlay.Capture = true;
            MouseDown(overlay, MouseButtons.Left, resize ? new Point(1, owner.ClientSize.Height / 2) : new Point(30, 10));

            Assert.Equal(resize ? 10 : 2, owner.NativeHit); // HTLEFT / HTCAPTION
            Assert.Equal(owner.Handle, owner.ActiveAtMoveStart);
            Assert.Equal(IntPtr.Zero, owner.CaptureAtMoveStart);
            Assert.Equal(owner.Handle, GetActiveWindow());
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ShowingAndRepositioningTheOverlayDoesNotActivateTheOwner(bool resize)
    {
        OnSta(() =>
        {
            using var owner = new MoveObserverForm();
            using var foreground = new Form { ShowInTaskbar = false };
            owner.Show();
            foreground.Show();
            foreground.Activate();
            Application.DoEvents();
            Assert.Equal(foreground.Handle, GetActiveWindow());

            using var overlay = CreateOverlay(owner, resize);
            overlay.Show(owner);
            overlay.UpdatePosition();
            owner.Left += 20;
            overlay.UpdatePosition();
            Application.DoEvents();

            Assert.True(overlay.Visible);
            Assert.Equal(foreground.Handle, GetActiveWindow());
            Assert.Null(owner.NativeHit);
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RightClickDoesNotActivateOrMoveTheOwner(bool resize)
    {
        OnSta(() =>
        {
            using var owner = new MoveObserverForm();
            using var foreground = new Form { ShowInTaskbar = false };
            owner.Show();
            using var overlay = CreateOverlay(owner, resize);
            overlay.Show(owner);
            overlay.UpdatePosition();
            foreground.Show();
            foreground.Activate();
            Application.DoEvents();
            Assert.Equal(foreground.Handle, GetActiveWindow());

            MouseDown(overlay, MouseButtons.Right, resize ? new Point(1, owner.ClientSize.Height / 2) : new Point(30, 10));

            Assert.Null(owner.NativeHit);
            Assert.Equal(foreground.Handle, GetActiveWindow());
        });
    }

    private static LayeredOverlayForm CreateOverlay(Form owner, bool resize) =>
        resize ? new ResizeBorderForm(owner) : new DragHandleForm(owner);

    private static void MouseDown(LayeredOverlayForm overlay, MouseButtons button, Point point) =>
        overlay.GetType().GetMethod("OnMouseDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(overlay, [new MouseEventArgs(button, 1, point.X, point.Y, 0)]);

    private sealed class MoveObserverForm : Form
    {
        public int? NativeHit { get; private set; }
        public IntPtr ActiveAtMoveStart { get; private set; }
        public IntPtr CaptureAtMoveStart { get; private set; }

        public MoveObserverForm()
        {
            ShowInTaskbar = false;
            ClientSize = new Size(360, 480);
        }

        protected override void WndProc(ref Message message)
        {
            if (message.Msg == 0x00A1) // WM_NCLBUTTONDOWN: observe the state before Windows enters its modal move/size loop.
            {
                NativeHit = message.WParam.ToInt32();
                ActiveAtMoveStart = GetActiveWindow();
                CaptureAtMoveStart = GetCapture();
                message.Result = IntPtr.Zero;
                return;
            }
            base.WndProc(ref message);
        }
    }

    private static void OnSta(Action action)
    {
        Exception? failure = null;
        var thread = new Thread(() => { try { action(); } catch (Exception ex) { failure = ex; } });
        thread.IsBackground = true;
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        Assert.True(thread.Join(TimeSpan.FromSeconds(10)), "Overlay interaction did not complete.");
        if (failure is not null) ExceptionDispatchInfo.Capture(failure).Throw();
    }

    [DllImport("user32.dll")] private static extern IntPtr GetActiveWindow();
    [DllImport("user32.dll")] private static extern IntPtr GetCapture();
}
