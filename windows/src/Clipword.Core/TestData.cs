using System.Text;

namespace Clipword.Core;

/// <summary>
/// Synthetic history for stress tests: a realistic mix of text, links, code,
/// colours, file paths and multi-line notes, spread over many days, with pins,
/// bookmarks and folders. Only ever written into a scratch data directory.
/// </summary>
public static class TestData
{
    private static readonly string[] Apps =
    [
        @"c:\program files\google\chrome\application\chrome.exe",
        @"c:\program files\microsoft vs code\code.exe",
        @"c:\windows\system32\notepad.exe",
        @"c:\program files\windowsapps\microsoft.windowsterminal\windowsterminal.exe",
        @"c:\program files\microsoft office\root\office16\winword.exe",
        @"c:\windows\explorer.exe",
    ];

    private static readonly string[] Words =
        ("lorem ipsum dolor sit amet consectetur adipiscing elit sed do eiusmod tempor incididunt ut labore et dolore magna aliqua " +
         "clipboard history palette search bookmark folder pinned keyboard arrow selection render virtual list scroll window fluent " +
         "meeting invoice address password reset deploy staging release notes quarterly report budget design review").Split(' ');

    public static string Sample(int i, Random random)
    {
        switch (i % 9)
        {
            case 0: return $"https://example.com/articles/{i}/{Words[random.Next(Words.Length)]}-{Words[random.Next(Words.Length)]}";
            case 1: return $"#{random.Next(0x1000000):X6}";
            case 2:
                return $"public static int Compute{i}(int value)\n{{\n    var total = value * {random.Next(2, 99)};\n    return total + {i};\n}}";
            case 3: return $@"C:\Users\me\Documents\Projects\clip-{i}\notes-{random.Next(1000)}.md";
            case 4:
                var lines = new StringBuilder();
                for (var l = 0; l < random.Next(2, 8); l++) lines.AppendLine(Sentence(random, random.Next(5, 14)));
                return lines.ToString().TrimEnd();
            case 5: return $"{Words[random.Next(Words.Length)]}@example.org";
            case 6: return Sentence(random, random.Next(30, 120));
            default: return Sentence(random, random.Next(2, 12)) + $" #{i}";
        }
    }

    private static string Sentence(Random random, int words)
    {
        var sb = new StringBuilder();
        for (var w = 0; w < words; w++)
        {
            if (w > 0) sb.Append(' ');
            sb.Append(Words[random.Next(Words.Length)]);
        }
        sb[0] = char.ToUpperInvariant(sb[0]);
        return sb.Append('.').ToString();
    }

    /// <summary>Adds <paramref name="count"/> clips copied over the last <paramref name="days"/> days (the clock is moved per clip).</summary>
    public static void Seed(string databasePath, int count, int days = 60, int seed = 42)
    {
        var random = new Random(seed);
        var now = DateTime.Now;
        var clock = now;
        var prefs = Prefs.InMemory();
        var seen = new HashSet<string>();
        using var store = new HistoryStore(databasePath, prefs, new NullClipboard(), new NullPaster(), () => clock);
        var folders = new[] { store.CreateFolder("Work"), store.CreateFolder("Snippets"), store.CreateFolder("Empty folder demo") };
        store.RunBulk(() =>
        {
        for (var i = 0; i < count; i++)
        {
            // Oldest first, so the newest clip ends up on top.
            clock = now.AddMinutes(-(double)(count - i) / count * days * 24 * 60);
            var text = Sample(i, random);
            // Every seeded row is distinct, so a seed of N gives exactly N clips.
            if (!seen.Add(text)) { text = $"{text} ({i})"; seen.Add(text); }
            var item = store.Add(new Snapshot { PlainText = text, ContentType = ContentType.Text, PasteboardTypes = ["CF_UNICODETEXT"] }, Apps[random.Next(Apps.Length)]);
            if (item is null) continue;
            if (i % 97 == 0) store.TogglePin(item);
            if (i % 53 == 0) store.Bookmark(item, i % 106 == 0 ? folders[i % 2] : null);
        }
        });
    }

    private sealed class NullClipboard : IClipboardService
    {
        public void Write(Snapshot snapshot, bool withoutFormatting) { }
        public void Clear() { }
    }

    private sealed class NullPaster : IPasteService
    {
        public string? TargetAppId => null;
        public void Paste() { }
    }
}
