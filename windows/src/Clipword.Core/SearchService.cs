using System.Diagnostics;
using System.Text.RegularExpressions;

namespace Clipword.Core;

/// <summary>
/// Port of <c>SearchService.searchIndices</c>. Works on extracted
/// (plainText, title) pairs and returns indices into them, so it runs off the
/// UI thread. Exact and regex keep list order; fuzzy returns best matches first.
/// </summary>
public static class SearchService
{
    public readonly record struct Text(string? PlainText, string? Title);

    public static int[] SearchIndices(string query, SearchMode mode, IReadOnlyList<Text> items, CancellationToken token = default)
    {
        if (string.IsNullOrEmpty(query)) return Enumerable.Range(0, items.Count).ToArray();
        var started = Stopwatch.GetTimestamp();
        int[] result;
        switch (mode)
        {
            case SearchMode.Exact: result = Exact(query, items, token); break;
            case SearchMode.Fuzzy: result = Fuzzy(query, items, token); break;
            case SearchMode.Regex: result = RegexSearch(query, items, token); break;
            default:
                result = Exact(query, items, token);
                if (result.Length == 0) result = RegexSearch(query, items, token);
                if (result.Length == 0) result = Fuzzy(query, items, token);
                break;
        }
        Log.Debug("search", "search completed",
            ("mode", mode.ToString()), ("queryChars", query.Length), ("items", items.Count), ("results", result.Length),
            ("durationMs", Stopwatch.GetElapsedTime(started).TotalMilliseconds));
        return result;
    }

    private static int[] Exact(string query, IReadOnlyList<Text> items, CancellationToken token)
    {
        var result = new List<int>();
        for (var i = 0; i < items.Count; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            var item = items[i];
            if ((item.PlainText?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false)
                || (item.Title?.Contains(query, StringComparison.OrdinalIgnoreCase) ?? false))
                result.Add(i);
        }
        return [.. result];
    }

    private static int[] RegexSearch(string query, IReadOnlyList<Text> items, CancellationToken token)
    {
        Regex regex;
        try
        {
            // Linear-time engine first (no catastrophic backtracking on huge clips);
            // patterns it can't handle (lookarounds, backreferences) fall back with a timeout.
            regex = new Regex(query, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant | RegexOptions.NonBacktracking);
        }
        catch (NotSupportedException)
        {
            try { regex = new Regex(query, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant, TimeSpan.FromMilliseconds(50)); }
            catch (ArgumentException)
            {
                Log.Debug("search", "regex search rejected an invalid pattern", ("queryChars", query.Length), ("engine", "backtracking"));
                return [];
            }
        }
        catch (ArgumentException)
        {
            Log.Debug("search", "regex search rejected an invalid pattern", ("queryChars", query.Length), ("engine", "non-backtracking"));
            return [];
        }
        var result = new List<int>();
        var timeouts = 0;
        for (var i = 0; i < items.Count; i++)
        {
            if ((i & 255) == 0) token.ThrowIfCancellationRequested();
            var text = items[i].PlainText ?? items[i].Title ?? "";
            try
            {
                if (regex.IsMatch(text)) result.Add(i);
            }
            catch (RegexMatchTimeoutException) { timeouts++; }
        }
        if (timeouts > 0) Log.Warning("search", "regex search timed out on some items", ("timeouts", timeouts), ("items", items.Count), ("queryChars", query.Length));
        return [.. result];
    }

    // MARK: Fuzzy (Fuse-style)

    private const double Threshold = 0.4;
    private const double Distance = 100;

    /// <summary>
    /// Fuse-compatible scoring: score = errors / pattern length + match position / 100,
    /// kept when ≤ 0.4. Because the position term alone passes 0.4 after 40
    /// characters, only a short head of each text can ever match, which keeps
    /// this fast on any history size.
    /// </summary>
    private static int[] Fuzzy(string query, IReadOnlyList<Text> items, CancellationToken token)
    {
        var pattern = query.ToLowerInvariant();
        if (pattern.Length > 32) pattern = pattern[..32];
        var m = pattern.Length;
        var maxErrors = (int)Math.Floor(Threshold * m);
        var scanLength = m + (int)(Threshold * Distance) + maxErrors + 1;
        var scored = new List<(int Index, double Score)>();
        var column = new int[m + 1];
        Span<char> buffer = stackalloc char[Math.Max(1, scanLength)];
        for (var i = 0; i < items.Count; i++)
        {
            if ((i & 1023) == 0) token.ThrowIfCancellationRequested();
            var text = items[i].PlainText ?? items[i].Title;
            if (text is null) continue;
            var length = Math.Min(text.Length, scanLength);
            var span = buffer[..length];
            text.AsSpan(0, length).ToLowerInvariant(span);
            var score = BestScore(pattern, span, column, maxErrors);
            if (score <= Threshold) scored.Add((i, score));
        }
        // Stable sort by score keeps list order among equal scores.
        return scored.Select((s, order) => (s.Index, s.Score, order))
            .OrderBy(s => s.Score).ThenBy(s => s.order)
            .Select(s => s.Index).ToArray();
    }

    /// <summary>Sellers' approximate substring match: the best Fuse score over every end position.</summary>
    private static double BestScore(string pattern, ReadOnlySpan<char> text, int[] column, int maxErrors)
    {
        var m = pattern.Length;
        for (var k = 0; k <= m; k++) column[k] = k;
        var best = double.MaxValue;
        for (var j = 0; j < text.Length; j++)
        {
            var diagonal = column[0]; // free start anywhere: row 0 stays 0
            column[0] = 0;
            for (var k = 1; k <= m; k++)
            {
                var up = column[k];
                var cost = pattern[k - 1] == text[j] ? 0 : 1;
                var value = Math.Min(Math.Min(up + 1, column[k - 1] + 1), diagonal + cost);
                diagonal = up;
                column[k] = value;
            }
            var errors = column[m];
            if (errors <= maxErrors)
            {
                var start = Math.Max(0, j - m + 1);
                var score = (double)errors / m + start / Distance;
                if (score < best) best = score;
                if (best == 0) break;
            }
        }
        return best;
    }
}
