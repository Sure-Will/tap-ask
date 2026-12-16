import AppKit
import WebKit
import XCTest
import TapAskCore
@testable import TapAsk

final class WebComposerFocusTests: XCTestCase {
    @MainActor
    func testOnlyTheDisplayedProviderCanReceiveFocus() async throws {
        _ = NSApplication.shared
        let suite = "TapAsk.Focus.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let catalog = try SharedFixtures.catalog()
        let provider = try XCTUnwrap(catalog.providers.first { $0.id == "deepseek" })
        let owner = AppDelegate(catalog: catalog, defaults: defaults, websiteDataStore: .nonPersistent())
        owner.configurePanel()
        defer { owner.closeLoginPopup(restoreFocus: false); owner.removeAllSessions(); owner.panel.orderOut(nil) }
        let session = owner.makeSession(for: provider)
        owner.displaySession(session)
        let view = session.webView
        let html = "<textarea>draft</textarea>"
        try await load(html, in: view, url: provider.home)
        XCTAssertFalse(owner.canFocusComposer(session, in: owner.panel))
        owner.panel.makeKeyAndOrderFront(nil)
        XCTAssertFalse(owner.canFocusComposer(session, in: nil))
        XCTAssertTrue(owner.canFocusComposer(session, in: owner.panel))
        try await load(html, in: view, url: provider.home.appendingPathComponent("sign_in"))
        XCTAssertFalse(owner.canFocusComposer(session, in: owner.panel))
        try await load(html, in: view, url: provider.home)
        let bar = PageFindBar(in: view)
        XCTAssertFalse(owner.canFocusComposer(session, in: owner.panel))
        bar.close()
        let config = WKWebViewConfiguration()
        config.websiteDataStore = .nonPersistent()
        _ = owner.openLoginPopup(configuration: config, policy: session.policy, initialURL: nil)
        XCTAssertFalse(owner.canFocusComposer(session, in: owner.panel))
        owner.closeLoginPopup()
        owner.displaySession(owner.makeSession(for: catalog.providers[0]))
        XCTAssertFalse(owner.canFocusComposer(session, in: owner.panel))
    }

    @MainActor
    func testNativeFocusRequiresOneEditableMultilineControlAndCurrentRequest() async throws {
        guard AXIsProcessTrusted() else { throw XCTSkip("WebKit accessibility requires an already trusted test runner") }
        let app = NSApplication.shared
        if !app.isRunning { app.finishLaunching() }
        let panel = NSPanel(contentRect: NSRect(x: 100, y: 100, width: 480, height: 320),
                            styleMask: [.titled, .resizable], backing: .buffered, defer: false)
        panel.isReleasedWhenClosed = false
        defer { panel.close() }
        let config = WKWebViewConfiguration()
        config.websiteDataStore = .nonPersistent()
        let view = WKWebView(frame: try XCTUnwrap(panel.contentView).bounds, configuration: config)
        panel.contentView = view
        app.unhide(nil)
        app.activate()
        panel.makeKeyAndOrderFront(nil)
        panel.makeFirstResponder(view)
        let url = try XCTUnwrap(URL(string: "https://one.invalid/"))
        let html = "<input type='password'><input type='search'><textarea readonly></textarea>" +
            "<textarea hidden></textarea><textarea disabled></textarea><textarea>draft</textarea>"
        try await load(html, in: view, url: url)
        _ = view.accessibilityChildren()
        let viewport = CGRect(x: 100, y: try XCTUnwrap(NSScreen.screens.first).frame.maxY - 420, width: 480, height: 320)
        let interrupted = await WebComposerFocus.focus(in: viewport) { false }
        XCTAssertFalse(interrupted)
        let single = await WebComposerFocus.focus(in: viewport) { true }
        XCTAssertTrue(single)
        try await load(html + "<div contenteditable='true' role='textbox'>another</div>", in: view, url: url)
        let multiple = await WebComposerFocus.focus(in: viewport) { true }
        XCTAssertFalse(multiple)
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
