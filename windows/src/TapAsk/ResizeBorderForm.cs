using TapAsk.Core;

namespace TapAsk;

// WebView2 owns its child HWND. Only the four narrow hit areas need to sit above it.
internal sealed class ResizeBorderForm : LayeredOverlayForm
{
    private readonly FrameHit edge;

    public ResizeBorderForm(Form owner, FrameHit edge) : base(owner)
    {
        this.edge = edge;
        BackColor = Color.Black;
        // Zero opacity passes mouse events through to WebView2.
        Opacity = 1.0 / 255;
    }

    protected override void OnMouseMove(MouseEventArgs e)
    {
        base.OnMouseMove(e);
        Cursor = Hit(e.Location) switch
        {
            FrameHit.Left or FrameHit.Right => Cursors.SizeWE,
            FrameHit.Top or FrameHit.Bottom => Cursors.SizeNS,
            FrameHit.TopLeft or FrameHit.BottomRight => Cursors.SizeNWSE,
            FrameHit.TopRight or FrameHit.BottomLeft => Cursors.SizeNESW,
            _ => Cursors.Default
        };
    }

    protected override void OnMouseDown(MouseEventArgs e)
    {
        base.OnMouseDown(e);
        var hit = Hit(e.Location);
        if (e.Button == MouseButtons.Left && hit != FrameHit.Client) MovePanel((int)hit);
    }

    public override void UpdatePosition()
    {
        if (!IsHandleCreated || !Panel.Visible) return;
        var frame = Panel.RectangleToScreen(Panel.ClientRectangle);
        int border = Border;
        if (frame.Width <= 2 * border || frame.Height <= 2 * border) return;
        // The horizontal strips include the corners. The vertical strips fit between them.
        Bounds = edge switch
        {
            FrameHit.Top => new Rectangle(frame.Left, frame.Top, frame.Width, border),
            FrameHit.Bottom => new Rectangle(frame.Left, frame.Bottom - border, frame.Width, border),
            FrameHit.Left => new Rectangle(frame.Left, frame.Top + border, border, frame.Height - 2 * border),
            FrameHit.Right => new Rectangle(frame.Right - border, frame.Top + border, border, frame.Height - 2 * border),
            _ => throw new InvalidOperationException("Expected a window edge.")
        };
    }

    private int Border => Math.Max(1, (int)Math.Round(6 * Panel.DeviceDpi / 96.0));

    private FrameHit Hit(Point point)
    {
        var local = Panel.PointToClient(PointToScreen(point));
        return WindowFrameHitTest.At(Panel.ClientSize.Width, Panel.ClientSize.Height, local.X, local.Y, Border);
    }
}
