using System.Text;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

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
    public static void Seed(string databasePath, int count, int days = 60, int seed = 42, bool includeHeavy = true)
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
        var heavyImages = includeHeavy ? HeavyImages(random) : [];
        for (var i = 0; i < count; i++)
        {
            // Oldest first, so the newest clip ends up on top.
            clock = now.AddMinutes(-(double)(count - i) / count * days * 24 * 60);
            HistoryItem? item;
            if (i % 20 == 12 && heavyImages.Length > 0)
            {
                // A large screenshot-sized image, like a screen capture.
                var png = heavyImages[i / 20 % heavyImages.Length];
                item = store.Add(new Snapshot { PlainText = $"Screenshot noise {i}", ImageData = png, ContentType = ContentType.Image, PasteboardTypes = ["CF_DIB"] }, Apps[random.Next(Apps.Length)]);
            }
            else if (includeHeavy && i % 15 == 7)
            {
                // A huge text clip: a long log or document paste.
                item = store.Add(new Snapshot { PlainText = LongText(i, random), ContentType = ContentType.Text, PasteboardTypes = ["CF_UNICODETEXT"] }, Apps[random.Next(Apps.Length)]);
            }
            else
            {
                var text = Sample(i, random);
                // Every seeded row is distinct, so a seed of N gives exactly N clips.
                if (!seen.Add(text)) { text = $"{text} ({i})"; seen.Add(text); }
                item = store.Add(new Snapshot { PlainText = text, ContentType = ContentType.Text, PasteboardTypes = ["CF_UNICODETEXT"] }, Apps[random.Next(Apps.Length)]);
            }
            if (item is null) continue;
            if (i % 97 == 0) store.TogglePin(item);
            if (i % 53 == 0) store.Bookmark(item, i % 106 == 0 ? folders[i % 2] : null);
        }
        });
    }

    private static string LongText(int i, Random random)
    {
        var sb = new StringBuilder(220_000);
        sb.AppendLine($"Log capture {i}");
        var lines = random.Next(1500, 3500);
        for (var l = 0; l < lines; l++)
            sb.AppendLine($"[{l:D5}] " + Sentence(random, random.Next(8, 20)));
        return sb.ToString();
    }

    /// <summary>A few distinct large noise PNGs (noise compresses badly, so these are multi-MB like real screenshots).</summary>
    private static byte[][] HeavyImages(Random random)
    {
        try
        {
            const int w = 1920, h = 1080;
            var tasks = new Task<byte[]>[4];
            for (var v = 0; v < tasks.Length; v++)
            {
                var variant = v;
                tasks[v] = Task.Run(async () =>
                {
                    var rng = new Random(variant * 7919 + 13);
                    var pixels = new byte[w * h * 4];
                    rng.NextBytes(pixels);
                    // Flat sky-ish band on top, so the image isn't pure noise (encodes faster, still heavy).
                    for (var y = 0; y < 200; y++)
                        for (var x = 0; x < w; x++)
                        {
                            var o = (y * w + x) * 4;
                            pixels[o] = (byte)(120 + variant * 20); pixels[o + 1] = 160; pixels[o + 2] = 220; pixels[o + 3] = 255;
                        }
                    using var stream = new InMemoryRandomAccessStream();
                    var encoder = await BitmapEncoder.CreateAsync(BitmapEncoder.PngEncoderId, stream);
                    encoder.SetPixelData(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Ignore, w, h, 96, 96, pixels);
                    await encoder.FlushAsync();
                    var bytes = new byte[stream.Size];
                    stream.Seek(0);
                    await stream.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
                    return bytes;
                });
            }
            return Task.WhenAll(tasks).GetAwaiter().GetResult();
        }
        catch
        {
            return [];
        }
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
