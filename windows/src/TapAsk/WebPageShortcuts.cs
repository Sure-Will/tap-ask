using Microsoft.Web.WebView2.WinForms;
using System.Runtime.InteropServices;
using TapAsk.Core;

namespace TapAsk;

internal enum WebPageShortcut { None, Find, ZoomIn, ZoomOut, ResetZoom }

internal static class WebPageShortcuts
{
    private static readonly double[] ZoomLevels =
        [0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0, 5.0];

    internal static WebPageShortcut For(Keys keyData)
    {
        var modifiers = keyData & Keys.Modifiers;
        var key = keyData & Keys.KeyCode;
        if (modifiers == (Keys.Control | Keys.Shift) && key == Keys.Oemplus) return WebPageShortcut.ZoomIn;
        if (modifiers != Keys.Control) return WebPageShortcut.None;
        return key switch
        {
            Keys.F => WebPageShortcut.Find,
            Keys.Oemplus or Keys.Add => WebPageShortcut.ZoomIn,
            Keys.OemMinus or Keys.Subtract => WebPageShortcut.ZoomOut,
            Keys.D0 or Keys.NumPad0 => WebPageShortcut.ResetZoom,
            _ => WebPageShortcut.None
        };
    }

    internal static bool ConflictsWith(GlobalShortcut shortcut)
    {
        var keyData = (Keys)shortcut.Key;
        if (shortcut.Modifiers.HasFlag(ShortcutModifiers.Control)) keyData |= Keys.Control;
        if (shortcut.Modifiers.HasFlag(ShortcutModifiers.Alt)) keyData |= Keys.Alt;
        if (shortcut.Modifiers.HasFlag(ShortcutModifiers.Shift)) keyData |= Keys.Shift;
        return For(keyData) != WebPageShortcut.None;
    }

    internal static double ZoomAfter(double current, WebPageShortcut shortcut)
    {
        if (shortcut == WebPageShortcut.ResetZoom) return 1.0;
        if (shortcut == WebPageShortcut.ZoomIn)
            return ZoomLevels.FirstOrDefault(level => level > current + 0.001, ZoomLevels[^1]);
        return ZoomLevels.LastOrDefault(level => level < current - 0.001, ZoomLevels[0]);
    }

    public static bool Handle(WebView2 view, KeyEventArgs e)
    {
        var shortcut = For(e.KeyData);
        if (shortcut == WebPageShortcut.None) return false;
        e.Handled = e.SuppressKeyPress = true;
        // WebView2's browser process is blocked during KeyDown; perform API calls afterwards.
        view.BeginInvoke(async () =>
        {
            if (view.IsDisposed || view.CoreWebView2 is not { } core) return;
            try
            {
                if (shortcut == WebPageShortcut.Find)
                {
                    var options = core.Environment.CreateFindOptions();
                    options.FindTerm = "";
                    await core.Find.StartAsync(options);
                }
                else view.ZoomFactor = ZoomAfter(view.ZoomFactor, shortcut);
            }
            catch (Exception ex) when (ex is COMException or NotImplementedException)
            {
                MessageBox.Show(view.FindForm(), "无法使用网页查找或缩放，请检查 WebView2 Runtime。", "TapAsk",
                    MessageBoxButtons.OK, MessageBoxIcon.Warning);
            }
        });
        return true;
    }
}
