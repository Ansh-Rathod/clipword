namespace Clipword.Tests;

public class LogTests
{
    private static readonly DateTimeOffset At = new(2026, 12, 16, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void FormatsLevelsCategoriesContextAndEscapesControlCharacters()
    {
        var line = Log.FormatLine(LogLevel.Warning, "test.category", "line one\nline two",
            context: [("count", 3), ("enabled", true), ("missing", null), ("text", "a\"b" + (char)0x5c + "c")], timestamp: At, threadId: 42);

        Assert.StartsWith("2026-12-16T12:00:00.000+00:00 WRN [test.category] line one", line);
        Assert.Contains("line one" + (char)0x5c + "nline two thread=42", line);
        Assert.Contains("count=3", line);
        Assert.Contains("enabled=true", line);
        Assert.Contains("missing=null", line);
        var quote = (char)0x22; var backslash = (char)0x5c;
        var expectedText = "text=" + quote + "a" + backslash + quote + "b" + backslash + backslash + "c" + quote;
        Assert.Contains(expectedText, line);
    }

    [Fact]
    public void FormatsExceptionsWithoutRawPaths()
    {
        Exception ex;
        try { throw new InvalidOperationException(@"could not open C:\Users\me\secret.txt", new ArgumentException("bad argument")); }
        catch (Exception caught) { ex = caught; }

        var line = Log.FormatLine(LogLevel.Error, "test.error", "operation failed", ex, [("id", "abc")], At, 7);

        Assert.Contains("ERR [test.error] operation failed", line);
        Assert.Contains("id=\"abc\"", line);
        Assert.Contains("exception.type=System.InvalidOperationException", line);
        Assert.Contains("inner.type=System.ArgumentException", line);
        Assert.DoesNotContain(@"C:\Users\me\secret.txt", line);
        Assert.Contains("<path>", line);
    }

    [Fact]
    public void RedactsUrlsAndWindowsPathsAsDefenseInDepth()
    {
        var line = Log.FormatLine(LogLevel.Debug, "test.redaction", "message",
            context:
            [
                ("url", "https://example.test/private?token=secret"),
                ("path", @"C:\Users\me\secret folder\secret-file.txt"),
                ("unc", new string((char)0x5c, 2) + @"server\private\secret.txt"),
            ], timestamp: At, threadId: 1);

        Assert.DoesNotContain("secret", line);
        Assert.DoesNotContain("example.test", line);
        Assert.DoesNotContain(@"C:\Users\me", line);
        Assert.DoesNotContain("server", line);
        Assert.Contains("url=\"<url>\"", line);
        Assert.Contains("path=\"<path>\"", line);
        Assert.Contains("unc=\"<path>\"", line);
    }

    [Fact]
    public void SnapshotAndClipMetadataContainSizesNotPayloads()
    {
        var snapshot = new Snapshot
        {
            PlainText = "clipboard secret",
            HtmlData = [1, 2, 3],
            ImageData = new byte[10],
            FileURLs = ["file:///C%3A/secret.txt"],
            ContentType = ContentType.Html,
            PasteboardTypes = ["HTML Format", "CF_UNICODETEXT"],
        };
        var line = Log.FormatLine(LogLevel.Debug, "test.metadata", "snapshot", context: LogMeta.Snapshot(snapshot), timestamp: At, threadId: 1);

        Assert.Contains("contentType=\"html\"", line);
        Assert.Contains("plainTextChars=16", line);
        Assert.Contains("htmlBytes=3", line);
        Assert.Contains("imageBytes=10", line);
        Assert.Contains("fileCount=1", line);
        Assert.Contains("formatCount=2", line);
        Assert.DoesNotContain("clipboard secret", line);
        Assert.DoesNotContain("secret.txt", line);
        Assert.DoesNotContain("HTML Format", line);

        var clip = new HistoryItem
        {
            Id = "clip-id",
            PlainText = "clipboard secret",
            ContentType = ContentType.Text,
            Category = Category.PlainText,
            AppId = @"C:\private folder\app.exe",
            CharCount = 16,
        };
        line = Log.FormatLine(LogLevel.Info, "test.metadata", "clip", context: LogMeta.Clip(clip), timestamp: At, threadId: 1);
        Assert.Contains("sourceApp=\"app.exe\"", line);
        Assert.Contains("chars=16", line);
        Assert.DoesNotContain("clipboard secret", line);
        Assert.DoesNotContain(@"C:\private folder", line);
    }

    [Fact]
    public void WriterRotatesAndRetainsBoundedArchives()
    {
        using var dir = new ScratchDir();
        var path = Path.Combine(dir.Path, "test.log");
        using (var writer = new FileLogWriter(path, maxFileBytes: 1024, retainedFiles: 2))
        {
            for (var i = 0; i < 40; i++) writer.Enqueue($"{i:D2} {new string('x', 90)}");
            writer.Flush(3000);
        }

        Assert.True(File.Exists(path));
        Assert.True(File.Exists(Path.Combine(dir.Path, "test.1.log")));
        Assert.True(File.Exists(Path.Combine(dir.Path, "test.2.log")));
        Assert.False(File.Exists(Path.Combine(dir.Path, "test.3.log")));
        Assert.All(Directory.GetFiles(dir.Path, "test*.log"), file => Assert.True(new FileInfo(file).Length <= 1024, file));
        Assert.Contains("39", File.ReadAllText(path));
    }

    [Fact]
    public void WriterFailureDoesNotThrowIntoApplicationCode()
    {
        using var dir = new ScratchDir();
        var blockingFile = Path.Combine(dir.Path, "not-a-directory");
        File.WriteAllText(blockingFile, "x");
        var impossiblePath = Path.Combine(blockingFile, "test.log");

        var writer = new FileLogWriter(impossiblePath, maxFileBytes: 1024, retainedFiles: 1);
        writer.Enqueue("line");
        writer.Flush(1000);
        writer.Dispose();
    }
}
