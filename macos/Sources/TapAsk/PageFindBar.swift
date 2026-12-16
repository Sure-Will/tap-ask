import AppKit
import TapAskCore
import WebKit

extension WKWebView {
    func handlePageShortcut(_ event: NSEvent) -> Bool {
        guard let command = WebPageCommand(key: event.charactersIgnoringModifiers ?? "",
                                           modifiers: ShortcutModifiers(eventFlags: event.modifierFlags)) else { return false }
        if command == .find {
            let bar = pageFindBar ?? PageFindBar(in: self)
            bar.focus()
        } else {
            pageZoom = command.zoom(from: pageZoom)
        }
        return true
    }

    var pageFindBar: PageFindBar? { subviews.compactMap { $0 as? PageFindBar }.first }
}

@MainActor
final class PageFindBar: NSVisualEffectView, NSSearchFieldDelegate {
    private weak var page: WKWebView?
    private let field = NSSearchField()
    private let status = NSTextField(labelWithString: "")

    init(in page: WKWebView) {
        self.page = page
        super.init(frame: .zero)
        blendingMode = .withinWindow
        material = .popover
        wantsLayer = true
        layer?.cornerRadius = 10
        layer?.masksToBounds = true
        field.delegate = self
        field.placeholderString = "在页面中查找"
        field.setAccessibilityLabel("在页面中查找")
        field.setContentCompressionResistancePriority(.defaultLow, for: .horizontal)
        status.font = .systemFont(ofSize: 11)
        status.textColor = .secondaryLabelColor
        let stack = NSStackView(views: [field, status])
        stack.spacing = 4
        for (image, label, action) in [("chevron.up", "上一个", #selector(previous)),
                                       ("chevron.down", "下一个", #selector(next)),
                                       ("xmark", "关闭查找", #selector(close))] {
            let button = NSButton(image: NSImage(systemSymbolName: image, accessibilityDescription: label)!,
                                  target: self, action: action)
            button.bezelStyle = .toolbar
            button.toolTip = label
            stack.addArrangedSubview(button)
        }
        stack.translatesAutoresizingMaskIntoConstraints = false
        addSubview(stack)
        translatesAutoresizingMaskIntoConstraints = false
        page.addSubview(self, positioned: .above, relativeTo: nil)
        let width = widthAnchor.constraint(equalToConstant: 318)
        width.priority = .defaultHigh
        NSLayoutConstraint.activate([
            topAnchor.constraint(equalTo: page.topAnchor, constant: 28),
            trailingAnchor.constraint(equalTo: page.trailingAnchor, constant: -12),
            widthAnchor.constraint(lessThanOrEqualTo: page.widthAnchor, constant: -24), width,
            stack.leadingAnchor.constraint(equalTo: leadingAnchor, constant: 8),
            stack.trailingAnchor.constraint(equalTo: trailingAnchor, constant: -8),
            stack.topAnchor.constraint(equalTo: topAnchor, constant: 6),
            stack.bottomAnchor.constraint(equalTo: bottomAnchor, constant: -6),
        ])
    }

    required init?(coder: NSCoder) { nil }

    func focus() { field.selectText(nil) }

    func controlTextDidChange(_ notification: Notification) {
        guard (field.currentEditor() as? NSTextView)?.hasMarkedText() != true else { return }
        find(backwards: false)
    }

    func control(_ control: NSControl, textView: NSTextView, doCommandBy command: Selector) -> Bool {
        switch command {
        case #selector(NSResponder.cancelOperation(_:)): close()
        case #selector(NSResponder.insertNewline(_:)), #selector(NSResponder.insertLineBreak(_:)):
            find(backwards: NSApp.currentEvent?.modifierFlags.contains(.shift) == true)
        default: return false
        }
        return true
    }

    @objc private func previous() { find(backwards: true) }
    @objc private func next() { find(backwards: false) }

    private func find(backwards: Bool) {
        let query = field.stringValue
        let configuration = WKFindConfiguration()
        configuration.backwards = backwards
        configuration.wraps = true
        page?.find(query, configuration: configuration) { [weak self] result in
            guard let self, self.field.stringValue == query else { return }
            self.status.stringValue = query.isEmpty || result.matchFound ? "" : "未找到"
        }
    }

    @objc func close() {
        page?.find("") { _ in }
        window?.makeFirstResponder(page)
        removeFromSuperview()
    }
}
