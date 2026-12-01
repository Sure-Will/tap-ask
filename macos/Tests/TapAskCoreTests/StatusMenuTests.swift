import AppKit
import XCTest
import TapAskCore
@testable import TapAsk

final class StatusMenuTests: XCTestCase {
    @MainActor
    func testMenuOrderAndSelection() throws {
        let target = MenuActionTarget()
        let providers = try SharedFixtures.catalog().providers
        let action = #selector(MenuActionTarget.action(_:))
        let items = makeProviderMenuItems(providers: providers, currentProviderID: "deepseek", target: target, action: action)
        let settings = ["登录时启动 TapAsk", "自动检查并下载更新", "设置快捷键…", "调整服务商顺序…"].map {
            let item = NSMenuItem(title: $0, action: action, keyEquivalent: "")
            item.target = target
            return item
        }
        let menu = makeStatusMenu(isPanelVisible: false, providerItems: items, target: target,
                                  toggleAction: action, reloadAction: action,
                                  shortcut: .defaultShortcut, settingsItems: settings)
        XCTAssertEqual(menu.items.map { $0.isSeparatorItem ? "separator" : $0.title },
                       ["显示 TapAsk", "separator", "ChatGPT", "Claude", "Gemini", "DeepSeek", "Grok", "豆包",
                        "separator", "登录时启动 TapAsk", "自动检查并下载更新", "设置快捷键…", "调整服务商顺序…",
                        "separator", "重新加载", "separator", "退出 TapAsk"])
        XCTAssertEqual(items.map(\.state), providers.map { $0.id == "deepseek" ? .on : .off })
        XCTAssertEqual(items.map(\.tag), Array(1...providers.count))
        XCTAssertTrue(menu.items[9].target === target)
        XCTAssertEqual(menu.items[14].keyEquivalent, "r")
    }

    @MainActor
    func testMenusOwnSeparateItemsAndUseSavedOrder() throws {
        let target = MenuActionTarget()
        let providers = ProviderOrder.ordered(try SharedFixtures.catalog().providers,
                                              savedIDs: ["doubao", "deepseek", "grok"])
        let action = #selector(MenuActionTarget.action(_:))
        let first = makeProviderMenuItems(providers: providers, currentProviderID: "deepseek", target: target, action: action)
        let second = makeProviderMenuItems(providers: providers, currentProviderID: "deepseek", target: target, action: action)
        let menu = makeStatusMenu(isPanelVisible: true, providerItems: second, target: target,
                                  toggleAction: action, reloadAction: action,
                                  shortcut: .defaultShortcut, settingsItems: [])
        XCTAssertEqual(menu.items.first?.title, "隐藏 TapAsk")
        XCTAssertEqual(second.map(\.title), ["豆包", "DeepSeek", "Grok", "ChatGPT", "Claude", "Gemini"])
        for (a, b) in zip(first, second) { XCTAssertFalse(a === b) }
    }

    @MainActor
    func testStatusImageIsTemplateAtMenuBarSize() {
        let image = makeStatusImage()
        XCTAssertEqual(image.size, NSSize(width: 22, height: 18))
        XCTAssertTrue(image.isTemplate)
    }

    @MainActor
    func testUpdateBadgeChangesTheTemplateImageWithoutChangingItsSize() throws {
        let plain = makeStatusImage()
        let marked = makeStatusImage(reminder: UpdateReminder(kind: .ready, version: "1.2"))
        XCTAssertEqual(marked.size, plain.size)
        XCTAssertTrue(marked.isTemplate)
        XCTAssertEqual(marked.accessibilityDescription, "TapAsk，更新 1.2 已准备好")
        XCTAssertNotEqual(try XCTUnwrap(marked.tiffRepresentation), try XCTUnwrap(plain.tiffRepresentation))
    }

    @MainActor
    func testPanelMenuKeepsProviderSelectionAndUsesExistingActions() throws {
        let target = MenuActionTarget()
        let providers = ProviderOrder.ordered(try SharedFixtures.catalog().providers,
                                               savedIDs: ["doubao", "deepseek"])
        let select = #selector(MenuActionTarget.action(_:))
        let reload = #selector(MenuActionTarget.reload(_:))
        let shortcut = #selector(MenuActionTarget.shortcut(_:))
        let order = #selector(MenuActionTarget.order(_:))
        let items = makeProviderMenuItems(providers: providers, currentProviderID: "deepseek", target: target, action: select)
        let menu = makePanelMenu(providerItems: items, target: target, reloadAction: reload,
                                 shortcutAction: shortcut, orderAction: order)
        XCTAssertEqual(menu.items.map { $0.isSeparatorItem ? "separator" : $0.title },
                       ["豆包", "DeepSeek", "ChatGPT", "Claude", "Gemini", "Grok",
                        "separator", "重新加载", "separator", "设置快捷键…", "调整服务商顺序…"])
        XCTAssertEqual(items.map(\.state), providers.map { $0.id == "deepseek" ? .on : .off })
        for (index, action) in [(0, select), (7, reload), (9, shortcut), (10, order)] {
            XCTAssertEqual(menu.items[index].action, action)
            XCTAssertTrue(menu.items[index].target === target)
        }
    }
}

@MainActor
private final class MenuActionTarget: NSObject {
    @objc func action(_ sender: Any?) {}
    @objc func reload(_ sender: Any?) {}
    @objc func shortcut(_ sender: Any?) {}
    @objc func order(_ sender: Any?) {}
}
