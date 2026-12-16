import AppKit

/// Bundle-id → display name / icon lookups. LaunchServices queries are slow
/// enough to show up when repeated per row or per filter-menu open, so both
/// are memoized for the process lifetime.
@MainActor
enum AppNames {
    private static var names: [String: String] = [:]
    private static var icons: [String: NSImage] = [:]

    static func name(for bundleId: String?) -> String {
        guard let bundleId, bundleId != "unknown" else { return "Unknown" }
        if let cached = names[bundleId] { return cached }
        let resolved: String
        if let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bundleId) {
            resolved = FileManager.default.displayName(atPath: url.path)
                .replacingOccurrences(of: ".app", with: "")
        } else {
            resolved = bundleId
        }
        names[bundleId] = resolved
        return resolved
    }

    static func icon(for bundleId: String?) -> NSImage? {
        guard let bundleId, bundleId != "unknown" else { return nil }
        if let cached = icons[bundleId] { return cached }
        guard let url = NSWorkspace.shared.urlForApplication(withBundleIdentifier: bundleId) else { return nil }
        let image = NSWorkspace.shared.icon(forFile: url.path)
        icons[bundleId] = image
        return image
    }
}
