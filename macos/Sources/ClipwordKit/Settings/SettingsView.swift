import Defaults
import KeyboardShortcuts
import SwiftUI

enum SettingsSection: String, CaseIterable, Identifiable {
    case general, storage, ignore, advanced

    var id: String { rawValue }

    var title: String {
        switch self {
        case .general: "General"
        case .storage: "Storage"
        case .ignore: "Ignore"
        case .advanced: "Advanced"
        }
    }

    var symbol: String {
        switch self {
        case .general: "gear"
        case .storage: "internaldrive"
        case .ignore: "eye.slash"
        case .advanced: "wrench.and.screwdriver"
        }
    }

    var tint: Color {
        switch self {
        case .general: .gray
        case .storage: .blue
        case .ignore: .orange
        case .advanced: .green
        }
    }
}

/// State and side effects the settings panes need from the running app.
@MainActor
final class SettingsModel: ObservableObject {
    @Published var section: SettingsSection = .general
    @Published var databaseSize = "—"
    @Published var previewCacheSize = "Empty"
    @Published var accessibilityGranted = PasteService.isAccessibilityTrusted

    var databaseSizeProvider: () -> String = { "—" }
    var onPickIgnoredApps: () -> Void = {}
    var onShortcutChanged: () -> Void = {}

    func refresh() {
        databaseSize = databaseSizeProvider()
        previewCacheSize = LinkPreviewService.cacheSizeDescription
        accessibilityGranted = PasteService.isAccessibilityTrusted
    }

    func clearPreviewCache() {
        Task {
            await LinkPreviewService.shared.clearCache()
            previewCacheSize = LinkPreviewService.cacheSizeDescription
        }
    }

    func requestAccessibility() {
        PasteService.requestAccessibility()
        accessibilityGranted = PasteService.isAccessibilityTrusted
    }
}

struct SettingsView: View {
    @ObservedObject var model: SettingsModel

    var body: some View {
        NavigationSplitView {
            List(SettingsSection.allCases, selection: Binding(
                get: { Optional(model.section) },
                set: { if let value = $0 { model.section = value } }
            )) { section in
                Label {
                    Text(section.title)
                } icon: {
                    SettingsGlyph(symbol: section.symbol, tint: section.tint)
                }
                .tag(section)
            }
            .navigationSplitViewColumnWidth(min: 180, ideal: 200, max: 240)
        } detail: {
            Group {
                switch model.section {
                case .general: GeneralPane(model: model)
                case .storage: StoragePane(model: model)
                case .ignore: IgnorePane(model: model)
                case .advanced: AdvancedPane(model: model)
                }
            }
            .navigationTitle(model.section.title)
        }
        .frame(minWidth: 640, minHeight: 420)
        .onAppear { model.refresh() }
        .onReceive(Timer.publish(every: 2, on: .main, in: .common).autoconnect()) { _ in
            // Permission and sizes can change outside the app.
            model.refresh()
        }
    }
}

/// White SF Symbol on a tinted rounded square, like System Settings.
struct SettingsGlyph: View {
    let symbol: String
    let tint: Color

    var body: some View {
        Image(systemName: symbol)
            .font(.system(size: 11, weight: .semibold))
            .foregroundStyle(.white)
            .frame(width: 22, height: 22)
            .background(tint.gradient, in: RoundedRectangle(cornerRadius: 6, style: .continuous))
    }
}

/// Row of keycaps ("⇧", "⌘", "V").
struct KeyCaps: View {
    let keys: [String]

    init(_ keys: [String]) {
        self.keys = keys
    }

    var body: some View {
        HStack(spacing: 3) {
            ForEach(Array(keys.enumerated()), id: \.offset) { _, key in
                Text(key)
                    .font(.system(size: 11, weight: .semibold))
                    .foregroundStyle(.secondary)
                    .frame(minWidth: 18, minHeight: 18)
                    .padding(.horizontal, key.count > 1 ? 4 : 0)
                    .background(.primary.opacity(0.08), in: RoundedRectangle(cornerRadius: 5, style: .continuous))
            }
        }
    }
}

// MARK: - General

struct GeneralPane: View {
    @ObservedObject var model: SettingsModel
    @Default(.launchAtLogin) private var launchAtLogin
    @Default(.paletteOpacity) private var paletteOpacity
    @Default(.popupPosition) private var popupPosition
    @Default(.searchMode) private var searchMode
    @Default(.pasteAutomatically) private var pasteAutomatically
    @Default(.pasteWithoutFormatting) private var pasteWithoutFormatting

    var body: some View {
        Form {
            Section("Startup") {
                Toggle("Launch at login", isOn: $launchAtLogin)
            }
            Section("Window") {
                Picker("Open at", selection: $popupPosition) {
                    ForEach(PopupPosition.allCases) { Text($0.label).tag($0) }
                }
                LabeledContent {
                    HStack(spacing: 10) {
                        Image(systemName: "circle.dotted")
                            .foregroundStyle(.secondary)
                            .help("Clear glass")
                        Slider(value: $paletteOpacity, in: 0...1)
                            .frame(minWidth: 160, maxWidth: 220)
                        Image(systemName: "circle.fill")
                            .foregroundStyle(.secondary)
                            .help("Solid")
                        Text(paletteOpacity, format: .percent.precision(.fractionLength(0)))
                            .monospacedDigit()
                            .foregroundStyle(.secondary)
                            .frame(width: 40, alignment: .trailing)
                    }
                } label: {
                    Text("Background opacity")
                    Text("Lower is more see-through glass")
                }
            }
            Section("Shortcuts") {
                LabeledContent {
                    KeyboardShortcuts.Recorder(for: .openClipword) { _ in
                        model.onShortcutChanged()
                    }
                } label: {
                    Text("Open Clipword")
                    Text("Click the field and press a new shortcut")
                }
                shortcut("Search clips and bookmarks", ["Type"])
                shortcut("Move through the list", ["↑", "↓"])
                shortcut(pasteAutomatically ? "Paste selected item" : "Copy selected item", ["↩"])
                shortcut(pasteAutomatically ? "Copy selected item" : "Paste selected item", ["⌘", "↩"])
                shortcut("Paste or copy without formatting", ["⇧", "↩"])
                shortcut("Toggle bookmarks / recent", ["⌘", "B"])
                shortcut("Item actions menu", ["⌘", "K"])
                shortcut("Copy selected item", ["⌘", "C"])
                shortcut("Edit selected item", ["⌘", "E"])
                shortcut("Add to paste stack", ["⇧", "⌘", "V"])
                shortcut("Bookmark selected item", ["⌥", "B"])
                shortcut("Pin selected item", ["⌥", "P"])
                shortcut("Delete selected item", ["⌘", "⌫"])
                shortcut("Focus search", ["⌘", "/"])
                shortcut("Jump to first / last item", ["Home", "End"])
            }
            Section("Search") {
                Picker("Search mode", selection: $searchMode) {
                    ForEach(SearchMode.allCases) { Text($0.label).tag($0) }
                }
            }
            Section("Paste") {
                Picker(selection: $pasteAutomatically) {
                    Text("Paste where you were working").tag(true)
                    Text("Copy to clipboard").tag(false)
                } label: {
                    Text("Return key")
                    Text(pasteAutomatically ? "⌘+Return copies instead" : "⌘+Return pastes instead")
                }
                Toggle("Paste without formatting by default", isOn: $pasteWithoutFormatting)
            }
        }
        .formStyle(.grouped)
    }

    private func shortcut(_ title: String, _ keys: [String]) -> some View {
        LabeledContent(title) { KeyCaps(keys) }
    }
}

// MARK: - Storage

struct StoragePane: View {
    @ObservedObject var model: SettingsModel
    @Default(.saveText) private var saveText
    @Default(.saveImages) private var saveImages
    @Default(.saveFiles) private var saveFiles
    @Default(.loadLinkPreviews) private var loadLinkPreviews
    @Default(.historySize) private var historySize
    @Default(.historyRetention) private var historyRetention
    @Default(.sortOrder) private var sortOrder

    var body: some View {
        Form {
            Section("Content types") {
                Toggle("Save text", isOn: $saveText)
                Toggle("Save images", isOn: $saveImages)
                Toggle("Save files", isOn: $saveFiles)
            }
            Section("Link previews") {
                Toggle("Load link previews", isOn: $loadLinkPreviews)
                LabeledContent("Preview cache", value: model.previewCacheSize)
                LabeledContent("Clear preview cache") {
                    Button("Clear") { model.clearPreviewCache() }
                }
            }
            Section("History") {
                Picker("History size", selection: $historySize) {
                    ForEach(HistorySize.presets, id: \.self) { Text(HistorySize.label($0)).tag($0) }
                    if !HistorySize.presets.contains(historySize) {
                        Text(HistorySize.label(historySize)).tag(historySize)
                    }
                }
                Picker("Keep history for", selection: $historyRetention) {
                    ForEach(HistoryRetention.allCases) { Text($0.label).tag($0) }
                }
                Picker("Sort by", selection: $sortOrder) {
                    ForEach(SortOrder.allCases) { Text($0.label).tag($0) }
                }
                LabeledContent("Database size", value: model.databaseSize)
            }
        }
        .formStyle(.grouped)
    }
}

// MARK: - Ignore

struct IgnorePane: View {
    enum Tab: String, CaseIterable, Identifiable {
        case apps = "Apps", types = "Types", regex = "Regex"
        var id: String { rawValue }
    }

    @ObservedObject var model: SettingsModel
    @State private var tab: Tab = .apps
    @State private var draft = ""
    @Default(.ignoredApps) private var ignoredApps
    @Default(.allowedAppsOnly) private var allowedAppsOnly
    @Default(.ignoredPasteboardTypes) private var ignoredTypes
    @Default(.ignoredRegexPatterns) private var ignoredPatterns

    private var items: [String] {
        switch tab {
        case .apps: ignoredApps
        case .types: ignoredTypes
        case .regex: ignoredPatterns
        }
    }

    private var emptyCopy: String {
        switch tab {
        case .apps: "No ignored apps"
        case .types: "No ignored pasteboard types"
        case .regex: "No ignored regex patterns"
        }
    }

    private var placeholder: String {
        switch tab {
        case .apps: "Bundle identifier, e.g. com.apple.Passwords"
        case .types: "Pasteboard type, e.g. org.nspasteboard.ConcealedType"
        case .regex: "Regular expression"
        }
    }

    var body: some View {
        Form {
            Section {
                Picker("Ignore", selection: $tab) {
                    ForEach(Tab.allCases) { Text($0.rawValue).tag($0) }
                }
                .pickerStyle(.segmented)
                .labelsHidden()
            }
            if tab == .apps {
                Section {
                    Toggle(isOn: $allowedAppsOnly) {
                        Text("Allow listed apps only")
                        Text("Only save copies from the apps below instead of ignoring them")
                    }
                }
            }
            Section {
                if items.isEmpty {
                    Text(emptyCopy).foregroundStyle(.secondary)
                } else {
                    ForEach(items, id: \.self) { item in
                        LabeledContent {
                            Button("Remove", role: .destructive) { remove(item) }
                        } label: {
                            if tab == .apps {
                                AppRow(bundleId: item)
                            } else {
                                Text(item).font(.system(.body, design: .monospaced))
                            }
                        }
                    }
                }
                HStack {
                    TextField("", text: $draft, prompt: Text(placeholder))
                        .textFieldStyle(.roundedBorder)
                        .labelsHidden()
                        .onSubmit(add)
                    Button("Add", action: add)
                        .disabled(draft.trimmingCharacters(in: .whitespaces).isEmpty)
                    if tab == .apps {
                        Button("Choose App…") { model.onPickIgnoredApps() }
                    }
                }
            }
        }
        .formStyle(.grouped)
        .onChange(of: tab) { draft = "" }
    }

    private func add() {
        let value = draft.trimmingCharacters(in: .whitespacesAndNewlines)
        guard !value.isEmpty else { return }
        switch tab {
        case .apps: if !ignoredApps.contains(value) { ignoredApps.append(value) }
        case .types: if !ignoredTypes.contains(value) { ignoredTypes.append(value) }
        case .regex: if !ignoredPatterns.contains(value) { ignoredPatterns.append(value) }
        }
        draft = ""
    }

    private func remove(_ item: String) {
        switch tab {
        case .apps: ignoredApps.removeAll { $0 == item }
        case .types: ignoredTypes.removeAll { $0 == item }
        case .regex: ignoredPatterns.removeAll { $0 == item }
        }
    }
}

private struct AppRow: View {
    let bundleId: String

    var body: some View {
        HStack(spacing: 8) {
            if let icon = AppNames.icon(for: bundleId) {
                Image(nsImage: icon).resizable().frame(width: 20, height: 20)
            } else {
                Image(systemName: "app").frame(width: 20, height: 20)
            }
            VStack(alignment: .leading, spacing: 1) {
                Text(AppNames.name(for: bundleId))
                Text(bundleId).font(.caption).foregroundStyle(.secondary)
            }
        }
    }
}

// MARK: - Advanced

struct AdvancedPane: View {
    @ObservedObject var model: SettingsModel
    @Default(.clearOnQuit) private var clearOnQuit
    @Default(.clearSystemClipboard) private var clearSystemClipboard

    var body: some View {
        Form {
            Section("Clipboard") {
                Toggle("Clear history on quit", isOn: $clearOnQuit)
                Toggle(isOn: $clearSystemClipboard) {
                    Text("Clear system clipboard on quit")
                    Text("Empties the clipboard when Clipword quits")
                }
            }
            Section("Device Access") {
                LabeledContent {
                    if model.accessibilityGranted {
                        Label("Granted", systemImage: "checkmark.circle.fill")
                            .foregroundStyle(.green)
                    } else {
                        Button("Request Permission") { model.requestAccessibility() }
                            .buttonStyle(.glassProminent)
                    }
                } label: {
                    Text("Permission")
                    Text("Needed to paste into other apps. macOS lists this as Device Control and Data Access.")
                }
            }
        }
        .formStyle(.grouped)
    }
}
