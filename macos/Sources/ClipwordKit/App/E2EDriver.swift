import AppKit
import Carbon.HIToolbox

/// Test mode only: replays `CLIPWORD_E2E_KEYS` (comma-separated, e.g.
/// `down,down,cmd+b,opt+p`) into the palette, one key every 0.4 s, so the
/// built app can be checked end to end without synthesizing system-wide
/// keystrokes. A `wait` step pauses one beat.
@MainActor
enum E2EDriver {
    static func run(keys: String, palette: PaletteViewController) {
        let steps = keys.split(separator: ",").map { String($0).trimmingCharacters(in: .whitespaces) }
        for (index, step) in steps.enumerated() {
            DispatchQueue.main.asyncAfter(deadline: .now() + 1.0 + Double(index) * 0.4) {
                if step == "whenmenu" {
                    palette.showFilterSubmenu("When")
                    return
                }
                if step == "rangemenu" {
                    palette.showFilterSubmenu("When/Custom Range")
                    return
                }
                guard step != "wait", let event = event(for: step, window: palette.view.window) else { return }
                if !palette.handleKeyDown(event) {
                    palette.view.window?.sendEvent(event)
                }
            }
        }
    }

    private static let named: [String: (Int, String)] = [
        "down": (kVK_DownArrow, ""), "up": (kVK_UpArrow, ""),
        "pagedown": (kVK_PageDown, ""), "pageup": (kVK_PageUp, ""),
        "home": (kVK_Home, ""), "end": (kVK_End, ""),
        "return": (kVK_Return, "\r"), "esc": (kVK_Escape, "\u{1b}"),
        "delete": (kVK_Delete, "\u{8}"), "space": (kVK_Space, " "),
    ]

    private static func event(for step: String, window: NSWindow?) -> NSEvent? {
        var parts = step.lowercased().split(separator: "+").map(String.init)
        let key = parts.removeLast()
        var flags: NSEvent.ModifierFlags = []
        for modifier in parts {
            switch modifier {
            case "cmd": flags.insert(.command)
            case "opt": flags.insert(.option)
            case "shift": flags.insert(.shift)
            case "ctrl": flags.insert(.control)
            default: break
            }
        }
        let code: Int
        let chars: String
        if let named = named[key] {
            (code, chars) = named
        } else if key.count == 1, let keyCode = letterCodes[key] {
            (code, chars) = (keyCode, key)
        } else {
            return nil
        }
        return NSEvent.keyEvent(
            with: .keyDown, location: .zero, modifierFlags: flags,
            timestamp: ProcessInfo.processInfo.systemUptime,
            windowNumber: window?.windowNumber ?? 0, context: nil,
            characters: chars, charactersIgnoringModifiers: chars,
            isARepeat: false, keyCode: UInt16(code)
        )
    }

    private static let letterCodes: [String: Int] = [
        "a": kVK_ANSI_A, "b": kVK_ANSI_B, "c": kVK_ANSI_C, "d": kVK_ANSI_D, "e": kVK_ANSI_E,
        "f": kVK_ANSI_F, "g": kVK_ANSI_G, "h": kVK_ANSI_H, "i": kVK_ANSI_I, "j": kVK_ANSI_J,
        "k": kVK_ANSI_K, "l": kVK_ANSI_L, "m": kVK_ANSI_M, "n": kVK_ANSI_N, "o": kVK_ANSI_O,
        "p": kVK_ANSI_P, "q": kVK_ANSI_Q, "r": kVK_ANSI_R, "s": kVK_ANSI_S, "t": kVK_ANSI_T,
        "u": kVK_ANSI_U, "v": kVK_ANSI_V, "w": kVK_ANSI_W, "x": kVK_ANSI_X, "y": kVK_ANSI_Y,
        "z": kVK_ANSI_Z, "/": kVK_ANSI_Slash, ",": kVK_ANSI_Comma,
        "0": kVK_ANSI_0, "1": kVK_ANSI_1, "2": kVK_ANSI_2, "3": kVK_ANSI_3, "4": kVK_ANSI_4,
        "5": kVK_ANSI_5, "6": kVK_ANSI_6, "7": kVK_ANSI_7, "8": kVK_ANSI_8, "9": kVK_ANSI_9,
    ]
}
