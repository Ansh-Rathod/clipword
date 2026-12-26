using System.Diagnostics;
using System.Runtime.InteropServices.WindowsRuntime;
using Windows.Graphics.Imaging;
using Windows.Media.Ocr;
using Windows.Storage.Streams;

namespace Clipword.Core;

/// <summary>Display names for app ids (exe paths), e.g. "c:\…\chrome.exe" → "Google Chrome".</summary>
public static class AppNames
{
    private static readonly Dictionary<string, string> Cache = new(StringComparer.OrdinalIgnoreCase);

    public static string Name(string? appId)
    {
        if (string.IsNullOrEmpty(appId) || appId == "unknown") return "Unknown";
        lock (Cache)
        {
            if (Cache.TryGetValue(appId, out var cached)) return cached;
        }
        var name = Describe(appId);
        lock (Cache) Cache[appId] = name;
        return name;
    }

    private static string Describe(string appId)
    {
        try
        {
            if (File.Exists(appId))
            {
                var info = FileVersionInfo.GetVersionInfo(appId);
                var description = info.FileDescription?.Trim();
                if (!string.IsNullOrEmpty(description) && description.Length <= 40) return description;
                if (!string.IsNullOrWhiteSpace(info.ProductName)) return info.ProductName.Trim();
            }
        }
        catch (Exception ex)
        {
            Log.Debug("apps", "app display name could not be read", ("app", LogMeta.App(appId)), ("errorType", ex.GetType().Name));
        }
        var norm = appId.Replace('/', '\\');
        var file = norm[(norm.LastIndexOf('\\') + 1)..];
        var dot = file.LastIndexOf('.');
        var stem = dot > 0 ? file[..dot] : file;
        if (stem.Length == 0) return "Unknown";
        return char.ToUpperInvariant(stem[0]) + stem[1..];
    }
}

/// <summary>Text recognition for copied images (the Mac app's Vision OCR), via Windows.Media.Ocr.</summary>
public static class OcrService
{
    public static async Task<string?> RecognizeAsync(byte[] imageData)
    {
        try
        {
            var engine = OcrEngine.TryCreateFromUserProfileLanguages();
            if (engine is null) return null;
            using var stream = new InMemoryRandomAccessStream();
            await stream.WriteAsync(imageData.AsBuffer());
            stream.Seek(0);
            var decoder = await BitmapDecoder.CreateAsync(stream);
            // OCR has a maximum image dimension; scale big screenshots down.
            var max = OcrEngine.MaxImageDimension;
            var transform = new BitmapTransform();
            if (decoder.PixelWidth > max || decoder.PixelHeight > max)
            {
                var scale = Math.Min((double)max / decoder.PixelWidth, (double)max / decoder.PixelHeight);
                transform.ScaledWidth = (uint)(decoder.PixelWidth * scale);
                transform.ScaledHeight = (uint)(decoder.PixelHeight * scale);
            }
            using var bitmap = await decoder.GetSoftwareBitmapAsync(BitmapPixelFormat.Bgra8, BitmapAlphaMode.Premultiplied, transform,
                ExifOrientationMode.RespectExifOrientation, ColorManagementMode.DoNotColorManage);
            var result = await engine.RecognizeAsync(bitmap);
            var lines = result.Lines.Select(l => l.Text).Where(t => !string.IsNullOrWhiteSpace(t)).ToList();
            return lines.Count == 0 ? null : string.Join("\n", lines);
        }
        catch (Exception ex)
        {
            Log.Warning("ocr", "image text recognition failed", ("errorType", ex.GetType().Name), ("hresult", ex.HResult), ("imageBytes", imageData.Length));
            return null;
        }
    }
}
