namespace Clipword.Core;

/// <summary>A key combination such as "Ctrl+Alt+Shift+V", stored as text in prefs.json.</summary>
public readonly record struct Hotkey(Mods Mods, int VirtualKey)
{
    private static readonly Dictionary<string, int> Named = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Space"] = 0x20, ["Enter"] = 0x0D, ["Tab"] = 0x09, ["Esc"] = 0x1B, ["Backspace"] = 0x08, ["Delete"] = 0x2E,
        ["Insert"] = 0x2D, ["Home"] = 0x24, ["End"] = 0x23, ["PageUp"] = 0x21, ["PageDown"] = 0x22,
        ["Left"] = 0x25, ["Up"] = 0x26, ["Right"] = 0x27, ["Down"] = 0x28,
        [";"] = 0xBA, ["="] = 0xBB, [","] = 0xBC, ["-"] = 0xBD, ["."] = 0xBE, ["/"] = 0xBF, ["`"] = 0xC0,
        ["["] = 0xDB, ["\\"] = 0xDC, ["]"] = 0xDD, ["'"] = 0xDE,
    };

    public static Hotkey? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return null;
        var mods = Mods.None;
        int? vk = null;
        // "Ctrl++" style isn't used; split on '+' and treat an empty last part as '+'.
        foreach (var raw in text.Split('+'))
        {
            var part = raw.Trim();
            switch (part.ToLowerInvariant())
            {
                case "ctrl" or "control": mods |= Mods.Ctrl; continue;
                case "alt": mods |= Mods.Alt; continue;
                case "shift": mods |= Mods.Shift; continue;
                case "win" or "windows": mods |= Mods.Win; continue;
                case "": continue;
            }
            if (Named.TryGetValue(part, out var named)) vk = named;
            else if (part.Length == 1 && char.IsAsciiLetterOrDigit(part[0])) vk = char.ToUpperInvariant(part[0]);
            else if (part.Length >= 2 && part[0] is 'F' or 'f' && int.TryParse(part[1..], out var f) && f is >= 1 and <= 24) vk = 0x70 + f - 1;
            else return null;
        }
        if (vk is null || mods == Mods.None) return null;
        return new Hotkey(mods, vk.Value);
    }

    public bool Matches(int virtualKey, Mods mods) => virtualKey == VirtualKey && (mods & ~Mods.Win) == (Mods & ~Mods.Win);

    public static string KeyName(int vk)
    {
        if (vk is >= 'A' and <= 'Z' or >= '0' and <= '9') return ((char)vk).ToString();
        if (vk is >= 0x70 and <= 0x87) return $"F{vk - 0x70 + 1}";
        foreach (var (name, code) in Named) if (code == vk) return name;
        return $"#{vk}";
    }

    public override string ToString() => string.Join("+", Parts());

    /// <summary>Keycap labels: ["Ctrl", "Alt", "Shift", "V"].</summary>
    public IEnumerable<string> Parts()
    {
        if (Mods.HasFlag(Mods.Ctrl)) yield return "Ctrl";
        if (Mods.HasFlag(Mods.Alt)) yield return "Alt";
        if (Mods.HasFlag(Mods.Shift)) yield return "Shift";
        if (Mods.HasFlag(Mods.Win)) yield return "Win";
        yield return KeyName(VirtualKey);
    }
}
