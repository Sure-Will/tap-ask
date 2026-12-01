using System.Text.Json;
using Microsoft.Web.WebView2.Core;

namespace TapAsk;

internal static class WebComposerFocus
{
    private const string EditorSelector = ":is(textarea, [contenteditable='true'], [contenteditable=''], [contenteditable='plaintext-only'])" +
        ":not([role='searchbox']):not([role='combobox'])" +
        ":not(:disabled):not([readonly]):not([aria-readonly='true']):not([aria-disabled='true'])" +
        ":not([aria-multiline='false']):not([hidden]):not([hidden] *):not([inert]):not([inert] *)" +
        ":not([aria-hidden='true']):not([aria-hidden='true'] *)";

    // Query node IDs and layout through the browser API; never execute page scripts or read editor text.
    internal static async Task<bool> FocusAsync(CoreWebView2 core, Func<bool> canFocus)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        async Task<JsonDocument> Call(string method, object parameters)
        {
            if (!canFocus()) throw new OperationCanceledException();
            var response = await core.CallDevToolsProtocolMethodAsync(method, JsonSerializer.Serialize(parameters))
                .WaitAsync(deadline.Token);
            if (!canFocus()) throw new OperationCanceledException();
            return JsonDocument.Parse(response);
        }

        bool cssRequested = false;
        if (!canFocus()) return false;
        try
        {
            using var document = await Call("DOM.getDocument", new { depth = 0 });
            int root = document.RootElement.GetProperty("root").GetProperty("nodeId").GetInt32();
            using var initialFocus = await Call("DOM.querySelector", new { nodeId = root, selector = ":focus" });
            int originalFocus = initialFocus.RootElement.GetProperty("nodeId").GetInt32();
            using var candidates = await Call("DOM.querySelectorAll", new { nodeId = root, selector = EditorSelector });
            if (candidates.RootElement.GetProperty("nodeIds").GetArrayLength() == 0) return false;
            cssRequested = true;
            using var css = await Call("CSS.enable", new { });
            // Opacity does not inherit, but a transparent ancestor hides every editor below it.
            using var ancestors = await Call("DOM.querySelectorAll", new { nodeId = root, selector = "*:has(" + EditorSelector + ")" });
            HashSet<int> transparentEditors = [];
            foreach (var ancestor in ancestors.RootElement.GetProperty("nodeIds").EnumerateArray())
            {
                int nodeId = ancestor.GetInt32();
                using var ancestorStyle = await Call("CSS.getComputedStyleForNode", new { nodeId });
                if (!ancestorStyle.RootElement.GetProperty("computedStyle").EnumerateArray().Any(property =>
                    property.GetProperty("name").GetString() == "opacity" && property.GetProperty("value").GetString() == "0")) continue;
                using var hidden = await Call("DOM.querySelectorAll", new { nodeId, selector = EditorSelector });
                foreach (var descendant in hidden.RootElement.GetProperty("nodeIds").EnumerateArray())
                    transparentEditors.Add(descendant.GetInt32());
            }
            int editor = 0;
            foreach (var candidate in candidates.RootElement.GetProperty("nodeIds").EnumerateArray())
            {
                int nodeId = candidate.GetInt32();
                if (transparentEditors.Contains(nodeId)) continue;
                using var style = await Call("CSS.getComputedStyleForNode", new { nodeId });
                if (style.RootElement.GetProperty("computedStyle").EnumerateArray().Any(property =>
                    (property.GetProperty("name").GetString(), property.GetProperty("value").GetString()) is
                        ("display", "none") or ("visibility", "hidden" or "collapse") or ("opacity", "0"))) continue;
                try
                {
                    using var bounds = await Call("DOM.getBoxModel", new { nodeId });
                    var model = bounds.RootElement.GetProperty("model");
                    if (model.GetProperty("width").GetDouble() <= 0 || model.GetProperty("height").GetDouble() <= 0) continue;
                }
                catch (ArgumentException ex) when (ex.HResult == unchecked((int)0x80070057))
                {
                    // A hidden ancestor or a detached node has no layout box in the DOM protocol.
                    continue;
                }
                if (editor != 0) return false;
                editor = nodeId;
            }
            if (editor == 0) return false;

            using var currentFocus = await Call("DOM.querySelector", new { nodeId = root, selector = ":focus" });
            int focused = currentFocus.RootElement.GetProperty("nodeId").GetInt32();
            if (focused == editor) return true;
            if (focused != originalFocus) return false;
            using var result = await Call("DOM.focus", new { nodeId = editor });
            return true;
        }
        finally
        {
            // These protocol domains belong to this serialized focus request, not to the page lifetime.
            try
            {
                if (cssRequested)
                    await core.CallDevToolsProtocolMethodAsync("CSS.disable", "{}").WaitAsync(TimeSpan.FromSeconds(1));
            }
            finally
            {
                await core.CallDevToolsProtocolMethodAsync("DOM.disable", "{}").WaitAsync(TimeSpan.FromSeconds(1));
            }
        }
    }
}
