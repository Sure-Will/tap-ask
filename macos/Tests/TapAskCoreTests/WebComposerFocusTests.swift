import AppKit
import WebKit
import XCTest
import TapAskCore
@testable import TapAsk

final class WebComposerFocusTests: XCTestCase {
    @MainActor
    func testPresentationAcceptsImmediateTypingInRichEditorAndPreservesDraft() async throws {
        try await withPanel { owner, session in
            let view = session.webView
            // Only the in-memory fixture reports these events. TapAsk receives no editor text.
            try await load("""
                <title>waiting</title><button>Sidebar</button>
                <div contenteditable="true" role="textbox" onfocus="document.title='focused'"
                     oninput="document.title=this.textContent.includes('draft') ? 'typed' : 'replaced'">draft</div>
                """, in: view, url: session.policy.provider.home)
            XCTAssertEqual(view.title, "waiting")
            owner.panel.orderOut(nil)
            _ = owner.applicationShouldHandleReopen(NSApp, hasVisibleWindows: false)
            let key = try XCTUnwrap(NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: [],
                timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: owner.panel.windowNumber,
                context: nil, characters: "x", charactersIgnoringModifiers: "x", isARepeat: false, keyCode: 7))
            owner.panel.sendEvent(key)
            try await waitForTitle("typed", in: view)
        }
    }

    @MainActor
    func testOnlyOneVisibleMainDocumentEditorIsFocusedInAnIsolatedWorld() async throws {
        try await withPanel { _, session in
            let view = session.webView
            let url = session.policy.provider.home
            try await load("""
                <style>textarea, div { height: 16px; width: 60px }</style>
                <input type="password"><input type="search"><textarea readonly></textarea>
                <textarea hidden></textarea><textarea disabled></textarea>
                <div inert><textarea></textarea></div>
                <div style="opacity:0"><textarea></textarea></div>
                <div style="visibility:hidden"><textarea></textarea></div>
                <div aria-hidden="true"><textarea></textarea></div>
                <textarea autocomplete="one-time-code"></textarea>
                <div contenteditable="true" role="searchbox"></div>
                <div contenteditable="true" aria-multiline="false"></div>
                <textarea style="position:absolute; top:200vh"></textarea>
                <textarea onfocus="document.title='editor'">draft</textarea>
                <iframe srcdoc="<textarea></textarea>"></iframe>
                <script>Document.prototype.querySelectorAll = () => [];</script>
                """, in: view, url: url)
            let focused = try await focus(view, expecting: url)
            XCTAssertTrue(focused)
            try await waitForTitle("editor", in: view)
            XCTAssertTrue(view.configuration.userContentController.userScripts.isEmpty)

            for html in [
                "<textarea></textarea><div contenteditable='true'>another</div>",
                "<div contenteditable='false'>read only</div><textarea aria-disabled='true'></textarea>",
                "<iframe srcdoc='<textarea></textarea>'></iframe>",
                "<div role='dialog'><textarea></textarea></div>",
                "<textarea></textarea><div style='position:fixed;inset:0;background:white'></div>"
            ] {
                try await load(html, in: view, url: url)
                let changed = try await focus(view, expecting: url)
                XCTAssertFalse(changed, html)
            }
            for field in ["<input type='search'>", "<div role='dialog'><button>Continue</button></div>"] {
                try await load("""
                    \(field)<textarea></textarea>
                    <script>
                    document.querySelector('input, button').focus();
                    if (document.activeElement.matches('input, button')) document.title = 'busy';
                    </script>
                    """, in: view, url: url)
                try await waitForTitle("busy", in: view)
                let interrupted = try await focus(view, expecting: url)
                XCTAssertFalse(interrupted, field)
            }
            try await load("<div contenteditable='plaintext-only'>chat</div>", in: view, url: url)
            let stale = try await focus(view, expecting: url.appendingPathComponent("old"))
            XCTAssertFalse(stale)
            let current = try await focus(view, expecting: url)
            XCTAssertTrue(current)
        }
    }

    @MainActor
    func testReactivatingHiddenAppFocusesTheCachedPage() async throws {
        var active = false
        try await withPanel(focus: { (active, $0) }) { owner, session in
            let view = session.webView
            owner.panel.orderOut(nil)
            try await load("<title>idle</title><textarea onfocus=\"document.title='shown'\"></textarea>",
                           in: view, url: session.policy.provider.home)
            XCTAssertNil(owner.composerPage(for: session))
            _ = owner.applicationShouldHandleReopen(NSApp, hasVisibleWindows: false)
            XCTAssertTrue(owner.panel.isVisible)
            XCTAssertNil(owner.composerPage(for: session))
            XCTAssertEqual(view.title, "idle")
            active = true
            owner.applicationDidBecomeActive(Notification(name: NSApplication.didBecomeActiveNotification))
            XCTAssertTrue(owner.panel.firstResponder === view)
            try await waitForTitle("shown", in: view)
        }
    }

    @MainActor
    func testReopenAfterActivationDoesNotFocusTwice() async throws {
        var active = false
        try await withPanel(focus: { (active, $0) }) { owner, session in
            let view = session.webView
            owner.panel.orderOut(nil)
            // Drop focus immediately so a second attempt is observable.
            try await load("""
                <title>idle</title>
                <textarea onfocus="document.title = document.title === 'idle' ? 'once' : 'twice'; this.blur()"></textarea>
                """, in: view, url: session.policy.provider.home)
            _ = owner.applicationShouldHandleReopen(NSApp, hasVisibleWindows: false)
            active = true
            owner.applicationDidBecomeActive(Notification(name: NSApplication.didBecomeActiveNotification))
            try await waitForTitle("once", in: view)
            _ = owner.applicationShouldHandleReopen(NSApp, hasVisibleWindows: true)
            // Wait for WebKit to process the queued messages without injecting a test script.
            _ = try await view.find("absent")
            XCTAssertEqual(view.title, "once")
        }
    }

    @MainActor
    func testNavigationWaitsForLoadAndFindInterruptsPendingFocus() async throws {
        try await withPanel { owner, session in
            let view = session.webView
            let url = session.policy.provider.home
            owner.panel.orderOut(nil)
            view.loadHTMLString("<textarea onfocus=\"document.title='loaded'\"></textarea>", baseURL: url)
            _ = owner.applicationShouldHandleReopen(NSApp, hasVisibleWindows: false)
            XCTAssertNotNil(session.webDelegate.onFinish)
            try await waitForTitle("loaded", in: view)
            XCTAssertNil(session.webDelegate.onFinish)

            owner.panel.orderOut(nil)
            view.loadHTMLString("<title>idle</title><textarea onfocus=\"document.title='late'\"></textarea>", baseURL: url)
            _ = owner.applicationShouldHandleReopen(NSApp, hasVisibleWindows: false)
            XCTAssertNotNil(session.webDelegate.onFinish)
            let find = try XCTUnwrap(NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .command,
                timestamp: 0, windowNumber: owner.panel.windowNumber, context: nil,
                characters: "f", charactersIgnoringModifiers: "f", isARepeat: false, keyCode: 3))
            XCTAssertTrue(owner.panel.performKeyEquivalent(with: find))
            XCTAssertNil(session.webDelegate.onFinish)
            try await waitForTitle("idle", in: view)
            XCTAssertNotNil(view.pageFindBar)
            let responder = owner.panel.firstResponder
            _ = owner.applicationShouldHandleReopen(NSApp, hasVisibleWindows: true)
            XCTAssertTrue(owner.panel.firstResponder === responder)
        }
    }

    @MainActor
    func testOnlyTheDisplayedProviderCanReceiveFocus() async throws {
        var isKey = true
        try await withPanel(focus: { (true, isKey ? $0 : nil) }) { owner, session in
            let view = session.webView
            let home = session.policy.provider.home
            let html = "<textarea>draft</textarea>"
            for url in [home.appendingPathComponent("sign_in"), home.appendingPathComponent("auth/login"),
                        try XCTUnwrap(URL(string: "https://accounts.google.com/"))] {
                try await load(html, in: view, url: url)
                XCTAssertNil(owner.composerPage(for: session))
            }
            try await load(html, in: view, url: try XCTUnwrap(URL(string: home.absoluteString + "?q=ignored#fragment")))
            owner.panel.orderOut(nil)
            XCTAssertNil(owner.composerPage(for: session))
            owner.panel.orderFront(nil)
            isKey = false
            XCTAssertNil(owner.composerPage(for: session))
            isKey = true
            XCTAssertEqual(owner.composerPage(for: session), home.absoluteString)
            let bar = PageFindBar(in: view)
            XCTAssertNil(owner.composerPage(for: session))
            bar.close()
            let config = WKWebViewConfiguration()
            config.websiteDataStore = .nonPersistent()
            _ = owner.openLoginPopup(configuration: config, policy: session.policy, initialURL: nil)
            XCTAssertNil(owner.composerPage(for: session))
            view.loadHTMLString(html, baseURL: home)
            owner.closeLoginPopup()
            XCTAssertNil(session.webDelegate.onFinish, "Closing a popup must not schedule chat focus")
            owner.panel.orderOut(nil)
            _ = owner.applicationShouldHandleReopen(NSApp, hasVisibleWindows: false)
            XCTAssertNotNil(session.webDelegate.onFinish)
            let other = try SharedFixtures.catalog().providers[0]
            owner.displaySession(owner.makeSession(for: other))
            XCTAssertNil(session.webDelegate.onFinish)
            XCTAssertNil(owner.composerPage(for: session))
        }
    }

    @MainActor
    private func withPanel(focus: @escaping (NSWindow?) -> (Bool, NSWindow?) = { (true, $0) },
                           _ test: (AppDelegate, ProviderSession) async throws -> Void) async throws {
        _ = NSApplication.shared
        let suite = "TapAsk.Focus.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let catalog = try SharedFixtures.catalog()
        let provider = try XCTUnwrap(catalog.providers.first { $0.id == "deepseek" })
        // WindowServer may decline activation of a command-line test runner.
        // Supply the foreground state, but still dispatch real panel events to WebKit.
        weak var window: NSWindow?
        let owner = AppDelegate(catalog: catalog, defaults: defaults, websiteDataStore: .nonPersistent(),
                                applicationFocus: { focus(window) })
        owner.configurePanel()
        defer { owner.closeLoginPopup(restoreFocus: false); owner.removeAllSessions(); owner.panel.orderOut(nil) }
        let session = owner.makeSession(for: provider)
        owner.displaySession(session)
        window = owner.panel
        owner.panel.orderFront(nil)
        try await test(owner, session)
    }

    @MainActor
    private func focus(_ view: WKWebView, expecting page: URL) async throws -> Bool {
        try await withCheckedThrowingContinuation { continuation in
            WebComposerFocus.focus(in: view, expectedPage: page.absoluteString) { continuation.resume(with: $0) }
        }
    }

    @MainActor
    private func waitForTitle(_ marker: String, in view: WKWebView,
                              file: StaticString = #filePath, line: UInt = #line) async throws {
        let deadline = ContinuousClock.now.advanced(by: .seconds(2))
        while view.title != marker, ContinuousClock.now < deadline {
            try await Task.sleep(for: .milliseconds(10))
        }
        XCTAssertEqual(view.title, marker, file: file, line: line)
    }

    @MainActor
    private func load(_ html: String, in view: WKWebView, url: URL) async throws {
        view.loadHTMLString(html, baseURL: url)
        let deadline = ContinuousClock.now.advanced(by: .seconds(5))
        while view.isLoading, ContinuousClock.now < deadline {
            try await Task.sleep(for: .milliseconds(10))
        }
        XCTAssertFalse(view.isLoading)
    }
}
