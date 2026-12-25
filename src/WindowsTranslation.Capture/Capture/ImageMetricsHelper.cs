using SkiaSharp;

namespace WindowsTranslation.Capture.Capture;

public static class ImageMetricsHelper
{
    public static byte[] EncodePng(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        // The screenshot is an in-memory OCR input. Favor low latency over minimum PNG size.
        using var pixels = bitmap.PeekPixels();
        using var data = pixels.Encode(new SKPngEncoderOptions(SKPngEncoderFilterFlags.None, 3))
            ?? throw new InvalidOperationException("无法编码截图。");
        return data.ToArray();
    }

    public static ulong ComputeVisualHash(byte[] pngBytes)
    {
        if (pngBytes is null || pngBytes.Length == 0)
        {
            return 0;
        }

        using var bitmap = SKBitmap.Decode(pngBytes);
        return bitmap is null ? 0 : ComputeVisualHash(bitmap);
    }

    // Four-pixel spacing catches small text changes that a 32x24 thumbnail can miss.
    // Read the native BGRA rows directly, ignoring GDI alpha and the lowest color bits.
    public static ulong ComputeVisualHash(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (bitmap.Width <= 0 || bitmap.Height <= 0) return 0;

        const ulong fnvOffset = 14695981039346656037UL;
        const ulong fnvPrime = 1099511628211UL;
        var width = bitmap.Width;
        var height = bitmap.Height;
        var stride = bitmap.RowBytes;
        var hash = (fnvOffset ^ (uint)width) * fnvPrime;
        hash = (hash ^ (uint)height) * fnvPrime;
        var bgra = bitmap.ColorType == SKColorType.Bgra8888;
        ReadOnlySpan<byte> pixels = bitmap.GetPixelSpan();
        for (var y = 0; y < height; y += 4)
        {
            for (var x = 0; x < width; x += 4)
            {
                var offset = y * stride + x * 4;
                var rgb = bgra
                    ? (uint)(pixels[offset] | pixels[offset + 1] << 8 | pixels[offset + 2] << 16)
                    : (uint)bitmap.GetPixel(x, y);
                hash = (hash ^ (rgb & 0x00FCFCFCu)) * fnvPrime;
            }
        }

        return hash == 0 ? 1UL : hash;
    }

    /// <summary>
    /// Detects pure-black frames typically returned by DRM-protected or hardware-protected windows.
    /// </summary>
    public static bool IsLikelyProtectedBlackFrame(SKBitmap bitmap, double blackPixelRatioThreshold = 0.995)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            return true;
        }

        var stepX = Math.Max(1, bitmap.Width / 64);
        var stepY = Math.Max(1, bitmap.Height / 64);

        var totalSamples = 0;
        var blackSamples = 0;

        for (var y = 0; y < bitmap.Height; y += stepY)
        {
            for (var x = 0; x < bitmap.Width; x += stepX)
            {
                var c = bitmap.GetPixel(x, y);
                totalSamples++;
                if (c.Red <= 2 && c.Green <= 2 && c.Blue <= 2)
                {
                    blackSamples++;
                }
            }
        }

        return totalSamples == 0 || (double)blackSamples / totalSamples >= blackPixelRatioThreshold;
    }
}
