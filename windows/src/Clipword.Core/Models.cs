namespace Clipword.Core;

public enum ContentType { Text, Rtf, Html, Image, File }

public enum Category { PlainText, Link, Code, StyledText, Image, File, Color }

public enum EventKind { Copied, Pasted }

public enum ActionKind { Copied, Pasted, Bookmarked, Unbookmarked, Pinned, Unpinned }

public static class ModelLabels
{
    public static string Raw(this ContentType t) => Prefs.RawName(t);
    public static string Raw(this Category c) => Prefs.RawName(c);

    public static ContentType ParseContentType(string? raw) => raw switch
    {
        "rtf" => ContentType.Rtf,
        "html" => ContentType.Html,
        "image" => ContentType.Image,
        "file" => ContentType.File,
        _ => ContentType.Text,
    };

    public static Category? ParseCategory(string? raw) => raw switch
    {
        "plainText" => Category.PlainText,
        "link" => Category.Link,
        "code" => Category.Code,
        "styledText" => Category.StyledText,
        "image" => Category.Image,
        "file" => Category.File,
        "color" => Category.Color,
        _ => null,
    };

    public static string Label(this ContentType t) => t switch
    {
        ContentType.Text => "Text",
        ContentType.Rtf => "Rich Text",
        ContentType.Html => "HTML",
        ContentType.Image => "Image",
        _ => "File",
    };

    public static string Label(this Category c) => c switch
    {
        Category.PlainText => "Plain Text",
        Category.Link => "Links",
        Category.Code => "Code",
        Category.StyledText => "Styled Text",
        Category.Image => "Images",
        Category.File => "Files",
        _ => "Colors",
    };

    /// <summary>Segoe Fluent Icons glyph for a category (the SF Symbol counterparts).</summary>
    public static string Glyph(this Category c) => c switch
    {
        Category.PlainText => "", // Document
        Category.Link => "",      // Link
        Category.Code => "",      // Code
        Category.StyledText => "", // Font / rich text
        Category.Image => "",     // Photo
        Category.File => "",      // Page
        _ => "",                   // Color
    };

    public static string RowGlyph(ContentType type, Category category) =>
        type == ContentType.Image ? Category.Image.Glyph()
        : type == ContentType.File ? Category.File.Glyph()
        : category.Glyph();

    public static string Label(this ActionKind kind) => kind switch
    {
        ActionKind.Copied => "Copied",
        ActionKind.Pasted => "Pasted",
        ActionKind.Bookmarked => "Bookmarked",
        ActionKind.Unbookmarked => "Removed bookmark",
        ActionKind.Pinned => "Pinned",
        _ => "Unpinned",
    };
}

/// <summary>Shared row fields of a history clip and a bookmark (everything the list and the detail pane show).</summary>
public abstract class ClipBase
{
    public required string Id { get; init; }
    public string? PlainText { get; set; }
    public string? Title { get; set; }
    public ContentType ContentType { get; set; }
    public Category Category { get; set; }
    public string? AppId { get; set; }
    public int WordCount { get; set; }
    public int LineCount { get; set; }
    public int CharCount { get; set; }
    public int ReadingTimeSeconds { get; set; }

    private string? _displayTitle;

    /// <summary>Row title: the stored title, else a bounded head of the text, else the type label. Cached; call <see cref="InvalidateTitle"/> after editing.</summary>
    public string DisplayTitle => _displayTitle ??= ComputeDisplayTitle();

    public void InvalidateTitle() => _displayTitle = null;

    private string ComputeDisplayTitle()
    {
        if (!string.IsNullOrEmpty(Title)) return Flatten(Title);
        if (!string.IsNullOrEmpty(PlainText))
        {
            // Trim only a bounded head so multi-MB payloads don't cost O(n) per row.
            var head = (PlainText.Length > 200 ? PlainText[..200] : PlainText).Trim();
            if (head.Length == 0)
            {
                var trimmed = PlainText.Trim();
                if (trimmed.Length == 0) return ContentType.Label();
                head = trimmed;
            }
            return Flatten(head.Length > 80 ? head[..80] + "…" : head);
        }
        return ContentType.Label();
    }

    /// <summary>List rows are single-line: tabs and line breaks become spaces.</summary>
    private static string Flatten(string text) =>
        text.IndexOfAny(['\r', '\n', '\t']) < 0 ? text : text.Replace("\r\n", " ").Replace('\r', ' ').Replace('\n', ' ').Replace('\t', ' ');
}

public sealed class HistoryItem : ClipBase
{
    public DateTime FirstCopiedAt { get; set; }
    public DateTime LastCopiedAt { get; set; }
    public int CopyCount { get; set; } = 1;
    public int PasteCount { get; set; }
    public DateTime? LastPastedAt { get; set; }
    public bool IsPinned { get; set; }
    public bool IsBookmarked { get; set; }
}

public sealed class BookmarkItem : ClipBase
{
    public DateTime BookmarkedAt { get; set; }
    public DateTime SourceCopiedAt { get; set; }
    public string? FolderId { get; set; }
}

public sealed class BookmarkFolder
{
    public required string Id { get; init; }
    public string Name { get; set; } = "";
    public DateTime CreatedAt { get; set; }
    public int SortIndex { get; set; }
}

public sealed record ActivityEvent(EventKind Kind, DateTime Date, string? AppId);

public sealed record AppFilterOption(string AppId, string Name, int Count);

public sealed record ActionEvent(ActionKind Kind, string ItemId);
