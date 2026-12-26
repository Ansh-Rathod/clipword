using System.Collections.Concurrent;
using System.Diagnostics;
using System.Net;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Clipword.Core;

public sealed record LinkPreview(Uri Url, string? Title, string? Description, byte[]? Image, byte[]? Icon);

/// <summary>
/// Open Graph title / description / image for a copied link, cached in
/// <c>LinkPreviews\&lt;sha256(url)&gt;.json</c> with the Flutter build's file format.
/// </summary>
public static partial class LinkPreviewService
{
    private const int MaxBodyBytes = 512 * 1024;
    private const int MaxImageBytes = 5 * 1024 * 1024;
    private static readonly TimeSpan SuccessTtl = TimeSpan.FromDays(14);
    private static readonly TimeSpan FailureTtl = TimeSpan.FromHours(6);
    private const long CacheBudgetBytes = 80L * 1024 * 1024;
    private const string UserAgent = "Mozilla/5.0 (Windows NT 10.0; Win64; x64) AppleWebKit/537.36 (KHTML, like Gecko) Chrome/126.0.0.0 Safari/537.36 Clipword/1.0";

    private static readonly ConcurrentDictionary<string, Task<LinkPreview?>> Inflight = new();
    private static readonly Lazy<HttpClient> Client = new(() =>
    {
        var client = new HttpClient(new HttpClientHandler { AllowAutoRedirect = true, MaxAutomaticRedirections = 5, AutomaticDecompression = DecompressionMethods.All })
        {
            Timeout = TimeSpan.FromSeconds(15),
        };
        client.DefaultRequestHeaders.UserAgent.ParseAdd(UserAgent);
        return client;
    });

    private static string CacheDir => AppEnvironment.LinkPreviewDirectory;

    private static string Key(string url) => Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(url)));

    public static Task<LinkPreview?> Fetch(Uri url)
    {
        var key = url.ToString();
        return Inflight.GetOrAdd(key, _ =>
        {
            var task = Task.Run(() => FetchUncached(url));
            task.ContinueWith(_ => Inflight.TryRemove(key, out var _), TaskScheduler.Default);
            return task;
        });
    }

    private static async Task<LinkPreview?> FetchUncached(Uri url)
    {
        var started = Stopwatch.GetTimestamp();
        var key = url.ToString();
        if (ReadCache(key, out var cached))
        {
            Log.Debug("linkpreview", "link preview cache hit", ("negative", cached is null));
            return cached is null ? null : cached with { Url = url };
        }
        Log.Debug("linkpreview", "link preview fetch started");
        try
        {
            var body = await GetCapped(url, MaxBodyBytes, html: true);
            if (body is null)
            {
                WriteCache(key, null);
                Log.Info("linkpreview", "link preview fetch produced no preview", ("durationMs", Stopwatch.GetElapsedTime(started).TotalMilliseconds));
                return null;
            }
            var meta = Parse(Encoding.UTF8.GetString(body), url);
            byte[]? image = null, icon = null;
            if (meta.Image is { } imageUrl) image = await GetCapped(imageUrl, MaxImageBytes, html: false);
            if (meta.Icon is { } iconUrl) icon = await GetCapped(iconUrl, MaxImageBytes, html: false);
            var preview = new LinkPreview(url, meta.Title, meta.Description, image, icon);
            WriteCache(key, preview);
            Log.Info("linkpreview", "link preview fetched",
                ("bodyBytes", body.Length), ("imageBytes", image?.Length ?? 0), ("iconBytes", icon?.Length ?? 0),
                ("hasTitle", meta.Title is not null), ("durationMs", Stopwatch.GetElapsedTime(started).TotalMilliseconds));
            return preview;
        }
        catch (Exception ex)
        {
            WriteCache(key, null);
            Log.Warning("linkpreview", "link preview fetch failed", ("errorType", ex.GetType().Name), ("hresult", ex.HResult), ("durationMs", Stopwatch.GetElapsedTime(started).TotalMilliseconds));
            return null;
        }
    }

    private static async Task<byte[]?> GetCapped(Uri url, int cap, bool html)
    {
        try
        {
            using var response = await Client.Value.GetAsync(url, HttpCompletionOption.ResponseHeadersRead);
            if ((int)response.StatusCode >= 400)
            {
                Log.Debug("linkpreview", "link preview request returned HTTP error", ("status", (int)response.StatusCode), ("html", html));
                return null;
            }
            var type = response.Content.Headers.ContentType?.MediaType ?? "";
            if (html && type.Length > 0 && !type.StartsWith("text/", StringComparison.OrdinalIgnoreCase))
            {
                Log.Debug("linkpreview", "link preview response had a non-text media type", ("mediaType", type), ("status", (int)response.StatusCode));
                return null;
            }
            await using var stream = await response.Content.ReadAsStreamAsync();
            var buffer = new MemoryStream();
            var chunk = new byte[16 * 1024];
            int read;
            while ((read = await stream.ReadAsync(chunk)) > 0)
            {
                buffer.Write(chunk, 0, read);
                if (buffer.Length > cap)
                {
                    Log.Debug("linkpreview", "link preview response exceeded size cap", ("capBytes", cap), ("html", html));
                    return html ? buffer.ToArray() : null;
                }
            }
            return buffer.ToArray();
        }
        catch (Exception ex)
        {
            Log.Debug("linkpreview", "link preview request failed", ("errorType", ex.GetType().Name), ("hresult", ex.HResult), ("html", html));
            return null;
        }
    }

    private sealed record Meta(string? Title, string? Description, Uri? Image, Uri? Icon);

    [GeneratedRegex(@"<title[^>]*>([^<]*)</title>", RegexOptions.IgnoreCase)]
    private static partial Regex TitleTag();

    private static Meta Parse(string html, Uri baseUrl)
    {
        string? MetaContent(string property)
        {
            var p = Regex.Escape(property);
            var patterns = new[]
            {
                $@"<meta[^>]+(?:property|name)=[""']{p}[""'][^>]+content=[""']([^""']*)[""']",
                $@"<meta[^>]+content=[""']([^""']*)[""'][^>]+(?:property|name)=[""']{p}[""']",
            };
            foreach (var pattern in patterns)
            {
                var m = Regex.Match(html, pattern, RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
                if (m.Success) return WebUtility.HtmlDecode(m.Groups[1].Value.Trim());
            }
            return null;
        }

        var title = MetaContent("og:title") ?? MetaContent("twitter:title");
        if (title is null && TitleTag().Match(html) is { Success: true } t) title = WebUtility.HtmlDecode(t.Groups[1].Value.Trim());
        var description = MetaContent("og:description") ?? MetaContent("twitter:description");
        var image = Absolute(MetaContent("og:image") ?? MetaContent("twitter:image"), baseUrl);
        var icon = Absolute(LinkRel(html, "icon") ?? LinkRel(html, "shortcut icon"), baseUrl)
            ?? new Uri($"{baseUrl.Scheme}://{baseUrl.Host}/favicon.ico");
        return new Meta(string.IsNullOrWhiteSpace(title) ? null : title, string.IsNullOrWhiteSpace(description) ? null : description, image, icon);
    }

    private static string? LinkRel(string html, string rel)
    {
        var m = Regex.Match(html, $@"<link[^>]+rel=[""'][^""']*{Regex.Escape(rel)}[^""']*[""'][^>]+href=[""']([^""']*)[""']", RegexOptions.IgnoreCase, TimeSpan.FromSeconds(1));
        return m.Success ? m.Groups[1].Value.Trim() : null;
    }

    private static Uri? Absolute(string? url, Uri baseUrl)
    {
        if (string.IsNullOrEmpty(url)) return null;
        return Uri.TryCreate(baseUrl, WebUtility.HtmlDecode(url), out var resolved) && resolved.Scheme is "http" or "https" ? resolved : null;
    }

    // MARK: Cache

    private static bool ReadCache(string url, out LinkPreview? preview)
    {
        preview = null;
        try
        {
            var path = Path.Combine(CacheDir, Key(url) + ".json");
            var info = new FileInfo(path);
            if (!info.Exists) return false;
            using var doc = JsonDocument.Parse(File.ReadAllBytes(path));
            var root = doc.RootElement;
            var success = root.TryGetProperty("success", out var s) && s.ValueKind == JsonValueKind.True;
            if (DateTime.Now - info.LastWriteTime > (success ? SuccessTtl : FailureTtl))
            {
                info.Delete();
                Log.Debug("linkpreview.cache", "expired link preview cache entry removed", ("success", success));
                return false;
            }
            if (success && root.TryGetProperty("data", out var data) && data.ValueKind == JsonValueKind.Object)
            {
                string? Str(string name) => data.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
                byte[]? Bytes(string name)
                {
                    var v = Str(name);
                    try { return v is null ? null : Convert.FromBase64String(v); }
                    catch (Exception ex)
                    {
                        Log.Warning("linkpreview.cache", "cached link preview field was not valid base64", ("field", name), ("encodedChars", v?.Length ?? 0), ("errorType", ex.GetType().Name));
                        return null;
                    }
                }
                preview = new LinkPreview(new Uri(url), Str("title"), Str("description"), Bytes("image"), Bytes("icon"));
            }
            return true;
        }
        catch (Exception ex)
        {
            Log.Warning("linkpreview.cache", "link preview cache entry could not be read", ("errorType", ex.GetType().Name), ("hresult", ex.HResult));
            return false;
        }
    }

    private static void WriteCache(string url, LinkPreview? preview)
    {
        try
        {
            Directory.CreateDirectory(CacheDir);
            using var stream = File.Create(Path.Combine(CacheDir, Key(url) + ".json"));
            using (var w = new Utf8JsonWriter(stream))
            {
                w.WriteStartObject();
                w.WriteBoolean("success", preview is not null);
                if (preview is null)
                {
                    w.WriteNull("data");
                }
                else
                {
                    w.WriteStartObject("data");
                    WriteOptional(w, "title", preview.Title);
                    WriteOptional(w, "description", preview.Description);
                    WriteOptional(w, "image", preview.Image is { } i ? Convert.ToBase64String(i) : null);
                    WriteOptional(w, "icon", preview.Icon is { } c ? Convert.ToBase64String(c) : null);
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            EvictIfNeeded();
        }
        catch (Exception ex)
        {
            Log.Warning("linkpreview.cache", "link preview cache entry could not be written", ("errorType", ex.GetType().Name), ("hresult", ex.HResult));
        }
    }

    private static void WriteOptional(Utf8JsonWriter w, string name, string? value)
    {
        if (value is null) w.WriteNull(name);
        else w.WriteString(name, value);
    }

    private static void EvictIfNeeded()
    {
        var files = new DirectoryInfo(CacheDir).GetFiles();
        var total = files.Sum(f => f.Length);
        if (total <= CacheBudgetBytes) return;
        foreach (var file in files.OrderBy(f => f.LastWriteTime))
        {
            if (total <= CacheBudgetBytes) break;
            total -= file.Length;
            try { file.Delete(); }
            catch (Exception ex) { Log.Warning("linkpreview.cache", "link preview cache eviction failed", ("errorType", ex.GetType().Name), ("hresult", ex.HResult)); }
        }
        Log.Info("linkpreview.cache", "link preview cache evicted old entries", ("remainingBytes", total), ("budgetBytes", CacheBudgetBytes));
    }

    public static long CacheBytes()
    {
        try
        {
            return Directory.Exists(CacheDir) ? new DirectoryInfo(CacheDir).GetFiles("*", SearchOption.AllDirectories).Sum(f => f.Length) : 0;
        }
        catch (Exception ex)
        {
            Log.Debug("linkpreview.cache", "link preview cache size could not be read", ("errorType", ex.GetType().Name), ("hresult", ex.HResult));
            return 0;
        }
    }

    public static void ClearCache()
    {
        try
        {
            if (!Directory.Exists(CacheDir)) return;
            foreach (var file in new DirectoryInfo(CacheDir).GetFiles()) file.Delete();
        }
        catch (Exception ex)
        {
            Log.Warning("linkpreview.cache", "link preview cache could not be cleared", ("errorType", ex.GetType().Name), ("hresult", ex.HResult));
        }
    }

    public static string FormatBytes(long bytes)
    {
        if (bytes <= 0) return "Empty";
        string[] units = ["B", "KB", "MB", "GB"];
        double size = bytes;
        var unit = 0;
        while (size >= 1024 && unit < units.Length - 1) { size /= 1024; unit++; }
        return unit == 0 ? $"{size:0} {units[unit]}" : $"{size:0.#} {units[unit]}";
    }
}
