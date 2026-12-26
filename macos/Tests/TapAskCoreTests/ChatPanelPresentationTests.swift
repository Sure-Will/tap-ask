import AppKit
import XCTest
@testable import TapAsk

/// Requires WindowServer. Uses synthetic screen bounds without changing system settings.
final class ChatPanelPresentationTests: XCTestCase {
    @MainActor
    private func doubleClickHandle(_ panel: ChatPanel) throws {
        let content = try XCTUnwrap(panel.contentView)
        content.layoutSubtreeIfNeeded()
        let point = NSPoint(x: content.bounds.midX, y: content.bounds.maxY - 8)
        XCTAssertTrue(content.hitTest(point) is PanelDragView)
        for type in [NSEvent.EventType.leftMouseDown, .leftMouseUp] {
            let event = try XCTUnwrap(NSEvent.mouseEvent(with: type, location: point, modifierFlags: [],
                timestamp: ProcessInfo.processInfo.systemUptime, windowNumber: panel.windowNumber,
                context: nil, eventNumber: 1, clickCount: 2, pressure: 1))
            panel.sendEvent(event)
        }
    }

    @MainActor
    func testDoubleClickFillsVisibleAreaAndRestoresNormalFrameAcrossPresentations() throws {
        _ = NSApplication.shared
        let screen = try XCTUnwrap(NSScreen.main)
        let suite = "TapAsk.ChatPanelPresentationTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let panel = ChatPanel(defaults: defaults)
        defer { panel.orderOut(nil) }
        let visible = screen.visibleFrame
        let normal = NSRect(x: visible.minX + 20, y: visible.minY + 24, width: 400, height: 500)
        panel.setFrame(normal, display: false)
        panel.orderFront(nil)
        for _ in 0..<5 {
            try doubleClickHandle(panel)
            XCTAssertEqual(panel.frame, visible)
            XCTAssertFalse(panel.styleMask.contains(.fullScreen))
            panel.setFrameOrigin(NSPoint(x: visible.minX + 2, y: visible.minY))
            panel.orderOut(nil)
            let smaller = visible.insetBy(dx: 20, dy: 20)
            panel.prepareForPresentation(screenFrame: screen.frame, visibleFrame: smaller)
            XCTAssertEqual(panel.frame, smaller)
            XCTAssertEqual(defaults.string(forKey: "PanelFrame"), NSStringFromRect(normal))
            panel.orderFront(nil)
            try doubleClickHandle(panel)
            XCTAssertEqual(panel.frame, normal)
        }
        try doubleClickHandle(panel)
        let relaunched = ChatPanel(defaults: defaults)
        defer { relaunched.orderOut(nil) }
        relaunched.prepareForPresentation(screenFrame: screen.frame, visibleFrame: visible)
        XCTAssertEqual(relaunched.frame, normal)
    }

    @MainActor
    func testOnlyAnActualLiveResizeReplacesTheNormalFrameWhileExpanded() throws {
        _ = NSApplication.shared
        let screen = try XCTUnwrap(NSScreen.main)
        let suite = "TapAsk.ChatPanelPresentationTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let panel = ChatPanel(defaults: defaults)
        defer { panel.orderOut(nil) }
        panel.prepareForPresentation(screenFrame: screen.frame, visibleFrame: screen.visibleFrame)
        panel.orderFront(nil)
        let normal = panel.frame
        try doubleClickHandle(panel)
        NotificationCenter.default.post(name: NSWindow.willStartLiveResizeNotification, object: panel)
        NotificationCenter.default.post(name: NSWindow.didEndLiveResizeNotification, object: panel)
        XCTAssertEqual(defaults.string(forKey: "PanelFrame"), NSStringFromRect(normal))

        NotificationCenter.default.post(name: NSWindow.willStartLiveResizeNotification, object: panel)
        let resized = screen.visibleFrame.insetBy(dx: 40, dy: 30)
        panel.setFrame(resized, display: true)
        XCTAssertEqual(defaults.string(forKey: "PanelFrame"), NSStringFromRect(normal))
        NotificationCenter.default.post(name: NSWindow.didEndLiveResizeNotification, object: panel)
        XCTAssertEqual(defaults.string(forKey: "PanelFrame"), NSStringFromRect(resized))
        try doubleClickHandle(panel)
        XCTAssertEqual(panel.frame, screen.visibleFrame)
        try doubleClickHandle(panel)
        XCTAssertEqual(panel.frame, resized)
    }

    @MainActor
    func testTinyScreenFitsActualPanelAndNormalScreenRestoresMinimum() throws {
        _ = NSApplication.shared
        let screen = try XCTUnwrap(NSScreen.main)
        let suite = "TapAsk.ChatPanelPresentationTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let panel = ChatPanel(defaults: defaults)
        defer { panel.orderOut(nil) }
        let tinyVisible = NSRect(origin: screen.visibleFrame.origin, size: NSSize(width: 320, height: 400))

        panel.prepareForPresentation(screenFrame: screen.frame, visibleFrame: tinyVisible)
        XCTAssertEqual(panel.frame, tinyVisible)
        XCTAssertEqual(panel.minSize, tinyVisible.size)
        XCTAssertEqual(defaults.string(forKey: "PanelFrame"), NSStringFromRect(panel.frame))
        panel.prepareForPresentation(screenFrame: screen.frame, visibleFrame: tinyVisible)
        XCTAssertEqual(panel.frame, tinyVisible, "Repeated presentation must remain stable")

        let restored = ChatPanel(defaults: defaults)
        defer { restored.orderOut(nil) }
        restored.prepareForPresentation(screenFrame: screen.frame, visibleFrame: tinyVisible)
        XCTAssertEqual(restored.frame, tinyVisible, "A reduced saved frame must survive relaunch")

        panel.prepareForPresentation(screenFrame: screen.frame, visibleFrame: screen.visibleFrame)
        XCTAssertEqual(panel.minSize, NSSize(width: 360, height: 480))
        XCTAssertEqual(panel.frame.size, NSSize(width: 360, height: 480))
        XCTAssertTrue(screen.visibleFrame.contains(panel.frame))
    }

    @MainActor
    func testMoveAndResizeCallbacksOnlySaveUntilNextPresentation() throws {
        _ = NSApplication.shared
        let screen = try XCTUnwrap(NSScreen.main)
        let suite = "TapAsk.ChatPanelPresentationTests.\(UUID().uuidString)"
        let defaults = try XCTUnwrap(UserDefaults(suiteName: suite))
        defer { defaults.removePersistentDomain(forName: suite) }
        let panel = ChatPanel(defaults: defaults)
        defer { panel.orderOut(nil) }
        let visible = screen.visibleFrame
        panel.setFrame(NSRect(x: visible.minX - 100, y: visible.minY,
                              width: 480, height: 720), display: false)
        let userFrame = panel.frame
        panel.windowDidMove(Notification(name: NSWindow.didMoveNotification, object: panel))
        panel.windowDidResize(Notification(name: NSWindow.didResizeNotification, object: panel))
        XCTAssertEqual(panel.frame, userFrame)
        XCTAssertEqual(defaults.string(forKey: "PanelFrame"), NSStringFromRect(userFrame))

        panel.prepareForPresentation(screenFrame: screen.frame, visibleFrame: visible)
        XCTAssertTrue(visible.contains(panel.frame))
        XCTAssertEqual(panel.frame.minX, visible.minX)
    }
}
