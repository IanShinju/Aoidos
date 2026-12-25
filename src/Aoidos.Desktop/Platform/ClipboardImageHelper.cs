using System.Runtime.InteropServices;
using Avalonia.Input;
using Avalonia.Input.Platform;
using Avalonia.Media.Imaging;
using Avalonia.Platform.Storage;

namespace Aoidos.Desktop.Platform;

/// <summary>
/// Strictly validates, decodes, and saves cover photos from file upload, drag-and-drop,
/// or Ctrl+V clipboard paste (both Windows screenshots/copied web images and Explorer photo files).
/// Rejects any non-image file or text cleanly.
/// </summary>
public static class ClipboardImageHelper
{
    private static readonly HashSet<string> AllowedExtensions = new(StringComparer.OrdinalIgnoreCase)
        { ".png", ".jpg", ".jpeg", ".webp", ".bmp" };

    public static string CoversDirectory
    {
        get
        {
            var dir = Path.Combine(
                Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
                "Aoidos",
                "covers");
            Directory.CreateDirectory(dir);
            return dir;
        }
    }

    public static bool IsAllowedPhotoFile(string path) =>
        !string.IsNullOrWhiteSpace(path) &&
        File.Exists(path) &&
        AllowedExtensions.Contains(Path.GetExtension(path));

    public static (Bitmap Preview, string SavedPath)? TryImportPhotoFile(string sourcePath)
    {
        if (!IsAllowedPhotoFile(sourcePath))
            return null;

        try
        {
            using var fs = File.OpenRead(sourcePath);
            return DecodeAndSaveCover(fs);
        }
        catch
        {
            return null;
        }
    }

    public static async Task<(Bitmap Preview, string SavedPath)?> TryReadPhotoFromClipboardAsync(IClipboard? clipboard)
    {
        // 1) Check copied image file(s) from Explorer via Avalonia clipboard
        if (clipboard is not null)
        {
            try
            {
                var filesObj = await clipboard.GetDataAsync(DataFormats.Files);
                if (filesObj is IEnumerable<IStorageItem> items)
                {
                    foreach (var item in items)
                    {
                        var path = item.TryGetLocalPath();
                        if (path is not null && IsAllowedPhotoFile(path))
                        {
                            var imported = TryImportPhotoFile(path);
                            if (imported is not null)
                                return imported;
                        }
                    }
                }
            }
            catch { }

            // 2) Check PNG / image/png bytes via Avalonia clipboard
            foreach (var fmt in new[] { "PNG", "image/png", "image/jpeg" })
            {
                try
                {
                    var data = await clipboard.GetDataAsync(fmt);
                    if (data is byte[] bytes && bytes.Length > 32)
                    {
                        using var ms = new MemoryStream(bytes);
                        var res = DecodeAndSaveCover(ms);
                        if (res is not null)
                            return res;
                    }
                    else if (data is Stream s)
                    {
                        var res = DecodeAndSaveCover(s);
                        if (res is not null)
                            return res;
                    }
                }
                catch { }
            }
        }

        // 3) Native Windows Clipboard fallback (handles PrintScreen, Snipping Tool, and browser "Copy Image" CF_DIB/PNG)
        if (OperatingSystem.IsWindows())
        {
            var rawBytes = TryReadWin32ClipboardImageBytes();
            if (rawBytes is { Length: > 32 })
            {
                try
                {
                    using var ms = new MemoryStream(rawBytes);
                    return DecodeAndSaveCover(ms);
                }
                catch { }
            }
        }

        return null;
    }

    private static (Bitmap Preview, string SavedPath)? DecodeAndSaveCover(Stream source)
    {
        try
        {
            using var mem = new MemoryStream();
            source.CopyTo(mem);
            if (mem.Length < 16 || mem.Length > 25 * 1024 * 1024)
                return null;

            mem.Position = 0;
            // Decode strictly as image (throws if invalid/non-photo!) and downscale to crisp 512px max
            var decoded = Bitmap.DecodeToWidth(mem, 512);
            var outPath = Path.Combine(CoversDirectory, $"cover_{Guid.NewGuid():N}.png");
            decoded.Save(outPath);
            return (decoded, outPath);
        }
        catch
        {
            return null;
        }
    }

    // --- Minimal Win32 Clipboard P/Invoke for CF_DIB & PNG (zero WinForms/GDI+ bloat) ---
    private const uint CF_DIB = 8;

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool OpenClipboard(IntPtr hWndNewOwner);

    [DllImport("user32.dll", SetLastError = true)]
    private static extern bool CloseClipboard();

    [DllImport("user32.dll")]
    private static extern bool IsClipboardFormatAvailable(uint format);

    [DllImport("user32.dll")]
    private static extern IntPtr GetClipboardData(uint uFormat);

    [DllImport("user32.dll", CharSet = CharSet.Unicode)]
    private static extern uint RegisterClipboardFormat(string lpszFormat);

    [DllImport("kernel32.dll")]
    private static extern IntPtr GlobalLock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern bool GlobalUnlock(IntPtr hMem);

    [DllImport("kernel32.dll")]
    private static extern UIntPtr GlobalSize(IntPtr hMem);

    private static byte[]? TryReadWin32ClipboardImageBytes()
    {
        if (!OpenClipboard(IntPtr.Zero))
            return null;

        try
        {
            // Prefer native PNG format when browser/app provides it (preserves alpha & quality)
            var pngFmt = RegisterClipboardFormat("PNG");
            if (pngFmt != 0 && IsClipboardFormatAvailable(pngFmt))
            {
                var pngData = CopyGlobalBytes(GetClipboardData(pngFmt));
                if (pngData is { Length: > 32 })
                    return pngData;
            }

            // Fallback to standard Windows CF_DIB (wrap with 14-byte BITMAPFILEHEADER -> valid BMP)
            if (IsClipboardFormatAvailable(CF_DIB))
            {
                var dib = CopyGlobalBytes(GetClipboardData(CF_DIB));
                if (dib is { Length: > 40 })
                    return WrapDibAsBmp(dib);
            }
        }
        catch { }
        finally
        {
            CloseClipboard();
        }

        return null;
    }

    private static byte[]? CopyGlobalBytes(IntPtr hGlobal)
    {
        if (hGlobal == IntPtr.Zero)
            return null;

        var size = (long)GlobalSize(hGlobal);
        if (size <= 0 || size > 32 * 1024 * 1024)
            return null;

        var ptr = GlobalLock(hGlobal);
        if (ptr == IntPtr.Zero)
            return null;

        try
        {
            var bytes = new byte[size];
            Marshal.Copy(ptr, bytes, 0, (int)size);
            return bytes;
        }
        finally
        {
            GlobalUnlock(hGlobal);
        }
    }

    private static byte[] WrapDibAsBmp(byte[] dib)
    {
        int headerSize = BitConverter.ToInt32(dib, 0);
        ushort bitCount = BitConverter.ToUInt16(dib, 14);
        int compression = BitConverter.ToInt32(dib, 16);
        int clrUsed = BitConverter.ToInt32(dib, 32);

        int paletteSize = clrUsed > 0
            ? clrUsed * 4
            : (bitCount <= 8 ? (1 << bitCount) * 4 : (compression == 3 && headerSize == 40 ? 12 : 0));

        int fileSize = 14 + dib.Length;
        int pixelOffset = 14 + headerSize + paletteSize;

        var bmp = new byte[fileSize];
        bmp[0] = (byte)'B';
        bmp[1] = (byte)'M';
        BitConverter.TryWriteBytes(bmp.AsSpan(2, 4), fileSize);
        BitConverter.TryWriteBytes(bmp.AsSpan(10, 4), pixelOffset);
        Buffer.BlockCopy(dib, 0, bmp, 14, dib.Length);
        return bmp;
    }
}
