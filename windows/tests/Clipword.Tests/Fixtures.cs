namespace Clipword.Tests;

/// <summary>A throwaway data folder per test: tests never touch the real store or prefs.</summary>
public sealed class ScratchDir : IDisposable
{
    public string Path { get; } = System.IO.Path.Combine(System.IO.Path.GetTempPath(), "clipword-tests", Guid.NewGuid().ToString("N"));
    public ScratchDir() => Directory.CreateDirectory(Path);
    public string Db => System.IO.Path.Combine(Path, "Storage.sqlite");
    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try { Directory.Delete(Path, true); } catch { }
    }
}

public sealed class FakeClipboard : IClipboardService
{
    public Snapshot? Current;
    public bool WithoutFormatting;
    public int Writes, Clears;
    public void Write(Snapshot snapshot, bool withoutFormatting) { Current = snapshot; WithoutFormatting = withoutFormatting; Writes++; }
    public void Clear() { Current = null; Clears++; }
}

public sealed class FakePaster : IPasteService
{
    public int Pastes;
    public string? TargetAppId => @"c:\windows\notepad.exe";
    public void Paste() => Pastes++;
}

public sealed class Env : IDisposable
{
    public readonly ScratchDir Dir = new();
    public readonly Prefs Prefs = Prefs.InMemory();
    public readonly FakeClipboard Clipboard = new();
    public readonly FakePaster Paster = new();
    public DateTime Now = new(2026, 12, 16, 12, 0, 0, DateTimeKind.Local);
    public HistoryStore Store { get; private set; }

    public Env(int seed = 0, bool heavySeed = true)
    {
        if (seed > 0) TestData.Seed(Dir.Db, seed, includeHeavy: heavySeed);
        Store = new HistoryStore(Dir.Db, Prefs, Clipboard, Paster, () => Now);
    }

    public HistoryStore Reopen()
    {
        Store.Dispose();
        Store = new HistoryStore(Dir.Db, Prefs, Clipboard, Paster, () => Now);
        return Store;
    }

    public HistoryItem AddText(string text, string? app = @"c:\program files\app\app.exe")
    {
        var item = Store.Add(new Snapshot { PlainText = text, ContentType = ContentType.Text, PasteboardTypes = ["CF_UNICODETEXT"] }, app)!;
        Now = Now.AddSeconds(1);
        return item;
    }

    public void Dispose()
    {
        Store.Dispose();
        Dir.Dispose();
    }
}
