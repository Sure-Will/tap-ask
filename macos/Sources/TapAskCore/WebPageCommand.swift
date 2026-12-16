public enum WebPageCommand: Equatable, Sendable {
    case find, zoomIn, zoomOut, resetZoom

    public init?(key: String, modifiers: ShortcutModifiers) {
        switch (modifiers, key.lowercased()) {
        case (.command, "f"): self = .find
        case (.command, "="), (.command, "+"), ([.command, .shift], "+"), ([.command, .shift], "="):
            self = .zoomIn
        case (.command, "-"): self = .zoomOut
        case (.command, "0"): self = .resetZoom
        default: return nil
        }
    }

    // Match the steps used by the Windows web views.
    private static let levels = [0.25, 0.33, 0.5, 0.67, 0.75, 0.8, 0.9, 1.0, 1.1, 1.25, 1.5, 1.75, 2.0, 2.5, 3.0, 4.0, 5.0]

    public func zoom(from current: Double) -> Double {
        switch self {
        case .zoomIn: Self.levels.first { $0 > current + 0.001 } ?? Self.levels.last!
        case .zoomOut: Self.levels.last { $0 < current - 0.001 } ?? Self.levels.first!
        case .resetZoom: 1
        case .find: current
        }
    }
}
