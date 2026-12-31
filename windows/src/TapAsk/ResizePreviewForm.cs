using System.Drawing.Drawing2D;
using System.Runtime.InteropServices;
using Microsoft.Web.WebView2.WinForms;

namespace TapAsk;

// Keep the previous client area visible while WebView2 lays out the new viewport.
internal sealed class ResizePreviewForm : LayeredOverlayForm
{
    private const int GwHwndPrev = 3;
    private const uint PwRenderFullContent = 2, LwaAlpha = 2;
    private const uint SwpNoSize = 1, SwpNoMove = 2, SwpNoZOrder = 4;
    private const uint SwpNoActivate = 0x10, SwpHideWindow = 0x80, SwpNoOwnerZOrder = 0x200;
    private const uint SwpNoCopyBits = 0x100;

    private readonly TaskCompletionSource cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private BufferedGraphics? buffer;
    private TaskCompletionSource? nextPaint;
    private bool staged;
    public Task Ready { get; private set; } = Task.CompletedTask;

    public ResizePreviewForm(Form owner) : base(owner)
    {
        Owner = owner;
        UpdatePosition();
    }

    public void Prepare(WebView2 view, Task released) =>
        Ready = PrepareAsync(Panel.Handle, Panel.ClientRectangle, view, released);

    public static ResizePreviewForm CaptureCurrent(Form owner)
    {
        var preview = new ResizePreviewForm(owner);
        preview.buffer = preview.CaptureFrame(owner.Handle, owner.Handle, owner.ClientRectangle);
        return preview;
    }

    public override void UpdatePosition() => Bounds = Panel.RectangleToScreen(Panel.ClientRectangle);

    protected override void OnHandleCreated(EventArgs e)
    {
        base.OnHandleCreated(e);
        // The panel keeps its own frame and shadow throughout the transition.
        const int nonClientRenderingPolicy = 2, transitionsForcedDisabled = 3;
        int disabled = 1;
        DwmSetWindowAttribute(Handle, nonClientRenderingPolicy, ref disabled, sizeof(int));
        DwmSetWindowAttribute(Handle, transitionsForcedDisabled, ref disabled, sizeof(int));
    }

    // WM_PAINT runs after pending input. Resume on this UI thread, after WinForms
    // has finished painting, so the last pass can immediately retire this window.
    public Task NextPaintAsync()
    {
        var paint = nextPaint = new TaskCompletionSource();
        Invalidate(new Rectangle(Width / 2, Height / 2, 1, 1));
        return paint.Task;
    }

    protected override void WndProc(ref Message message)
    {
        const int wmPaint = 0x000F;
        base.WndProc(ref message);
        if (message.Msg == wmPaint) CompletePaint();
    }

    private void CompletePaint()
    {
        var paint = nextPaint;
        nextPaint = null;
        paint?.SetResult();
    }

    public void CancelPreparation()
    {
        cancelled.TrySetResult();
        // The worker can still hold this window's DC. Remove the window
        // from the desktop now, but keep its handle until drawing returns.
        if (IsHandleCreated && !Ready.IsCompleted)
        {
            Hide();
            Owner = null;
        }
        else Dispose();
    }

    protected override void Dispose(bool disposing)
    {
        cancelled.TrySetResult();
        if (disposing)
        {
            buffer?.Dispose();
            buffer = null;
        }
        base.Dispose(disposing);
        if (disposing) CompletePaint();
    }

    private async Task PrepareAsync(IntPtr window, Rectangle bounds, WebView2 view, Task released)
    {
        // Printing our own window during the native move loop can stall delivery
        // of the second press. Only the browser's separate window can draw early.
        var host = view.Handle;
        var process = view.CoreWebView2.BrowserProcessId;
        var origin = Cursor.Position;
        // Give a drag a short head start. A longer delay can push the copy
        // past a fast second press. Releasing the mouse ends the wait.
        var start = Task.WhenAny(released, cancelled.Task, Task.Delay(11));
        // Read WinForms properties only on the UI thread. Never create a
        // native window here, as that can stall the second press.
        var destination = IsHandleCreated ? Handle : IntPtr.Zero;
        var frame = await Task.Run(DrawAfterPressAsync);
        if (cancelled.Task.IsCompleted)
        {
            frame?.Dispose();
            if (!IsDisposed) Dispose();
        }
        else buffer = frame;

        async Task<BufferedGraphics?> DrawAfterPressAsync()
        {
            await start.ConfigureAwait(false);
            if (cancelled.Task.IsCompleted) return null;
            var source = released.IsCompleted || Cursor.Position == origin
                ? BrowserWindow(host, process, bounds) : IntPtr.Zero;
            if (source == IntPtr.Zero)
            {
                await Task.WhenAny(released, cancelled.Task).ConfigureAwait(false);
                if (cancelled.Task.IsCompleted) return null;
                source = window;
            }
            var pixels = CaptureFrame(window, source, bounds);
            if (destination == IntPtr.Zero || pixels is null) return pixels;
            // Render to the transparent window on this worker. Wait until
            // GDI and the compositor have both processed the drawing.
            using (pixels)
            {
                if (!cancelled.Task.IsCompleted) staged = PaintSurface(destination, pixels);
            }
            return null;
        }
    }

    private static bool PaintSurface(IntPtr destination, BufferedGraphics pixels)
    {
        using (var graphics = Graphics.FromHwnd(destination)) pixels.Render(graphics);
        return GdiFlush() && DwmFlush() >= 0;
    }

    private static IntPtr BrowserWindow(IntPtr view, uint browserProcess, Rectangle bounds)
    {
        // The child hierarchy varies by WebView2 runtime. Require a visible,
        // full-size surface owned by this view's browser process.
        var host = FindWindowEx(view, IntPtr.Zero, "Chrome_WidgetWin_0", null);
        if (host == IntPtr.Zero) return IntPtr.Zero;
        var child = FindWindowEx(host, IntPtr.Zero, "Chrome_WidgetWin_1", null);
        if (child == IntPtr.Zero || !IsWindowVisible(child) || !GetClientRect(child, out var client) ||
            client != bounds) return IntPtr.Zero;
        GetWindowThreadProcessId(child, out uint process);
        return process == browserProcess ? child : IntPtr.Zero;
    }

    private BufferedGraphics? CaptureFrame(IntPtr owner, IntPtr source, Rectangle bounds)
    {
        using var target = Graphics.FromHwnd(owner);
        var frame = BufferedGraphicsManager.Current.Allocate(target, bounds);
        bool drawn = false;
        try
        {
            drawn = !cancelled.Task.IsCompleted && Draw(source, frame.Graphics);
            return drawn ? frame : null;
        }
        finally { if (!drawn) frame.Dispose(); }
    }

    private static bool Draw(IntPtr window, Graphics graphics)
    {
        var dc = graphics.GetHdc();
        try { return PrintWindow(window, dc, PwRenderFullContent); }
        finally { graphics.ReleaseHdc(dc); }
    }

    // An alpha-zero layered window passes mouse input through to the page.
    // Allocate it only while idle, before the first press. No page pixels yet.
    public bool TryReserve()
    {
        if (!ShowAbovePanel(transparent: true)) return false;
        Update();
        return true;
    }

    private bool ShowAbovePanel(bool transparent)
    {
        // Keep the real border and rounded corners exposed. Older Windows
        // versions without the Windows 11 frame use the rectangular surface.
        const int visibleFrameBorderThickness = 37;
        if (DwmGetWindowAttribute(Panel.Handle, visibleFrameBorderThickness, out int border, sizeof(int)) >= 0)
        {
            // AddRoundedRectangle uses the size of each arc's bounding box.
            // Match the 8 DIP outer radius along the middle of the frame.
            int diameter = Panel.LogicalToDeviceUnits(16) - border;
            using var path = new GraphicsPath();
            path.AddRoundedRectangle(Rectangle.Inflate(ClientRectangle, -border, -border), new Size(diameter, diameter));
            Region = new Region(path);
        }

        // Set the region before creating the layered HWND. Changing it after
        // enabling transparency can leave a hole for the first desktop frame.
        if (transparent && !SetLayeredWindowAttributes(Handle, 0, 0, LwaAlpha)) return false;

        // Insert just above the panel, leaving the drag handle and origin label above us.
        var previous = GetWindow(Panel.Handle, GwHwndPrev);
        if (previous == Handle) previous = GetWindow(Handle, GwHwndPrev);
        Show(Panel);
        return previous == IntPtr.Zero || SetWindowPos(Handle, previous, 0, 0, 0, 0,
            SwpNoSize | SwpNoMove | SwpNoActivate | SwpNoOwnerZOrder);
    }

    // Redirected windows keep their pixels. Painting the default
    // background here would overwrite the prepared page.
    protected override void OnPaintBackground(PaintEventArgs e) { }

    public bool TryReveal()
    {
        if (staged) return SetLayeredWindowAttributes(Handle, 0, 255, LwaAlpha);
        if (buffer is null || !ShowAbovePanel(transparent: false)) return false;
        var dc = buffer.Graphics.GetHdc();
        try { return TrySetOpaqueSurface(dc); }
        finally { buffer.Graphics.ReleaseHdc(dc); }
    }

    public bool TryApplyBounds(Rectangle target, DragHandleForm handle)
    {
        // One top-level batch keeps the bar, panel and previous surface in sync.
        // Hiding a child separately can expose the resized page in the old frame.
        var bar = handle.BoundsFor(target);
        const uint flags = SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder;
        var batch = BeginDeferWindowPos(3);
        if (batch == IntPtr.Zero) return false;
        batch = DeferWindowPos(batch, Handle, IntPtr.Zero, 0, 0, 0, 0, flags | SwpNoSize | SwpNoMove | SwpHideWindow);
        if (batch == IntPtr.Zero) return false;
        batch = DeferWindowPos(batch, handle.Handle, IntPtr.Zero, bar.X, bar.Y, 0, 0, flags | SwpNoSize);
        if (batch == IntPtr.Zero) return false;
        // Copying the old client area to the new origin can expose a small page
        // in the top-left corner of a maximized panel for one composition.
        batch = DeferWindowPos(batch, Panel.Handle, IntPtr.Zero, target.X, target.Y, target.Width, target.Height,
            flags | SwpNoCopyBits);
        return batch != IntPtr.Zero && EndDeferWindowPos(batch);
    }

    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
    [DllImport("dwmapi.dll")] private static extern int DwmFlush();
    [DllImport("user32.dll")] private static extern bool SetLayeredWindowAttributes(IntPtr window, uint key, byte alpha, uint flags);
    [DllImport("dwmapi.dll")] private static extern int DwmGetWindowAttribute(IntPtr window, int attribute, out int value, int size);
    [DllImport("dwmapi.dll")] private static extern int DwmSetWindowAttribute(IntPtr window, int attribute, ref int value, int size);
    [DllImport("user32.dll")] private static extern IntPtr BeginDeferWindowPos(int count);
    [DllImport("user32.dll")] private static extern IntPtr DeferWindowPos(IntPtr batch, IntPtr window, IntPtr insertAfter,
        int x, int y, int width, int height, uint flags);
    [DllImport("user32.dll")] private static extern bool EndDeferWindowPos(IntPtr batch);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern IntPtr FindWindowEx(IntPtr parent, IntPtr after, string className, string? title);
    [DllImport("user32.dll")] private static extern bool IsWindowVisible(IntPtr window);
    [DllImport("user32.dll")] private static extern bool GetClientRect(IntPtr window, out Rectangle rect);
    [DllImport("user32.dll")] private static extern uint GetWindowThreadProcessId(IntPtr window, out uint process);
    [DllImport("user32.dll")] private static extern IntPtr GetWindow(IntPtr window, int command);
    [DllImport("user32.dll")] private static extern bool PrintWindow(IntPtr window, IntPtr destination, uint flags);
}
