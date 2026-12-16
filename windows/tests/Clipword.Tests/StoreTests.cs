using System.Text;
using Microsoft.Data.Sqlite;

namespace Clipword.Tests;

public class SnapshotTests
{
    [Fact]
    public void EncodesLikeDartJsonEncodeWithSortedKeys()
    {
        var s = new Snapshot
        {
            PlainText = "a\"b\\c\n\t\u0001é😀",
            ContentType = ContentType.Text,
            PasteboardTypes = ["CF_UNICODETEXT"],
        };
        var json = Encoding.UTF8.GetString(s.Encode());
        Assert.Equal("{\"contentType\":\"text\",\"pasteboardTypes\":[\"CF_UNICODETEXT\"],\"plainText\":\"a\\\"b\\\\c\\n\\t\\u0001é😀\"}", json);
    }

    [Fact]
    public void RoundTripsEveryField()
    {
        var s = new Snapshot
        {
            PlainText = "x",
            HtmlData = [1, 2, 3],
            RtfData = [4],
            ImageData = [5, 6],
            FileURLs = ["file:///C%3A/a%20b.txt"],
            ContentType = ContentType.Html,
            PasteboardTypes = ["HTML Format"],
            HasColorOnPasteboard = false,
        };
        var back = Snapshot.Decode(s.Encode())!;
        Assert.Equal(s.Encode(), back.Encode());
        Assert.Equal(ContentType.Html, back.ContentType);
        Assert.Equal(new byte[] { 1, 2, 3 }, back.HtmlData);
    }

    [Fact]
    public void FileUrisMatchTheFlutterBuild()
    {
        Assert.Equal("file:///C%3A/Users/me/My%20File.txt", Core.Win32.WinClipboard.PathToFileUri(@"C:\Users\me\My File.txt"));
        Assert.Equal(@"C:\Users\me\My File.txt", Core.Win32.WinClipboard.FileUriToPath("file:///C%3A/Users/me/My%20File.txt"));
    }
}

public class StoreTests
{
    [Fact]
    public void OpensADatabaseWrittenByTheFlutterBuildAsItIs()
    {
        using var dir = new ScratchDir();
        // Rows exactly as the Flutter Windows build stores them.
        using (var db = new SqliteConnection($"Data Source={dir.Db};Pooling=False"))
        {
            db.Open();
            using var cmd = db.CreateCommand();
            cmd.CommandText = """
                CREATE TABLE history (id TEXT PRIMARY KEY, contentData BLOB NOT NULL, plainText TEXT, contentType TEXT NOT NULL,
                  category TEXT NOT NULL DEFAULT 'plainText', pasteboardTypes BLOB, applicationBundleId TEXT,
                  firstCopiedAt REAL NOT NULL, lastCopiedAt REAL NOT NULL, copyCount INTEGER NOT NULL DEFAULT 1,
                  pasteCount INTEGER NOT NULL DEFAULT 0, lastPastedAt REAL, isPinned INTEGER NOT NULL DEFAULT 0,
                  isBookmarked INTEGER NOT NULL DEFAULT 0, wordCount INTEGER NOT NULL DEFAULT 0, lineCount INTEGER NOT NULL DEFAULT 0,
                  charCount INTEGER NOT NULL DEFAULT 0, readingTimeSeconds INTEGER NOT NULL DEFAULT 0, imageData BLOB, title TEXT);
                INSERT INTO history VALUES ('4f1c0a9e-0000-4000-8000-000000000001',
                  CAST('{"contentType":"text","plainText":"from flutter"}' AS BLOB), 'from flutter', 'text', 'plainText',
                  CAST('["CF_UNICODETEXT"]' AS BLOB), 'c:\windows\notepad.exe', 1765000000.5, 1765000100.25, 3, 1, NULL, 1, 0, 2, 1, 12, 1, NULL, 'from flutter');
                """;
            cmd.ExecuteNonQuery();
        }
        using var store = new HistoryStore(dir.Db, Prefs.InMemory(), new FakeClipboard(), new FakePaster());
        var item = Assert.Single(store.Items);
        Assert.Equal("from flutter", item.PlainText);
        Assert.True(item.IsPinned);
        Assert.Equal(3, item.CopyCount);
        Assert.Equal(HistoryStore.FromUnix(1765000100.25), item.LastCopiedAt);
        Assert.Equal(@"c:\windows\notepad.exe", item.AppId);
    }

    [Fact]
    public void KeepsDataAcrossReopen()
    {
        using var env = new Env();
        var a = env.AddText("alpha");
        env.AddText("beta");
        env.Store.TogglePin(a);
        env.Reopen();
        Assert.Equal(2, env.Store.Items.Count);
        Assert.True(env.Store.Items.Single(i => i.PlainText == "alpha").IsPinned);
        Assert.Equal(Encoding.UTF8.GetBytes("{\"contentType\":\"text\",\"pasteboardTypes\":[\"CF_UNICODETEXT\"],\"plainText\":\"alpha\"}"),
            env.Store.LoadContentData(a.Id));
    }

    [Fact]
    public void CopyingTheSameTextAgainBumpsTheExistingClip()
    {
        using var env = new Env();
        var first = env.AddText("same");
        var second = env.AddText("same");
        Assert.Same(first, second);
        Assert.Single(env.Store.Items);
        Assert.Equal(2, first.CopyCount);
        Assert.Equal(2, env.Store.ActivityTimeline(first.Id).Count);
    }

    [Fact]
    public void ClearUnpinnedKeepsPinsAndBookmarks()
    {
        using var env = new Env();
        var pinned = env.AddText("pinned");
        var other = env.AddText("other");
        env.Store.TogglePin(pinned);
        env.Store.Bookmark(other, null);
        env.Store.Clear(unpinnedOnly: true);
        Assert.Equal("pinned", Assert.Single(env.Store.Items).PlainText);
        Assert.Single(env.Store.Bookmarks);
    }

    [Fact]
    public void HistorySizeNeverDropsPins()
    {
        using var env = new Env();
        var pin = env.AddText("keep me");
        env.Store.TogglePin(pin);
        for (var i = 0; i < 120; i++) env.AddText($"clip {i}");
        env.Prefs.HistorySize = 100;
        env.Store.ApplyHistorySize();
        Assert.Contains(env.Store.Items, i => i.Id == pin.Id);
        Assert.Equal(100, env.Store.Items.Count(i => !i.IsPinned));
    }

    [Fact]
    public void SelectWritesTheClipboardAndPastes()
    {
        using var env = new Env();
        var item = env.AddText("paste me");
        env.Store.Select(item, paste: true, withoutFormatting: true);
        Assert.Equal("paste me", env.Clipboard.Current!.PlainText);
        Assert.True(env.Clipboard.WithoutFormatting);
        Assert.Equal(1, env.Paster.Pastes);
        Assert.Equal(1, item.PasteCount);
    }
}

public class PrefsTests
{
    [Fact]
    public void KeepsUnknownKeysAndUsesFlutterNames()
    {
        using var dir = new ScratchDir();
        var path = Path.Combine(dir.Path, "prefs.json");
        File.WriteAllText(path, """{"someFutureKey": {"a": 1}, "historySize": 200, "popupPosition": "cursor"}""");
        var prefs = Prefs.Load(path);
        Assert.Equal(200, prefs.HistorySize);
        Assert.Equal(PopupPosition.Cursor, prefs.PopupPosition);
        prefs.SortOrder = SortOrder.CopyCount;
        var text = File.ReadAllText(path);
        Assert.Contains("someFutureKey", text);
        Assert.Contains("\"sortOrder\": \"copyCount\"", text);
        Assert.Equal(SortOrder.CopyCount, Prefs.Load(path).SortOrder);
    }

    [Fact]
    public void AnUnreadableFileIsBackedUpNotLost()
    {
        using var dir = new ScratchDir();
        var path = Path.Combine(dir.Path, "prefs.json");
        File.WriteAllText(path, "{ not json");
        var prefs = Prefs.Load(path);
        prefs.HistorySize = 500;
        Assert.Contains(Directory.GetFiles(dir.Path), f => f != path && File.ReadAllText(f) == "{ not json");
    }

    [Fact]
    public void ParsesShortcuts()
    {
        var hotkey = Hotkey.Parse("Ctrl+Alt+Shift+V")!.Value;
        Assert.Equal(Mods.Ctrl | Mods.Alt | Mods.Shift, hotkey.Mods);
        Assert.Equal('V', hotkey.VirtualKey);
        Assert.Equal("Ctrl+Alt+Shift+V", hotkey.ToString());
        Assert.Null(Hotkey.Parse("V"));
    }
}
