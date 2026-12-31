using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace TapAsk;

// A layout reply can arrive before the renderer has replaced the old surface.
// Check the dimensions of the frame supplied by WebView2, without running script.
internal static class WebViewFrame
{
    private const int Edge = 96;

    internal static async Task<bool> WaitAsync(CoreWebView2 core, ResizePreviewForm preview, Size target)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromMilliseconds(500));
        void Cancel(object? sender, EventArgs args) => deadline.Cancel();
        preview.Disposed += Cancel;
        try
        {
            var token = deadline.Token;
            if (NeedsFullPreview(preview.ClientSize, target))
            {
                // Proportional thumbnails cannot distinguish these viewports.
                // Request a fresh full render after layout and discard the output.
                await core.CallDevToolsProtocolMethodAsync("Page.getLayoutMetrics", "{}").WaitAsync(token);
                token.ThrowIfCancellationRequested();
                await core.CapturePreviewAsync(CoreWebView2CapturePreviewImageFormat.Jpeg, Stream.Null).WaitAsync(token);
            }
            else await WaitForThumbnailAsync(core, target, token);
            return true;
        }
        catch (Exception ex) when (ex is InvalidOperationException or COMException or ArgumentException or
            OperationCanceledException or TimeoutException or JsonException or KeyNotFoundException or FormatException)
        {
            return false;
        }
        finally { preview.Disposed -= Cancel; }
    }

    private static async Task WaitForThumbnailAsync(CoreWebView2 core, Size target, CancellationToken token)
    {
        var receiver = core.GetDevToolsProtocolEventReceiver("Page.screencastFrame");
        var next = new TaskCompletionSource<string>();
        void OnFrame(object? sender, CoreWebView2DevToolsProtocolEventReceivedEventArgs args) =>
            next.TrySetResult(args.ParameterObjectAsJson);

        receiver.DevToolsProtocolEventReceived += OnFrame;
        try
        {
            await core.CallDevToolsProtocolMethodAsync("Page.startScreencast",
                $$"""{"format":"png","maxWidth":{{Edge}},"maxHeight":{{Edge}}}""").WaitAsync(token);
            while (true)
            {
                using var frame = JsonDocument.Parse(await next.Task.WaitAsync(token));
                if (MatchesTarget(frame.RootElement, target)) return;

                // An older frame can arrive with the new viewport's metadata.
                // Only acknowledge that frame when another one is needed.
                token.ThrowIfCancellationRequested();
                int session = frame.RootElement.GetProperty("sessionId").GetInt32();
                next = new TaskCompletionSource<string>();
                await core.CallDevToolsProtocolMethodAsync("Page.screencastFrameAck",
                    JsonSerializer.Serialize(new { sessionId = session })).WaitAsync(token);
            }
        }
        finally
        {
            receiver.DevToolsProtocolEventReceived -= OnFrame;
            await core.CallDevToolsProtocolMethodAsync("Page.stopScreencast", "{}")
                .WaitAsync(TimeSpan.FromMilliseconds(500));
        }
    }

    // Keep the old and new aspect ratios farther apart than the rounding
    // errors of both thumbnails combined.
    internal static bool NeedsFullPreview(Size previous, Size target) => SimilarShape(previous, target, 3);

    // Read the PNG signature and IHDR dimensions only. No pixels are decoded.
    internal static bool MatchesTarget(JsonElement frame, Size target)
    {
        var data = frame.GetProperty("data").GetString();
        Span<byte> header = stackalloc byte[24];
        if (data is not { Length: >= 32 } ||
            !Convert.TryFromBase64Chars(data.AsSpan(0, 32), header, out int length) || length != header.Length ||
            BinaryPrimitives.ReadUInt64BigEndian(header) != 0x89504e470d0a1a0a ||
            !header[12..16].SequenceEqual("IHDR"u8)) throw new FormatException();
        int width = BinaryPrimitives.ReadInt32BigEndian(header[16..]);
        int height = BinaryPrimitives.ReadInt32BigEndian(header[20..]);
        if (width <= 0 || height <= 0) throw new FormatException();
        return SimilarShape(new Size(width, height), target, 1);
    }

    // Compare aspect ratios at thumbnail resolution, allowing for rounding.
    private static bool SimilarShape(Size source, Size target, int tolerance) =>
        Math.Abs((double)source.Width * target.Height - (double)source.Height * target.Width) * Edge <=
        tolerance * (double)Math.Max(source.Width, source.Height) * Math.Max(target.Width, target.Height);
}
