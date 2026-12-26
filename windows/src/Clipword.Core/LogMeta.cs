namespace Clipword.Core;

/// <summary>Metadata shapes approved for diagnostics: never payloads, titles, search text, URLs or file paths.</summary>
public static class LogMeta
{
    public static string? App(string? appId) => appId is null ? null : IgnoreRules.ExeName(appId);

    public static (string Key, object? Value)[] Snapshot(Snapshot snapshot) =>
    [
        ("contentType", snapshot.ContentType.Raw()),
        ("plainTextChars", snapshot.PlainText?.Length ?? 0),
        ("rtfBytes", snapshot.RtfData?.Length ?? 0),
        ("htmlBytes", snapshot.HtmlData?.Length ?? 0),
        ("imageBytes", snapshot.ImageData?.Length ?? 0),
        ("fileCount", snapshot.FileURLs?.Count ?? 0),
        ("formatCount", snapshot.PasteboardTypes?.Count ?? 0),
    ];

    public static (string Key, object? Value)[] Clip(ClipBase clip)
    {
        var values = new List<(string Key, object? Value)>
        {
            ("id", clip.Id),
            ("contentType", clip.ContentType.Raw()),
            ("category", clip.Category.Raw()),
            ("sourceApp", App(clip.AppId)),
            ("chars", clip.CharCount),
            ("words", clip.WordCount),
            ("lines", clip.LineCount),
        };
        if (clip is HistoryItem history)
        {
            values.Add(("copies", history.CopyCount));
            values.Add(("pastes", history.PasteCount));
            values.Add(("pinned", history.IsPinned));
            values.Add(("bookmarked", history.IsBookmarked));
        }
        if (clip is BookmarkItem bookmark)
        {
            values.Add(("inFolder", bookmark.FolderId is not null));
        }
        return [.. values];
    }
}
