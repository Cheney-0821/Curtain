using System.Runtime.InteropServices;
using System.Runtime.InteropServices.WindowsRuntime;
using Curtain.Core.Protection;
using Microsoft.UI.Xaml.Media;
using Microsoft.UI.Xaml.Media.Imaging;
using Windows.ApplicationModel;
using Windows.Foundation;

namespace Curtain.App.Services;

internal static class ApplicationIconLoader
{
    private const int Edge = 48;

    internal static async Task<ImageSource?> LoadAsync(ProtectedAppIdentity identity)
    {
        if (identity.ApplicationUserModelId is { Length: > 0 } appId)
        {
            try
            {
                var logo = AppInfo.GetFromAppUserModelId(appId)?.DisplayInfo.GetLogo(new Size(Edge, Edge));
                if (logo is not null)
                {
                    using var stream = await logo.OpenReadAsync();
                    var image = new BitmapImage { DecodePixelWidth = Edge };
                    await image.SetSourceAsync(stream);
                    return image;
                }
            }
            catch (Exception ex) when (ex is COMException or IOException or UnauthorizedAccessException or ArgumentException)
            { /* Unavailable package logos can still have an executable icon. */ }
        }

        byte[]? pixels = await Task.Run(() => ReadExecutablePixels(identity.ExecutablePath));
        if (pixels is null) return null;
        var bitmap = new WriteableBitmap(Edge, Edge);
        using (var buffer = bitmap.PixelBuffer.AsStream()) buffer.Write(pixels);
        bitmap.Invalidate();
        return bitmap;
    }

    private static byte[]? ReadExecutablePixels(string path)
    {
        if (!File.Exists(path)) return null;
        if (SHDefExtractIconW(path, 0, 0, out nint icon, 0, Edge) != 0 || icon == 0)
        {
            if (icon != 0) DestroyIcon(icon);
            ExtractIconExW(path, 0, out icon, 0, 1);
        }
        if (icon == 0) return null;
        try { return DrawIcon(icon); }
        finally { DestroyIcon(icon); }
    }

    private static byte[]? DrawIcon(nint icon)
    {
        const uint normal = 3, maskOnly = 1;
        nint dc = CreateCompatibleDC(0);
        if (dc == 0) return null;
        nint dib = 0, previous = 0;
        try
        {
            var info = new BitmapInfo
            {
                HeaderSize = 40, Width = Edge, Height = -Edge, Planes = 1, BitsPerPixel = 32
            };
            dib = CreateDIBSection(dc, ref info, 0, out nint bits, 0, 0);
            if (dib == 0 || bits == 0) return null;
            previous = SelectObject(dc, dib);
            if (previous == 0 || previous == -1) return null;

            var pixels = new byte[Edge * Edge * 4];
            Marshal.Copy(pixels, 0, bits, pixels.Length);
            if (!DrawIconEx(dc, 0, 0, icon, Edge, Edge, 0, 0, normal)) return null;
            GdiFlush();
            Marshal.Copy(bits, pixels, 0, pixels.Length);
            for (int i = 3; i < pixels.Length; i += 4)
                if (pixels[i] != 0) return pixels;

            // Legacy icons can carry transparency in the AND mask instead of the alpha channel.
            if (!DrawIconEx(dc, 0, 0, icon, Edge, Edge, 0, 0, maskOnly)) return null;
            GdiFlush();
            var mask = new byte[pixels.Length];
            Marshal.Copy(bits, mask, 0, mask.Length);
            bool hasPixels = false;
            for (int i = 0; i < pixels.Length; i += 4)
                if (mask[i] < 128) { pixels[i + 3] = 255; hasPixels = true; }
                else Array.Clear(pixels, i, 4);
            return hasPixels ? pixels : null;
        }
        finally
        {
            if (previous != 0 && previous != -1) SelectObject(dc, previous);
            if (dib != 0) DeleteObject(dib);
            DeleteDC(dc);
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct BitmapInfo
    {
        public uint HeaderSize;
        public int Width, Height;
        public ushort Planes, BitsPerPixel;
        public uint Compression, ImageSize;
        public int HorizontalResolution, VerticalResolution;
        public uint ColorsUsed, ImportantColors, ColorTableEntry;
    }

    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern int SHDefExtractIconW(string path, int index, uint flags,
        out nint largeIcon, nint smallIcon, uint size);
    [DllImport("shell32.dll", CharSet = CharSet.Unicode, ExactSpelling = true)]
    private static extern uint ExtractIconExW(string path, int index, out nint largeIcon, nint smallIcon, uint count);
    [DllImport("user32.dll")] private static extern bool DestroyIcon(nint icon);
    [DllImport("user32.dll")] private static extern bool DrawIconEx(nint dc, int x, int y, nint icon,
        int width, int height, uint step, nint background, uint flags);
    [DllImport("gdi32.dll")] private static extern nint CreateCompatibleDC(nint dc);
    [DllImport("gdi32.dll")] private static extern nint CreateDIBSection(nint dc, ref BitmapInfo info,
        uint colors, out nint bits, nint section, uint offset);
    [DllImport("gdi32.dll")] private static extern nint SelectObject(nint dc, nint item);
    [DllImport("gdi32.dll")] private static extern bool DeleteDC(nint dc);
    [DllImport("gdi32.dll")] private static extern bool DeleteObject(nint item);
    [DllImport("gdi32.dll")] private static extern bool GdiFlush();
}
