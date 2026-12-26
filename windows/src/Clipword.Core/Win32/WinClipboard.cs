using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using System.Text;
using Windows.Graphics.Imaging;
using Windows.Storage.Streams;

namespace Clipword.Core.Win32;

/// <summary>What one clipboard change looked like: the formats, our own marker, who copied it, and the payload.</summary>
public sealed class ClipboardCapture
{
    public required IReadOnlyList<string> Formats { get; init; }
    public bool HasMarker { get; init; }
    public string? SourceApp { get; init; }
    public Snapshot? Snapshot { get; init; }
    /// <summary>A DIB that still needs converting to PNG (done off the UI thread).</summary>
    public byte[]? PendingDib { get; init; }
}

/// <summary>
/// Raw Win32 clipboard access, ported from the Flutter build's
/// <c>clipboard.dart</c>: capture with the same precedence
/// (files → URL → image → HTML → RTF → text), and write a snapshot back.
/// </summary>
public sealed unsafe class WinClipboard : IClipboardService
{
    private static readonly uint CfHtml = Native.RegisterClipboardFormat("HTML Format");
    private static readonly uint CfRtf = Native.RegisterClipboardFormat("Rich Text Format");
    private static readonly uint CfPng = Native.RegisterClipboardFormat("PNG");
    private static readonly uint CfMarker = Native.RegisterClipboardFormat(IgnoreRules.MarkerFormat);

    private static readonly Dictionary<uint, string> StandardNames = new()
    {
        [1] = "CF_TEXT", [2] = "CF_BITMAP", [3] = "CF_METAFILEPICT", [7] = "CF_OEMTEXT", [8] = "CF_DIB", [9] = "CF_PALETTE",
        [13] = "CF_UNICODETEXT", [14] = "CF_ENHMETAFILE", [15] = "CF_HDROP", [16] = "CF_LOCALE", [17] = "CF_DIBV5",
        [0x0082] = "CF_DSPBITMAP",
    };

    private static bool Open()
    {
        // Another app may hold the clipboard for a moment after it changes.
        for (var attempt = 0; attempt < 10; attempt++)
        {
            if (Native.OpenClipboard(0)) return true;
            Thread.Sleep(15);
        }
        return false;
    }

    private static string? FormatName(uint id)
    {
        if (StandardNames.TryGetValue(id, out var name)) return name;
        var buffer = stackalloc char[256];
        var length = Native.GetClipboardFormatName(id, buffer, 256);
        return length > 0 ? new string(buffer, 0, length) : null;
    }

    private static byte[]? ReadData(uint format)
    {
        var handle = Native.GetClipboardData(format);
        if (handle == 0) return null;
        var size = (int)Native.GlobalSize(handle);
        if (size <= 0) return null;
        var ptr = Native.GlobalLock(handle);
        if (ptr is null) return null;
        try
        {
            return new ReadOnlySpan<byte>(ptr, size).ToArray();
        }
        finally
        {
            Native.GlobalUnlock(handle);
        }
    }

    private static string? ReadText()
    {
        var handle = Native.GetClipboardData(Native.CF_UNICODETEXT);
        if (handle == 0) return null;
        var size = (int)Native.GlobalSize(handle);
        var ptr = (char*)Native.GlobalLock(handle);
        if (ptr is null) return null;
        try
        {
            var span = new ReadOnlySpan<char>(ptr, size / 2);
            var end = span.IndexOf('\0');
            return (end >= 0 ? span[..end] : span).ToString();
        }
        finally
        {
            Native.GlobalUnlock(handle);
        }
    }

    private static List<string>? ReadFileDrop()
    {
        var handle = Native.GetClipboardData(Native.CF_HDROP);
        if (handle == 0) return null;
        var count = Native.DragQueryFile(handle, 0xFFFFFFFF, null, 0);
        if (count == 0) return null;
        var paths = new List<string>((int)count);
        for (uint i = 0; i < count; i++)
        {
            var length = Native.DragQueryFile(handle, i, null, 0) + 1;
            var buffer = new char[length];
            fixed (char* p = buffer)
            {
                var written = Native.DragQueryFile(handle, i, p, length);
                paths.Add(new string(p, 0, (int)written));
            }
        }
        return paths;
    }

    /// <summary>Reads the clipboard. Called on the UI thread right after <c>WM_CLIPBOARDUPDATE</c>; holds the clipboard only while copying bytes out.</summary>
    public static ClipboardCapture Capture()
    {
        var owner = Native.GetClipboardOwner();
        var source = Native.ProcessPathForWindow(owner) ?? Native.ProcessPathForWindow(Native.GetForegroundWindow());
        if (!Open())
        {
            Log.Warning("clipboard.capture", "clipboard could not be opened after retries", ("sourceApp", LogMeta.App(source)));
            return new ClipboardCapture { Formats = [], SourceApp = source };
        }
        try
        {
            var ids = new List<uint>();
            uint format = 0;
            while ((format = Native.EnumClipboardFormats(format)) != 0) ids.Add(format);
            var names = new List<string>(ids.Count);
            foreach (var id in ids) if (FormatName(id) is { } n) names.Add(n);
            var hasMarker = ids.Contains(CfMarker);
            ClipboardCapture Result(Snapshot? s, byte[]? dib = null) =>
                new() { Formats = names, HasMarker = hasMarker, SourceApp = source, Snapshot = s, PendingDib = dib };

            if (ids.Contains(Native.CF_HDROP) && ReadFileDrop() is { Count: > 0 } paths)
            {
                return Result(new Snapshot
                {
                    PlainText = string.Join("\n", paths),
                    FileURLs = paths.Select(PathToFileUri).ToList(),
                    ContentType = ContentType.File,
                    PasteboardTypes = names,
                });
            }

            if (names.Any(n => n.Contains("uniformresourcelocator", StringComparison.OrdinalIgnoreCase) || n.Equals("CFSTR_INETURLA", StringComparison.OrdinalIgnoreCase))
                && ReadText() is { Length: > 0 } url)
            {
                return Result(new Snapshot { PlainText = url, ContentType = ContentType.Text, PasteboardTypes = names });
            }

            if (ids.Contains(CfPng) && ReadData(CfPng) is { } png)
            {
                return Result(new Snapshot { PlainText = ImageLabel(png), ImageData = png, ContentType = ContentType.Image, PasteboardTypes = names });
            }
            if (ids.Contains(Native.CF_DIBV5) || ids.Contains(Native.CF_DIB) || ids.Contains(Native.CF_BITMAP))
            {
                var dib = ReadData(ids.Contains(Native.CF_DIBV5) ? Native.CF_DIBV5 : Native.CF_DIB);
                if (dib is { Length: >= 40 })
                    return Result(new Snapshot { ContentType = ContentType.Image, PasteboardTypes = names }, dib);
            }

            if (ids.Contains(CfHtml) && ReadData(CfHtml) is { } rawHtml)
            {
                var html = Encoding.UTF8.GetString(rawHtml).Replace("\0", "");
                return Result(new Snapshot
                {
                    PlainText = ReadText() ?? html,
                    HtmlData = Encoding.UTF8.GetBytes(html),
                    ContentType = ContentType.Html,
                    PasteboardTypes = names,
                });
            }

            if (ids.Contains(CfRtf) && ReadData(CfRtf) is { } rtf)
            {
                return Result(new Snapshot { PlainText = ReadText(), RtfData = rtf, ContentType = ContentType.Rtf, PasteboardTypes = names });
            }

            if (ReadText() is { Length: > 0 } text)
            {
                return Result(new Snapshot { PlainText = text, ContentType = ContentType.Text, PasteboardTypes = names });
            }
            return Result(null);
        }
        finally
        {
            Native.CloseClipboard();
        }
    }

    /// <summary>Finishes an image capture off the UI thread: DIB → PNG plus the "Image (W×H)" label.</summary>
    public static void CompleteImage(Snapshot snapshot, byte[] dib)
    {
        var png = DibToPng(dib);
        if (png is null) return;
        snapshot.ImageData = png.Value.Png;
        snapshot.PlainText = $"Image ({png.Value.Width}×{png.Value.Height})";
    }

    private static string ImageLabel(byte[] png)
    {
        // PNG IHDR: width and height are big-endian at bytes 16..23.
        if (png.Length >= 24 && png[0] == 0x89 && png[1] == 0x50)
        {
            var w = (png[16] << 24) | (png[17] << 16) | (png[18] << 8) | png[19];
            var h = (png[20] << 24) | (png[21] << 16) | (png[22] << 8) | png[23];
            return $"Image ({w}×{h})";
        }
        return "Image";
    }

    private static (byte[] Png, int Width, int Height)? DibToPng(byte[] dib)
    {
        try
        {
            var headerSize = BitConverter.ToInt32(dib, 0);
            var bpp = BitConverter.ToUInt16(dib, 14);
            var compression = BitConverter.ToUInt32(dib, 16);
            var colors = dib.Length >= 36 ? BitConverter.ToInt32(dib, 32) : 0;
            var paletteBytes = colors * 4;
            if (colors == 0 && bpp is > 0 and <= 8) paletteBytes = 1 << (bpp + 2);
            var masks = headerSize == 40 && compression == 3 ? 12 : headerSize == 40 && compression == 6 ? 16 : 0;
            var dataOffset = 14 + headerSize + masks + paletteBytes;
            var bmp = new byte[14 + dib.Length];
            bmp[0] = (byte)'B';
            bmp[1] = (byte)'M';
            BitConverter.TryWriteBytes(bmp.AsSpan(2), bmp.Length);
            BitConverter.TryWriteBytes(bmp.AsSpan(10), dataOffset);
            dib.CopyTo(bmp, 14);
            return Task.Run(() => ImageCodec.Reencode(bmp, BitmapEncoder.PngEncoderId)).GetAwaiter().GetResult();
        }
        catch (Exception ex)
        {
            Log.Warning("clipboard.image", "DIB image could not be converted to PNG", ("errorType", ex.GetType().Name), ("hresult", ex.HResult), ("dibBytes", dib.Length));
            return null;
        }
    }

    // MARK: Write

    public void Write(Snapshot snapshot, bool withoutFormatting)
    {
        // Image conversion happens before the clipboard is opened.
        byte[]? dib = null;
        if (!withoutFormatting && snapshot.ContentType == ContentType.Image && snapshot.ImageData is { } image)
            dib = PngToDib(image);
        if (!Open())
        {
            Log.Warning("clipboard.write", "clipboard could not be opened for writing", [.. LogMeta.Snapshot(snapshot), ("withoutFormatting", withoutFormatting)]);
            return;
        }
        try
        {
            Native.EmptyClipboard();
            var plain = snapshot.PlainText;
            if (withoutFormatting)
            {
                // No marker: the store skips the next change itself (IgnoreNextEvent).
                if (plain is not null) SetText(plain);
                SetFiles(snapshot.FileURLs);
                return;
            }
            switch (snapshot.ContentType)
            {
                case ContentType.File:
                    SetFiles(snapshot.FileURLs);
                    if (plain is not null) SetText(plain);
                    break;
                case ContentType.Image:
                    if (snapshot.ImageData is { } png) SetData(CfPng, png);
                    if (dib is not null) SetData(Native.CF_DIB, dib);
                    break;
                case ContentType.Html:
                    if (snapshot.HtmlData is { } html) SetData(CfHtml, WrapCfHtml(html));
                    if (plain is not null) SetText(plain);
                    break;
                case ContentType.Rtf:
                    if (snapshot.RtfData is { } rtf) SetData(CfRtf, rtf);
                    if (plain is not null) SetText(plain);
                    break;
                default:
                    if (plain is not null) SetText(plain);
                    break;
            }
            SetData(CfMarker, [1]);
        }
        finally
        {
            Native.CloseClipboard();
        }
        Log.Debug("clipboard.write", "snapshot written to clipboard", [.. LogMeta.Snapshot(snapshot), ("withoutFormatting", withoutFormatting)]);
    }

    public void Clear()
    {
        if (!Open())
        {
            Log.Warning("clipboard.write", "clipboard could not be opened for clearing");
            return;
        }
        Native.EmptyClipboard();
        Native.CloseClipboard();
        Log.Debug("clipboard.write", "system clipboard cleared");
    }

    private static void SetData(uint format, ReadOnlySpan<byte> bytes)
    {
        var handle = Native.GlobalAlloc(Native.GMEM_MOVEABLE, (nuint)Math.Max(1, bytes.Length));
        if (handle == 0)
        {
            Log.Warning("clipboard.write", "clipboard memory allocation failed", ("format", format), ("bytes", bytes.Length), ("win32Error", Marshal.GetLastWin32Error()));
            return;
        }
        var ptr = Native.GlobalLock(handle);
        if (ptr is null)
        {
            Log.Warning("clipboard.write", "clipboard memory could not be locked", ("format", format), ("bytes", bytes.Length), ("win32Error", Marshal.GetLastWin32Error()));
            Native.GlobalFree(handle);
            return;
        }
        bytes.CopyTo(new Span<byte>(ptr, bytes.Length));
        Native.GlobalUnlock(handle);
        if (Native.SetClipboardData(format, handle) == 0)
        {
            Log.Warning("clipboard.write", "clipboard data could not be set", ("format", format), ("bytes", bytes.Length), ("win32Error", Marshal.GetLastWin32Error()));
            Native.GlobalFree(handle);
        }
    }

    private static void SetText(string text)
    {
        var bytes = new byte[(text.Length + 1) * 2];
        MemoryMarshal.AsBytes(text.AsSpan()).CopyTo(bytes);
        SetData(Native.CF_UNICODETEXT, bytes);
    }

    private static void SetFiles(List<string>? urls)
    {
        if (urls is null || urls.Count == 0) return;
        var paths = urls.Select(FileUriToPath).Where(p => p.Length > 0).ToList();
        if (paths.Count == 0) return;
        // DROPFILES: 20-byte header, then a double-NUL-terminated UTF-16 path list.
        var joined = string.Join('\0', paths) + "\0\0";
        var bytes = new byte[20 + joined.Length * 2];
        BitConverter.TryWriteBytes(bytes.AsSpan(0), 20);
        BitConverter.TryWriteBytes(bytes.AsSpan(16), 1);
        MemoryMarshal.AsBytes(joined.AsSpan()).CopyTo(bytes.AsSpan(20));
        SetData(Native.CF_HDROP, bytes);
    }

    /// <summary>CF_HTML needs a "Version:0.9" header with byte offsets. Stored HTML that already has one is written as it is.</summary>
    internal static byte[] WrapCfHtml(byte[] htmlBytes)
    {
        var body = Encoding.UTF8.GetString(htmlBytes);
        if (body.StartsWith("Version:", StringComparison.Ordinal)) return htmlBytes;
        const string fragStart = "<!--StartFragment-->";
        const string fragEnd = "<!--EndFragment-->";
        if (!body.Contains(fragStart, StringComparison.Ordinal)) body = $"<html><body>{fragStart}{body}{fragEnd}</body></html>";
        const string template = "Version:0.9\r\nStartHTML:{0:D10}\r\nEndHTML:{1:D10}\r\nStartFragment:{2:D10}\r\nEndFragment:{3:D10}\r\n";
        var headerLength = Encoding.UTF8.GetByteCount(string.Format(template, 0, 0, 0, 0));
        var bodyBytes = Encoding.UTF8.GetBytes(body);
        var startIdx = body.IndexOf(fragStart, StringComparison.Ordinal);
        var endIdx = body.IndexOf(fragEnd, StringComparison.Ordinal);
        var fragS = headerLength + Encoding.UTF8.GetByteCount(body.AsSpan(0, startIdx + fragStart.Length));
        var fragE = endIdx >= 0 ? headerLength + Encoding.UTF8.GetByteCount(body.AsSpan(0, endIdx)) : headerLength + bodyBytes.Length;
        var header = Encoding.UTF8.GetBytes(string.Format(template, headerLength, headerLength + bodyBytes.Length, fragS, fragE));
        return [.. header, .. bodyBytes];
    }

    private static byte[]? PngToDib(byte[] image)
    {
        try
        {
            var (bmp, _, _) = Task.Run(() => ImageCodec.Reencode(image, BitmapEncoder.BmpEncoderId, ignoreAlpha: true)).GetAwaiter().GetResult();
            return bmp.Length > 14 ? bmp[14..] : null;
        }
        catch (Exception ex)
        {
            Log.Warning("clipboard.image", "PNG image could not be converted to DIB", ("errorType", ex.GetType().Name), ("hresult", ex.HResult), ("pngBytes", image.Length));
            return null;
        }
    }

    // MARK: File URIs (byte-compatible with Dart's Uri.encodeComponent per path segment)

    public static string PathToFileUri(string path)
    {
        var segments = path.Replace('\\', '/').Split('/');
        var encoded = string.Join("/", segments.Select(EncodeComponent));
        return "file:///" + (encoded.StartsWith('/') ? encoded[1..] : encoded);
    }

    private static string EncodeComponent(string segment)
    {
        var sb = new StringBuilder(segment.Length);
        foreach (var b in Encoding.UTF8.GetBytes(segment))
        {
            var c = (char)b;
            if (char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.' or '!' or '~' or '*' or '\'' or '(' or ')') sb.Append(c);
            else sb.Append('%').Append(b.ToString("X2"));
        }
        return sb.ToString();
    }

    public static string FileUriToPath(string uri)
    {
        if (!uri.StartsWith("file:", StringComparison.OrdinalIgnoreCase)) return "";
        var rest = uri[5..].TrimStart('/');
        return Uri.UnescapeDataString(rest).Replace('/', '\\');
    }
}

/// <summary>Test-mode clipboard: never touches the system clipboard.</summary>
public sealed class MemoryClipboard : IClipboardService
{
    public Snapshot? Current { get; private set; }
    public bool LastWithoutFormatting { get; private set; }
    public int Writes { get; private set; }

    public void Write(Snapshot snapshot, bool withoutFormatting)
    {
        Current = snapshot;
        LastWithoutFormatting = withoutFormatting;
        Writes++;
    }

    public void Clear() => Current = null;
}

/// <summary>WIC image conversions (kept out of the unsafe clipboard class: async code can't be unsafe).</summary>
internal static class ImageCodec
{
    public static async Task<(byte[], int, int)> Reencode(byte[] input, Guid encoderId, bool ignoreAlpha = false)
    {
        using var source = new InMemoryRandomAccessStream();
        await source.WriteAsync(input.AsBuffer());
        source.Seek(0);
        var decoder = await BitmapDecoder.CreateAsync(source);
        using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, ignoreAlpha ? BitmapAlphaMode.Ignore : BitmapAlphaMode.Straight);
        using var output = new InMemoryRandomAccessStream();
        var encoder = await BitmapEncoder.CreateAsync(encoderId, output);
        encoder.SetSoftwareBitmap(bitmap);
        await encoder.FlushAsync();
        var bytes = new byte[output.Size];
        output.Seek(0);
        await output.ReadAsync(bytes.AsBuffer(), (uint)bytes.Length, InputStreamOptions.None);
        return (bytes, (int)decoder.PixelWidth, (int)decoder.PixelHeight);
    }

}
