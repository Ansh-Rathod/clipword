using System.Text.RegularExpressions;

namespace Clipword.Core;

/// <summary>Port of <c>ContentClassifier</c>: picks a clip's category from its content and clipboard formats.</summary>
public static partial class ContentClassifier
{
    private const int ClassifyTextLimit = 20_000;

    private static readonly string[] CodeFormatHints = ["chromium web page mime type", "vscode/editordata", "application/x-code"];

    private static readonly string[] CodeKeywords =
        ["import ", "function ", "def ", "class ", "#include", "const ", "let ", "var ", "return ", "async ", "await ", "public ", "private ", "struct ", "enum "];

    [GeneratedRegex(@"https?://[^\s<>""']+", RegexOptions.IgnoreCase)]
    private static partial Regex LinkRegex();

    [GeneratedRegex(@"^#[0-9A-Fa-f]{3,8}$")]
    private static partial Regex HexColor();

    [GeneratedRegex(@"^rgb\(\s*\d+\s*,\s*\d+\s*,\s*\d+\s*\)$")]
    private static partial Regex RgbColor();

    [GeneratedRegex(@"^hsl\(\s*\d+\s*,\s*\d+%?\s*,\s*\d+%?\s*\)$")]
    private static partial Regex HslColor();

    public static Category Classify(Snapshot snapshot, IReadOnlyList<string>? formats = null, bool hasColor = false)
    {
        formats ??= [];
        switch (snapshot.ContentType)
        {
            case ContentType.File: return Category.File;
            case ContentType.Image: return Category.Image;
        }
        if (hasColor || snapshot.HasColorOnPasteboard == true || IsColorText(snapshot.PlainText)) return Category.Color;
        if (HasLinkFormat(formats) || IsLinkText(snapshot.PlainText)) return Category.Link;
        if (snapshot.ContentType is ContentType.Rtf or ContentType.Html) return Category.StyledText;
        if (IsCode(formats, snapshot.PlainText)) return Category.Code;
        return Category.PlainText;
    }

    /// <summary>Category after the text of a stored clip was edited.</summary>
    public static Category ClassifyEdited(ContentType type, string? text) => type switch
    {
        ContentType.File => Category.File,
        ContentType.Image => Category.Image,
        _ when IsColorText(text) => Category.Color,
        _ when IsLinkText(text) => Category.Link,
        ContentType.Rtf or ContentType.Html => Category.StyledText,
        _ when IsCode([], text) => Category.Code,
        _ => Category.PlainText,
    };

    private static string? Head(string? text) =>
        text is null ? null : text.Length <= ClassifyTextLimit ? text : text[..ClassifyTextLimit];

    private static bool HasLinkFormat(IReadOnlyList<string> formats)
    {
        foreach (var f in formats)
        {
            var lower = f.ToLowerInvariant();
            if (lower is "uniformresourcelocator" or "uniformresourcelocatorw" || (lower.Contains("url") && lower.Contains("link")))
                return true;
        }
        return false;
    }

    /// <summary>http(s) URL suitable for a link preview, if the clip is itself a link.</summary>
    public static Uri? LinkPreviewUrl(string? text)
    {
        if (!IsLinkText(text)) return null;
        var trimmed = NormalizedLinkText(text);
        if (string.IsNullOrEmpty(trimmed)) return null;
        if (Uri.TryCreate(trimmed, UriKind.Absolute, out var uri) && IsPreviewable(uri)) return uri;
        var match = LinkRegex().Match(trimmed);
        if (match.Success && Uri.TryCreate(match.Value, UriKind.Absolute, out var candidate) && IsPreviewable(candidate))
            return candidate;
        return null;
    }

    private static bool IsPreviewable(Uri uri) =>
        (uri.Scheme == Uri.UriSchemeHttp || uri.Scheme == Uri.UriSchemeHttps) && uri.Host.Length > 0;

    public static bool IsLinkText(string? text)
    {
        var trimmed = NormalizedLinkText(text);
        if (string.IsNullOrEmpty(trimmed)) return false;
        if (!trimmed.Any(char.IsWhiteSpace)
            && Uri.TryCreate(trimmed, UriKind.Absolute, out var uri)
            && uri.Scheme.ToLowerInvariant() is "http" or "https" or "ftp" or "mailto")
            return true;
        var matches = LinkRegex().Matches(trimmed);
        if (matches.Count == 1 && (double)matches[0].Length / trimmed.Length >= 0.9) return true;
        return false;
    }

    public static string? NormalizedLinkText(string? text)
    {
        var head = Head(text);
        if (head is null) return null;
        var trimmed = head.Trim();
        if (trimmed.Length == 0) return null;
        trimmed = trimmed.Replace("​", "").Replace("﻿", "").Trim();
        if (trimmed.Length >= 2)
        {
            var first = trimmed[0];
            var last = trimmed[^1];
            if ((first == '<' && last == '>') || (first == '"' && last == '"') || (first == '\'' && last == '\''))
                trimmed = trimmed[1..^1].Trim();
        }
        return trimmed.Length == 0 ? null : trimmed;
    }

    public static bool IsColorText(string? text)
    {
        var head = Head(text);
        if (head is null) return false;
        var trimmed = head.Trim();
        if (trimmed.Length > 64) return false;
        return HexColor().IsMatch(trimmed) || RgbColor().IsMatch(trimmed) || HslColor().IsMatch(trimmed);
    }

    public static bool IsCode(IReadOnlyList<string> formats, string? text)
    {
        foreach (var f in formats)
        {
            var lower = f.ToLowerInvariant();
            foreach (var hint in CodeFormatHints)
                if (lower.Contains(hint)) return true;
        }
        var head = Head(text);
        if (string.IsNullOrEmpty(head)) return false;
        var score = 0;
        if (head.Contains('{') && head.Contains('}')) score++;
        if (head.Contains(';')) score++;
        if (head.Contains("=>") || head.Contains("->")) score++;
        foreach (var k in CodeKeywords)
        {
            if (head.Contains(k, StringComparison.Ordinal)) { score++; break; }
        }
        if (head.Contains("#include") || head.Contains("#!/")) score++;
        var indented = 0;
        foreach (var line in head.Split('\n'))
            if (line.StartsWith("    ", StringComparison.Ordinal) || line.StartsWith('\t')) indented++;
        if (indented >= 2) score++;
        return score >= 2;
    }
}

/// <summary>Word, line, character counts and reading time for a clip's text.</summary>
public static class TextAnalytics
{
    /// <summary>Word/line counting is bounded to a head so multi-MB payloads don't stall a copy. The character count stays exact.</summary>
    private const int AnalysisLimit = 50_000;

    public readonly record struct Metrics(int WordCount, int LineCount, int CharCount, int ReadingTimeSeconds);

    public static Metrics For(string text)
    {
        var chars = text.Length;
        var head = chars > AnalysisLimit ? text[..AnalysisLimit] : text;
        var trimmed = head.Trim();
        var words = WordCount(trimmed);
        var lines = 0;
        foreach (var line in trimmed.Split(['\r', '\n']))
            if (line.Length > 0) lines++;
        lines = Math.Max(1, lines);
        var reading = Math.Max(1, (int)Math.Ceiling(words / 200.0 * 60.0));
        return new Metrics(words, lines, chars, reading);
    }

    public static int WordCount(string text)
    {
        var count = 0;
        var inWord = false;
        foreach (var c in text)
        {
            if (char.IsWhiteSpace(c)) inWord = false;
            else if (!inWord) { inWord = true; count++; }
        }
        return count;
    }

    /// <summary>First line of the head of the text: titles stay short even for huge payloads.</summary>
    public static string BoundedTitle(string text)
    {
        var head = text.Length > 200 ? text[..200] : text;
        var newline = head.IndexOfAny(['\n', '\r']);
        return newline >= 0 ? head[..newline] : head;
    }
}
