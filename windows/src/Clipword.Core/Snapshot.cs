using System.Globalization;
using System.Text;
using System.Text.Json;

namespace Clipword.Core;

/// <summary>
/// One captured clipboard payload, stored in <c>contentData</c> as UTF-8 JSON
/// with alphabetically sorted keys. The bytes are compared directly to find
/// duplicates, so <see cref="Encode"/> must produce exactly what the earlier
/// Flutter build (Dart's <c>jsonEncode</c>) produced for the same content.
/// </summary>
public sealed class Snapshot
{
    public string? PlainText { get; set; }
    public byte[]? RtfData { get; set; }
    public byte[]? HtmlData { get; set; }
    public byte[]? ImageData { get; set; }
    public List<string>? FileURLs { get; set; }
    public ContentType ContentType { get; set; }
    public List<string>? PasteboardTypes { get; set; }
    public bool? HasColorOnPasteboard { get; set; }

    public byte[] Encode()
    {
        var sb = new StringBuilder(64 + (PlainText?.Length ?? 0) + (ImageData?.Length ?? 0) * 4 / 3);
        sb.Append('{');
        var first = true;
        void Key(string name)
        {
            if (!first) sb.Append(',');
            first = false;
            sb.Append('"').Append(name).Append("\":");
        }
        Key("contentType");
        WriteString(sb, ContentType.Raw());
        if (FileURLs is not null) { Key("fileURLs"); WriteList(sb, FileURLs); }
        if (HasColorOnPasteboard is bool color) { Key("hasColorOnPasteboard"); sb.Append(color ? "true" : "false"); }
        if (HtmlData is not null) { Key("htmlData"); sb.Append('"').Append(Convert.ToBase64String(HtmlData)).Append('"'); }
        if (ImageData is not null) { Key("imageData"); sb.Append('"').Append(Convert.ToBase64String(ImageData)).Append('"'); }
        if (PasteboardTypes is not null) { Key("pasteboardTypes"); WriteList(sb, PasteboardTypes); }
        if (PlainText is not null) { Key("plainText"); WriteString(sb, PlainText); }
        if (RtfData is not null) { Key("rtfData"); sb.Append('"').Append(Convert.ToBase64String(RtfData)).Append('"'); }
        sb.Append('}');
        return Encoding.UTF8.GetBytes(sb.ToString());
    }

    private static void WriteList(StringBuilder sb, List<string> values)
    {
        sb.Append('[');
        for (var i = 0; i < values.Count; i++)
        {
            if (i > 0) sb.Append(',');
            WriteString(sb, values[i]);
        }
        sb.Append(']');
    }

    /// <summary>Dart <c>jsonEncode</c> string escaping: short escapes for \b \t \n \f \r, \u00xx (lowercase hex) for other control characters and lone surrogates, nothing else.</summary>
    internal static void WriteString(StringBuilder sb, string value)
    {
        sb.Append('"');
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            switch (c)
            {
                case '"': sb.Append("\\\""); break;
                case '\\': sb.Append("\\\\"); break;
                case '\b': sb.Append("\\b"); break;
                case '\t': sb.Append("\\t"); break;
                case '\n': sb.Append("\\n"); break;
                case '\f': sb.Append("\\f"); break;
                case '\r': sb.Append("\\r"); break;
                default:
                    if (c < 0x20)
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else if (char.IsHighSurrogate(c))
                    {
                        if (i + 1 < value.Length && char.IsLowSurrogate(value[i + 1]))
                        {
                            sb.Append(c).Append(value[i + 1]);
                            i++;
                        }
                        else
                        {
                            sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                        }
                    }
                    else if (char.IsLowSurrogate(c))
                    {
                        sb.Append("\\u").Append(((int)c).ToString("x4", CultureInfo.InvariantCulture));
                    }
                    else
                    {
                        sb.Append(c);
                    }
                    break;
            }
        }
        sb.Append('"');
    }

    public static Snapshot? Decode(byte[]? data)
    {
        if (data is null || data.Length == 0) return null;
        try
        {
            using var doc = JsonDocument.Parse(data);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var snapshot = new Snapshot();
            foreach (var prop in root.EnumerateObject())
            {
                var v = prop.Value;
                switch (prop.Name)
                {
                    case "plainText" when v.ValueKind == JsonValueKind.String: snapshot.PlainText = v.GetString(); break;
                    case "rtfData" when v.ValueKind == JsonValueKind.String: snapshot.RtfData = Blob(v, "rtfData"); break;
                    case "htmlData" when v.ValueKind == JsonValueKind.String: snapshot.HtmlData = Blob(v, "htmlData"); break;
                    case "imageData" when v.ValueKind == JsonValueKind.String: snapshot.ImageData = Blob(v, "imageData"); break;
                    case "fileURLs" when v.ValueKind == JsonValueKind.Array: snapshot.FileURLs = Strings(v); break;
                    case "pasteboardTypes" when v.ValueKind == JsonValueKind.Array: snapshot.PasteboardTypes = Strings(v); break;
                    case "contentType" when v.ValueKind == JsonValueKind.String: snapshot.ContentType = ModelLabels.ParseContentType(v.GetString()); break;
                    case "hasColorOnPasteboard" when v.ValueKind is JsonValueKind.True or JsonValueKind.False: snapshot.HasColorOnPasteboard = v.GetBoolean(); break;
                }
            }
            return snapshot;
        }
        catch (Exception ex)
        {
            Log.Warning("snapshot.decode", "clipboard payload could not be decoded", ("bytes", data.Length), ("errorType", ex.GetType().Name));
            return null;
        }
    }

    private static byte[]? Blob(JsonElement v, string field)
    {
        try { return Convert.FromBase64String(v.GetString()!); }
        catch (Exception ex)
        {
            Log.Warning("snapshot.decode", "clipboard payload field was not valid base64", ("field", field), ("encodedChars", v.GetString()?.Length ?? 0), ("errorType", ex.GetType().Name));
            return null;
        }
    }

    private static List<string> Strings(JsonElement v)
    {
        var list = new List<string>();
        foreach (var e in v.EnumerateArray())
            if (e.ValueKind == JsonValueKind.String) list.Add(e.GetString()!);
        return list;
    }
}
