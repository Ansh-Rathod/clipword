using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;

namespace Clipword;

/// <summary>Icons of source apps (exe paths), extracted once with the shell and cached as bitmaps.</summary>
public static unsafe partial class AppIcons
{
    private static readonly Dictionary<string, ImageSource?> Cache = new(StringComparer.OrdinalIgnoreCase);

    [StructLayout(LayoutKind.Sequential, CharSet = CharSet.Unicode)]
    private struct SHFILEINFOW
    {
        public nint hIcon;
        public int iIcon;
        public uint dwAttributes;
        public fixed char szDisplayName[260];
        public fixed char szTypeName[80];
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct ICONINFO { public int fIcon; public int xHotspot, yHotspot; public nint hbmMask, hbmColor; }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAPINFOHEADER
    {
        public int biSize, biWidth, biHeight;
        public short biPlanes, biBitCount;
        public int biCompression, biSizeImage, biXPelsPerMeter, biYPelsPerMeter, biClrUsed, biClrImportant;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BITMAP { public int bmType, bmWidth, bmHeight, bmWidthBytes; public short bmPlanes, bmBitsPixel; public nint bmBits; }

    [LibraryImport("shell32.dll", EntryPoint = "SHGetFileInfoW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint SHGetFileInfo(string path, uint attributes, SHFILEINFOW* info, uint size, uint flags);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool GetIconInfo(nint icon, ICONINFO* info);
    [LibraryImport("user32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DestroyIcon(nint icon);
    [LibraryImport("gdi32.dll")] private static partial int GetObjectW(nint obj, int size, void* buffer);
    [LibraryImport("gdi32.dll")] private static partial int GetDIBits(nint dc, nint bitmap, uint start, uint lines, void* bits, BITMAPINFOHEADER* info, uint usage);
    [LibraryImport("gdi32.dll")] [return: MarshalAs(UnmanagedType.Bool)] private static partial bool DeleteObject(nint obj);
    [LibraryImport("user32.dll")] private static partial nint GetDC(nint hwnd);
    [LibraryImport("user32.dll")] private static partial int ReleaseDC(nint hwnd, nint dc);

    public static ImageSource? Get(string? appId)
    {
        if (string.IsNullOrEmpty(appId) || appId == "unknown") return null;
        if (Cache.TryGetValue(appId, out var cached)) return cached;
        ImageSource? source = null;
        try { source = Extract(appId); }
        catch (Exception ex) { Core.Log.Debug("appicons", "app icon extraction failed", ("app", Core.LogMeta.App(appId)), ("errorType", ex.GetType().Name), ("hresult", ex.HResult)); }
        Cache[appId] = source;
        return source;
    }

    private static ImageSource? Extract(string path)
    {
        if (!File.Exists(path)) return null;
        const uint SHGFI_ICON = 0x100, SHGFI_LARGEICON = 0x0;
        SHFILEINFOW info;
        if (SHGetFileInfo(path, 0, &info, (uint)sizeof(SHFILEINFOW), SHGFI_ICON | SHGFI_LARGEICON) == 0 || info.hIcon == 0) return null;
        try
        {
            ICONINFO iconInfo;
            if (!GetIconInfo(info.hIcon, &iconInfo)) return null;
            try
            {
                if (iconInfo.hbmColor == 0) return null;
                BITMAP bm;
                GetObjectW(iconInfo.hbmColor, sizeof(BITMAP), &bm);
                int w = bm.bmWidth, h = bm.bmHeight;
                var header = new BITMAPINFOHEADER { biSize = sizeof(BITMAPINFOHEADER), biWidth = w, biHeight = -h, biPlanes = 1, biBitCount = 32 };
                var pixels = new byte[w * h * 4];
                var dc = GetDC(0);
                fixed (byte* p = pixels) GetDIBits(dc, iconInfo.hbmColor, 0, (uint)h, p, &header, 0);
                ReleaseDC(0, dc);
                // Old-style icons have no alpha channel: treat them as opaque.
                var hasAlpha = false;
                for (var i = 3; i < pixels.Length; i += 4) if (pixels[i] != 0) { hasAlpha = true; break; }
                if (!hasAlpha) for (var i = 3; i < pixels.Length; i += 4) pixels[i] = 255;
                // WriteableBitmap expects premultiplied BGRA.
                for (var i = 0; i < pixels.Length; i += 4)
                {
                    var a = pixels[i + 3];
                    if (a == 255) continue;
                    pixels[i] = (byte)(pixels[i] * a / 255);
                    pixels[i + 1] = (byte)(pixels[i + 1] * a / 255);
                    pixels[i + 2] = (byte)(pixels[i + 2] * a / 255);
                }
                var bitmap = new WriteableBitmap(w, h);
                using (var stream = bitmap.PixelBuffer.AsStream()) stream.Write(pixels, 0, pixels.Length);
                bitmap.Invalidate();
                return bitmap;
            }
            finally
            {
                if (iconInfo.hbmColor != 0) DeleteObject(iconInfo.hbmColor);
                if (iconInfo.hbmMask != 0) DeleteObject(iconInfo.hbmMask);
            }
        }
        finally
        {
            DestroyIcon(info.hIcon);
        }
    }
}
