using System.IO;
using System.Windows.Media;
using System.Windows.Media.Imaging;

namespace AiroSharePlay.App;

/// <summary>
/// Builds FileIcon JPEG preview thumbnails (&lt;= 480 px, &lt;= 96 KiB,
/// EXIF-oriented, alpha composited over white) for outbound AirDrop /Ask prompts.
/// </summary>
public static class AirDropMediaHelper
{
    static readonly HashSet<string> ImageExts = new(StringComparer.OrdinalIgnoreCase)
    {
        ".png", ".jpg", ".jpeg", ".gif", ".bmp", ".tif", ".tiff", ".heic", ".heif", ".webp",
    };

    public static bool IsImage(string path) =>
        !string.IsNullOrWhiteSpace(path) && ImageExts.Contains(Path.GetExtension(path));

    public static byte[]? TryBuildAirDropFileIcon(IEnumerable<string> files)
    {
        const int maxDim = 480;
        const int maxBytes = 98_304;

        foreach (var path in files)
        {
            if (!IsImage(path) || !File.Exists(path))
                continue;
            try
            {
                var src = TryLoadBitmap(path);
                if (src is null || src.PixelWidth <= 0 || src.PixelHeight <= 0) continue;

                BitmapSource scaled = src;
                int longest = Math.Max(src.PixelWidth, src.PixelHeight);
                if (longest > maxDim)
                {
                    double factor = (double)maxDim / longest;
                    scaled = new TransformedBitmap(src, new ScaleTransform(factor, factor));
                }

                var bgra = new FormatConvertedBitmap(scaled, PixelFormats.Bgra32, null, 0);
                int w = bgra.PixelWidth;
                int h = bgra.PixelHeight;
                if (w <= 0 || h <= 0) continue;

                int bgraStride = w * 4;
                var bgraBytes = new byte[bgraStride * h];
                bgra.CopyPixels(bgraBytes, bgraStride, 0);

                // Flatten alpha onto opaque white in RGB24 for clean JPEG preview encoding.
                int rgbStride = w * 3;
                var rgb = new byte[rgbStride * h];
                int dst = 0;
                for (int i = 0; i < bgraBytes.Length; i += 4)
                {
                    int b = bgraBytes[i];
                    int g = bgraBytes[i + 1];
                    int r = bgraBytes[i + 2];
                    int a = bgraBytes[i + 3];
                    if (a < 255)
                    {
                        int inv = 255 - a;
                        r = (r * a + 255 * inv) / 255;
                        g = (g * a + 255 * inv) / 255;
                        b = (b * a + 255 * inv) / 255;
                    }
                    rgb[dst++] = (byte)r;
                    rgb[dst++] = (byte)g;
                    rgb[dst++] = (byte)b;
                }

                var flattened = BitmapSource.Create(w, h, 96, 96, PixelFormats.Rgb24, null, rgb, rgbStride);
                flattened.Freeze();

                foreach (int q in new[] { 85, 72, 58, 42 })
                {
                    using var ms = new MemoryStream();
                    var enc = new JpegBitmapEncoder { QualityLevel = q };
                    enc.Frames.Add(BitmapFrame.Create(flattened));
                    enc.Save(ms);
                    var bytes = ms.ToArray();
                    if (bytes is { Length: >= 16 and <= maxBytes } &&
                        bytes[0] == 0xFF && bytes[1] == 0xD8 && bytes[2] == 0xFF)
                    {
                        return bytes;
                    }
                }
            }
            catch
            {
                // Try the next image in the batch if this one cannot be decoded.
            }
        }
        return null;
    }

    static BitmapSource? TryLoadBitmap(string path)
    {
        try
        {
            using var fs = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
            var decoder = BitmapDecoder.Create(fs, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
            var frame = decoder.Frames.FirstOrDefault();
            if (frame is null) return null;
            var oriented = ApplyExifOrientation(frame);
            oriented.Freeze();
            return oriented;
        }
        catch { return null; }
    }

    static BitmapSource ApplyExifOrientation(BitmapFrame frame)
    {
        try
        {
            if (frame.Metadata is BitmapMetadata meta && meta.ContainsQuery("System.Photo.Orientation"))
            {
                var raw = meta.GetQuery("System.Photo.Orientation");
                var orientation = raw is ushort u ? u : raw is int i ? (ushort)i : (ushort)1;
                Transform? transform = orientation switch
                {
                    2 => new ScaleTransform(-1, 1),
                    3 => new RotateTransform(180),
                    4 => new ScaleTransform(1, -1),
                    6 => new RotateTransform(90),
                    8 => new RotateTransform(270),
                    _ => null,
                };
                if (transform is not null)
                    return new TransformedBitmap(frame, transform);
            }
        }
        catch { }
        return frame;
    }

    public static void VerifySelfTest(string tempDir)
    {
        var pngPath = Path.Combine(tempDir, "thumb_wide.png");
        const int pw = 960, ph = 480;
        var pixels = new byte[pw * ph * 4];
        for (int i = 0; i < pixels.Length; i += 4)
        {
            pixels[i] = 200;
            pixels[i + 1] = 120;
            pixels[i + 2] = 40;
            pixels[i + 3] = 128;
        }
        var src = BitmapSource.Create(pw, ph, 96, 96, PixelFormats.Bgra32, null, pixels, pw * 4);
        var enc = new PngBitmapEncoder();
        enc.Frames.Add(BitmapFrame.Create(src));
        using (var fs = File.Create(pngPath)) enc.Save(fs);

        var txtPath = Path.Combine(tempDir, "note.txt");
        File.WriteAllText(txtPath, "hello");

        if (TryBuildAirDropFileIcon([txtPath]) is not null)
            throw new InvalidOperationException("Non-image file must not produce FileIcon");

        var jpg = Task.Run(() => TryBuildAirDropFileIcon([txtPath, pngPath])).GetAwaiter().GetResult();
        if (jpg is null || jpg.Length < 16 || jpg.Length > 98_304 ||
            jpg[0] != 0xFF || jpg[1] != 0xD8 || jpg[2] != 0xFF)
        {
            throw new InvalidOperationException("Failed to encode AirDrop FileIcon JPEG thumbnail");
        }

        using var ms = new MemoryStream(jpg, writable: false);
        var dec = BitmapDecoder.Create(ms, BitmapCreateOptions.PreservePixelFormat, BitmapCacheOption.OnLoad);
        var frame = dec.Frames.FirstOrDefault()
            ?? throw new InvalidOperationException("Decoded FileIcon thumbnail had no frame");
        if (frame.PixelWidth != 480 || frame.PixelHeight != 240)
            throw new InvalidOperationException($"Expected 480x240 FileIcon thumbnail, got {frame.PixelWidth}x{frame.PixelHeight}");
    }
}
