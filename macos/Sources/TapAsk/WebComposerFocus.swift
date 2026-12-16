import ApplicationServices
import Foundation

/// Only inspect the current process's focused window. WebKit exposes the document
/// from a different process, so the queries must stay off AppKit's main thread.
enum WebComposerFocus {
    static func focus(in viewport: CGRect, canFocus: @MainActor @Sendable () -> Bool) async -> Bool {
        let app = AXUIElementCreateApplication(getpid())
        let deadline = ContinuousClock.now.advanced(by: .seconds(2))
        guard let window = element(app, kAXFocusedWindowAttribute) else { return false }
        let original = element(app, kAXFocusedUIElementAttribute)
        // WebKit publishes the accessibility tree asynchronously on first use.
        while !Task.isCancelled, ContinuousClock.now < deadline {
            var pending = [(window, false)]
            var editor: AXUIElement?
            var foundDocument = false
            while let (node, inDocument) = pending.popLast() {
                guard !Task.isCancelled, ContinuousClock.now < deadline else { return false }
                AXUIElementSetMessagingTimeout(node, 0.15)
                guard let role = attribute(node, kAXRoleAttribute) as? String else {
                    if inDocument { return false }
                    continue
                }
                if role == "AXWebArea" {
                    if inDocument { continue } // Never focus an embedded frame.
                    foundDocument = true
                }
                if inDocument, role == kAXTextAreaRole {
                    if editable(node, in: viewport) {
                        guard editor == nil else { return false }
                        editor = node
                    }
                    continue
                }
                if role == kAXStaticTextRole || role == kAXImageRole || role == kAXTextFieldRole { continue }
                let children = attribute(node, kAXChildrenAttribute) as? [AXUIElement] ?? []
                for child in children { pending.append((child, inDocument || role == "AXWebArea")) }
            }
            if let editor {
                guard await canFocus(), !Task.isCancelled, ContinuousClock.now < deadline,
                      element(app, kAXFocusedWindowAttribute) == window else { return false }
                let current = element(app, kAXFocusedUIElementAttribute)
                if current == editor { return true }
                guard current == original, !Task.isCancelled else { return false }
                return AXUIElementSetAttributeValue(editor, kAXFocusedAttribute as CFString, kCFBooleanTrue) == .success
            }
            if foundDocument { return false }
            do { try await Task.sleep(for: .milliseconds(75)) } catch { return false }
        }
        return false
    }

    private static func editable(_ node: AXUIElement, in viewport: CGRect) -> Bool {
        var writable: DarwinBoolean = false
        var origin = CGPoint.zero
        var size = CGSize.zero
        // Check writability only. Neither the draft nor any other page text is read.
        guard attribute(node, kAXEnabledAttribute) as? Bool == true,
              AXUIElementIsAttributeSettable(node, kAXValueAttribute as CFString, &writable) == .success,
              writable.boolValue,
              let position = attribute(node, kAXPositionAttribute), CFGetTypeID(position) == AXValueGetTypeID(),
              let dimensions = attribute(node, kAXSizeAttribute), CFGetTypeID(dimensions) == AXValueGetTypeID(),
              AXValueGetValue(position as! AXValue, .cgPoint, &origin),
              AXValueGetValue(dimensions as! AXValue, .cgSize, &size) else { return false }
        let frame = CGRect(origin: origin, size: size)
        return !frame.isEmpty && viewport.intersects(frame)
    }

    private static func element(_ node: AXUIElement, _ key: String) -> AXUIElement? {
        guard let value = attribute(node, key), CFGetTypeID(value) == AXUIElementGetTypeID() else { return nil }
        return (value as! AXUIElement)
    }

    private static func attribute(_ node: AXUIElement, _ key: String) -> CFTypeRef? {
        var value: CFTypeRef?
        guard AXUIElementCopyAttributeValue(node, key as CFString, &value) == .success else { return nil }
        return value
    }
}
