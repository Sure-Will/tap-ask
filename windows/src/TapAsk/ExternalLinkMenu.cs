using Microsoft.Web.WebView2.Core;
using System.Runtime.InteropServices;
using TapAsk.Core;

namespace TapAsk;

// A context-menu selection identifies an actual link and is explicitly initiated by the user.
internal sealed class ExternalLinkMenu : IDisposable
{
    private readonly CoreWebView2 core;
    private readonly NavigationPolicy policy;
    private readonly Func<bool> isActive;
    private readonly Action<Uri> open;
    private readonly CoreWebView2ContextMenuItem item;
    private (Uri Link, string Page)? pending;
    private bool disposed;

    public ExternalLinkMenu(CoreWebView2 core, NavigationPolicy policy, Func<bool> isActive, Action<Uri> open)
    {
        this.core = core;
        this.policy = policy;
        this.isActive = isActive;
        this.open = open;
        item = core.Environment.CreateContextMenuItem("在默认浏览器中打开", null, CoreWebView2ContextMenuItemKind.Command);
        item.CustomItemSelected += OnSelected;
        core.ContextMenuRequested += OnRequested;
    }

    private void OnRequested(object? sender, CoreWebView2ContextMenuRequestedEventArgs args)
    {
        var target = args.ContextMenuTarget;
        pending = Offer(args.MenuItems, item, policy, isActive(), target.HasLinkUri,
            target.LinkUri, target.FrameUri, target.PageUri);
    }

    internal static (Uri Link, string Page)? Offer<T>(IList<T> menu, T item, NavigationPolicy policy,
        bool active, bool hasLink, string? link, string? frame, string? page)
    {
        if (!active || string.IsNullOrEmpty(page)) return null;
        var url = ExternalLinkContext.BrowserUrl(policy, hasLink, link, frame);
        if (url is null) return null;
        menu.Insert(0, item);
        return (url, page);
    }

    private void OnSelected(object? sender, object args)
    {
        var selected = pending;
        pending = null;
        if (selected is null || !isActive() || !string.Equals(core.Source, selected.Value.Page, StringComparison.Ordinal)) return;
        open(selected.Value.Link);
    }

    public void Dispose()
    {
        if (disposed) return;
        pending = null;
        Unsubscribe(() => core.ContextMenuRequested -= OnRequested);
        Unsubscribe(() => item.CustomItemSelected -= OnSelected);
        disposed = true;
    }

    private static void Unsubscribe(Action unsubscribe)
    {
        try { unsubscribe(); }
        catch (InvalidOperationException ex) when (
            ex.InnerException is COMException { HResult: unchecked((int)0x8007139F) })
        {
            // WebView2 wraps ERROR_INVALID_STATE when its native controller has already closed.
        }
    }
}
