import AppKit
import TapAskCore
import WebKit
import XCTest
@testable import TapAsk

final class WebPageCommandTests: XCTestCase {
    func testPageKeysAndZoomBoundaries() throws {
        XCTAssertEqual(WebPageCommand(key: "+", modifiers: [.command, .shift]), .zoomIn)
        XCTAssertEqual(WebPageCommand(key: "=", modifiers: .command), .zoomIn)
        XCTAssertEqual(WebPageCommand(key: "F", modifiers: .command), .find)
        XCTAssertNil(WebPageCommand(key: "f", modifiers: [.command, .option]))
        XCTAssertNil(WebPageCommand(key: "-", modifiers: .shift))
        XCTAssertNil(WebPageCommand(key: "r", modifiers: .command))
        XCTAssertEqual(WebPageCommand.zoomIn.zoom(from: 5), 5)
        XCTAssertEqual(WebPageCommand.zoomOut.zoom(from: 0.25), 0.25)
        XCTAssertEqual(WebPageCommand.zoomIn.zoom(from: 1.10000001), 1.25)
        XCTAssertEqual(WebPageCommand.zoomOut.zoom(from: 1.24999999), 1.1)
        let existing = try XCTUnwrap(GlobalShortcut(keyCode: 3, modifiers: .command))
        XCTAssertEqual(GlobalShortcut.restored(from: existing.propertyList), existing)
    }

    @MainActor
    func testMainAndLoginViewsSearchAndZoomIndependently() async throws {
        _ = NSApplication.shared
        let suite = "TapAsk.PageCommands.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let catalog = try SharedFixtures.catalog()
        let owner = AppDelegate(catalog: catalog, defaults: defaults, websiteDataStore: .nonPersistent())
        owner.configurePanel()
        defer { owner.closeLoginPopup(restoreFocus: false); owner.removeAllSessions(); owner.panel.orderOut(nil) }
        let session = owner.makeSession(for: catalog.providers[0])
        owner.displaySession(session)
        owner.panel.makeKeyAndOrderFront(nil)
        let main = session.webView
        try await checkFind(in: owner.panel, page: main)
        XCTAssertTrue(owner.panel.performKeyEquivalent(with: try key("=", code: 24)))
        XCTAssertEqual(main.pageZoom, 1.1, accuracy: 0.001)
        let config = WKWebViewConfiguration()
        config.websiteDataStore = .nonPersistent()
        let page = owner.openLoginPopup(configuration: config, policy: session.policy, initialURL: nil)
        let popup = try XCTUnwrap(owner.loginPopup)
        try await checkFind(in: popup.panel, page: page)
        XCTAssertTrue(popup.panel.performKeyEquivalent(with: try key("-", code: 27)))
        XCTAssertEqual(page.pageZoom, 0.9, accuracy: 0.001)
        XCTAssertEqual(main.pageZoom, 1.1, accuracy: 0.001)
        XCTAssertTrue(popup.panel.performKeyEquivalent(with: try key("0", code: 29)))
        XCTAssertEqual(page.pageZoom, 1)
        XCTAssertTrue(popup.panel.performKeyEquivalent(with: try key("f", code: 3)))
        owner.panel.onCancel?()
        XCTAssertNil(page.pageFindBar)
        XCTAssertTrue(owner.loginPopup === popup)
    }

    @MainActor
    private func checkFind(in panel: NSPanel, page: WKWebView) async throws {
        page.loadHTMLString("<p>TapAsk local fixture</p>", baseURL: URL(string: "https://chatgpt.com/"))
        let deadline = ContinuousClock.now.advanced(by: .seconds(5))
        while page.isLoading, ContinuousClock.now < deadline { try await Task.sleep(for: .milliseconds(10)) }
        XCTAssertFalse(page.isLoading)
        XCTAssertTrue(panel.performKeyEquivalent(with: try key("f", code: 3)))
        let bar = try XCTUnwrap(page.pageFindBar)
        XCTAssertTrue(panel.performKeyEquivalent(with: try key("f", code: 3)))
        XCTAssertTrue(bar === page.pageFindBar)
        let stack = try XCTUnwrap(bar.subviews.compactMap { $0 as? NSStackView }.first)
        let field = try XCTUnwrap(stack.arrangedSubviews.first as? NSSearchField)
        let status = try XCTUnwrap(stack.arrangedSubviews.dropFirst().first as? NSTextField)
        let editor = try XCTUnwrap(field.currentEditor() as? NSTextView)
        page.layoutSubtreeIfNeeded()
        XCTAssertTrue(page.bounds.contains(bar.frame))
        for (term, message) in [("absent", "未找到"), ("TapAsk", "")] {
            field.stringValue = term
            bar.controlTextDidChange(Notification(name: NSControl.textDidChangeNotification, object: field))
            let limit = ContinuousClock.now.advanced(by: .seconds(2))
            while status.stringValue != message, ContinuousClock.now < limit { try await Task.sleep(for: .milliseconds(10)) }
            XCTAssertEqual(status.stringValue, message)
        }
        XCTAssertTrue(bar.control(field, textView: editor, doCommandBy: #selector(NSResponder.insertNewline(_:))))
        XCTAssertTrue(bar.control(field, textView: editor, doCommandBy: #selector(NSResponder.cancelOperation(_:))))
        XCTAssertNil(page.pageFindBar)
        XCTAssertTrue(panel.isVisible)
    }

    @MainActor
    private func key(_ character: String, code: UInt16) throws -> NSEvent {
        try XCTUnwrap(NSEvent.keyEvent(with: .keyDown, location: .zero, modifierFlags: .command,
            timestamp: 0, windowNumber: 0, context: nil, characters: character,
            charactersIgnoringModifiers: character, isARepeat: false, keyCode: code))
    }
}
