using System.Drawing.Drawing2D;
using System.Drawing.Imaging;

namespace TapAsk;

// Only the 60x20 hit area sits above the webpage; its background is almost transparent.
internal sealed class DragHandleForm(Form owner) : LayeredOverlayForm(owner)
{
    private int paintedDpi;

    public event Action<Task>? PressStarted;
    public event Action? ToggleExpansionRequested;

    protected override void WndProc(ref Message message)
    {
        const int wmMouseActivate = 0x0021, maNoActivate = 3;
        if (message.Msg == wmMouseActivate)
        {
            // Deliver the click without moving keyboard focus from WebView2 to the bar.
            message.Result = maNoActivate;
            return;
        }
        base.WndProc(ref message);
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        if (e.Button != MouseButtons.Left) return;
        if (e.Clicks == 2)
        {
            if (ActiveForm != Panel) Panel.Activate();
            ToggleExpansionRequested?.Invoke();
            return;
        }

        // The native caption loop returns on release. Let the panel prepare
        // during the press without delaying the start of a drag.
        var released = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        PressStarted?.Invoke(released.Task);
        try { MovePanel(2); } // HTCAPTION
        finally { released.SetResult(); }
    }

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        paintedDpi = 0;
        Cursor = Cursors.Hand;
    }

    internal Rectangle BoundsFor(Rectangle panel)
    {
        float scale = Panel.DeviceDpi / 96f;
        int width = (int)Math.Round(60 * scale);
        int height = (int)Math.Round(20 * scale);
        return new Rectangle(panel.Left + (panel.Width - width) / 2, panel.Top + (int)Math.Round(2 * scale), width, height);
    }

    public override void UpdatePosition()
    {
        if (!IsHandleCreated || !Panel.Visible) return;
        var target = BoundsFor(Panel.RectangleToScreen(Panel.ClientRectangle));
        if (paintedDpi == Panel.DeviceDpi)
        {
            MoveOverlay(target.Location);
            return;
        }

        float scale = Panel.DeviceDpi / 96f;
        using var bitmap = new Bitmap(target.Width, target.Height, PixelFormat.Format32bppPArgb);
        using (var graphics = Graphics.FromImage(bitmap))
        {
            graphics.Clear(Color.FromArgb(1, 0, 0, 0));
            graphics.SmoothingMode = SmoothingMode.AntiAlias;
            float barWidth = 36 * scale, barHeight = 4 * scale;
            float x = (target.Width - barWidth) / 2, y = (target.Height - barHeight) / 2;
            using var shadow = new SolidBrush(Color.FromArgb(55, 0, 0, 0));
            using var white = new SolidBrush(Color.FromArgb(217, 255, 255, 255));
            FillCapsule(graphics, shadow, x, y + scale, barWidth, barHeight);
            FillCapsule(graphics, white, x, y, barWidth, barHeight);
        }
        SetBitmap(bitmap, target.Location);
        paintedDpi = Panel.DeviceDpi;
    }

    private static void FillCapsule(Graphics graphics, Brush brush, float x, float y, float width, float height)
    {
        using var path = new GraphicsPath();
        path.AddArc(x, y, height, height, 90, 180);
        path.AddArc(x + width - height, y, height, height, 270, 180);
        path.CloseFigure();
        graphics.FillPath(brush, path);
    }
}
