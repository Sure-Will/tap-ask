using System.Reflection;
using System.Runtime.ExceptionServices;
using System.Runtime.InteropServices;
using TapAsk;
using TapAsk.Core;
using Xunit;

namespace TapAsk.WindowsTests;

[Collection("Desktop UI")]
public class LayeredOverlayInteractionTests
{
    [Fact]
    public void DoubleClickOnHandleDoesNotEnterTheNativeMoveLoop()
    {
        OnSta(() =>
        {
            using var owner = new MoveObserverForm();
            owner.Show();
            using var handle = new DragHandleForm(owner);
            int toggles = 0;
            handle.ToggleExpansionRequested += () => toggles++;
            handle.Show(owner);
            handle.UpdatePosition();
            MouseDown(handle, MouseButtons.Right, new Point(30, 10), clicks: 2);
            Assert.Equal(0, toggles);
            MouseDown(handle, MouseButtons.Left, new Point(30, 10), clicks: 2);
            Assert.Equal(1, toggles);
            Assert.Null(owner.NativeHit);
        });
    }

    [Fact]
    public void DoubleClickRestoresNormalBoundsAfterMovingHidingAndReopeningAnExpandedPanel()
    {
        OnSta(() =>
        {
            string path = Path.Combine(Path.GetTempPath(), Path.GetRandomFileName());
            try
            {
                var store = new SettingsStore(path);
                store.SaveGlobalShortcut(new GlobalShortcut((uint)Keys.F24,
                    ShortcutModifiers.Control | ShortcutModifiers.Alt | ShortcutModifiers.Shift));
                var provider = new Provider("fixture", "Fixture", new Uri("https://fixture.invalid/"), ["fixture.invalid"]);
                using var owner = new MainForm(settingsStore: store, providerCatalog: new([], [provider]));
                typeof(MainForm).GetField("environmentStarted", BindingFlags.Instance | BindingFlags.NonPublic)!
                    .SetValue(owner, true);
                owner.Show();
                Application.DoEvents();
                var handle = Assert.Single(owner.OwnedForms.OfType<DragHandleForm>());
                var work = Screen.FromControl(owner).WorkingArea;
                owner.Bounds = new Rectangle(work.X + 12, work.Y + 18, 400, 500);
                var normal = owner.Bounds;
                var saved = new PanelRect(normal.X, normal.Y, normal.Width, normal.Height);
                void DoubleClick() => MouseDown(handle, MouseButtons.Left, new Point(30, 10), clicks: 2);

                for (int i = 0; i < 5; i++)
                {
                    DoubleClick();
                    Assert.Equal(FormWindowState.Normal, owner.WindowState);
                    Assert.Equal(work, owner.Bounds);
                    owner.Left += 2;
                    SendMessage(owner.Handle, 0x0232, 0, 0); // WM_EXITSIZEMOVE
                    SendMessage(owner.Handle, 0x0312, 1, 0); // WM_HOTKEY
                    Assert.False(owner.Visible);
                    Assert.Equal(saved, new SettingsStore(path).GetPanelFrame());
                    SendMessage(owner.Handle, 0x0312, 1, 0);
                    Assert.True(owner.Visible);
                    Assert.Equal(work, owner.Bounds);
                    DoubleClick();
                    Assert.Equal(normal, owner.Bounds);
                }

                DoubleClick();
                owner.WindowState = FormWindowState.Maximized;
                DoubleClick();
                Assert.Equal(FormWindowState.Normal, owner.WindowState);
                Assert.Equal(normal, owner.Bounds);
            }
            finally { File.Delete(path); }
        });
    }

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

    private static void MouseDown(LayeredOverlayForm overlay, MouseButtons button, Point point, int clicks = 1) =>
        overlay.GetType().GetMethod("OnMouseDown", BindingFlags.Instance | BindingFlags.NonPublic)!
            .Invoke(overlay, [new MouseEventArgs(button, clicks, point.X, point.Y, 0)]);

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
    [DllImport("user32.dll")] private static extern IntPtr SendMessage(IntPtr window, uint message, nint wParam, nint lParam);
}
