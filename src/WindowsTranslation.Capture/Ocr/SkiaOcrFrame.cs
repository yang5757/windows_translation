using SkiaSharp;
using WindowsTranslation.Core.Interfaces;
using WindowsTranslation.Core.Models;

namespace WindowsTranslation.Capture.Ocr;

internal interface ISkiaOcrEngine
{
    Task<OcrResult> RecognizeAsync(SkiaOcrFrame frame, CancellationToken ct);
}

// One request owns the original pixels until layout completes. WinRT still reads the PNG.
internal sealed class SkiaOcrFrame(byte[] pngBytes) : IDisposable
{
    private readonly Lazy<SKBitmap?> _bitmap = new(() => pngBytes.Length > 0 ? SKBitmap.Decode(pngBytes) : null);

    public byte[] PngBytes => pngBytes;
    public SKBitmap? Bitmap => _bitmap.Value;

    public static async Task<OcrResult> RecognizeStandaloneAsync(ISkiaOcrEngine engine, byte[] pngBytes, CancellationToken ct)
    {
        using var frame = new SkiaOcrFrame(pngBytes);
        return await engine.RecognizeAsync(frame, ct).ConfigureAwait(false);
    }

    public Task<OcrResult> RecognizeAsync(IOcrEngine engine, CancellationToken ct) =>
        engine is ISkiaOcrEngine skia
            ? skia.RecognizeAsync(this, ct)
            : engine.RecognizeAsync(pngBytes, ct);

    public void Dispose()
    {
        if (_bitmap.IsValueCreated) _bitmap.Value?.Dispose();
    }
}
