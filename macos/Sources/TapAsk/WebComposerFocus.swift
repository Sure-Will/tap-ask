import WebKit

@MainActor
enum WebComposerFocus {
    // Submit before returning to AppKit so the first key isn't queued ahead of focus.
    // AppKit determines foreground visibility. WebKit can still report the old hidden
    // state when a cached page is shown. Recheck the document address in WebKit.
    static func focus(in view: WKWebView, expectedPage: String,
                      completion: @escaping @MainActor (Result<Bool, Error>) -> Void) {
        view.callAsyncJavaScript(script, arguments: ["expectedPage": expectedPage],
                                 in: nil, in: .defaultClient) { result in
            completion(result.map { $0 as? Bool == true })
        }
    }

    private static let script = """
    if (location.origin + location.pathname !== expectedPage) return false;

    function visible(element) {
        const rect = element.getBoundingClientRect();
        const left = Math.max(0, rect.left), right = Math.min(innerWidth, rect.right);
        const top = Math.max(0, rect.top), bottom = Math.min(innerHeight, rect.bottom);
        if (left >= right || top >= bottom || getComputedStyle(element).visibility !== 'visible') return false;
        for (let node = element; node; node = node.parentElement) {
            if (getComputedStyle(node).opacity === '0') return false;
        }
        // A hidden, clipped or covered editor must not steal focus from a dialog.
        return element.contains(document.elementFromPoint((left + right) / 2, (top + bottom) / 2));
    }

    const excluded = 'input, :disabled, [readonly], [aria-multiline="false" i], ' +
                     '[role="searchbox" i], [role="combobox" i], [autocomplete="one-time-code" i]';
    const blocked = '[hidden], [inert], [aria-hidden="true" i], [aria-disabled="true" i], ' +
                    '[aria-readonly="true" i], [role="search" i], [role="dialog" i], dialog';
    let editor = null;
    for (const node of document.querySelectorAll('textarea, [contenteditable]')) {
        if (!(node instanceof HTMLTextAreaElement) &&
            (!node.isContentEditable || node.parentElement?.isContentEditable)) continue;
        if (node.matches(excluded) || node.closest(blocked) || !visible(node)) continue;
        if (editor) return false;
        editor = node;
    }
    if (!editor) return false;
    const active = document.activeElement;
    if (active === editor) return true;
    if (active?.matches('input, textarea, iframe') || active?.isContentEditable ||
        active?.closest('dialog, [role="dialog" i]')) return false;
    editor.focus({ preventScroll: true });
    return document.activeElement === editor;
    """
}
