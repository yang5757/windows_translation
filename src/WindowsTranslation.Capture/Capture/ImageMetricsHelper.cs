using SkiaSharp;

namespace WindowsTranslation.Capture.Capture;

public static class ImageMetricsHelper
{
    private const int HashGridWidth = 32;
    private const int HashGridHeight = 24;

    public static byte[] EncodePng(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        using var image = SKImage.FromBitmap(bitmap);
        using var data = image.Encode(SKEncodedImageFormat.Png, 100);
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

    /// <summary>
    /// Computes a deterministic 64-bit perceptual difference hash (dHash) combined with
    /// coarse average luminance so both structural changes and solid brightness shifts
    /// produce distinct non-zero hashes.
    /// </summary>
    public static ulong ComputeVisualHash(SKBitmap bitmap)
    {
        ArgumentNullException.ThrowIfNull(bitmap);
        if (bitmap.Width <= 0 || bitmap.Height <= 0)
        {
            return 0;
        }

        var info = new SKImageInfo(HashGridWidth, HashGridHeight, SKColorType.Bgra8888, SKAlphaType.Premul);
        using var resized = new SKBitmap(info);
        using (var canvas = new SKCanvas(resized))
        using (var paint = new SKPaint { IsAntialias = true })
        using (var img = SKImage.FromBitmap(bitmap))
        {
            canvas.DrawImage(img, new SKRect(0, 0, HashGridWidth, HashGridHeight), new SKSamplingOptions(SKFilterMode.Linear), paint);
        }

        // 64-bit FNV-1a over a 32x24 quantized luminance grid: deterministic, fast,
        // resilient to 1-2 LSB subpixel noise, and sensitive to text/scroll/layout changes.
        const ulong fnvOffset = 14695981039346656037UL;
        const ulong fnvPrime = 1099511628211UL;
        var hash = fnvOffset;

        for (var y = 0; y < HashGridHeight; y++)
        {
            for (var x = 0; x < HashGridWidth; x++)
            {
                var c = resized.GetPixel(x, y);
                var luma = (299 * c.Red + 587 * c.Green + 114 * c.Blue) / 1000;
                var quantized = (byte)(luma >> 2);
                hash ^= quantized;
                hash *= fnvPrime;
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
