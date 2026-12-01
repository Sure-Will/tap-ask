import AppKit
import TapAskCore
import WebKit
import XCTest
@testable import TapAsk

/// Uses the existing public assembly paths so this file can also run on the pre-change sources.
final class ExperienceRegressionTests: XCTestCase {
    @MainActor
    func testPreparedUpdateMenuNamesTheTargetDisplayVersion() throws {
        _ = NSApplication.shared
        let updater = ExperienceUpdater()
        updater.updateReadyToInstall = true
        updater.preparedUpdateVersion = "99"
        updater.updateDisplayVersion = "1.2.3"
        let owner = AppDelegate(updater: updater, websiteDataStore: .nonPersistent())
        owner.configurePanel()
        defer { owner.panel.orderOut(nil) }
        XCTAssertTrue(owner.makeCurrentStatusMenu().items.contains { $0.title == "更新 1.2.3 已准备好" })
    }

    @MainActor
    func testFailedRestoreShowsBriefFallbackNotice() throws {
        _ = NSApplication.shared
        let catalog = try SharedFixtures.catalog()
        let provider = try XCTUnwrap(catalog.providers.first { $0.id == "gemini" })
        let suite = "TapAsk.ExperienceRegressionTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        defaults.set("https://gemini.google.com/u/1/app", forKey: "LastPage.gemini")
        let owner = AppDelegate(catalog: catalog, defaults: defaults, websiteDataStore: .nonPersistent())
        owner.configurePanel()
        defer { owner.removeAllSessions(); owner.panel.orderOut(nil) }
        let session = owner.makeSession(for: provider)
        owner.displaySession(session)
        let blocker = ExperienceNavigationBlocker()
        session.webView.navigationDelegate = blocker
        session.loadInitialPage()
        session.webDelegate.webView(session.webView, didStartProvisionalNavigation: nil)
        session.webDelegate.webView(session.webView, didFailProvisionalNavigation: nil,
                                    withError: NSError(domain: NSURLErrorDomain, code: NSURLErrorTimedOut))
        let notice = try XCTUnwrap(session.webView.subviews.compactMap { $0 as? NavigationNoticeView }.first)
        XCTAssertFalse(notice.isHidden)
        XCTAssertTrue(notice.subviews.compactMap { $0 as? NSTextField }
            .contains { $0.stringValue == "上次页面恢复失败，改为打开首页" })
        XCTAssertNil(notice.hitTest(.zero))
        withExtendedLifetime(blocker) {}
    }
}

@MainActor
private final class ExperienceUpdater: AppUpdating {
    var canCheckForUpdates = false
    var automaticUpdatesEnabled = false
    var updateReadyToInstall = false
    var updateAvailable = false
    var preparedUpdateVersion: String?
    var updateDisplayVersion: String?
    var onStateChange: (() -> Void)?
    func start() {}
    func checkForUpdates() {}
    func installAndRestart() {}
}

@MainActor
private final class ExperienceNavigationBlocker: NSObject, WKNavigationDelegate {
    func webView(_ webView: WKWebView, decidePolicyFor navigationAction: WKNavigationAction,
                 decisionHandler: @escaping @MainActor (WKNavigationActionPolicy) -> Void) {
        decisionHandler(.cancel)
    }
}
