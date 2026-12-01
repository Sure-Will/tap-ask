import AppKit
import TapAskCore

/// Each menu owns fresh items; NSMenuItem instances cannot belong to two menus.
@MainActor
func makeProviderMenuItems(providers: [Provider], currentProviderID: String,
                           target: AnyObject, action: Selector) -> [NSMenuItem] {
    providers.enumerated().map { index, provider in
        let item = NSMenuItem(title: provider.name, action: action,
                              keyEquivalent: index < 9 ? String(index + 1) : "")
        item.target = target
        item.tag = index + 1
        item.keyEquivalentModifierMask = .command
        item.state = provider.id == currentProviderID ? .on : .off
        return item
    }
}

/// Menu assembly is independent of NSStatusBar so its contract can be tested.
@MainActor
func makeStatusMenu(isPanelVisible: Bool, providerItems: [NSMenuItem], target: AnyObject,
                    toggleAction: Selector, reloadAction: Selector, shortcut: GlobalShortcut,
                    settingsItems: [NSMenuItem]) -> NSMenu {
    let menu = NSMenu()
    menu.autoenablesItems = false
    let toggle = menu.addItem(withTitle: panelVisibilityMenuTitle(isVisible: isPanelVisible),
                              action: toggleAction, keyEquivalent: shortcut.keyEquivalent)
    toggle.target = target
    toggle.keyEquivalentModifierMask = shortcut.modifiers.eventFlags
    menu.addItem(.separator())
    for item in providerItems { menu.addItem(item) }
    menu.addItem(.separator())
    for item in settingsItems { menu.addItem(item) }
    menu.addItem(.separator())
    let reload = menu.addItem(withTitle: "重新加载", action: reloadAction, keyEquivalent: "r")
    reload.target = target
    reload.keyEquivalentModifierMask = .command
    menu.addItem(.separator())
    let quit = menu.addItem(withTitle: "退出 TapAsk", action: #selector(NSApplication.terminate(_:)),
                            keyEquivalent: "q")
    quit.target = NSApp
    quit.keyEquivalentModifierMask = .command
    return menu
}

func panelVisibilityMenuTitle(isVisible: Bool) -> String {
    isVisible ? "隐藏 TapAsk" : "显示 TapAsk"
}

@MainActor
func makePanelMenu(providerItems: [NSMenuItem], target: AnyObject, reloadAction: Selector,
                   shortcutAction: Selector, orderAction: Selector) -> NSMenu {
    let menu = NSMenu()
    menu.autoenablesItems = false
    for item in providerItems { menu.addItem(item) }
    menu.addItem(.separator())
    let reload = menu.addItem(withTitle: "重新加载", action: reloadAction, keyEquivalent: "r")
    reload.target = target
    menu.addItem(.separator())
    let shortcut = menu.addItem(withTitle: "设置快捷键…", action: shortcutAction, keyEquivalent: "")
    shortcut.target = target
    let order = menu.addItem(withTitle: "调整服务商顺序…", action: orderAction, keyEquivalent: "")
    order.target = target
    return menu
}

@MainActor
struct UpdateReminder: Equatable {
    enum Kind { case available, ready }
    let kind: Kind
    let version: String?

    var message: String {
        switch (kind, version) {
        case let (.available, .some(version)): "有可用更新 \(version)"
        case (.available, .none): "有可用更新"
        case let (.ready, .some(version)): "更新 \(version) 已准备好"
        case (.ready, .none): "更新已准备好"
        }
    }
}

@MainActor
func updateReminder(for updater: (any AppUpdating)?) -> UpdateReminder? {
    guard let updater else { return nil }
    if updater.updateReadyToInstall {
        return UpdateReminder(kind: .ready, version: updater.updateDisplayVersion)
    }
    if updater.updateAvailable {
        return UpdateReminder(kind: .available, version: updater.updateDisplayVersion)
    }
    return nil
}

@MainActor
func makeStatusImage(reminder: UpdateReminder? = nil) -> NSImage {
    let image = NSImage(size: BrandMark.viewBox.size, flipped: true) { _ in
        guard let context = NSGraphicsContext.current?.cgContext else { return false }
        context.setFillColor(CGColor(gray: 0, alpha: 1))
        context.addPath(BrandMark.path())
        context.drawPath(using: .eoFill)
        if reminder != nil {
            // Cut a small gap so the template-colored dot remains distinct in either appearance.
            context.setBlendMode(.clear)
            context.fillEllipse(in: CGRect(x: 16, y: 0, width: 7, height: 7))
            context.setBlendMode(.normal)
            context.setFillColor(CGColor(gray: 0, alpha: 1))
            context.fillEllipse(in: CGRect(x: 17.8, y: 1.8, width: 3.4, height: 3.4))
        }
        return true
    }
    image.isTemplate = true
    image.accessibilityDescription = reminder.map { "TapAsk，\($0.message)" } ?? "TapAsk"
    return image
}
